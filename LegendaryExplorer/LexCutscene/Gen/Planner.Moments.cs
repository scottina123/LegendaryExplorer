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
    const float KissSpacing = 100, HoldHandsSpacing = 100, CheekTouchSpacing = 76;
    const float KissEnterOffset = 0.0f, KissFromHoldHandsOffset = 2.75f, KissDefaultRate = 0.78f, KissActiveEnd = 6.7f, KissFromHoldActiveEnd = 7.75f;
    const float CheekTouchRootForwardCm = 9.5f, CheekTouchPartnerLeanCm = 2.0f, CheekTouchShoulderScale = 0.93f, CheekTouchPartnerHeadLeanDeg = 14f, CheekTouchDefaultRate = 0.85f;

    static readonly Dictionary<string, (string Set, string Enter, string Idle)[]> PairClips = new(StringComparer.OrdinalIgnoreCase)
    {
        ["kiss"] = [("HMM_2P_KissMale", "2P_Kissing_Male_Female_A_Enter", "2P_Kissing_Male_Female_A_Idle"),
                    ("HMF_2P_Main", "2P_Kissing_Male_Female_B_Enter", "2P_Kissing_Male_Female_B_Idle")],
        ["hold_hands"] = [("HMM_2P_HoldingHands", "2P_HoldHand_A_Enter", "2P_HoldHand_A_Idle"),
                          ("HMM_2P_HoldingHands", "2P_HoldHand_B_Enter", "2P_HoldHand_B_Idle")],
        // HMF_2P_GarrusRomance.HandToCheek_A plays cleanly on Player (both HMF & HMM); partner uses a synthesized
        // gentle cheek-lean derived from HMM_DP_StandingDefault.DL_NeutralPose01 synchronized 1:1 to HandToCheek_A
        // (6.57s) so non-Player HMM henchmen lean warmly into the toucher's palm across entry + continuation nodes.
        ["cheek_touch"] = [("HMF_2P_GarrusRomance", "HandToCheek_A", null),
                           ("HMM_DP_StandingDefault", "DL_NeutralPose01", null)],
    };

    static float DefaultMomentSpacing(string kind) => (kind ?? "").ToLowerInvariant() switch
    {
        "cheek_touch" => CheekTouchSpacing,
        "hold_hands" => HoldHandsSpacing,
        _ => KissSpacing,
    };

    static (string Set, string Enter, string Idle)[] ResolveMomentClips(MomentSpec m)
    {
        if (!string.IsNullOrEmpty(m.ASet) && !string.IsNullOrEmpty(m.AAnim) && !string.IsNullOrEmpty(m.BSet) && !string.IsNullOrEmpty(m.BAnim))
            return [(m.ASet, m.AAnim, m.AIdle), (m.BSet, m.BAnim, m.BIdle)];
        if (PairClips.TryGetValue(m.Kind ?? "", out var clips)) return clips;
        throw new UsageException($"moment {m.Node}: unknown kind '{m.Kind}' (known: {string.Join(", ", PairClips.Keys)})");
    }

    readonly Dictionary<string, ContactSolver.CheekSolveResult> cheekSolves = new(StringComparer.OrdinalIgnoreCase);

    float HeadHeightOf(string tag)
    {
        if (actors.TryGetValue(tag, out var ai))
            return ai.Skeleton.Equals("HMF", StringComparison.OrdinalIgnoreCase) ? ContactSolver.HmfHeadZ : ContactSolver.HmmHeadZ;
        return ContactSolver.HmmHeadZ;
    }

    ContactSolver.CheekSolveResult GetCheekSolve(MomentSpec m, string a, string b, (string Set, string Enter, string Idle)[] clips)
    {
        if (cheekSolves.TryGetValue(m.Node, out var cached)) return cached;
        // Continuation cheek_touch nodes (startOffset > 2s, lowering hand off the cheek) must reuse the primary
        // touch node's solved spacing/reach/shoulder-scale so the hand stays locked seamlessly across the cut.
        if ((m.StartOffset ?? 0f) > 2.0f)
        {
            var primary = spec.Moments.FirstOrDefault(x => x != m
                && x.Kind.Equals("cheek_touch", StringComparison.OrdinalIgnoreCase)
                && (x.StartOffset ?? 0f) <= 2.0f
                && ResolveTag(x.A).Equals(a, StringComparison.OrdinalIgnoreCase)
                && ResolveTag(x.B).Equals(b, StringComparison.OrdinalIgnoreCase));
            if (primary != null)
            {
                var pSolve = GetCheekSolve(primary, a, b, ResolveMomentClips(primary));
                cheekSolves[m.Node] = pSolve;
                return pSolve;
            }
        }
        bool isPlayer = a.Equals("Player", StringComparison.OrdinalIgnoreCase);
        float startOff = m.StartOffset ?? 0.95f;
        var res = ContactSolver.SolveCheekTouch(
            clips[0].Set, clips[0].Enter, startOff,
            m.Spacing > 0 ? m.Spacing : null,
            m.RootForwardCm, m.ShoulderScale,
            CheekTouchPartnerLeanCm, CheekTouchPartnerHeadLeanDeg,
            checkBothGenders: isPlayer,
            toucherHeadZ: HeadHeightOf(a),
            receiverHeadZ: HeadHeightOf(b));
        cheekSolves[m.Node] = res;
        return res;
    }

    /// <summary>Puts each moment's two actors at the clip pair's spacing, face to face, for the whole beat it happens in.</summary>
    void StageMoments()
    {
        foreach (var m in spec.Moments)
        {
            if (doc.Node(m.Node) == null) throw new UsageException($"moment: no node {m.Node}");
            var clips = ResolveMomentClips(m);
            string a = ResolveTag(m.A), b = ResolveTag(m.B);
            ContactSolver.CheekSolveResult fkSolve = m.Kind.Equals("cheek_touch", StringComparison.OrdinalIgnoreCase) ? GetCheekSolve(m, a, b, clips) : null;
            float spacing = m.Spacing > 0 ? m.Spacing : fkSolve?.Spacing ?? DefaultMomentSpacing(m.Kind);
            foreach (var c in clips)
                foreach (var anim in new[] { c.Enter, c.Idle }.Where(x => !string.IsNullOrEmpty(x)).Distinct())
                    if (!Clips.Exists(c.Set, anim)) throw new UsageException($"moment {m.Node}: clip {c.Set}.{anim} is not in the animation index");
            var beat = beats[beatOf[m.Node]];
            string MarkOf(string tag)
            {
                if (beat.Walks.LastOrDefault(w => ResolveTag(w.Who) == tag)?.To is { } wm) return wm;
                if (beat.Blocking?.FirstOrDefault(k => ResolveTag(k.Key) == tag).Value is { } bm) return bm;
                // Fall back to the latest preceding beat's blocking/walk so sub-beats don't need duplicate blocking.
                for (int bi = beatOf[m.Node] - 1; bi >= 0; bi--)
                {
                    if (beats[bi].Walks.LastOrDefault(w => ResolveTag(w.Who) == tag)?.To is { } pw) return pw;
                    if (beats[bi].Blocking?.FirstOrDefault(k => ResolveTag(k.Key) == tag).Value is { } pb) return pb;
                }
                throw new UsageException($"moment {m.Node}: its beat must place {tag} (blocking or a walk) so the pair can be staged");
            }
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
            string fkNote = fkSolve != null ? $" [FK: fwd={fkSolve.RootForwardCm:0.0}cm sh={fkSolve.ShoulderScale:0.00} HMF/HMM miss={fkSolve.HmfMissCm:0.0}/{fkSolve.HmmMissCm:0.0}cm head={fkSolve.MinHeadDistCm:0.0}cm]" : "";
            plan.Notes.Add($"moment {m.Node} ({m.Kind}): {a} (A) on {mA.Name}, {b} (B) on {mB.Name}, {spacing:0} cm apart face to face; {moved.Name} moved to {Fmt(moved.Pos)}{fkNote}");
        }
    }

    /// <summary>
    /// Romantic couple coverage on the scene's side of the 180-degree line:
    /// - for kiss/fade-out moments: cue close-up -> slow push-in/arc on midpoint -> tender pull-out/crane-up into fade;
    /// - for mid-scene moments (hold_hands, cheek_touch): continuous intimate couple two-shot (with slow push-in/arc)
    ///   so the viewer clearly sees their hands clasp or Shepard's hand caress James's cheek.
    /// </summary>
    void PlanMomentShots(NodeInfo n, NodePlan np, FlowState st, MomentSpec m, Func<float, Bodies> bodiesAt)
    {
        float L = np.Length, at = m.At;
        string a = ResolveTag(m.A), b = ResolveTag(m.B);
        string speaker = n.Speaker, listener = n.Listener != n.Speaker ? n.Listener : cast.FirstOrDefault(c => c != n.Speaker);
        np.Moment = m.Kind;
        bool isKiss = m.Kind.Equals("kiss", StringComparison.OrdinalIgnoreCase);
        bool defaultKiss = isKiss && m.ASet == null;
        bool fromHoldHands = isKiss && st.HeldPairPose.Values.Any(p => p.Contains("HoldHand", StringComparison.OrdinalIgnoreCase));
        float kissRate = m.Rate ?? (defaultKiss ? KissDefaultRate : 1f);
        float startOff = m.StartOffset ?? (fromHoldHands ? KissFromHoldHandsOffset : KissEnterOffset);
        float activeClipEnd = fromHoldHands ? KissFromHoldActiveEnd : KissActiveEnd;

        var bodies = bodiesAt(at);
        string where = string.Join(";", cast.Select(c => st.At[c]));
        var bank = SolveBank(where, a, b, bodies, "intimate");
        string pair = string.Join("|", new[] { a, b }.Order(StringComparer.Ordinal));
        int side = sceneSide.GetValueOrDefault(pair, bank.Side != 0 ? bank.Side : 1);

        if (!isKiss && !m.FadeOut)
        {
            if (spec.Directions.GetValueOrDefault(n.Id)?.Setup != null)
            {
                PlanCoverage(n, np, st, beats[np.Beat], bodiesAt, new());
                return;
            }
            // Mid-scene romantic moment (hold_hands or cheek_touch):
            // - cheek_touch uses a tight, intimate 3/4 portrait two-shot favoring the speaker (so R50 frames Shepard
            //   3/4 as she cups James's cheek and E61 reverses to a warm 3/4 on James's face with her hand on his cheek,
            //   never a flat 90-degree side profile);
            // - hold_hands covers both actors clasping hands in a warm two-shot with gentle push-in + arc.
            bool isCheek = m.Kind.Equals("cheek_touch", StringComparison.OrdinalIgnoreCase);
            bool receiverSpeaking = isCheek && speaker == b;
            float fov = isCheek ? (receiverSpeaking ? 25f : 27f) : 35f;
            bool hands = m.Kind.Equals("hold_hands", StringComparison.OrdinalIgnoreCase);
            var shot = SolveCoupleShot(a, b, speaker, side, bodies, 0, L, fov, pullAway: false, preferThreeQuarter: isCheek,
                favorActor: isCheek ? b : null, includeHands: hands);
            if (shot == null)
            {
                shot = MoveShot(bank.Setups.FirstOrDefault(s => s.Class == "two") ?? bank.Setups[0], 0, L, bodiesAt, "calm", "intimate", 0.94f, "push");
                // An ordinary dialogue two-shot can cut the clasp off at the wrists.
                if (hands && shot.Type == "two" && shot.Keys.Count == 2)
                {
                    var aim = (bodies.Eye(a) + bodies.Eye(b)) / 2 - new Vector3(0, 0, 8);
                    Pose Frame(float t) => CameraSolver.Aim(Scene.CamAt(shot, t).Pos, aim, 0, 0.22f, shot.Fov + 3.5f);
                    var start = Frame(0);
                    var end = Frame(L);
                    if (Enumerable.Range(0, 5).All(i => solver.Valid(Extrapolate(start, end, i / 4f), a, b, "two", bodies, out _)))
                    {
                        shot.Keys = [Key(0, start), Key(L, end)];
                        shot.Fov = shot.FovEnd = start.Fov;
                    }
                }
            }
            shot.Role = shot.Subject == speaker ? "speaker" : "listener";
            np.Shots.Add(shot);
            np.Notes.Add($"{m.Kind}: paired performance from {at:0.0}s" + (m.HoldUntil != null ? $" (held until {m.HoldUntil})" : ""));
        }
        else
        {
            // Cut from the cue close-up right when the embrace starts so the partner never snaps into the cue close-up.
            float c1 = MathF.Round(Math.Clamp(MathF.Max(at, np.SpeechEnd + 0.15f), 1.0f, MathF.Max(1.0f, L * 0.25f)), 3);
            if (m.FadeOut)
            {
                if (m.Linger)
                {
                    if (L < c1 + 2.35f) throw new UsageException($"{n.Id}: linger needs at least 2.35s after the cue");
                    // Let the transition resolve into the looping pose before fading out.
                    np.Fade = [MathF.Round(L - 2.35f, 3), MathF.Round(L - 0.4f, 3)];
                }
                else if (defaultKiss)
                {
                    float activeEnd = c1 + (activeClipEnd - startOff) / kissRate;
                    float fe = MathF.Round(MathF.Min(L - 0.4f, activeEnd), 3);
                    float fs = MathF.Round(MathF.Max(c1 + (fromHoldHands ? 3.4f : 3.8f), fe - 2.6f), 3);
                    np.Fade = [fs, fe];
                    float idealLen = MathF.Round(MathF.Max(np.SpeechEnd + 1.0f, fe + 0.8f), 3);
                    if (idealLen < L - 0.5f) L = np.Length = idealLen;
                }
                else
                {
                    float fe = MathF.Round(L - 0.4f, 3), fs = MathF.Round(MathF.Max(at + 3.5f, fe - 2.8f), 3);
                    np.Fade = [fs, fe];
                }
            }

            float c2 = np.Fade != null ? MathF.Round(MathF.Max(c1 + (fromHoldHands ? 2.4f : 3.4f), np.Fade[0] - 1.5f), 3) : L;
            if (m.Linger || L - c2 < 2.2f) c2 = L;

            // Shot 1: Intimate cue shot on the speaker delivering the line ("Come here.").
            var cueSetup = bank.Setups.FirstOrDefault(s => s.Subject == speaker && s.Class == "inside")
                           ?? bank.Setups.FirstOrDefault(s => s.Subject == speaker && s.Class == "clean")
                           ?? bank.Setups.FirstOrDefault(s => s.Subject == speaker)
                           ?? bank.Setups[0];
            var shot1 = MoveShot(cueSetup, 0, c1, bodiesAt, "calm", "intimate", 0.92f, c1 >= 1.5f ? "push" : "static");
            shot1.Role = "speaker";
            np.Shots.Add(shot1);

            // Shot 2: Intimate couple two-shot with slow romantic push-in + gentle arc on their midpoint.
            var coupleShot = SolveCoupleShot(a, b, speaker, side, bodies, c1, c2, fov: 32f, pullAway: false, preferThreeQuarter: m.Linger)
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

            np.Notes.Add($"{m.Kind}: enter clips from {c1:0.0}s" + (fromHoldHands ? $" (blended from hold_hands at offset {startOff:0.00}s)" : "") + (np.Fade != null ? $", fade to black {np.Fade[0]:0.0}-{np.Fade[1]:0.0}s and the screen stays black" : ""));
        }

        var last = np.Shots[^1];
        st.EndHeld = false;
        st.EndSetup = last.Setup; st.EndSubject = last.Subject; st.EndLength = L;
        st.EndKeys = last.Keys.Select(k => new CamKey { T = k.T, Pos = k.Pos, Rot = k.Rot, Fov = k.Fov }).ToList();
        st.EndShot = last;
        st.EndCam = Scene.CamAt(last, L);
        st.EndState = Shots.State(last.Role, last.Type, last.Size);
        FinishDof(np, bodiesAt);
    }

    ShotPlan SolveCoupleShot(string a, string b, string speaker, int side, Bodies bodies, float t0, float t1, float fov, bool pullAway, bool preferThreeQuarter = false, string favorActor = null, bool includeHands = false)
    {
        Vector3 eA = bodies.Eye(a), eB = bodies.Eye(b);
        float spacing = MathX.FlatDist(eA, eB);
        Vector3 mid = (eA + eB) / 2;
        float topZ = MathF.Max(eA.Z, eB.Z);
        string lineA = string.CompareOrdinal(a, b) <= 0 ? a : b;
        Vector3 canon = MathX.Flat(bodies.Eye(lineA == a ? b : a) - bodies.Eye(lineA));
        if (canon.LengthSquared() < 1) return null;
        canon = Vector3.Normalize(canon);

        float dur = t1 - t0;
        string subject = favorActor ?? (speaker == a || speaker == b ? speaker : a);
        string partner = subject == a ? b : a;
        string favored = favorActor ?? subject;
        Vector3 aimPt = preferThreeQuarter
            ? Vector3.Lerp(mid, bodies.Eye(favored), 0.16f) with { Z = topZ - 6f }
            : new Vector3(mid.X, mid.Y, topZ - (includeHands ? 11f : 5f));
        float sy = pullAway ? 0.16f : preferThreeQuarter ? 0.22f : 0.18f;

        // When preferThreeQuarter is true, angle off the perpendicular toward the non-favored actor's side so the
        // favored actor's face and cheek touch are unobstructed in 3/4 view. When the toucher is speaking (favored !=
        // speaker), use a balanced 24-34 deg 3/4 angle so both faces and the hand contact read clearly; when the
        // receiver speaks, push deeper to 40-46 deg for an intimate 3/4 close-up on their reaction.
        float qSign = favored == lineA ? 1f : -1f;
        bool tightReceiver = preferThreeQuarter && favored == speaker;
        float[] angOrder = !preferThreeQuarter
            ? [0f, 15f, -15f, 28f, -28f]
            : tightReceiver
                ? [qSign * 42f, qSign * 46f, qSign * 36f, qSign * 30f, -qSign * 36f, 20f, 0f]
                : [qSign * 28f, qSign * 24f, qSign * 34f, qSign * 18f, qSign * 40f, 15f, 0f];

        foreach (int useSide in spec.CameraSide == 0 ? new[] { side, -side } : new[] { side })
        {
            Vector3 usePerp = new Vector3(-canon.Y, canon.X, 0) * useSide;
            foreach (float angOff in angOrder)
            {
                float rad = angOff * MathX.Rad;
                Vector3 dir = usePerp * MathF.Cos(rad) + canon * MathF.Sin(rad);
                // Analytically size camera distance for the foreshortened 3/4 span so both faces stay lush & intimate.
                float projSpan = MathF.Max(36f, spacing * MathF.Cos(MathF.Abs(rad)));
                float targetFill = pullAway ? 0.45f : preferThreeQuarter ? 0.48f : includeHands ? 0.52f : 0.56f;
                float idealDist = (projSpan * 0.5f / targetFill) / MathF.Tan(fov * MathX.Rad / 2);
                float[] distRange = [idealDist, idealDist * 1.15f, idealDist * 0.9f, idealDist * 1.32f, idealDist * 1.46f, idealDist * 1.6f];

                foreach (float dist in distRange)
                {
                    Vector3 basePos = new(mid.X + dir.X * dist, mid.Y + dir.Y * dist, topZ + (pullAway ? -2f : preferThreeQuarter ? -5f : -4f));
                    Vector3 toMid = Vector3.Normalize(aimPt - basePos);
                    Vector3 lateral = Vector3.Normalize(new Vector3(-toMid.Y, toMid.X, 0));

                    // Silky-slow romantic camera move (~4.0-6.0 cm/s) with subtle optical push/pull.
                    Vector3 delta = pullAway
                        ? -toMid * Math.Clamp(dur * 5.2f, 16f, 30f) + new Vector3(0, 0, Math.Clamp(dur * 2.4f, 7f, 15f))
                        : preferThreeQuarter
                            ? toMid * Math.Clamp(dur * 3.8f, 12f, 24f) + lateral * (qSign * Math.Clamp(dur * 4.2f, 12f, 24f))
                            : toMid * Math.Clamp(dur * 4.2f, 18f, 34f) + lateral * Math.Clamp(dur * 4.0f, 16f, 32f);
                    float fovEnd = pullAway ? MathF.Min(42f, fov + 2f) : MathF.Max(23f, fov - 2.5f);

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
                        Setup = (pullAway ? "couple_pull@" : preferThreeQuarter ? "couple_34@" : "couple_push@") + subject,
                        Screen = [0, sy], Fov = fov, FovEnd = fovEnd,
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
    void PlanMomentPerformance(NodePlan np, MomentSpec m, FlowState st)
    {
        var clips = ResolveMomentClips(m);
        string[] tags = [ResolveTag(m.A), ResolveTag(m.B)];
        bool isKiss = m.Kind.Equals("kiss", StringComparison.OrdinalIgnoreCase);
        bool isHoldHands = m.Kind.Equals("hold_hands", StringComparison.OrdinalIgnoreCase);
        bool isCheekTouch = m.Kind.Equals("cheek_touch", StringComparison.OrdinalIgnoreCase);
        bool fromHoldHands = isKiss && st.HeldPairPose.Values.Any(p => p.Contains("HoldHand", StringComparison.OrdinalIgnoreCase));
        bool holdPose = m.HoldPose ?? (!isCheekTouch && clips.All(c => !string.IsNullOrEmpty(c.Idle)));

        float fireAt = isKiss && np.Shots.Count >= 2 ? np.Shots[1].Start : m.At;
        float rate = m.Rate ?? (isKiss && m.ASet == null ? KissDefaultRate : isHoldHands ? 1.04f : isCheekTouch ? CheekTouchDefaultRate : 1f);
        if (m.KissReachCm != 0 && (!isKiss || !holdPose || m.ASet != null || m.BSet != null || m.AAnim != null || m.BAnim != null || m.KissReachCm is < 0 or > 4))
            throw new UsageException($"{np.Id}: kissReachCm requires the default paired kiss and a distance of 0 to 4 cm");
        if ((m.CheekOutCm != 0 || m.CheekDropCm != 0) && (!isCheekTouch || m.ASet != null || m.AAnim != null
            || m.CheekOutCm is < 0 or > 10 || m.CheekDropCm is < 0 or > 10))
            throw new UsageException($"{np.Id}: cheekOutCm and cheekDropCm require the default cheek touch and distances of 0 to 10 cm");
        if (m.BridgeDuration is float blend && (!fromHoldHands || blend < 0.25f || fireAt + blend > np.Length || rate <= 0f))
            throw new UsageException($"{np.Id}: bridgeDuration needs a preceding handhold and at least 0.25s within the kiss node");

        for (int i = 0; i < 2; i++)
        {
            var (set, enter, idle) = clips[i];
            float startOff = i == 0
                ? (m.StartOffset ?? (isCheekTouch ? 0.95f : fromHoldHands ? KissFromHoldHandsOffset : KissEnterOffset))
                : (m.BStartOffset ?? (isCheekTouch ? 0.0f : m.StartOffset ?? (fromHoldHands ? KissFromHoldHandsOffset : KissEnterOffset)));
            var gp = np.Gestures.TryGetValue(tags[i], out var g) ? g : np.Gestures[tags[i]] = new GesturePlan();

            if (fromHoldHands && st.HeldPairPose.TryGetValue(tags[i], out var prevPair) && SplitClip(prevPair) is { } ppc)
            {
                // Preserve the incoming handhold phase through the cue. Fade out the moving loop
                // over just the approach, leaving the synchronized contact frames at their original rate.
                gp.StartPoseSet = ppc.Set;
                gp.StartPoseAnim = ppc.Anim;
                gp.Keys.Clear();
                float bridge = m.BridgeDuration * rate ?? 0.60f;
                if (m.BridgeDuration.HasValue && bridge > Clips.Length(set, enter) - startOff)
                    throw new UsageException($"{np.Id}: bridgeDuration exceeds the trimmed {enter} clip");
                gp.Keys.Add(new GestureKey
                {
                    T = fireAt, TransSet = set, TransAnim = enter, Set = set, Anim = idle, Pose = true,
                    BridgeFromSet = ppc.Set, BridgeFromAnim = ppc.Anim, BridgeDuration = bridge,
                    BridgeFromTime = gp.StartPoseOffset + fireAt,
                    KissReachCm = m.KissReachCm / 2,
                    TrimStart = startOff,
                    Rate = rate, StartOffset = 0f, BlendIn = 0f, BlendOut = 0.5f, Weight = 1f, TerminateAll = true,
                    Why = $"{m.Kind} ({(i == 0 ? "A" : "B")} role)",
                });
            }
            else if (holdPose && !string.IsNullOrEmpty(idle))
            {
                // BioWare pose-transition staging (kiss from standing or hold_hands enter): start from neutral DL_Idle
                // and fire with fStartBlendDuration = 0 + bTerminateAllGestures = true so LE3 never slides root bones.
                gp.StartPoseSet = "HMM_DL_StandingDefault";
                gp.StartPoseAnim = "DL_Idle";
                gp.StartPoseOffset = 0f;
                gp.Keys.RemoveAll(k => k.T > fireAt - 0.8f);
                gp.Keys.Add(new GestureKey
                {
                    T = fireAt, TransSet = set, TransAnim = enter, Set = set, Anim = idle, Pose = true,
                    TrimStart = startOff > 0.05f ? startOff : 0f,
                    KissReachCm = m.KissReachCm / 2,
                    Rate = rate, StartOffset = 0f, BlendIn = 0f, BlendOut = 0.5f, Weight = 1f, TerminateAll = true,
                    Why = $"{m.Kind} ({(i == 0 ? "A" : "B")} role)",
                });
            }
            else
            {
                // One-shot paired gesture (e.g. cheek_touch): bake smooth forward reach, shoulder height tuning, and
                // exact start-trim into a derived AnimSequence so the palm meets the partner's cheek softly without
                // triggering UE3 pawn encroachment or down-and-up snapping across continuation nodes.
                gp.StartPoseSet = "HMM_DL_StandingDefault";
                gp.StartPoseAnim = "DL_Idle";
                gp.StartPoseOffset = 0f;
                gp.Keys.Clear();
                bool isContinuation = isCheekTouch && (m.StartOffset ?? 0f) > 2.0f;
                var fk = isCheekTouch ? GetCheekSolve(m, tags[0], tags[1], clips) : null;
                float solveFwd = m.RootForwardCm ?? fk?.RootForwardCm ?? CheekTouchRootForwardCm;
                float solveSh = m.ShoulderScale ?? fk?.ShoulderScale ?? CheekTouchShoulderScale;
                float aTrim = m.StartOffset ?? 0.95f;
                float useTrim = isCheekTouch ? (i == 0 ? startOff : aTrim) : startOff;
                float clipT = fireAt;
                if (isContinuation && isCheekTouch)
                {
                    // Continuation across node boundary: BOTH toucher and leaning partner use Pose=true with
                    // TransAnim -> DL_Idle at BlendIn=0 so LE3 holds the cheek-touch & head-lean seamlessly across the
                    // cut and releases both in unison back into DL_Idle.
                    gp.Keys.Add(new GestureKey
                    {
                        T = clipT, TransSet = set, TransAnim = enter,
                        Set = "HMM_DL_StandingDefault", Anim = "DL_Idle", Pose = true,
                        TrimStart = useTrim > 0.05f ? useTrim : 0f,
                        TargetLengthSec = i == 1 ? 6.567f : 0f,
                        RootForwardCm = i == 0 ? solveFwd : CheekTouchPartnerLeanCm,
                        ShoulderScale = i == 0 ? solveSh : 0f,
                        CheekOutCm = i == 0 ? m.CheekOutCm : 0f,
                        CheekDropCm = i == 0 ? m.CheekDropCm : 0f,
                        HeadLeanDeg = i == 1 ? CheekTouchPartnerHeadLeanDeg : 0f,
                        Rate = rate, StartOffset = 0f,
                        BlendIn = 0f, BlendOut = 0.45f, Weight = 1f,
                        TerminateAll = true,
                        Why = $"{m.Kind} ({(i == 0 ? "A" : "B")} role)",
                    });
                }
                else
                {
                    gp.Keys.Add(new GestureKey
                    {
                        T = clipT, Set = set, Anim = enter, Pose = false,
                        TrimStart = useTrim > 0.05f ? useTrim : 0f,
                        TargetLengthSec = isCheekTouch && i == 1 ? 6.567f : 0f,
                        RootForwardCm = isCheekTouch ? (i == 0 ? solveFwd : CheekTouchPartnerLeanCm) : 0f,
                        ShoulderScale = isCheekTouch && i == 0 ? solveSh : 0f,
                        CheekOutCm = i == 0 ? m.CheekOutCm : 0f,
                        CheekDropCm = i == 0 ? m.CheekDropCm : 0f,
                        HeadLeanDeg = isCheekTouch && i == 1 ? CheekTouchPartnerHeadLeanDeg : 0f,
                        Rate = rate, StartOffset = 0f,
                        BlendIn = 0.30f,
                        BlendOut = isCheekTouch ? 0.45f : 0.35f,
                        Weight = 1f,
                        PlayUntilNext = false, TerminateAll = true,
                        Why = $"{m.Kind} ({(i == 0 ? "A" : "B")} role)",
                    });
                }
            }
            // Disable LookAt during paired moments (including cheek_touch) so head-tracking never overrides the
            // partner's tender cheek-lean into the toucher's palm.
            np.LookAt[tags[i]] = "none";
        }

        // Persist the paired idle pose across following nodes if HoldUntil is set (e.g. hold_hands until R69 kiss).
        if (!string.IsNullOrEmpty(m.HoldUntil) && holdPose)
        {
            st.HeldPairUntil = m.HoldUntil;
            for (int i = 0; i < 2; i++)
                if (!string.IsNullOrEmpty(clips[i].Idle))
                {
                    st.HeldPairPose[tags[i]] = $"{clips[i].Set}.{clips[i].Idle}";
                    // Both actors start the paired loop together, independent of their standing idle phases.
                    st.PosePhase[tags[i]] = 0;
                }
        }
        else if (isKiss)
        {
            st.HeldPairPose.Clear();
            st.HeldPairUntil = null;
        }
    }
}
