using System.Numerics;
using LexCutscene.Dialogue;
using LexCutscene.Util;

namespace LexCutscene.Gen;

static class Audit
{
    public static DofKey Focus(NodePlan n, float t)
    {
        var k = n.Dof.LastOrDefault(d => d.T <= t);
        if (k == null) return new();
        var prev = n.Dof.LastOrDefault(d => d.T < k.T);
        if (prev == null || k.InterpolateSeconds <= 0) return k;
        float u = Math.Min(1, (t - k.T) / k.InterpolateSeconds);
        return new() { Focus = MathX.Lerp(prev.Focus, k.Focus, u), Inner = MathX.Lerp(prev.Inner, k.Inner, u), Blur = MathX.Lerp(prev.Blur, k.Blur, u) };
    }

    public static IEnumerable<(string Label, Vector3 From, Vector3 To, float Distance)> Near(Dictionary<string, BodyPose> bodies)
    {
        foreach (var (actor, p) in bodies)
            foreach (var (other, q) in bodies)
            {
                if (actor == other) continue;
                foreach (var (bone, j) in p.World)
                {
                    if (!bone.Contains("Finger") || !bone.EndsWith('2')) continue;
                    foreach (var eye in new[] { "Eye_Left", "Eye_Right" })
                        if (q.World.TryGetValue(eye, out var e) && Vector3.Distance(j.P, e.P) is float dist && dist < 3)
                            yield return ($"{actor} fingertip near {other} eye", j.P, e.P, dist);
                }
                if (string.CompareOrdinal(actor, other) > 0) continue;
                foreach (var (bone, limit) in new[] { ("Nose", 2.2f), ("Chest1", 16f), ("Head", 14f), ("Pelvis", 14f) })
                    if (p.World.TryGetValue(bone, out var a) && q.World.TryGetValue(bone, out var b) && Vector3.Distance(a.P, b.P) is float d && d < limit)
                        yield return ($"{actor} / {other} {bone} clearance", a.P, b.P, d);
            }
    }

    public static object Run(Plan plan, Rig rig, DialogueDoc doc, string loc, string main, int fps, string id)
    {
        var check = Checker.Run(plan, loc, loc == null ? null : main, doc);
        var nodes = plan.Nodes.Where(n => !n.Keep && n.Shots.Count > 0 && n.Length > 0).ToList();
        if (id != null && !nodes.Any(n => n.Id == id)) throw new UsageException("Expected a generated node with shots");
        var samples = new List<object>();
        var flags = new List<object>();
        flags.AddRange(check.Pacing.Issues.Where(issue => id == null || issue.Node == id));
        var ends = new Dictionary<(string, string), (BodyPose Start, BodyPose End)>();
        foreach (var issue in Acting.Problems(plan, doc).Where(p => id == null || id == p.Node.Id))
            flags.Add(new { node = issue.Node.Id, issue.Actor, time = issue.Key.T, issue.Reason });
        int frames = 0;
        foreach (var n in nodes.Where(n => id == null || n.Id == id))
        {
            var review = new Dictionary<string, (float Time, float Amount)>();
            void Flag(string reason, float time, float amount = 1)
            {
                if (!review.TryGetValue(reason, out var old) || old.Amount < amount) review[reason] = (time, amount);
            }
            int steps = (int)Math.Ceiling(n.Length * fps);
            var actors = n.Gestures.Keys.Where(a => n.ActorKeys.ContainsKey(a)).ToArray();
            var previous = new Dictionary<string, BodyPose>();
            var feet = new Dictionary<(string, string), List<Vector3>>();
            var distances = new List<float>();
            var dir = plan.Spec.Directions.GetValueOrDefault(n.Id);
            float worstEyes = 0, worstSpeed = 0;
            for (int f = 0; f <= steps; f++)
            {
                float t = n.Length * f / steps;
                frames++;
                var bodies = actors.ToDictionary(a => a, a => rig.At(n, a, t));
                var shot = n.Shots.LastOrDefault(s => s.Start <= t) ?? n.Shots[0];
                var cam = Scene.CamAt(shot, t);
                var dof = Focus(n, t);
                foreach (var (a, p) in bodies)
                {
                    if (!p.World.TryGetValue("Head", out var head)) { Flag(a + " missing head", t); continue; }
                    if (f == 0) ends[(n.Id, a)] = (p, p);
                    if (f == steps) ends[(n.Id, a)] = (ends[(n.Id, a)].Start, p);
                    worstEyes = Math.Max(worstEyes, p.EyeAngle);
                    if (p.EyeAngle > 28) Flag(a + " eye rotation (degrees)", t, p.EyeAngle);
                    if (previous.TryGetValue(a, out var before) && before.World.TryGetValue("Head", out var last))
                    {
                        float speed = Rig.Angle(last.Q, head.Q) * steps / n.Length;
                        worstSpeed = Math.Max(speed, worstSpeed);
                        if (speed > 180) Flag(a + " abrupt head movement (degrees/s)", t, speed);
                    }
                    if (dof.Blur > .25f && dof.Focus > 0 && (shot.Subject == a || dir?.DualFocus == true))
                    {
                        float miss = Math.Abs(Vector3.Distance(cam.Pos, p.World.GetValueOrDefault("Eyes", head).P) - dof.Focus) - dof.Inner;
                        if (miss > 10) Flag(a + " outside focus band (cm)", t, miss);
                    }
                    foreach (var name in new[] { "LeftAnkle", "RightAnkle" })
                    {
                        if (!p.World.TryGetValue(name, out var foot)) continue;
                        if (!feet.TryGetValue((a, name), out var path)) feet[(a, name)] = path = [];
                        path.Add(foot.P);
                    }
                }
                foreach (var hit in Near(bodies)) Flag(hit.Label + " (cm)", t, 1 / Math.Max(.01f, hit.Distance));
                foreach (var cue in dir?.Contacts ?? [])
                    if (t >= cue.Start + cue.Fade && t <= cue.End - cue.Fade)
                    {
                        float d = MotionEdits.Error(plan, rig, cue, bodies).Length();
                        if (d > 1.5f) Flag($"{cue.Actor} {cue.Bone} contact error (cm)", t, d);
                    }
                if (bodies.Count == 2 && bodies.Values.All(b => b.World.ContainsKey("Lips")))
                    distances.Add(Vector3.Distance(bodies.Values.First()["Lips"].P, bodies.Values.Last()["Lips"].P));
                previous = bodies;
            }
            foreach (var ((actor, foot), path) in feet)
            {
                float floor = path.Min(p => p.Z);
                int start = -1;
                for (int i = 0; i < path.Count; i++)
                {
                    if (path[i].Z > floor + 2 || i > 0 && MathX.FlatDist(path[i - 1], path[i]) > 85 * n.Length / steps) { start = -1; continue; }
                    if (start < 0) start = i;
                    float d = MathX.FlatDist(path[start], path[i]);
                    if (d > 4 && i - start >= .12f * fps) Flag(actor + " " + foot + " possible planted foot slide (cm)", i * n.Length / steps, d);
                }
            }
            if (n.Moment?.Contains("kiss", StringComparison.OrdinalIgnoreCase) == true && distances.Count > 0 && distances.Min() > 2)
                Flag("nearest lip gap (cm)", distances.IndexOf(distances.Min()) * n.Length / steps, distances.Min());
            if (n.Audio?.Alignment == "estimated" && dir?.Voice?.ReactionWord != null) Flag("listen to estimated word cut", n.Shots.Last().Start);
            if (n.Shots.Count > 1 && dir?.SplitEdit == null && n.Shots[1].Subject == n.Listener && n.SpeechEnd - n.Shots[1].Start > 1)
                Flag("review early reaction (seconds of speech remaining)", n.Shots[1].Start, n.SpeechEnd - n.Shots[1].Start);
            foreach (var (reason, hit) in review) flags.Add(new { node = n.Id, reason, time = hit.Time, value = reason.Contains("clearance") || reason.Contains("fingertip") ? 1 / hit.Amount : hit.Amount });
            samples.Add(new
            {
                node = n.Id,
                worstEyes,
                worstSpeed,
                lipGapCm = distances.Count == 0 ? (float?)null : distances.Min(),
                contactSeconds = distances.Count(d => d <= 1.5f) * n.Length / (steps + 1)
            });
        }
        foreach (var (a, b) in Acting.Edges(plan, doc).Where(e => id == null || e.After.Id == id || e.Before.Id == id))
        {
            var x = a.Shots[^1]; var y = b.Shots[0];
            string edge = a.Id + " → " + b.Id;
            if (!y.Held && x.Subject == y.Subject && x.Size == y.Size && Math.Abs(MathX.Wrap(x.Keys[^1].Rot[2] - y.Keys[0].Rot[2])) < 20)
                flags.Add(new { edge, reason = "similar angle jump cut" });
            foreach (var actor in a.Gestures.Keys.Intersect(b.Gestures.Keys))
            {
                if (!ends.TryGetValue((a.Id, actor), out var prev) || !ends.TryGetValue((b.Id, actor), out var next)) continue;
                foreach (var bone in new[] { "Head", "LeftWrist", "RightWrist", "Pelvis" })
                {
                    if (!prev.End.World.TryGetValue(bone, out var p) || !next.Start.World.TryGetValue(bone, out var q)) continue;
                    float angle = Rig.Angle(p.Q, q.Q), cm = Vector3.Distance(p.P, q.P);
                    if (cm > (bone == "Head" ? 9 : 22) || bone == "Head" && angle > 28) flags.Add(new { edge, actor, bone, cm, angle, reason = "pose discontinuity" });
                }
            }
        }
        return new { check.Ok, check, frames, samples, review = flags, rig.Warnings };
    }
}
