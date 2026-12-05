using System.Numerics;
using LexCutscene.Dialogue;
using LexCutscene.Style;
using LexCutscene.Util;

namespace LexCutscene.Gen;

/// <summary>
/// Paired performances (a kiss), staged the way BioWare stages them. Measured over every placed use of the
/// 2P_Kissing_Male_Female clips in LE3 (Liara, Garrus, Thane, Cortez, Allers, Samara ...):
/// - the two actors stand 98-109 cm apart, facing each other within 10 degrees, on the same floor;
/// - the A role (HMM_2P_KissMale) goes to the male partner, B (HMF_2P_Main) to the other; BioWare's male-male kiss
///   (Cortez) gives Shepard B, so a male partner is always A whoever Shepard is;
/// - each actor gets one gesture key: the enter clip as the transition into the held idle pose, usually entered
///   about 2.4 s in;
/// - the coverage is long, slow moves on the couple (push in, arc, crane), ending wide or pulling out into a fade to
///   black (InterpTrackFade 0 -> 1 over ~2.5-3.4 s, then a BlackScreen turned on so the screen stays black).
/// </summary>
sealed partial class Planner
{
    const float KissSpacing = 100, KissEnterOffset = 2.4f;

    static readonly Dictionary<string, (string Set, string Enter, string Idle)[]> PairClips = new(StringComparer.OrdinalIgnoreCase)
    {
        ["kiss"] = [("HMM_2P_KissMale", "2P_Kissing_Male_Female_A_Enter", "2P_Kissing_Male_Female_A_Idle"),
                    ("HMF_2P_Main", "2P_Kissing_Male_Female_B_Enter", "2P_Kissing_Male_Female_B_Idle")],
    };

    /// <summary>Puts each moment's two actors at the clip pair's spacing, face to face, for the whole beat it happens in.</summary>
    void StageMoments()
    {
        foreach (var m in spec.Moments)
        {
            if (doc.Node(m.Node) == null) throw new UsageException($"moment: no node {m.Node}");
            if (!PairClips.TryGetValue(m.Kind ?? "", out var clips)) throw new UsageException($"moment {m.Node}: unknown kind '{m.Kind}' (known: {string.Join(", ", PairClips.Keys)})");
            foreach (var c in clips)
                foreach (var anim in new[] { c.Enter, c.Idle })
                    if (!Clips.Exists(c.Set, anim)) throw new UsageException($"moment {m.Node}: clip {c.Set}.{anim} is not in the animation index");
            string a = ResolveTag(m.A), b = ResolveTag(m.B);
            var beat = beats[beatOf[m.Node]];
            string MarkOf(string tag) =>
                beat.Walks.LastOrDefault(w => ResolveTag(w.Who) == tag)?.To
                ?? beat.Blocking?.FirstOrDefault(k => ResolveTag(k.Key) == tag).Value
                ?? throw new UsageException($"moment {m.Node}: its beat must place {tag} (blocking or a walk) so the pair can be staged");
            var mA = marks[MarkOf(a)]; var mB = marks[MarkOf(b)];
            if (mA == mB) throw new UsageException($"moment {m.Node}: {a} and {b} are on the same mark");
            var dir = MathX.Flat(mB.Pos - mA.Pos);
            dir = dir.LengthSquared() < 1 ? MathX.Dir(mA.Yaw ?? 0) : Vector3.Normalize(dir);
            // Move the mark someone walks to in this beat (it exists for this moment), else B's, else A's.
            bool walkTo(Mark mk) => beat.Walks.Any(w => w.To.Equals(mk.Name, StringComparison.OrdinalIgnoreCase));
            bool moveA = !mA.Pinned && (walkTo(mA) && !walkTo(mB) || mB.Pinned);
            Mark moved;
            if (moveA) { var p = SnapPawn(mB.Pos - dir * KissSpacing); mA.Pos = p; moved = mA; }
            else if (!mB.Pinned) { var p = SnapPawn(mA.Pos + dir * KissSpacing); mB.Pos = p; moved = mB; }
            else throw new UsageException($"moment {m.Node}: both marks are pinned to stage bones; one must be free to stage the pair");
            float yaw = MathX.YawOf(mB.Pos - mA.Pos);
            mA.Yaw = MathF.Round(yaw, 1); mB.Yaw = MathF.Round(MathX.Wrap(yaw + 180), 1);
            mA.Facing = mB.Facing = null;
            if (!Capsule(moved.Pos)) plan.Notes.Add($"moment {m.Node}: mark {moved.Name} at {Fmt(moved.Pos)} is within a body's width of geometry (check the probe map)");
            plan.Notes.Add($"moment {m.Node} ({m.Kind}): {a} (A) on {mA.Name}, {b} (B) on {mB.Name}, {KissSpacing:0} cm apart face to face; {moved.Name} moved to {Fmt(moved.Pos)}");
        }
    }

    /// <summary>Coverage of a paired moment: the cue line, then the couple with slow moves, then wide into the fade.</summary>
    void PlanMomentShots(NodeInfo n, NodePlan np, FlowState st, MomentSpec m, Func<float, Bodies> bodiesAt)
    {
        float L = np.Length, at = m.At;
        string a = ResolveTag(m.A), b = ResolveTag(m.B);
        string speaker = n.Speaker, listener = n.Listener != n.Speaker ? n.Listener : cast.FirstOrDefault(c => c != n.Speaker);
        np.Moment = m.Kind;
        if (m.FadeOut)
        {
            float fe = MathF.Round(L - 0.4f, 3), fs = MathF.Round(MathF.Max(at + 3f, fe - 2.8f), 3);
            np.Fade = [fs, fe];
        }
        float c1 = Math.Clamp(MathF.Max(at + 0.6f, np.SpeechEnd + 0.4f), 1.2f, MathF.Max(1.2f, L * 0.35f));
        float c2 = np.Fade != null ? MathF.Max(c1 + 3f, np.Fade[0] - 1.5f) : L;
        if (L - c2 < 2.5f) c2 = L;
        string couple = speaker == a || speaker == b ? speaker : a;
        string other = couple == a ? b : a;
        string coupleRole = couple == speaker ? "speaker" : "listener";
        // On the couple: drift in or around them. Into the fade: draw away (pull out or crane up), never push in.
        static bool Close(string move) => !move.Contains("pull_out") && (move.Contains("push_in") || move.Contains("arc") || move.Contains("crane"));
        static bool Away(string move) => !move.Contains("push_in") && (move.Contains("pull_out") || move.Contains("crane_up"));
        var segments = new List<(float T0, float T1, string Role, string Type, string Subject, string Partner, string[] Sizes, bool Move, Func<string, bool> Ok)>
        {
            (0, c1, "speaker", "single", speaker, listener, ["CU", "MCU", "ECU"], false, null),
            (c1, c2, coupleRole, "two", couple, other, ["MCU", "CU", "MS"], true, Close),
        };
        if (c2 < L) segments.Add((c2, L, coupleRole, "two", couple, other, ["MS", "MWS", "FS", "WS"], true, Away));
        foreach (var sg in segments)
        {
            var shot = SolveFixed(np, st, sg.Role, sg.Type, sg.Sizes, sg.Subject, sg.Partner, bodiesAt, sg.T0, sg.T1, sg.Move, sg.Ok)
                       ?? SolveFixed(np, st, sg.Role, sg.Type, sg.Sizes, sg.Subject, sg.Partner, bodiesAt, sg.T0, sg.T1, false, null)
                       ?? SolveFixed(np, st, sg.Role, "ots", sg.Sizes, sg.Subject, sg.Partner, bodiesAt, sg.T0, sg.T1, sg.Move, sg.Ok);
            if (shot == null)
            {
                if (np.Shots.Count > 0) { np.Shots[^1].End = sg.T1; np.Notes.Add($"no valid {sg.Type} camera at {sg.T0:0.0}s: previous shot extended"); continue; }
                throw new InvalidOperationException($"{n.Id}: no valid camera for the moment's first shot (check the marks)");
            }
            np.Shots.Add(shot);
        }
        np.Notes.Add($"{m.Kind}: enter clips from {at:0.0}s" + (np.Fade != null ? $", fade to black {np.Fade[0]:0.0}-{np.Fade[1]:0.0}s and the screen stays black" : ""));
        FinishShots(np, st, bodiesAt);
    }

    /// <summary>One framing family (role, type) at the first of the sizes that solves; keeps the line side and setup history.</summary>
    ShotPlan SolveFixed(NodePlan np, FlowState st, string role, string type, string[] sizes, string subject, string partner,
                        Func<float, Bodies> bodiesAt, float t0, float t1, bool mustMove, Func<string, bool> moveOk)
    {
        if (subject == null) return null;
        var order = sizes.ToList();
        if (order.Count > 1 && rng.Chance(0.35f)) (order[0], order[1]) = (order[1], order[0]);
        string pairKey = partner == null ? subject : string.Join("|", new[] { subject, partner }.Order(StringComparer.Ordinal));
        string lineA = pairKey.Split('|')[0];
        int side = st.Sides.GetValueOrDefault(pairKey);
        foreach (var size in order)
        {
            var setup = solver.Solve(role, type, size, np.Mood, subject, partner, lineA, side, bodiesAt, t0, t1, allowMove: mustMove, recentConvs, mustMove, moveOk);
            if (setup == null) continue;
            if (setup.Sample != null) { recentConvs.Add(setup.Sample.Conv); if (recentConvs.Count > 12) recentConvs.Remove(recentConvs.First()); }
            if (partner != null)
            {
                var b0 = bodiesAt(t0);
                Vector3 eA = b0.Eye(lineA), eB = b0.Eye(lineA == subject ? partner : subject);
                Vector3 u = MathX.Flat(eB - eA); Vector3 v = new(-u.Y, u.X, 0);
                st.Sides[pairKey] = MathF.Sign(Vector3.Dot(setup.Start.Pos - eA, v));
            }
            string state = Shots.State(role, type, size);
            usedSetups.Add((state + "@" + subject, setup, "moment" + np.Id, np.Beat));
            return MakeShot(setup, state, subject, t0, t1, bodiesAt);
        }
        return null;
    }

    /// <summary>Each actor of the pair: talking gestures stop before the moment, then the enter clip into the held pose.</summary>
    void PlanMomentPerformance(NodePlan np, MomentSpec m)
    {
        var clips = PairClips[m.Kind];
        string[] tags = [ResolveTag(m.A), ResolveTag(m.B)];
        for (int i = 0; i < 2; i++)
        {
            var (set, enter, idle) = clips[i];
            var gp = np.Gestures.TryGetValue(tags[i], out var g) ? g : np.Gestures[tags[i]] = new GesturePlan();
            gp.Keys.RemoveAll(k => k.T > m.At - 0.8f);
            gp.Keys.Add(new GestureKey
            {
                T = m.At, TransSet = set, TransAnim = enter, Set = set, Anim = idle, Pose = true,
                StartOffset = KissEnterOffset, BlendIn = 0.2f, BlendOut = 0.5f, Weight = 1, Why = $"{m.Kind} ({(i == 0 ? "A" : "B")} role)",
            });
        }
    }
}
