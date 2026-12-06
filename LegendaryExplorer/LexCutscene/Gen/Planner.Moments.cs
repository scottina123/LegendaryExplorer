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
///   about 2.4 s in, with LookAt disabled so head-tracking never fights the embrace;
/// - the coverage stays on the scene's side of the 180-degree line with romantic long lenses: cue line close-up,
///   then a slow push-in/arc on the couple's midpoint, then a tender pull-out/crane-up into a fade to black.
/// </summary>
sealed partial class Planner
{
    const float KissSpacing = 100, KissEnterOffset = 0.0f, KissDefaultRate = 0.78f, KissActiveEnd = 6.7f;

    static readonly Dictionary<string, (string Set, string Enter, string Idle)[]> PairClips = new(StringComparer.OrdinalIgnoreCase)
    {
        ["kiss"] = [("HMM_2P_KissMale", "2P_Kissing_Male_Female_A_Enter", "2P_Kissing_Male_Female_A_Idle"),
                    ("HMF_2P_Main", "2P_Kissing_Male_Female_B_Enter", "2P_Kissing_Male_Female_B_Idle")],
    };

    static (string Set, string Enter, string Idle)[] ResolveMomentClips(MomentSpec m)
    {
        if (!string.IsNullOrEmpty(m.ASet) && !string.IsNullOrEmpty(m.AAnim) && !string.IsNullOrEmpty(m.BSet) && !string.IsNullOrEmpty(m.BAnim))
            return [(m.ASet, m.AAnim, m.AIdle ?? m.AAnim), (m.BSet, m.BAnim, m.BIdle ?? m.BAnim)];
        if (PairClips.TryGetValue(m.Kind ?? "", out var clips)) return clips;
        throw new UsageException($"moment {m.Node}: unknown kind '{m.Kind}' (known: {string.Join(", ", PairClips.Keys)})");
    }

    /// <summary>Puts each moment's two actors at the clip pair's spacing, face to face, for the whole beat it happens in.</summary>
    void StageMoments()
    {
        foreach (var m in spec.Moments)
        {
            if (doc.Node(m.Node) == null) throw new UsageException($"moment: no node {m.Node}");
            var clips = ResolveMomentClips(m);
            float spacing = m.Spacing > 0 ? m.Spacing : KissSpacing;
            foreach (var c in clips)
                foreach (var anim in new[] { c.Enter, c.Idle }.Distinct())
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
            bool walkTo(Mark mk) => beat.Walks.Any(w => w.To.Equals(mk.Name, StringComparison.OrdinalIgnoreCase));
            bool moveA = !mA.Pinned && (walkTo(mA) && !walkTo(mB) || mB.Pinned);
            Mark moved;
            if (moveA) { var p = SnapPawn(mB.Pos - dir * spacing); mA.Pos = p; moved = mA; }
            else if (!mB.Pinned) { var p = SnapPawn(mA.Pos + dir * spacing); mB.Pos = p; moved = mB; }
            else throw new UsageException($"moment {m.Node}: both marks are pinned to stage bones; one must be free to stage the pair");
            float yaw = MathX.YawOf(mB.Pos - mA.Pos);
            mA.Yaw = MathF.Round(yaw, 1); mB.Yaw = MathF.Round(MathX.Wrap(yaw + 180), 1);
            mA.Facing = mB.Facing = null;
            if (!Capsule(moved.Pos)) plan.Notes.Add($"moment {m.Node}: mark {moved.Name} at {Fmt(moved.Pos)} is within a body's width of geometry (check the probe map)");
            plan.Notes.Add($"moment {m.Node} ({m.Kind}): {a} (A) on {mA.Name}, {b} (B) on {mB.Name}, {spacing:0} cm apart face to face; {moved.Name} moved to {Fmt(moved.Pos)}");
        }
    }

    /// <summary>
    /// Romantic couple coverage on the scene's side of the 180-degree line:
    /// 1) intimate cue shot on the speaker,
    /// 2) smooth, slow push-in + gentle arc on the couple's midpoint as they embrace,
    /// 3) tender pull-out + slight crane-up into fade to black.
    /// </summary>
    void PlanMomentShots(NodeInfo n, NodePlan np, FlowState st, MomentSpec m, Func<float, Bodies> bodiesAt)
    {
        float L = np.Length, at = m.At;
        string a = ResolveTag(m.A), b = ResolveTag(m.B);
        string speaker = n.Speaker, listener = n.Listener != n.Speaker ? n.Listener : cast.FirstOrDefault(c => c != n.Speaker);
        np.Moment = m.Kind;
        bool defaultKiss = m.Kind.Equals("kiss", StringComparison.OrdinalIgnoreCase) && m.ASet == null;
        float kissRate = defaultKiss ? KissDefaultRate : 1f;
        float startOff = m.StartOffset ?? KissEnterOffset;
        // Cut from the cue close-up right when the embrace starts so the partner never snaps into the cue close-up.
        float c1 = MathF.Round(Math.Clamp(MathF.Max(at, np.SpeechEnd + 0.15f), 1.0f, MathF.Max(1.0f, L * 0.25f)), 3);
        if (m.FadeOut)
        {
            if (defaultKiss)
            {
                // Time the fade-to-black squarely inside the active kiss climax (2P_Kissing_Male_Female_Enter is 8.23s:
                // 0..2.4s step-in, 2.4..6.7s continuous active kiss, 6.7..8.23s settle into static idle). At 0.78x rate,
                // active kissing runs ~4.1s..9.6s so fading 6.9..9.5s finishes cleanly during the kiss with zero freeze or loop.
                float activeEnd = c1 + (KissActiveEnd - startOff) / kissRate;
                float fe = MathF.Round(MathF.Min(L - 0.4f, activeEnd), 3);
                float fs = MathF.Round(MathF.Max(c1 + 3.8f, fe - 2.6f), 3);
                np.Fade = [fs, fe];
                // Trim excess dead black-screen tail after fade completes (never cutting off speech).
                float idealLen = MathF.Round(MathF.Max(np.SpeechEnd + 1.0f, fe + 0.8f), 3);
                if (idealLen < L - 0.5f) L = np.Length = idealLen;
            }
            else
            {
                float fe = MathF.Round(L - 0.4f, 3), fs = MathF.Round(MathF.Max(at + 3.5f, fe - 2.8f), 3);
                np.Fade = [fs, fe];
            }
        }

        float c2 = np.Fade != null ? MathF.Round(MathF.Max(c1 + 3.4f, np.Fade[0] - 1.6f), 3) : L;
        if (L - c2 < 2.6f) c2 = L;

        var bodies = bodiesAt(at);
        string where = string.Join(";", cast.Select(c => st.At[c]));
        var bank = SolveBank(where, a, b, bodies, "intimate");
        string pair = string.Join("|", new[] { a, b }.Order(StringComparer.Ordinal));
        int side = sceneSide.GetValueOrDefault(pair, bank.Side != 0 ? bank.Side : 1);

        // Shot 1: Intimate cue shot on the speaker delivering the line ("Come here.").
        var cueSetup = bank.Setups.FirstOrDefault(s => s.Subject == speaker && s.Class == "inside")
                       ?? bank.Setups.FirstOrDefault(s => s.Subject == speaker && s.Class == "clean")
                       ?? bank.Setups.FirstOrDefault(s => s.Subject == speaker)
                       ?? bank.Setups[0];
        var shot1 = MoveShot(cueSetup, 0, c1, bodiesAt, "calm", "intimate", 0.92f, c1 >= 1.5f ? "push" : "static");
        shot1.Role = "speaker";
        np.Shots.Add(shot1);

        // Shot 2: Intimate couple two-shot with slow romantic push-in + gentle arc on their midpoint.
        var coupleShot = SolveCoupleShot(a, b, speaker, side, bodies, c1, c2, fov: 32f, pullAway: false)
                         ?? MoveShot(bank.Setups.FirstOrDefault(s => s.Class == "two") ?? bank.Setups[0], c1, c2, bodiesAt, "calm", "intimate", 0.96f, "push");
        coupleShot.Role = coupleShot.Subject == speaker ? "speaker" : "listener";
        np.Shots.Add(coupleShot);

        // Shot 3: Tender pull-out + slight crane-up into the fade to black.
        if (c2 < L)
        {
            var fadeShot = SolveCoupleShot(a, b, speaker, side, bodies, c2, L, fov: 36f, pullAway: true)
                           ?? MoveShot(bank.Setups.FirstOrDefault(s => s.Class is "two" or "wide") ?? bank.Setups[0], c2, L, bodiesAt, "calm", "close", 0.95f, "drift");
            fadeShot.Role = fadeShot.Subject == speaker ? "speaker" : "listener";
            np.Shots.Add(fadeShot);
        }

        np.Notes.Add($"{m.Kind}: enter clips from {at:0.0}s" + (np.Fade != null ? $", fade to black {np.Fade[0]:0.0}-{np.Fade[1]:0.0}s and the screen stays black" : ""));
        var last = np.Shots[^1];
        st.EndHeld = false;
        st.EndSetup = last.Setup; st.EndSubject = last.Subject; st.EndLength = L;
        st.EndKeys = last.Keys.Select(k => new CamKey { T = k.T, Pos = k.Pos, Rot = k.Rot, Fov = k.Fov }).ToList();
        st.EndShot = last;
        st.EndCam = Scene.CamAt(last, L);
        st.EndState = Shots.State(last.Role, last.Type, last.Size);
        FinishDof(np, bodiesAt);
    }

    ShotPlan SolveCoupleShot(string a, string b, string speaker, int side, Bodies bodies, float t0, float t1, float fov, bool pullAway)
    {
        Vector3 eA = bodies.Eye(a), eB = bodies.Eye(b);
        float spacing = MathX.FlatDist(eA, eB);
        Vector3 mid = (eA + eB) / 2;
        float topZ = MathF.Max(eA.Z, eB.Z);
        string lineA = string.CompareOrdinal(a, b) <= 0 ? a : b;
        Vector3 canon = MathX.Flat(bodies.Eye(lineA == a ? b : a) - bodies.Eye(lineA));
        if (canon.LengthSquared() < 1) return null;
        canon = Vector3.Normalize(canon);
        Vector3 perp = new Vector3(-canon.Y, canon.X, 0) * side;

        float dur = t1 - t0;
        string subject = speaker == a || speaker == b ? speaker : a;
        string partner = subject == a ? b : a;
        Vector3 aimPt = new(mid.X, mid.Y, topZ - 5f);
        float sy = pullAway ? 0.16f : 0.18f;
        // Analytically size camera distance so both actors sit comfortably around ±0.52 of the frame width.
        float idealDist = (spacing * 0.5f / (pullAway ? 0.45f : 0.56f)) / MathF.Tan(fov * MathX.Rad / 2);
        float[] distRange = [idealDist, idealDist * 1.15f, idealDist * 0.9f, idealDist * 1.32f];

        foreach (int useSide in new[] { side, -side })
        {
            Vector3 usePerp = new Vector3(-canon.Y, canon.X, 0) * useSide;
            foreach (float dist in distRange)
            {
                foreach (float angOff in new[] { 0f, 15f, -15f, 28f, -28f })
                {
                    float rad = angOff * MathX.Rad;
                    Vector3 dir = usePerp * MathF.Cos(rad) + canon * MathF.Sin(rad);
                    Vector3 basePos = new(mid.X + dir.X * dist, mid.Y + dir.Y * dist, topZ + (pullAway ? -2f : -4f));
                    Vector3 toMid = Vector3.Normalize(aimPt - basePos);
                    Vector3 lateral = Vector3.Normalize(new Vector3(-toMid.Y, toMid.X, 0));

                    // Silky-slow romantic camera move (~4.5-6.5 cm/s) with subtle optical push/pull.
                    Vector3 delta = pullAway
                        ? -toMid * Math.Clamp(dur * 5.2f, 16f, 30f) + new Vector3(0, 0, Math.Clamp(dur * 2.4f, 7f, 15f))
                        : toMid * Math.Clamp(dur * 4.2f, 18f, 34f) + lateral * Math.Clamp(dur * 4.0f, 16f, 32f);
                    float fovEnd = pullAway ? MathF.Min(42f, fov + 2f) : MathF.Max(26f, fov - 2.5f);

                    Pose pA = CameraSolver.Aim(basePos - delta * 0.45f, aimPt, 0, sy, fov);
                    Pose pB = CameraSolver.Aim(basePos + delta * 0.55f, aimPt, 0, sy, fovEnd);

                    bool ok = true;
                    for (int k = 0; k <= 4; k++)
                        if (!solver.Valid(Extrapolate(pA, pB, k / 4f), subject, partner, "two", bodies, out _)) { ok = false; break; }
                    if (!ok) continue;

                    var shot = new ShotPlan
                    {
                        Start = MathF.Round(t0, 3), End = MathF.Round(t1, 3), Subject = subject, Type = "two",
                        Size = SizeOf(fov, dist), Move = pullAway ? "pull_out+crane_up" : "push_in+arc",
                        Setup = (pullAway ? "couple_pull@" : "couple_push@") + subject, Screen = [0, sy], Fov = fov, FovEnd = fovEnd,
                    };
                    shot.Keys.Add(Key(t0, pA));
                    shot.Keys.Add(Key(t1, pB));
                    return shot;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Plays ONE single continuous paired performance from t=0 (smooth step-in from 100cm with zero jump) and disables
    /// LookAt so head-tracking never fights the embrace. Never chains repeated TransAnim keys (LE3 always plays
    /// nmTransitionAnim from t=0 regardless of fStartOffset, which would restart the embrace from the beginning).
    /// </summary>
    void PlanMomentPerformance(NodePlan np, MomentSpec m)
    {
        var clips = ResolveMomentClips(m);
        string[] tags = [ResolveTag(m.A), ResolveTag(m.B)];
        // Fire the paired animation on the cut into the couple two-shot so neither actor snaps into the cue close-up.
        float fireAt = np.Shots.Count >= 2 ? np.Shots[1].Start : m.At;
        float startOff = m.StartOffset ?? KissEnterOffset;
        float rate = m.Kind.Equals("kiss", StringComparison.OrdinalIgnoreCase) && m.ASet == null ? KissDefaultRate : 1f;
        for (int i = 0; i < 2; i++)
        {
            var (set, enter, idle) = clips[i];
            var gp = np.Gestures.TryGetValue(tags[i], out var g) ? g : np.Gestures[tags[i]] = new GesturePlan();
            // Match BioWare's 2P_Kissing_Male_Female staging: start from neutral DL_Idle (matching frame 0 of the
            // enter clip) and fire with fStartBlendDuration = 0 + bTerminateAllGestures = true so LE3 never slides
            // root bones across the floor during blend-in.
            gp.StartPoseSet = "HMM_DL_StandingDefault";
            gp.StartPoseAnim = "DL_Idle";
            gp.StartPoseOffset = 0f;
            gp.Keys.RemoveAll(k => k.T > fireAt - 0.8f);
            gp.Keys.Add(new GestureKey
            {
                T = fireAt, TransSet = set, TransAnim = enter, Set = set, Anim = idle, Pose = true,
                Rate = rate, StartOffset = startOff, BlendIn = 0f, BlendOut = 0.5f, Weight = 1, TerminateAll = true,
                Why = $"{m.Kind} ({(i == 0 ? "A" : "B")} role)",
            });
            // Disable engine LookAt during paired animations so automatic head-tracking never twists necks during the kiss.
            np.LookAt[tags[i]] = "none";
        }
    }
}
