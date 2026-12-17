using System.Numerics;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LexCutscene.Util;

namespace LexCutscene.Gen;

/// <summary>
/// Two-actor forward-kinematics (FK) contact solver using real UE3 AnimSequence bone chains
/// (God -> Root -> LowerBack -> Chest -> Chest1 -> Chest2 -> Collar -> Shoulder -> Elbow -> Wrist / Neck -> Head).
/// Evaluates world-space palm-to-cheek reach and head-sphere clearance across both HMF and HMM skeletons so physical
/// contact moments (e.g. cheek_touch) land cleanly on the cheek without missing or clipping into the partner's face.
/// </summary>
static class ContactSolver
{
    static readonly string[] HeadChain = ["God", "Root", "LowerBack", "Chest", "Chest1", "Chest2", "Neck", "Neck1", "Head"];
    static readonly string[] LeftHandChain = ["God", "Root", "LowerBack", "Chest", "Chest1", "Chest2", "LeftCollar", "LeftShoulder", "LeftElbow", "LeftWrist"];
    static readonly string[] RightHandChain = ["God", "Root", "LowerBack", "Chest", "Chest1", "Chest2", "RightCollar", "RightShoulder", "RightElbow", "RightWrist"];

    // Reference human head heights above feet (cm) for UE3 HMF (FemShep) and HMM (MaleShep/human males).
    public const float HmfHeadZ = 165.8f, HmmHeadZ = 174.5f;
    const float HeadSphereRadius = 10.5f, PalmReachCm = 7.5f;

    sealed class ClipBones
    {
        public float Length;
        public int NumFrames;
        public Dictionary<string, int> Index = new(StringComparer.OrdinalIgnoreCase);
        public List<AnimTrack> Tracks;
    }

    static readonly Dictionary<string, ClipBones> Cache = new(StringComparer.OrdinalIgnoreCase);

    // HandToCheek_A sweeps inward across the face as the palm settles. Solve in
    // source time so the same motion continues through a cut into a trimmed clip.
    public static void AdjustCheekHand(AnimSequence clip, float outward, float drop)
    {
        static float Ease(float start, float end, float t)
        {
            float u = Math.Clamp((t - start) / (end - start), 0f, 1f);
            return u * u * (3 - 2 * u);
        }

        static Quaternion Align(Vector3 from, Vector3 to)
        {
            from = Vector3.Normalize(from);
            to = Vector3.Normalize(to);
            return Quaternion.Normalize(new Quaternion(Vector3.Cross(from, to), 1 + Vector3.Dot(from, to)));
        }

        var chain = LeftHandChain.Select(name =>
        {
            int i = clip.Bones.FindIndex(b => b.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (i < 0) throw new InvalidDataException($"Missing {name} on cheek touch");
            return clip.RawAnimationData[i];
        }).ToArray();
        if (chain.TakeLast(3).Any(tr => tr.Rotations.Count != clip.NumFrames))
            throw new InvalidDataException("Expected animated shoulder, elbow and wrist on cheek touch");
        var points = new Vector3[chain.Length];
        var axes = new Quaternion[chain.Length];
        for (int f = 0; f < clip.NumFrames; f++)
        {
            float t = f * clip.SequenceLength / (clip.NumFrames - 1);
            float y = -outward * Ease(2.59f, 3.8f, t) * (1 - Ease(4f, 4.84f, t));
            float z = -drop * Ease(2f, 3.2f, t) * (1 - Ease(4.08f, 4.85f, t));
            if (y == 0 && z == 0) continue;

            Vector3 pos = Vector3.Zero;
            Quaternion world = Quaternion.Identity;
            for (int i = 0; i < chain.Length; ++i)
            {
                var tr = chain[i];
                var q = tr.Rotations[Math.Min(f, tr.Rotations.Count - 1)];
                pos += Vector3.Transform(tr.Positions[Math.Min(f, tr.Positions.Count - 1)], world);
                world = Quaternion.Normalize(world * (i == 0 ? q : Quaternion.Conjugate(q)));
                points[i] = pos;
                axes[i] = world;
            }

            // Two-bone IK with the original elbow as pole and the palm angle fixed.
            var arm = points[^2] - points[^3];
            var forearm = points[^1] - points[^2];
            var target = arm + forearm + new Vector3(0, y, z);
            float a = arm.Length(), b = forearm.Length();
            float distance = Math.Clamp(target.Length(), MathF.Abs(a - b) + 0.001f, a + b - 0.001f);
            var direction = Vector3.Normalize(target);
            var pole = arm - Vector3.Dot(arm, direction) * direction;
            if (pole.LengthSquared() < 1e-8f) throw new InvalidDataException("Degenerate cheek touch elbow");
            float along = (a * a - b * b + distance * distance) / (2 * distance);
            var elbow = direction * along + Vector3.Normalize(pole) * MathF.Sqrt(MathF.Max(0, a * a - along * along));
            var upper = Align(arm, elbow) * axes[^3];
            var lower = Align(forearm, direction * distance - elbow) * axes[^2];
            chain[^3].Rotations[f] = Quaternion.Normalize(Quaternion.Conjugate(upper) * axes[^4]);
            chain[^2].Rotations[f] = Quaternion.Normalize(Quaternion.Conjugate(lower) * upper);
            chain[^1].Rotations[f] = Quaternion.Normalize(Quaternion.Conjugate(axes[^1]) * lower);
        }
    }

    // 2P_Kissing_Male_Female_*_Enter only. Work in the source clip's clock so trimming
    // and retiming both partners preserve the same approach, contact and release frames.
    public static void ApplyKissReach(AnimSequence clip, float cm)
    {
        var chain = HeadChain.Select(name =>
        {
            int i = clip.Bones.FindIndex(b => b.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (i < 0) throw new InvalidDataException($"Missing {name} on paired kiss");
            return clip.RawAnimationData[i];
        }).ToArray();
        var neck = chain[^3];
        var middle = chain[^2];
        var head = chain[^1];
        if (neck.Rotations.Count != clip.NumFrames || head.Rotations.Count != clip.NumFrames)
            throw new InvalidDataException("Expected animated neck and head on paired kiss");

        // The pair turns towards each other on a diagonal. Tilt at the neck, then
        // counter-rotate at the head to keep the original face angle and nose clearance.
        var toward = Vector3.Normalize(new Vector3(1, 0.52f, 0));
        for (int frame = 0; frame < clip.NumFrames; frame++)
        {
            float seconds = frame * clip.SequenceLength / (clip.NumFrames - 1);
            float u = Math.Clamp(Math.Min((seconds - 5.62f) / 0.83f, (8.19f - seconds) / 0.66f), 0f, 1f);
            if (u <= 0) continue;
            float reach = cm * u * u * (3 - 2 * u);
            Quaternion world = Quaternion.Identity;
            for (int i = 0; i < chain.Length - 2; ++i)
            {
                var rotations = chain[i].Rotations;
                var q = rotations[Math.Min(frame, rotations.Count - 1)];
                world = Quaternion.Normalize(world * (i == 0 ? q : Quaternion.Conjugate(q)));
            }

            // Stored UE3 child rotations are the conjugates of the FK rotations.
            var mid = Quaternion.Conjugate(middle.Rotations[Math.Min(frame, middle.Rotations.Count - 1)]);
            var span = middle.Positions[Math.Min(frame, middle.Positions.Count - 1)]
                     + Vector3.Transform(head.Positions[Math.Min(frame, head.Positions.Count - 1)], mid);
            var direction = Vector3.Transform(toward, Quaternion.Conjugate(world));
            var axis = Vector3.Normalize(Vector3.Cross(span, direction));
            var tilt = Quaternion.CreateFromAxisAngle(axis, MathF.Asin(reach / span.Length()));
            neck.Rotations[frame] = Quaternion.Normalize(Quaternion.Conjugate(tilt) * neck.Rotations[frame]);
            head.Rotations[frame] = Quaternion.Normalize(head.Rotations[frame] * Quaternion.Conjugate(mid) * tilt * mid);
        }
    }

    public sealed class CheekSolveResult
    {
        public float Spacing, RootForwardCm, ShoulderScale;
        public float HmfMissCm, HmmMissCm, MinHeadDistCm;
        public bool LeftHand;
    }

    public sealed class CheekEvalResult
    {
        public bool Available;
        public float PeakTimeSec;
        public float DistToCheekCm;     // palm-to-cheek surface distance at peak contact
        public float DistToHeadCenterCm; // palm-to-head-center distance (clipping if < ~7.5 cm)
        public Vector3 PalmLocalA;
    }

    static ClipBones Load(string set, string anim)
    {
        if (string.IsNullOrEmpty(set) || string.IsNullOrEmpty(anim)) return null;
        string key = $"{set}.{anim}";
        if (Cache.TryGetValue(key, out var cached)) return cached;
        try
        {
            var (src, owner) = Clips.Find(null, set, anim);
            try
            {
                var seq = ObjectBinary.From<AnimSequence>(src);
                seq.DecompressAnimationData();
                var names = Clips.ResolveBones(src, seq);
                var cb = new ClipBones
                {
                    Length = src.GetProperty<FloatProperty>("SequenceLength")?.Value ?? 0f,
                    NumFrames = seq.NumFrames,
                    Tracks = seq.RawAnimationData,
                };
                for (int i = 0; i < Math.Min(names.Count, seq.RawAnimationData.Count); i++)
                    cb.Index.TryAdd(names[i], i);
                Cache[key] = cb;
                return cb;
            }
            finally { owner?.Dispose(); }
        }
        catch
        {
            Cache[key] = null;
            return null;
        }
    }

    /// <summary>Evaluates a bone chain in character-local space (+X forward, +Y right, +Z up from feet) at frame f.</summary>
    static (Vector3 Pos, Vector3 PrevPos) EvalChain(ClipBones cb, string[] chain, int f, float shoulderScale, string scaleBone)
    {
        Vector3 pos = Vector3.Zero, prev = Vector3.Zero;
        Quaternion rot = Quaternion.Identity;
        for (int ci = 0; ci < chain.Length; ci++)
        {
            if (!cb.Index.TryGetValue(chain[ci], out int bi)) continue;
            var tr = cb.Tracks[bi];
            Vector3 lp = tr.Positions.Count == 0 ? Vector3.Zero : tr.Positions[Math.Min(f, tr.Positions.Count - 1)];
            Quaternion lr = tr.Rotations.Count == 0 ? Quaternion.Identity : tr.Rotations[Math.Min(f, tr.Rotations.Count - 1)];
            if (shoulderScale is > 0.05f and < 0.999f && scaleBone != null && chain[ci].Equals(scaleBone, StringComparison.OrdinalIgnoreCase) && tr.Rotations.Count > 1)
            {
                // Matches Compiler.cs PrepareDerivedClips shoulder attenuation toward frame 0.
                Quaternion r0 = tr.Rotations[0];
                if (Quaternion.Dot(r0, lr) < 0) lr = -lr;
                lr = Quaternion.Normalize(Quaternion.Slerp(r0, lr, shoulderScale));
            }
            if (ci > 0) lr = Quaternion.Conjugate(lr);
            prev = pos;
            pos += Vector3.Transform(lp, rot);
            rot = Quaternion.Normalize(rot * lr);
        }
        return (pos, prev);
    }

    static (bool LeftHand, int PeakFrame, float MaxReachX) FindActiveHand(ClipBones cb, float startOffset)
    {
        int f0 = cb.Length > 1e-4f ? Math.Clamp((int)MathF.Round(startOffset / cb.Length * Math.Max(1, cb.NumFrames - 1)), 0, Math.Max(0, cb.NumFrames - 1)) : 0;
        int f1 = Math.Max(f0, cb.NumFrames - 1);
        float bestL = float.MinValue, bestR = float.MinValue;
        int bestLf = f0, bestRf = f0;
        int step = Math.Max(1, (f1 - f0) / 48);
        for (int f = f0; f <= f1; f += step)
        {
            var (lp, _) = EvalChain(cb, LeftHandChain, f, 1f, null);
            var (rp, _) = EvalChain(cb, RightHandChain, f, 1f, null);
            if (lp.X > bestL) { bestL = lp.X; bestLf = f; }
            if (rp.X > bestR) { bestR = rp.X; bestRf = f; }
        }
        return bestL >= bestR ? (true, bestLf, bestL) : (false, bestRf, bestR);
    }

    /// <summary>Evaluates palm-to-cheek distance and head-center clearance for a given cheek_touch configuration.</summary>
    public static CheekEvalResult EvaluateCheekTouch(
        string aSet, string aAnim, float startOffset,
        float spacing, float rootForwardCm, float shoulderScale,
        float partnerLeanCm, float partnerHeadLeanDeg,
        float toucherHeadZ, float receiverHeadZ)
    {
        var cb = Load(aSet, aAnim);
        if (cb == null || cb.NumFrames < 2) return new CheekEvalResult { Available = false };

        var (isLeft, peakF, _) = FindActiveHand(cb, startOffset);
        string[] handChain = isLeft ? LeftHandChain : RightHandChain;
        string shBone = isLeft ? "LeftShoulder" : "RightShoulder";

        // Scale the clip's local geometry to match the toucher's actual skeleton height (HMF vs HMM).
        var (clipHead0, _) = EvalChain(cb, HeadChain, 0, 1f, null);
        float heightScale = clipHead0.Z > 100f ? toucherHeadZ / clipHead0.Z : 1f;

        // Receiver stands face-to-face at (+spacing, 0, 0) in toucher's frame, leaning forward by partnerLeanCm.
        // Cheek target sits on the side of the receiver's face facing the toucher's active hand (offset ~8.5 cm
        // toward toucher and ~6.5 cm laterally, slightly below eye/head center).
        float leanRad = Math.Clamp(partnerHeadLeanDeg, 0f, 25f) * MathX.Rad;
        Vector3 headCenter = new(spacing - partnerLeanCm - MathF.Sin(leanRad) * 2.5f, (isLeft ? -1f : 1f) * MathF.Sin(leanRad) * 3.0f, receiverHeadZ);
        Vector3 cheekTarget = headCenter + new Vector3(-7.5f, (isLeft ? -6.5f : 6.5f), -3.5f);

        // Scan around peak reach window to measure closest contact and deepest head penetration.
        int f0 = cb.Length > 1e-4f ? Math.Clamp((int)MathF.Round(startOffset / cb.Length * (cb.NumFrames - 1)), 0, cb.NumFrames - 1) : 0;
        int span = Math.Max(8, (cb.NumFrames - f0) / 3);
        int lo = Math.Max(f0, peakF - span), hi = Math.Min(cb.NumFrames - 1, peakF + span);
        float bestCheekDist = float.MaxValue, minHeadDist = float.MaxValue;
        int bestF = peakF;
        Vector3 bestPalm = Vector3.Zero;

        for (int f = lo; f <= hi; f += 2)
        {
            var (wrist, elbow) = EvalChain(cb, handChain, f, shoulderScale, shBone);
            Vector3 foreDir = wrist - elbow;
            foreDir = foreDir.LengthSquared() > 1e-4f ? Vector3.Normalize(foreDir) : Vector3.UnitX;
            Vector3 palm = (wrist + foreDir * PalmReachCm) * heightScale + new Vector3(rootForwardCm, 0f, 0f);
            float dCheek = Vector3.Distance(palm, cheekTarget);
            float dHead = Vector3.Distance(palm, headCenter);
            if (dCheek < bestCheekDist) { bestCheekDist = dCheek; bestF = f; bestPalm = palm; }
            if (dHead < minHeadDist) minHeadDist = dHead;
        }

        return new CheekEvalResult
        {
            Available = true,
            PeakTimeSec = cb.NumFrames > 1 ? cb.Length * bestF / (cb.NumFrames - 1) : 0f,
            DistToCheekCm = MathF.Round(bestCheekDist, 1),
            DistToHeadCenterCm = MathF.Round(minHeadDist, 1),
            PalmLocalA = bestPalm,
        };
    }

    /// <summary>
    /// Solves (spacing, rootForwardCm, shoulderScale) for cheek_touch so the palm lands softly on the partner's cheek
    /// with zero head-sphere clipping across both HMF (FemShep) and HMM (MaleShep) heights when the toucher is Player,
    /// or the toucher's specific skeleton height otherwise.
    /// </summary>
    public static CheekSolveResult SolveCheekTouch(
        string aSet, string aAnim, float startOffset,
        float? fixedSpacing, float? fixedRootFwd, float? fixedShoulderScale,
        float partnerLeanCm, float partnerHeadLeanDeg,
        bool checkBothGenders, float toucherHeadZ, float receiverHeadZ)
    {
        var cb = Load(aSet, aAnim);
        if (cb == null || cb.NumFrames < 2) return null;

        float[] spacings = fixedSpacing is > 0 ? [fixedSpacing.Value] : [74f, 76f, 78f, 80f];
        float[] fwds = fixedRootFwd.HasValue ? [fixedRootFwd.Value] : [5f, 7f, 8.5f, 9.5f, 11f, 12.5f];
        float[] scales = fixedShoulderScale.HasValue ? [fixedShoulderScale.Value] : [0.88f, 0.91f, 0.93f, 0.95f, 0.98f];

        CheekSolveResult best = null;
        float bestScore = float.MaxValue;
        var (isLeft, _, _) = FindActiveHand(cb, startOffset);

        foreach (float sp in spacings)
            foreach (float fwd in fwds)
                foreach (float sc in scales)
                {
                    var evF = EvaluateCheekTouch(aSet, aAnim, startOffset, sp, fwd, sc, partnerLeanCm, partnerHeadLeanDeg, checkBothGenders ? HmfHeadZ : toucherHeadZ, receiverHeadZ);
                    var evM = checkBothGenders
                        ? EvaluateCheekTouch(aSet, aAnim, startOffset, sp, fwd, sc, partnerLeanCm, partnerHeadLeanDeg, HmmHeadZ, receiverHeadZ)
                        : evF;
                    if (!evF.Available || !evM.Available) continue;

                    float minHead = MathF.Min(evF.DistToHeadCenterCm, evM.DistToHeadCenterCm);
                    // Penalize penetrating inside the head sphere (< 9.0 cm from head center) strongly,
                    // while minimizing cheek surface miss across both genders and keeping spacing/reach natural.
                    float clipPen = minHead < 9.0f ? (9.0f - minHead) * 14f : 0f;
                    float miss = checkBothGenders ? MathF.Max(evF.DistToCheekCm, evM.DistToCheekCm) + 0.35f * (evF.DistToCheekCm + evM.DistToCheekCm) : evF.DistToCheekCm;
                    float reg = MathF.Abs(sp - 76f) * 0.25f + MathF.Abs(fwd - 9.5f) * 0.15f + MathF.Abs(sc - 0.93f) * 6f;
                    float score = miss + clipPen + reg;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = new CheekSolveResult
                        {
                            Spacing = sp, RootForwardCm = fwd, ShoulderScale = sc,
                            HmfMissCm = evF.DistToCheekCm, HmmMissCm = evM.DistToCheekCm,
                            MinHeadDistCm = minHead, LeftHand = isLeft,
                        };
                    }
                }
        return best;
    }
}
