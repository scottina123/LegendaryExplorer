using System.Numerics;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LexCutscene.Dialogue;
using LexCutscene.Util;

namespace LexCutscene.Gen;

readonly record struct Joint(Vector3 P, Quaternion Q)
{
    public Joint Then(Joint local) => new(P + Vector3.Transform(local.P, Q), Quaternion.Normalize(Q * local.Q));
    public Matrix4x4 Matrix => Matrix4x4.CreateFromQuaternion(Q) * Matrix4x4.CreateTranslation(P);
    public static readonly Joint Identity = new(Vector3.Zero, Quaternion.Identity);
}

sealed class BodyPose
{
    public readonly Dictionary<string, Joint> Local = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, Joint> World = new(StringComparer.OrdinalIgnoreCase);
    public Joint Origin;
    public float EyeAngle;
    public Joint this[string name] => World.TryGetValue(name, out var j) ? j : throw new UsageException($"Missing bone or landmark {name}");

    public void Compose(Dictionary<string, string> parents, CastMember cast)
    {
        Joint Get(string name)
        {
            if (name == null || !Local.TryGetValue(name, out var j)) return Origin;
            if (!World.TryGetValue(name, out var world))
                World[name] = world = Get(parents.GetValueOrDefault(name)).Then(j);
            return world;
        }
        foreach (var name in Local.Keys) Get(name);
        if (!World.TryGetValue("Head", out var head)) return;
        foreach (string name in new[] { "Eye_Left", "Eye_Right" })
            if (Local.TryGetValue(name, out var eye))
                EyeAngle = Math.Max(EyeAngle, Rig.Angle(eye.Q, Quaternion.Conjugate(new Quaternion(.5f, -.5f, -.5f, .5f))));
        Vector3 Pair(string a, string b, Vector3 fallback) =>
            World.ContainsKey(a) && World.ContainsKey(b) ? (World[a].P + World[b].P) / 2 : fallback;
        Vector3 ahead = Vector3.Transform(Vector3.UnitX, Origin.Q);
        var eyes = Pair("Eye_Left", "Eye_Right", head.P + ahead * 8);
        var lips = Pair("upperLip_Left", "upperLip_Right", head.P + ahead * 10 - Vector3.UnitZ * 4);
        var lower = Pair("lowerLip_Left", "lowerLip_Right", lips - Vector3.UnitZ);
        World["Lips"] = new((lips + lower) / 2, head.Q);
        World["Eyes"] = new(eyes, head.Q);
        World["Nose"] = new(Vector3.Lerp(eyes, lips, .57f) + ahead * 2.2f, head.Q);
        foreach (var (name, v) in cast?.Landmarks ?? [])
        {
            if (v.Length != 3) throw new UsageException("Landmarks require a head-relative XYZ offset");
            World[name] = head.Then(new(Rig.V(v), Quaternion.Identity));
        }
    }
}

/// <summary>Shared LE3 clip sampler. Compiled gesture tracks take precedence over source names,
/// so time trims, bridges, retargeting, IK and derived eye keys are evaluated only once.</summary>
sealed class Rig(Plan plan, IMEPackage package, DialogueDoc compiled = null)
{
    public Dictionary<GestureKey, string> Derived = [];
    public AnimSequence Active(GestureKey k) => Clip(k.TransSet ?? k.Set, Derived.GetValueOrDefault(k) ?? k.TransAnim ?? k.Anim)
        ?? throw new UsageException("Missing active contact clip");
    readonly Dictionary<string, AnimSequence> clips = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<(string, string), GesturePlan> tracks = [];
    public readonly Dictionary<string, string> Parents = Human();
    public List<string> Warnings = [];
    public Dictionary<string, Dictionary<string, Vector3>> MorphOffsets = [];
    public string Tag(string tag) => tag == "Owner" ? plan.OwnerTag : tag;
    public CastMember Cast(string actor) => plan.Spec?.Cast.FirstOrDefault(p => Tag(p.Key) == actor).Value;
    public static Vector3 V(float[] v) => new(v[0], v[1], v[2]);
    public static float Angle(Quaternion a, Quaternion b) => 2 * MathF.Acos(Math.Clamp(Math.Abs(Quaternion.Dot(a, b)), 0, 1)) * MathX.Deg;
    public static Dictionary<string, string> Human()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Link(params string[] chain)
        {
            for (int i = 1; i < chain.Length; i++) map[chain[i]] = chain[i - 1];
        }
        Link("God", "Root", "LowerBack", "Chest", "Chest1", "Chest2", "Neck", "Neck1", "Head", "headBase", "mouthBase", "jawBone");
        Link("Root", "Pelvis");
        foreach (string side in new[] { "Left", "Right" })
        {
            Link("Chest2", side + "Collar", side + "Shoulder", side + "Elbow", side + "Wrist");
            Link("Pelvis", side + "Hip", side + "Knee", side + "Ankle", side + "Toe");
            foreach (var finger in new[] { "Thumb", "Middle", "Index", "Ring", "Pink" })
            {
                string f = side + finger + "Finger";
                Link(side + "Wrist", f, f + "1", f + "2");
            }
            foreach (var name in new[] { "Eye", "eyeBlink", "cheek", "lowLid", "brow" }) Link("headBase", name + "_" + side);
            Link("mouthBase", "cheek_" + side);
            Link("mouthBase", "innerUpperLip_" + side, "upperLip_" + side);
            Link("jawBone", "innerLowLip_" + side, "lowerLip_" + side);
            Link("mouthBase", "outerUpperLip_" + side, "LipCorner_" + side);
        }
        return map;
    }

    AnimSequence Clip(string set, string anim)
    {
        if (string.IsNullOrEmpty(set) || string.IsNullOrEmpty(anim) || anim == "None") return null;
        string id = set + "." + anim;
        if (clips.TryGetValue(id, out var seq)) return seq;
        var (exp, owner) = Clips.Find(package, set, anim);
        using (owner)
        {
            seq = ObjectBinary.From<AnimSequence>(exp);
            seq.DecompressAnimationData();
            seq.Bones = Clips.ResolveBones(exp, seq);
            if (seq.Bones.Count != seq.RawAnimationData.Count || seq.Bones[0] == "???")
                throw new InvalidDataException($"Unresolved skeleton for {id}");
            return clips[id] = seq;
        }
    }

    GesturePlan Track(NodePlan node, string actor)
    {
        if (compiled == null) return node.Gestures.GetValueOrDefault(actor);
        if (tracks.TryGetValue((node.Id, actor), out var found)) return found;
        var e = Studio.Tracks(package, compiled, compiled.Node(node.Id)).FirstOrDefault(x => x.Actor == actor && x.Track.ClassName == "BioEvtSysTrackGesture").Track;
        if (e == null)
        {
            Warnings.Add($"{node.Id} {actor}: no compiled gesture track, using plan");
            return tracks[(node.Id, actor)] = node.Gestures.GetValueOrDefault(actor);
        }
        var g = new GesturePlan
        {
            StartPoseAnim = e.GetProperty<NameProperty>("nmStartingPoseAnim")?.Value.Instanced,
            StartPoseSet = e.GetProperty<NameProperty>("nmStartingPoseSet")?.Value.Instanced,
            StartPoseOffset = e.GetProperty<FloatProperty>("m_fStartPoseOffset")?.Value ?? 0
        };
        var times = e.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys");
        var keys = e.GetProperty<ArrayProperty<StructProperty>>("m_aGestures");
        if (keys?.Count != times?.Count || keys?.Count != node.Gestures.GetValueOrDefault(actor)?.Keys.Count)
            Warnings.Add($"{node.Id} {actor}: compiled gesture count differs from plan");
        for (int i = 0; i < (keys?.Count ?? 0); i++)
        {
            var k = keys[i];
            string Name(string n) => k.GetProp<NameProperty>("nm" + n)?.Value.Instanced is { } s && s != "None" ? s : null;
            float F(string n, float fallback = 0) => k.GetProp<FloatProperty>("f" + n)?.Value ?? fallback;
            g.Keys.Add(new()
            {
                T = times[i].GetProp<FloatProperty>("fTime").Value,
                Anim = Name("GestureAnim") ?? Name("PoseAnim"),
                Set = Name("GestureSet") ?? Name("PoseSet"),
                Pose = Name("PoseAnim") != null,
                TransSet = Name("TransitionSet"),
                TransAnim = Name("TransitionAnim"),
                Rate = F("PlayRate", 1),
                StartOffset = F("StartOffset"),
                BlendIn = F("StartBlendDuration"),
                BlendOut = F("EndBlendDuration"),
                Weight = F("Weight", 1),
                OneShot = k.GetProp<BoolProperty>("bOneShotAnim")?.Value ?? false,
                PlayUntilNext = k.GetProp<BoolProperty>("bPlayUntilNext")?.Value ?? false
            });
        }
        return tracks[(node.Id, actor)] = g;
    }

    public static Joint Sample(AnimTrack tr, float u, bool root)
    {
        float f = Math.Clamp(u, 0, 1);
        float p = f * Math.Max(0, tr.Positions.Count - 1), q = f * Math.Max(0, tr.Rotations.Count - 1);
        var v = tr.Positions.Count == 0 ? Vector3.Zero : Vector3.Lerp(tr.Positions[(int)p], tr.Positions[(int)Math.Ceiling(p)], p - (int)p);
        var r = tr.Rotations.Count == 0 ? Quaternion.Identity : Quaternion.Slerp(tr.Rotations[(int)q], tr.Rotations[(int)Math.Ceiling(q)], q - (int)q);
        return new(v, root ? r : Quaternion.Conjugate(r));
    }

    public BodyPose At(NodePlan node, string actor, float t)
    {
        var keys = node.ActorKeys[actor];
        var origin = keys.LastOrDefault(k => k.T <= t + .0001f) ?? keys[0];
        float yaw = origin.Yaw;
        var upcoming = keys.FirstOrDefault(x => x.T > t + .0001f);
        if (upcoming != null && Vector3.Distance(V(upcoming.Pos), V(origin.Pos)) < 1 && upcoming.T > origin.T &&
            node.Gestures.GetValueOrDefault(actor)?.Keys.Any(k => k.Why == "turn" && Math.Abs(k.T - upcoming.T) < .02f) != true)
            yaw += MotionEdits.Ease((t - origin.T) / (upcoming.T - origin.T)) * MathX.Wrap(upcoming.Yaw - yaw);
        var b = new BodyPose { Origin = new(V(origin.Pos) - Vector3.UnitZ * 88, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, yaw * MathX.Rad)) };
        var g = Track(node, actor);
        if (g == null) return b;
        void Blend(AnimSequence seq, float time, float weight)
        {
            if (seq == null || weight <= 0) return;
            for (int i = 0; i < seq.Bones.Count; i++)
            {
                string name = seq.Bones[i];
                var j = Sample(seq.RawAnimationData[i], time / Math.Max(.001f, seq.SequenceLength), i == 0);
                if (weight < 1 && b.Local.TryGetValue(name, out var prev))
                    j = new(Vector3.Lerp(prev.P, j.P, weight), Quaternion.Slerp(prev.Q, j.Q, weight));
                b.Local[name] = j;
            }
        }
        var idle = Clip(g.StartPoseSet, g.StartPoseAnim);
        if (idle != null) Blend(idle, (t * g.StartPoseRate + g.StartPoseOffset) % Math.Max(.001f, idle.SequenceLength), 1);
        for (int i = 0; i < g.Keys.Count; i++)
        {
            var k = g.Keys[i];
            if (t < k.T) break;
            var next = g.Keys.ElementAtOrDefault(i + 1);
            if (next != null && next.T <= t && (next.Pose || !k.Pose && t >= next.T + next.BlendIn)) continue;
            string derived = Derived.GetValueOrDefault(k);
            float elapsed = (t - k.T) * k.Rate + (derived != null ? (k.TrimStart > .05f || k.BridgeFromAnim != null ? 0 : k.StartOffset) : Math.Max(k.StartOffset, k.TrimStart));
            if (compiled == null && derived == null && k.Stride != null) elapsed = k.Stride.At(elapsed, k.StartOffset);
            var trans = k.TransAnim != null ? Active(k) : null;
            var seq = trans;
            bool loop = false;
            if (trans == null || elapsed >= trans.SequenceLength)
            {
                elapsed -= trans?.SequenceLength ?? 0;
                seq = trans == null && derived != null ? Active(k) : Clip(k.Set, k.Anim);
                loop = k.Pose || k.PlayUntilNext;
            }
            if (seq == null) continue;
            float len = derived == null && k.TargetLengthSec > 0 ? k.TargetLengthSec : seq.SequenceLength;
            if (len <= 0 || !loop && elapsed >= len) continue;
            float w = k.BlendIn <= 0 ? 1 : Math.Min(1, (t - k.T) / k.BlendIn);
            if (!loop && trans == null && k.BlendOut > 0) w = Math.Min(w, (len - elapsed) / (k.BlendOut * k.Rate));
            Blend(seq, (elapsed % len) * seq.SequenceLength / len, w * k.Weight);
        }
        var cast = Cast(actor);
        b.Compose(Parents, cast);
        if (MorphOffsets.TryGetValue(actor, out var offsets) && b.World.TryGetValue("Head", out var head))
            foreach (var (name, offset) in offsets)
                if (cast?.Landmarks?.ContainsKey(name) != true && b.World.TryGetValue(name, out var j))
                    b.World[name] = j with { P = j.P + Vector3.Transform(offset, head.Q) };
        return b;
    }
}
