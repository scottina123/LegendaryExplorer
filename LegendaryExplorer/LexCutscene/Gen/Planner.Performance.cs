using System.Numerics;
using System.Text.RegularExpressions;
using LexCutscene.Dialogue;
using LexCutscene.Style;
using LexCutscene.Util;

namespace LexCutscene.Gen;

sealed partial class Planner
{
    /// <summary>Clips that move, need a partner or a prop, or change stance: never used as talking gestures.</summary>
    [GeneratedRegex("walk|run|turn|enter|exit|sit|stand_?up|getup|kneel|crouch|death|die|dead|hug|kiss|embrace|paired|2p_|jump|fall|ladder|cover|melee|shoot|fire|weapon|grab|push|punch|carry|drink|lean|lie|lying|sleep|injur|wound|dance|salute|console|typing|datapad|holo|ceiling|wall|rail|desk|table|crate",
                    RegexOptions.IgnoreCase)]
    private static partial Regex NotAGesture();

    /// <summary>Sets BioWare authored for conversations (standing talk, head gestures, pose breakers, shrugs...).</summary>
    [GeneratedRegex(@"_DL_(?!Turns|Sparring|HenchActions)|_AM_Talk$", RegexOptions.IgnoreCase)]
    private static partial Regex DialogueSet();

    void PlanPerformance(NodeInfo n, NodePlan np, FlowState st, BeatSpec beat, bool newBeat, Dictionary<string, WalkPlan> walks)
    {
        var perf = style.Performance;
        float L = np.Length;
        string listener = n.Listener != n.Speaker ? n.Listener : null;
        string family = Mood.Family(np.Mood);
        foreach (var a in cast)
        {
            var gp = np.Gestures.TryGetValue(a, out var g) ? g : np.Gestures[a] = new GesturePlan();
            string skel = actors[a].Skeleton;
            // Idle pose: one per actor per beat, from what BioWare stands its actors in for this kind of scene.
            if (newBeat || !st.Pose.ContainsKey(a) || np.CreateMatinee)
            {
                if (newBeat || !st.Pose.ContainsKey(a))
                {
                    var table = perf.StartPoses.GetValueOrDefault($"{skel}|standing|{family}") is { Count: > 0 } t1 ? t1 : perf.StartPoses.GetValueOrDefault($"{skel}|standing");
                    var options = (table ?? new()).Where(k => SplitClip(k.Key) is { } c && DialogueSet().IsMatch(c.Set) && !NotAGesture().IsMatch(c.Anim) && Clips.Exists(c.Set, c.Anim)).ToList();
                    if (options.Count > 0) st.Pose[a] = options[rng.Weighted(options.Select(o => (float)o.Value).ToList())].Key;
                }
                if (st.Pose.TryGetValue(a, out var pose) && SplitClip(pose) is { } pc && !walks.ContainsKey(a))
                { gp.StartPoseSet = pc.Set; gp.StartPoseAnim = pc.Anim; }
            }

            string role = a == n.Speaker ? "speaker" : a == listener ? "listener" : null;
            if (role == null || string.IsNullOrWhiteSpace(n.Text)) continue;
            float free = walks.TryGetValue(a, out var w) ? w.Arrive + 0.4f : 0.2f;
            var onsets = new List<float>();
            if (role == "speaker")
            {
                // How many: a density drawn from BioWare's per-line distribution. Where: first onset, then BioWare's
                // spacing (gestures come in small clusters), pulled onto stressed words at BioWare's rate.
                float speech = MathF.Max(0.5f, np.SpeechEnd - np.SpeechStart);
                float density = Quantile(perf.Density.GetValueOrDefault("speaker"), rng.Float(), 0.3f);
                int want = (int)MathF.Floor(density * L + rng.Float());
                float t = np.SpeechStart + Math.Clamp(Sample(perf.FirstOnset.GetValueOrDefault("speaker"), 0.4f), -0.3f, 2.5f);
                while (onsets.Count < want && t < np.SpeechStart + speech - 0.2f)
                {
                    float at = t;
                    if (n.Stresses is { Count: > 0 } stresses && rng.Chance(perf.StressAligned))
                    {
                        float near = stresses.OrderBy(s => MathF.Abs(s - t)).First();
                        if (MathF.Abs(near - t) < 1.0f) at = near + Math.Clamp(Sample(perf.StressOffsets, 0), -0.5f, 0.5f);
                    }
                    if (at >= free && (onsets.Count == 0 || at - onsets[^1] >= 0.8f)) onsets.Add(at);
                    t = MathF.Max(t, at) + Math.Clamp(Sample(perf.Intervals.GetValueOrDefault("speaker"), 1.5f), 0.8f, 6f);
                }
            }
            else
            {
                // Listeners mostly hold still: BioWare gives them a reaction in a minority of lines.
                float rate = perf.ListenerGestureRate.GetValueOrDefault(np.Mood, perf.ListenerGestureRate.GetValueOrDefault("neutral", 0.2f));
                if (rng.Chance(rate))
                {
                    float t = Math.Clamp(Sample(perf.FirstOnset.GetValueOrDefault("listener"), 1.2f), 0.3f, MathF.Max(0.3f, L - 1f));
                    if (t >= free) onsets.Add(t);
                    float next = t + Math.Clamp(Sample(perf.Intervals.GetValueOrDefault("listener"), 3f), 1.5f, 8f);
                    if (next < L - 1f && rng.Chance(0.3f)) onsets.Add(next);
                }
            }
            foreach (var t in onsets)
            {
                var clip = PickGesture(a, skel, role, np.Mood);
                if (clip == null) break;
                var u = clip.Value.U;
                gp.Keys.Add(new GestureKey
                {
                    T = MathF.Round(t, 3), Set = clip.Value.Set, Anim = clip.Value.Anim,
                    Rate = MathF.Round(Math.Clamp(Nz(u.Rate, 1), 0.7f, 1.3f), 3), BlendIn = MathF.Round(Math.Clamp(Nz(u.BlendIn, 0.2f), 0.05f, 0.8f), 3),
                    BlendOut = MathF.Round(Math.Clamp(Nz(u.BlendOut, 0.25f), 0.05f, 0.8f), 3), Weight = MathF.Round(Math.Clamp(Nz(u.Weight, 1), 0.3f, 1), 3),
                    OneShot = u.OneShot > 0.5f, PlayUntilNext = false,
                    Why = role == "speaker" ? (n.Stresses?.Any(s => MathF.Abs(s - t) < 0.5f) == true ? "on a stressed word" : "speech rhythm") : "listener reaction",
                });
            }
            gp.Keys.Sort((x, y) => x.T.CompareTo(y.T));
        }
        foreach (var k in np.Gestures.Where(k => k.Value.Keys.Count == 0 && k.Value.StartPoseSet == null).Select(k => k.Key).ToList()) np.Gestures.Remove(k);
    }

    (string Set, string Anim, ClipUsage U)? PickGesture(string actor, string skel, string role, string mood)
    {
        string key = skel + "|" + role;
        if (!gestureBank.TryGetValue(key, out var bank))
        {
            bank = new();
            foreach (var (id, u) in style.Performance.Clips)
            {
                if (SplitClip(id) is not { } c || !c.Set.StartsWith(skel + "_", StringComparison.OrdinalIgnoreCase)) continue;
                if (!DialogueSet().IsMatch(c.Set)) continue; // ambient, wander, workstation and combat sets are staged for other contexts
                int uses = role == "speaker" ? u.Speaker : u.Listener;
                if (u.Count - u.Pose < 3 || uses < 2 || NotAGesture().IsMatch(c.Set + "_" + c.Anim) || !Clips.Exists(c.Set, c.Anim)) continue;
                bank.Add((c.Set, c.Anim, u));
            }
            gestureBank[key] = bank;
        }
        var recent = recentClips.TryGetValue(actor, out var r) ? r : recentClips[actor] = new();
        for (int attempt = 0; attempt < 12; attempt++)
        {
            var pool = bank.Where(b => !badClips.Contains(b.Set + "." + b.Anim) && !recent.Contains(b.Set + "." + b.Anim)).ToList();
            if (pool.Count == 0) return null;
            var weights = pool.Select(b =>
            {
                int uses = role == "speaker" ? b.U.Speaker : b.U.Listener;
                float moodShare = (b.U.Moods.GetValueOrDefault(mood) + 1f) / (b.U.Count + 8f);
                float famShare = (b.U.Moods.Where(m => Mood.Family(m.Key) == Mood.Family(mood)).Sum(m => m.Value) + 1f) / (b.U.Count + 8f);
                return MathF.Pow(uses, 0.6f) * (0.3f + 2f * moodShare + famShare);
            }).ToList();
            var pick = pool[rng.Weighted(weights)];
            // Stationary only: a talking gesture must not slide the actor off their mark.
            var root = Clips.Root(pick.Set, pick.Anim);
            if (root != null && root.Drift > 10) { badClips.Add(pick.Set + "." + pick.Anim); continue; }
            recent.Add(pick.Set + "." + pick.Anim);
            if (recent.Count > 6) recent.RemoveAt(0);
            return pick;
        }
        return null;
    }

    static (string Set, string Anim)? SplitClip(string id)
    {
        int dot = id.IndexOf('.');
        return dot <= 0 || dot >= id.Length - 1 ? null : (id[..dot], id[(dot + 1)..]);
    }

    /// <summary>Value at quantile q (0..1) of a 5-point percentile summary.</summary>
    static float Quantile(Pct p, float q, float fallback)
    {
        if (p == null || p.N == 0) return fallback;
        float[] qs = [0.05f, 0.25f, 0.5f, 0.75f, 0.95f], vs = [p.P5, p.P25, p.P50, p.P75, p.P95];
        if (q <= qs[0]) return vs[0];
        for (int i = 1; i < 5; i++) if (q <= qs[i]) return MathX.Lerp(vs[i - 1], vs[i], (q - qs[i - 1]) / (qs[i] - qs[i - 1]));
        return vs[4];
    }

    float Sample(List<float> values, float fallback) => values is { Count: > 0 } ? values[rng.Int(values.Count)] : fallback;

    // ------------------------------------------------------------------ novelty

    /// <summary>
    /// Distance from this node's shot pattern to the closest BioWare node of similar length and shot count.
    /// Single-shot nodes are generic by nature (one framing on the speaker); only multi-shot patterns are compared.
    /// </summary>
    NoveltyInfo Novelty(NodePlan np, Dictionary<string, float> yaw)
    {
        if (np.Shots.Count < 2) return null;
        var mine = np.Shots.Select(s =>
        {
            var k = s.Keys[0];
            var origin = marks[FindMark(np, s.Subject)].Pos;
            float az = MathX.Wrap(yaw.GetValueOrDefault(s.Subject) - MathX.YawOf(V(k.Pos) - origin));
            return new[] { Array.IndexOf(Shots.Sizes, s.Size), Array.IndexOf(Shots.Roles, s.Role), Array.IndexOf(Shots.Types, s.Type), s.Start / np.Length, az };
        }).ToList();
        float best = float.MaxValue; string nearest = null;
        foreach (var sig in style.Signatures)
        {
            if (sig.Shots.Length != mine.Count * 5 || MathF.Abs(sig.L - np.Length) > 0.3f * np.Length) continue;
            float d = 0;
            for (int i = 0; i < mine.Count; i++)
            {
                var m = mine[i];
                d += MathF.Abs(m[0] - sig.Shots[i * 5]) / 2 + (m[1] != sig.Shots[i * 5 + 1] ? 1 : 0) + (m[2] != sig.Shots[i * 5 + 2] ? 0.5f : 0)
                     + 3 * MathF.Abs(m[3] - sig.Shots[i * 5 + 3]) + MathF.Abs(MathX.Wrap(m[4] - sig.Shots[i * 5 + 4])) / 45;
            }
            d /= mine.Count;
            if (d < best) { best = d; nearest = $"conv {sig.Conv} {sig.Node}"; }
        }
        return nearest == null ? null : new NoveltyInfo { Distance = MathF.Round(best, 3), Nearest = nearest };
    }

    static string FindMark(NodePlan np, string actor) => np.Facing.TryGetValue(actor, out var f) && f.Count > 0 ? f[0].Mark : null;
}
