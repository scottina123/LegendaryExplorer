using System.Numerics;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LexCutscene.Util;

namespace LexCutscene.Gen;

static class MotionEdits
{
    public static float Ease(float u)
    {
        u = Math.Clamp(u, 0, 1);
        return u * u * (3 - 2 * u);
    }

    public static Vector3 Error(Plan plan, Rig rig, ContactCue c, Dictionary<string, BodyPose> bodies)
    {
        var source = bodies[rig.Tag(c.Actor)][c.Bone].P;
        var target = plan.Marks.TryGetValue(c.Partner, out var mark) ? Rig.V(mark.Pos) : bodies[rig.Tag(c.Partner)][c.Target].P;
        if (c.Offset != null) target += Rig.V(c.Offset);
        var d = target - source;
        float length = d.Length();
        return length < .001f || c.Mode == "avoid" && length >= c.Gap ? Vector3.Zero : d * (1 - c.Gap / length);
    }

    // Measure the actual trimmed/bridged performance, then bake into fresh, scene-local clips.
    public static void Solve(Plan plan, Rig rig)
    {
        foreach (var node in plan.Nodes.Where(n => !n.Keep))
            foreach (var c in plan.Spec.Directions.GetValueOrDefault(node.Id)?.Contacts ?? [])
            {
                if (string.IsNullOrWhiteSpace(c.Actor) || string.IsNullOrWhiteSpace(c.Bone) || string.IsNullOrWhiteSpace(c.Partner) ||
                    !plan.Marks.ContainsKey(c.Partner) && string.IsNullOrWhiteSpace(c.Target))
                    throw new UsageException($"{node.Id}: contact needs actor, bone, partner and a target bone or mark");
                string actor = rig.Tag(c.Actor), partner = rig.Tag(c.Partner);
                if (c.Start < 0 || c.End <= c.Start || c.End > node.Length || c.Fade < 0 || c.Limit is <= 0 or > 30 ||
                    c.Gap < 0 || c.Mode is not ("touch" or "avoid") || c.Offset is { Length: not 3 } ||
                    !node.Gestures.TryGetValue(actor, out var g) || !plan.Marks.ContainsKey(c.Partner) && !node.Gestures.ContainsKey(partner))
                    throw new UsageException($"{node.Id}: invalid contact cue for {actor}");
                var k = g.Keys.LastOrDefault(key => key.T <= c.Start)
                    ?? throw new UsageException($"{node.Id}: {actor} contact needs an action or pose key at or before contact");
                if (g.Keys.Any(x => x.T > c.Start && x.T < c.End))
                    throw new UsageException($"{node.Id}: split the contact at each gesture boundary");
                var clip = rig.Active(k);
                float offset = k.TrimStart > .05f || k.BridgeFromAnim != null ? 0 : k.StartOffset;
                float Time(float t) => (t - k.T) * k.Rate + offset;
                if (Time(c.End) > clip.SequenceLength + .02f) throw new UsageException($"{node.Id}: contact must fit in one clip ({clip.SequenceLength:0.00}s)");
                string drive = c.Bone.StartsWith("Left") || c.Bone.StartsWith("Right")
                    ? (c.Bone.Contains("Finger") || c.Bone.EndsWith("Wrist") ? (c.Bone.StartsWith("Left") ? "Left" : "Right") + "Wrist"
                        : c.Bone.EndsWith("Ankle") || c.Bone.EndsWith("Toe") ? (c.Bone.StartsWith("Left") ? "Left" : "Right") + "Ankle" : "Root")
                    : "Root";
                int steps = Math.Max(2, (int)Math.Ceiling((c.End - c.Start) * 30));
                var changes = k.Adjustments ??= [];
                if (changes.Any(x => x.Bone == drive && x.T >= Time(c.Start) && x.T <= Time(c.End)))
                    throw new UsageException($"{node.Id}: overlapping corrections for {drive}");
                for (int i = 0; i <= steps; i++)
                {
                    float t = MathX.Lerp(c.Start, c.End, i / (float)steps);
                    var b = rig.At(node, actor, t);
                    var bodies = new Dictionary<string, BodyPose> { [actor] = b };
                    if (!plan.Marks.ContainsKey(c.Partner)) bodies[partner] = rig.At(node, partner, t);
                    var delta = Vector3.Transform(Error(plan, rig, c, bodies), Quaternion.Conjugate(b.Origin.Q));
                    float w = c.Fade == 0 ? 1 : Ease(Math.Min(t - c.Start, c.End - t) / c.Fade);
                    if (delta.Length() > c.Limit) delta = Vector3.Normalize(delta) * c.Limit;
                    changes.Add(new() { T = Time(t), Bone = drive, Delta = MathX.A(delta * w) });
                }
            }
    }

    static Quaternion Align(Vector3 from, Vector3 to)
    {
        from = Vector3.Normalize(from); to = Vector3.Normalize(to);
        float w = 1 + Vector3.Dot(from, to);
        if (w < .00001f) return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(from, Math.Abs(from.Z) < .9f ? Vector3.UnitZ : Vector3.UnitY)), MathF.PI);
        return Quaternion.Normalize(new Quaternion(Vector3.Cross(from, to), w));
    }

    public static void Apply(AnimSequence clip, GestureKey key)
    {
        var names = clip.Bones.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i, StringComparer.OrdinalIgnoreCase);
        var parents = Rig.Human();
        var stride = key.Stride;
        int count = clip.NumFrames;
        float dt = clip.SequenceLength / (count - 1);
        var edits = (key.Adjustments ?? []).GroupBy(x => x.Bone).ToDictionary(g => g.Key, g => g.OrderBy(x => x.T).ToList());
        AnimTrack Track(string n) => names.TryGetValue(n, out int i) ? clip.RawAnimationData[i] : throw new UsageException($"Missing motion bone {n}");
        if (stride?.Ease > 0)
        {
            foreach (var tr in clip.RawAnimationData)
            {
                var frames = Enumerable.Range(0, count).Select(i =>
                {
                    float x = i / (float)(count - 1);
                    float end = stride.End > 0 ? stride.End : clip.SequenceLength;
                    float time = StrideEdit.Warp(x * clip.SequenceLength, key.StartOffset, end, stride.Ease);
                    return Rig.Sample(tr, time / clip.SequenceLength, true);
                }).ToArray();
                if (tr.Positions.Count > 1) tr.Positions = frames.Select(x => x.P).ToList();
                if (tr.Rotations.Count > 1) tr.Rotations = frames.Select(x => x.Q).ToList();
            }
        }
        int f = 0;
        Joint World(string bone)
        {
            if (bone == null) return Joint.Identity;
            return World(parents.GetValueOrDefault(bone)).Then(Rig.Sample(Track(bone), f / (float)(count - 1), bone == "God"));
        }
        void Rotate(string bone, Quaternion q)
        {
            var tr = Track(bone);
            if (tr.Rotations.Count == 1) tr.Rotations = Enumerable.Repeat(tr.Rotations[0], count).ToList();
            tr.Rotations[f] = Quaternion.Normalize(q);
        }
        void Move(string bone, Vector3 delta)
        {
            if (delta.LengthSquared() < .0001f) return;
            if (bone == "Root")
            {
                var tr = Track("Root");
                if (tr.Positions.Count == 1) tr.Positions = Enumerable.Repeat(tr.Positions[0], count).ToList();
                tr.Positions[f] += Vector3.Transform(delta, Quaternion.Conjugate(World("God").Q));
                return;
            }
            string mid = parents[bone], top = parents[mid];
            var a = World(top); var b = World(mid); var c = World(bone);
            var arm = b.P - a.P; var forearm = c.P - b.P;
            var target = c.P + delta - a.P;
            float x = arm.Length(), y = forearm.Length();
            if (Math.Min(x, y) < .01f || target.Length() < .01f) return;
            var dir = Vector3.Normalize(target);
            var pole = arm - Vector3.Dot(arm, dir) * dir;
            if (pole.LengthSquared() < .00001f) return;
            float dist = Math.Clamp(target.Length(), Math.Abs(x - y) + .001f, x + y - .001f);
            float along = (x * x - y * y + dist * dist) / (2 * dist);
            var elbow = dir * along + Vector3.Normalize(pole) * MathF.Sqrt(Math.Max(0, x * x - along * along));
            var upper = Align(arm, elbow) * a.Q;
            var lower = Align(forearm, dir * dist - elbow) * b.Q;
            Rotate(top, Quaternion.Conjugate(upper) * World(parents[top]).Q);
            Rotate(mid, Quaternion.Conjugate(lower) * upper);
            Rotate(bone, Quaternion.Conjugate(c.Q) * lower);
        }
        for (f = 0; f < count; f++)
        {
            float t = f * dt;
            if (stride?.Anticipate is float deg && deg != 0)
            {
                var chest = World("Chest");
                var tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, deg * MathX.Rad * Ease((t - key.StartOffset) / .25f) * Ease((clip.SequenceLength - t) / .45f));
                Rotate("Chest", Quaternion.Conjugate(tilt * chest.Q) * World("LowerBack").Q);
            }
            foreach (var (bone, list) in edits.OrderBy(x => x.Key == "Root" ? 0 : 1))
            {
                int j = list.FindIndex(x => x.T >= t);
                if (j < 0) continue;
                if (j == 0)
                {
                    if (Math.Abs(t - list[0].T) < .0001f) Move(bone, Rig.V(list[0].Delta));
                    continue;
                }
                var l = list[j - 1]; var r = list[j];
                // Never interpolate a correction through the space between two separate cues.
                if (r.T - l.T > .035f && Math.Abs(t - r.T) > .0001f) continue;
                Move(bone, Vector3.Lerp(Rig.V(l.Delta), Rig.V(r.Delta), (t - l.T) / (r.T - l.T)));
            }
        }
        if (stride?.PlantFeet != true) return;
        foreach (var foot in new[] { "LeftAnkle", "RightAnkle" })
        {
            var p = new Vector3[count];
            for (f = 0; f < count; f++) p[f] = World(foot).P;
            float floor = p.Min(v => v.Z);
            bool Low(int i) => p[i].Z < floor + 2.5f && (i == 0 || MathX.FlatDist(p[i - 1], p[i]) < 85 * dt);
            for (int start = 0; start < count;)
            {
                if (!Low(start)) { start++; continue; }
                int end = start + 1;
                while (end < count && Low(end)) end++;
                var anchor = p[(start + end - 1) / 2];
                for (f = start; f < end; f++)
                {
                    var d = MathX.Flat(anchor - p[f]);
                    if (d.Length() > 6) d = Vector3.Normalize(d) * 6;
                    Move(foot, d * Ease(Math.Min(f - start + 1, end - f) * dt / .075f));
                }
                start = end;
            }
        }
    }
}
