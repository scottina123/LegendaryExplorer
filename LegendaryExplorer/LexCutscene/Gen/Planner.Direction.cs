using System.Numerics;
using LexCutscene.Dialogue;
using LexCutscene.Util;

namespace LexCutscene.Gen;

sealed partial class Planner
{
    readonly Dictionary<string, PerformanceProfile> profiles = new(StringComparer.OrdinalIgnoreCase);

    void PrepareProfiles()
    {
        foreach (var (key, cm) in spec.Cast)
        {
            if (cm.Profile is not { } p) continue;
            string actor = ResolveTag(key);
            if (!actors.TryGetValue(actor, out var info) || (p.Skeleton != null && p.Skeleton != info.Skeleton)
                || p.Weight <= 0 || p.Frequency is < 0 or > 1 || p.ListenerRate <= 0 || p.SpeakerRate <= 0
                || p.Clips.Values.Any(x => x < 0))
                throw new UsageException($"Invalid profile or skeleton mismatch for {key}");
            profiles[actor] = p;
        }
    }

    (string Set, string Anim)? ProfilePose(string actor, string stance)
    {
        if (!profiles.TryGetValue(actor, out var p) || stance is not ("neutral" or "relaxed" or "open")) return null;
        foreach (var pair in p.Poses.OrderByDescending(pair => pair.Value))
            if (SplitClip(pair.Key.Split("_LC_")[0]) is { } clip && clip.Set.Contains("Standing") && Clips.Exists(clip.Set, clip.Anim))
                return (clip.Set, clip.Anim);
        return null;
    }

    void ApplyVoice(NodeInfo n, NodePlan np, NodeDirection d)
    {
        var cue = d.Voice;
        var audio = np.Audio = Voice.Read(plan.Pcc, n, cue);
        np.SpeechStart = audio.Start;
        np.SpeechEnd = Math.Min(np.Length, audio.End);
        n.Stresses = audio.Peaks;
        n.Phrases = [];
        float previous = audio.Start;
        foreach (var pause in audio.Pauses)
        {
            n.Phrases.Add(new() { Start = previous, End = pause[0] });
            previous = pause[1];
        }
        n.Phrases.Add(new() { Start = previous, End = audio.End });
        if (cue.ReactionWord != null)
        {
            if (d.ReactionLead.HasValue) throw new UsageException($"{np.Id}: reactionWord conflicts with reactionLead");
            d.ReactionAt = audio.Anchor(cue.ReactionWord, true) + cue.Offset;
        }
        foreach (var (actor, word) in cue.GestureWords ?? [])
        {
            float time = audio.Anchor(word, false) + cue.Offset;
            if (time < .15f && time >= 0)
            {
                np.Notes.Add($"{actor} word cue at {time:0.00}s shifted to first available gesture time 0.15s");
                time = .15f;
            }
            (d.GestureAt ??= [])[actor] = time;
        }
        np.Notes.Add($"Voice {audio.Source}, {audio.Alignment} word boundaries");
    }

    void DirectPerformance(NodePlan n, NodeDirection d, List<WalkSpec> walks, Dictionary<string, WalkPlan> paths)
    {
        foreach (var w in walks.Where(w => w.PlantFeet || w.Ease != 0 || w.Anticipate != 0))
        {
            if (w.Ease is < 0 or > 1 || Math.Abs(w.Anticipate) > 30) throw new UsageException($"{n.Id}: invalid walk ease or shoulder angle");
            var key = n.Gestures[ResolveTag(w.Who)].Keys.FirstOrDefault(k => k.Why == "walk");
            var path = paths[ResolveTag(w.Who)];
            if (key != null) key.Stride = new()
            {
                PlantFeet = w.PlantFeet,
                Ease = w.Ease,
                Anticipate = w.Anticipate,
                End = path.AnchorAtStart ? path.ClipEnd : path.Clip.Length
            };
        }
        if (d == null) return;
        if (d.SplitEdit != null && (d.SplitEdit.ToUpperInvariant() is not ("J" or "L")
            || n.Shots.Count != 2 || !(d.ReactionAt.HasValue || d.ReactionLead.HasValue)))
            throw new UsageException($"{n.Id}: J or L edit requires a reaction cut");
        foreach (var action in d.Actions ?? [])
        {
            var actor = ResolveTag(action.Actor);
            float length = Clips.Length(action.Set, action.Anim);
            if (!float.IsFinite(length) || action.Offset >= length) throw new UsageException($"{n.Id}: invalid action offset for {action.Anim}");
            if (!n.Gestures.TryGetValue(actor, out var g) || action.T < 0 || action.T >= n.Length || action.Rate <= 0 ||
                action.Weight is <= 0 or > 1 || action.Blend < 0 || action.Offset < 0 || !Clips.Exists(action.Set, action.Anim))
                throw new UsageException($"{n.Id}: invalid action {actor} {action.Set}.{action.Anim}");
            if (action.PropMark != null)
            {
                if (!marks.TryGetValue(action.PropMark, out var mark) || !n.ActorKeys.TryGetValue(actor, out var keys)
                    || MathX.FlatDist(new(keys[^1].Pos[0], keys[^1].Pos[1], keys[^1].Pos[2]), mark.Pos) > 120)
                    throw new UsageException($"{n.Id}: {actor} must be within reach of {action.PropMark}");
            }
            if (g.Keys.Any(k => Math.Abs(action.T - k.T) < .02f)) throw new UsageException($"{n.Id}: overlapping action start");
            g.Keys.Add(new()
            {
                T = action.T,
                Anim = action.Anim,
                Set = action.Set,
                Pose = action.Pose,
                StartOffset = action.Offset,
                BlendIn = action.Blend,
                BlendOut = action.Blend,
                Weight = action.Weight,
                Rate = action.Rate,
                PlayUntilNext = action.Pose,
                OneShot = !action.Pose,
                Why = "action"
            });
            g.Keys.Sort((a, b) => a.T.CompareTo(b.T));
        }
        if (d.Gaze is { Count: > 0 })
        {
            n.Gaze = [];
            foreach (var q in d.Gaze.OrderBy(q => q.T))
            {
                var actor = ResolveTag(q.Actor);
                var target = q.Target == "none" ? "none" : ResolveTag(q.Target);
                if (!actors.ContainsKey(actor) || (target != "none" && !actors.ContainsKey(target)) || target == actor
                    || q.T < 0 || q.T >= n.Length || n.Gaze.Any(g => g.Actor == actor && g.T == q.T))
                    throw new UsageException($"{n.Id}: invalid gaze {actor} to {target} at {q.T}");
                if (q.Ease < 0 || q.EyePitch.HasValue && (actor != n.Speaker || Math.Abs(q.EyePitch.Value) > .5f || d.FaceCurves?.ContainsKey("Gaze_Eye_Pitch") == true))
                    throw new UsageException($"{n.Id}: eyePitch requires the speaker, a value within ±0.5 and no conflicting gaze curve");
                n.Gaze.Add(new() { Actor = actor, Target = target, T = q.T, Ease = q.Ease, EyePitch = q.EyePitch });
            }
        }
    }

    void DirectCamera(NodePlan n, NodeDirection d, Func<float, Bodies> bodies)
    {
        if (d == null || n.Shots.Count == 0) return;
        if (d.MatchFrom != null)
        {
            var prev = plan.Nodes.SingleOrDefault(p => p.Id == d.MatchFrom)?.Shots.LastOrDefault()
                ?? throw new UsageException($"{n.Id}: matchFrom must reference an earlier shot");
            var first = n.Shots[0];
            var end = prev.Keys[^1];
            var start = first.Keys[0];
            foreach (var k in first.Keys.AsEnumerable().Reverse())
            {
                k.Pos = k.Pos.Select((x, i) => x + end.Pos[i] - start.Pos[i]).ToArray();
                k.Rot = k.Rot.Select((x, i) => x + MathX.Wrap(end.Rot[i] - start.Rot[i])).ToArray();
                k.Fov += end.Fov - start.Fov;
            }
            first.Held = true;
            first.Fov = first.Keys[0].Fov;
            first.FovEnd = first.Keys[^1].Fov;
        }
        foreach (var group in (d.CameraPath ?? []).GroupBy(x => x.Shot))
        {
            if (group.Key < 0 || group.Key >= n.Shots.Count || group.Key == 0 && d.MatchFrom != null)
                throw new UsageException($"{n.Id}: invalid or matched camera path index");
            var shot = n.Shots[group.Key];
            var points = group.OrderBy(k => k.T).ToArray();
            if (points.Length < 2 || Math.Abs(points[0].T - shot.Start) > .001f || Math.Abs(points[^1].T - shot.End) > .001f
                || points.Any(p => p.Pos?.Length != 3 || p.Fov is < 5 or > 140 || p.Ease is < 0 or > 1 || (p.Rot?.Length != 3 && p.Target == null)))
                throw new UsageException($"{n.Id}: camera points must span the shot and supply position, FOV and target or rotation");
            shot.Keys.Clear();
            shot.Move = "path"; shot.Held = false;
            Vector3 V(float[] p) => new(p[0], p[1], p[2]);
            for (int i = 1; i < points.Length; i++)
            {
                var a = points[i - 1]; var b = points[i];
                if (b.T <= a.T) throw new UsageException($"{n.Id}: repeated camera key");
                int steps = (int)Math.Ceiling((b.T - a.T) * 20);
                var p0 = V(points[Math.Max(i - 2, 0)].Pos); var p1 = V(a.Pos);
                var p2 = V(b.Pos); var p3 = V(points[Math.Min(i + 1, points.Length - 1)].Pos);
                for (int j = i == 1 ? 0 : 1; j <= steps; j++)
                {
                    float u = (float)j / steps, time = MathX.Lerp(a.T, b.T, u);
                    float h = u * u * (3 - 2 * u);
                    var pos = Vector3.Lerp(p1, p2, h) + .5f * ((p2 - p0) * (1 - a.Ease) * u * (1 - u) * (1 - u) - (p3 - p1) * (1 - b.Ease) * u * u * (1 - u));
                    float[] Rot(CameraPoint p)
                    {
                        if (p.Target == null) return p.Rot;
                        var v = bodies(time).Eye(ResolveTag(p.Target)) - pos;
                        return [0, MathF.Atan2(v.Z, new Vector2(v.X, v.Y).Length()) * 180 / MathF.PI, MathX.YawOf(v)];
                    }
                    var r = Rot(a); var s = Rot(b);
                    float f = MathX.Lerp(u, h, (a.Ease + b.Ease) / 2);
                    shot.Keys.Add(new() { T = time, Pos = MathX.A(pos), Rot = r.Select((x, k) => x + MathX.Wrap(s[k] - x) * f).ToArray(), Fov = MathX.Lerp(a.Fov, b.Fov, f) });
                }
            }
            shot.Fov = points[0].Fov; shot.FovEnd = points[^1].Fov;
        }
        if (!d.DualFocus && d.FocusKeys == null) return;
        if (d.FocusPullLead != null || d.DualFocus && d.FocusKeys != null)
            throw new UsageException($"{n.Id}: choose one focus strategy");
        var requests = d.FocusKeys ?? n.Shots.Select(s => new FocusPoint { T = s.Start, Target = "both" }).ToList();
        if (requests.Count == 0 || requests[0].T != 0) throw new UsageException($"{n.Id}: first focus key must start at zero");
        n.Dof.Clear();
        foreach (var key in requests)
        {
            if (key.Target == null) throw new UsageException($"{n.Id}: focus requires an actor or both");
            var shot = n.Shots.FirstOrDefault(s => key.T >= s.Start && key.T < s.End);
            if (shot == null || key.Duration < 0 || key.Radius < 0 || key.Blur < 0 || key.T + key.Duration > shot.End + .001f
                || n.Dof.Count > 0 && key.T <= n.Dof[^1].T)
                throw new UsageException($"{n.Id}: invalid or unordered focus keys");
            string[] tags = key.Target == "both" ? [n.Speaker, n.Listener] : [ResolveTag(key.Target)];
            var depths = new List<float>();
            int steps = tags.Length > 1 ? 12 : 0;
            for (int i = 0; i <= steps; i++)
            {
                float t = steps == 0 ? key.T + key.Duration : MathX.Lerp(key.T, shot.End, i / 12f);
                var camera = Scene.CamAt(shot, t);
                foreach (var tag in tags) depths.Add(Vector3.Distance(camera.Pos, bodies(t).Eye(tag)));
            }
            float focus = (depths.Min() + depths.Max()) / 2;
            n.Dof.Add(new()
            {
                T = key.T,
                Focus = focus,
                Inner = depths.Max() - focus + key.Radius,
                Blur = key.Blur,
                MaxNear = 1,
                MaxFar = 1,
                Falloff = 2,
                InterpolateSeconds = key.Duration
            });
        }
    }
}
