using System.Numerics;
using LexCutscene.Dialogue;
using LexCutscene.Style;
using LexCutscene.Util;

namespace LexCutscene.Gen;

/// <summary>
/// Scene-level camera coverage, the way BioWare covers a two-person conversation:
/// a bank of setups is solved once per staging from BioWare's measured geometry and the scene cuts between them;
/// one side of the line holds for the scene; reverses mirror their partner; moves are calm, deliberate two-key
/// curves running past the cuts; walks are framed and tracked across their full path; substantive lines always
/// feature the speaker.
/// </summary>
sealed partial class Planner
{
    /// <summary>One measured BioWare setup class. Distances in cm, d = spacing between the eyes.</summary>
    sealed record SetupClass(string Name, string Type, float Fov, float Sx, float Sy, Func<float, (float Fx, float Perp, float Up)> Place);

    // Subject frame: x runs from the other actor O to the subject S (S at +d/2, O at -d/2 from the midpoint), perp is
    // the camera's offset to the scene's side of the line, up is camera height relative to eyes.
    static readonly SetupClass[] Classes =
    [
        new("ots", "ots", 34, 0.36f, 0.16f, d => (-d / 2 - (125 + 0.30f * d), 62 + 0.14f * d, 4f)),
        new("two", "two", 36, 0.34f, 0.18f, d => (-0.90f * d, 76 + 1.05f * d, -3f)),
        new("inside", "single", 32, 0.24f, 0.08f, d => (float.NaN, float.NaN, -2f)),
        new("side", "single", 32, 0.28f, 0.12f, d => (-0.26f * d, 124, -4f)),
        new("clean", "single", 30, 0.28f, 0.14f, d => (-0.68f * d, 72, -5f)),
        new("wide", "two", 42, 0.0f, 0.16f, d => (-0.90f * d, Math.Clamp(1.8f * d, 210f, 340f), -8f)),
    ];

    sealed class BankSetup
    {
        public string Class, Type, Subject, Partner; public Pose Pose; public float Sx, Sy; public float Dist;
        public string Size => SizeOf(Pose.Fov, Dist);
        public string Id => Class + "@" + Subject;
    }

    sealed class Bank { public string Where; public int Side; public float D; public List<BankSetup> Setups = new(); }

    readonly Dictionary<string, Bank> banks = new();
    readonly Dictionary<string, int> sceneSide = new();               // pair -> side of the line for the whole scene
    readonly Dictionary<string, int> setupUse = new();
    readonly Dictionary<string, string> lastReject = new();          // class@subject@side -> why the formula's setup failed

    /// <summary>Longer lenses for closer beats, as BioWare shoots cabin romance & intimate dialogue (FOV 26-34).</summary>
    static float LensFov(string cls, string intimacy, float fov) => cls == "wide" ? fov : intimacy switch
    {
        "intimate" => cls == "two" ? 32 : cls == "ots" ? 26 : 28,
        "close" => cls == "two" ? 34 : cls == "ots" ? 28 : 30,
        "personal" => MathF.Min(fov, 32),
        _ => fov,
    };

    Bank SolveBank(string where, string a, string b, Bodies bodies, string intimacy, bool cache = true)
    {
        Vector3 eA = bodies.Eye(a), eB = bodies.Eye(b);
        float d = MathX.FlatDist(eA, eB);
        string key = $"{where}|{intimacy}|{(int)MathF.Round(d / 10f) * 10}";
        if (cache && banks.TryGetValue(key, out var bank)) return bank;
        string pair = string.Join("|", new[] { a, b }.Order(StringComparer.Ordinal));
        Bank Build(int side)
        {
            var bk = new Bank { Where = where, Side = side, D = d };
            foreach (var (s, o) in new[] { (a, b), (b, a) })
                foreach (var c in Classes)
                    if (SolveSetup(c, s, o, side, pair, bodies, intimacy) is { } st) bk.Setups.Add(st);
            return bk;
        }
        if (sceneSide.TryGetValue(pair, out int fixedSide)) bank = Build(fixedSide);
        else
        {
            var p = Build(1); var n = Build(-1);
            bank = spec.CameraSide switch
            {
                -1 => n, 1 => p, 0 => n.Setups.Count > p.Setups.Count ? n : p,
                _ => throw new UsageException("cameraSide must be -1, 0 (automatic), or 1")
            };
            sceneSide[pair] = bank.Side;
        }
        if (cache) banks[key] = bank;
        var missing = Classes.SelectMany(c => new[] { a, b }.Where(x => !bank.Setups.Any(st => st.Class == c.Name && st.Subject == x)).Select(x => $"{c.Name}@{x} ({lastReject.GetValueOrDefault(c.Name + "@" + x + "@" + bank.Side) ?? "?"})")).ToList();
        plan.Notes.Add($"camera bank for {where} ({intimacy}, {d:0} cm apart, side {bank.Side}): {bank.Setups.Count} setups" + (missing.Count > 0 ? "; none for " + string.Join(", ", missing) : ""));
        return bank;
    }

    /// <summary>The setup from its formula, then the nearest valid variation (geometry, bodies, headroom & framing rules).</summary>
    BankSetup SolveSetup(SetupClass c, string subject, string other, int side, string pair, Bodies bodies, string intimacy)
    {
        Vector3 eS = bodies.Eye(subject), eO = bodies.Eye(other);
        float d = MathX.FlatDist(eS, eO);
        Vector3 x = MathX.Flat(eS - eO); if (x.LengthSquared() < 1) return null; x = Vector3.Normalize(x);
        string lineA = pair.Split('|')[0];
        Vector3 canon = lineA == subject ? -x : x;
        Vector3 v = new Vector3(-canon.Y, canon.X, 0) * side;
        Vector3 mid = (eS + eO) / 2;
        float topEyeZ = MathF.Max(eS.Z, eO.Z);
        float fov0 = LensFov(c.Name, intimacy, c.Fov);
        float lens = MathF.Tan(c.Fov * MathX.Rad / 2) / MathF.Tan(fov0 * MathX.Rad / 2);
        string type = c.Type;

        foreach (var (k, kp, along, up) in Variations())
        {
            Vector3 cam;
            if (c.Name == "inside")
            {
                float dist = (122 + 0.22f * MathF.Min(d, 240)) * k * lens;
                Vector3 toO = bodies.Yaw.TryGetValue(subject, out float sYaw) ? MathX.Dir(sYaw) : Vector3.Normalize(MathX.Flat(eO - eS));
                float sgn = MathF.Sign(Vector3.Dot(v, new Vector3(-toO.Y, toO.X, 0))); if (sgn == 0) sgn = 1;
                float yaw = MathX.YawOf(toO) + sgn * (25 * kp + along * 18);
                cam = eS + MathX.Dir(yaw) * dist + new Vector3(0, 0, c.Place(d).Up + up);
            }
            else
            {
                var (fx, perp, h) = c.Place(d);
                Vector3 rel = mid + x * (fx + along * d * 0.25f) + v * perp * kp - eS;
                rel = new Vector3(rel.X, rel.Y, 0) * k * (c.Name == "wide" ? 1 : lens);
                // OTS and two-shots anchor their height against the taller actor's eyes so we never shoot up into a
                // foreground partner's chin or let their shoulder swallow the frame.
                float baseZ = c.Name is "ots" or "two" or "wide" ? topEyeZ : eS.Z;
                cam = new Vector3(eS.X + rel.X, eS.Y + rel.Y, baseZ + h + up);
            }
            float fov = fov0;
            Pose pose;
            float sx = 0, sy = c.Sy;
            if (c.Name is "wide" or "two")
            {
                // Frame the couple cleanly around their midpoint (biased slightly toward the subject for "two").
                Vector3 aimPt = c.Name == "wide"
                    ? mid - new Vector3(0, 0, 8)
                    : Vector3.Lerp(eS, eO, 0.44f);
                pose = CameraSolver.Aim(cam, aimPt, 0, c.Sy, fov);
                if (MathX.Project(pose.Pos, pose.Pitch, pose.Yaw, pose.Fov, eS) is { } ps) { sx = ps.X; sy = ps.Y; }
            }
            else
            {
                var probe = CameraSolver.Aim(cam, eS, 0, 0, fov);
                Vector3 right = new(-MathF.Sin(probe.Yaw * MathX.Rad), MathF.Cos(probe.Yaw * MathX.Rad), 0);
                float lat = Vector3.Dot(eO - eS, right);
                sx = -MathF.Sign(lat == 0 ? 1 : lat) * c.Sx;
                pose = CameraSolver.Aim(cam, eS, sx, c.Sy, fov);
            }
            if (!solver.Valid(pose, subject, other, type, bodies, out string why))
            {
                if (k == 1 && kp == 1 && along == 0 && up == 0) lastReject[c.Name + "@" + subject + "@" + side] = why;
                continue;
            }
            return new BankSetup { Class = c.Name, Type = type, Subject = subject, Partner = other, Pose = pose, Sx = sx, Sy = sy, Dist = Vector3.Distance(cam, eS) };
        }
        return null;

        static IEnumerable<(float K, float Kp, float Along, float Up)> Variations()
        {
            yield return (1, 1, 0, 0);
            foreach (float kp in new[] { 1f, 1.25f, 1.55f, 0.85f, 1.9f })
                foreach (float k in new[] { 1f, 0.92f, 1.12f, 1.25f, 1.42f, 0.82f })
                    foreach (float along in new[] { 0f, 0.35f, -0.35f })
                        foreach (float up in new[] { 0f, 6f, -6f })
                            yield return (k, kp, along, up);
        }
    }

    static string SizeOf(float fov, float dist)
    {
        float h = MathX.FrameHeight(fov, dist);
        return h < 38 ? "ECU" : h < 60 ? "CU" : h < 95 ? "MCU" : h < 150 ? "MS" : h < 220 ? "MWS" : h < 330 ? "FS" : "WS";
    }

    static Dictionary<string, float> ClassWeights(float d, bool opening, string mood)
    {
        var w = d switch
        {
            < 95 => new Dictionary<string, float> { ["two"] = 0.38f, ["ots"] = 0.26f, ["inside"] = 0.18f, ["side"] = 0.10f, ["clean"] = 0.07f, ["wide"] = opening ? 0.08f : 0.01f },
            < 135 => new Dictionary<string, float> { ["two"] = 0.34f, ["ots"] = 0.30f, ["inside"] = 0.18f, ["clean"] = 0.09f, ["side"] = 0.07f, ["wide"] = opening ? 0.08f : 0.02f },
            < 205 => new Dictionary<string, float> { ["ots"] = 0.34f, ["two"] = 0.24f, ["inside"] = 0.20f, ["clean"] = 0.12f, ["side"] = 0.08f, ["wide"] = opening ? 0.08f : 0.03f },
            _ => new Dictionary<string, float> { ["inside"] = 0.34f, ["ots"] = 0.28f, ["clean"] = 0.16f, ["side"] = 0.10f, ["two"] = 0.08f, ["wide"] = opening ? 0.08f : 0.04f },
        };
        if (mood is "tender" or "warm")
        {
            w["two"] *= 1.30f;
            w["ots"] *= 1.10f;
        }
        return w;
    }

    /// <summary>
    /// Plans natural BioWare-paced coverage for one node: respects beat allow/avoid/pacing/cameraMotion and per-node
    /// directions, ensures substantive lines feature the speaker, tracks walks cleanly across their full path, and
    /// writes calm, geometry-validated camera moves.
    /// </summary>
    void PlanCoverage(NodeInfo n, NodePlan np, FlowState st, BeatSpec beat, Func<float, Bodies> bodiesAt, Dictionary<string, WalkPlan> walks)
    {
        float L = np.Length;
        string speaker = n.Speaker, listener = n.Listener != n.Speaker ? n.Listener : null;
        listener ??= cast.FirstOrDefault(c => c != speaker);
        if (listener == null) throw new InvalidOperationException($"{n.Id}: coverage needs two actors");

        spec.Directions.TryGetValue(n.Id, out var dir);
        float arrive = walks.Count > 0 ? walks.Values.Max(w => w.Arrive) : 0;
        var settled = bodiesAt(walks.Count > 0 ? L : 0);
        string where = string.Join(";", cast.Select(c => st.At[c]));
        var bank = SolveBank(where, cast[0], cast.Count > 1 ? cast[1] : listener, settled, np.Intimacy, cache: walks.Count == 0);
        if (bank.Setups.Count == 0) throw new InvalidOperationException($"{n.Id}: no camera setup is valid for this staging (marks too close to walls?)");
        bool newBank = st.EndCam == null || st.EndSetup == null || !bank.Setups.Any(s => s.Id == st.EndSetup);

        // Allowed shot sizes from the beat spec.
        var allowedSizes = new HashSet<string>(beat.Allow.Count > 0 ? beat.Allow : Shots.Sizes, StringComparer.OrdinalIgnoreCase);
        foreach (var x in beat.Avoid) allowedSizes.Remove(x);

        // Beat emotional intensity arc (0..1) and director profile cadence.
        if (np.Beat != st.Beat) st.BeatNodeIndex = 0;
        int beatTotal = Math.Max(1, beatOf.Values.Count(bi => bi == np.Beat));
        float intensity = DirectorStyle.Intensity(spec, beat, n.Id, st.BeatNodeIndex, beatTotal, np.Mood, np.Intimacy);
        st.BeatNodeIndex++;

        // Pacing determines hold probability and internal cut threshold, modulated by DirectorProfile.
        string pacing = (beat.Pacing ?? (np.Mood is "tender" or "sad" ? "measured" : "normal")).ToLowerInvariant();
        float holdRate = Math.Clamp((pacing switch { "slow" => 0.42f, "measured" => 0.36f, "brisk" => 0.22f, _ => 0.32f }) + director.HoldBias, 0.12f, 0.58f);
        float cutThresh = (pacing switch { "slow" => 5.6f, "measured" => 4.8f, "brisk" => 3.5f, _ => 4.4f }) * director.CutThreshMult;

        // Cut plan: (time, subject, forcedClass).
        var cuts = new List<(float T, string Subject, string ForcedClass)>();
        bool canHold = !newBank && walks.Count == 0 && !st.EndHeld && st.EndSubject is { } es && (es == speaker || es == listener);
        // Silent wheel-hub nodes (<= 1.5s) frame both actors in a cinematic two-shot so the dialogue wheel opens on a
        // warm couple composition (backed by matching BioStage static wheel cameras) instead of a single face close-up.
        bool silentHub = np.IsWheelHub && string.IsNullOrWhiteSpace(n.Text) && L <= 1.5f;
        bool wantHold = dir?.Hold ?? (!silentHub && canHold && (rng.Chance(holdRate) && (st.EndSubject == speaker || L >= 2.8f || string.IsNullOrWhiteSpace(n.Text))));
        bool hold = canHold && wantHold && dir?.Focus == null && dir?.Size == null && dir?.Setup == null;

        bool longLeadIn = walks.Count == 0 && np.SpeechStart >= 1.8f && np.SpeechStart < L - 1.3f && !string.IsNullOrWhiteSpace(n.Text);

        if (walks.Count > 0)
        {
            string walker = walks.Values.OrderBy(w => w.At).First().Who;
            cuts.Add((0, walker, "walk"));
            float settledAt = walks.Values.Max(w => w.TurnAnim != null ? MathF.Min(w.TurnEnd, L)
                : MathF.Abs(MathX.Wrap(w.Yaw - w.FinalYaw)) > 0.5f ? MathF.Min(w.Arrive + 0.9f, L) : w.Arrive);
            if (settledAt + 0.25f < L - 1.4f)
                cuts.Add((MathF.Round(settledAt + 0.25f, 3), speaker, null));
        }
        else if (dir?.ReactionLead != null || dir?.ReactionAt != null || dir?.FocusPullLead != null)
        {
            hold = false;
            if (dir.ReactionAt != null || dir.ReactionLead != null)
            {
                if (dir.FocusPullLead != null) throw new UsageException($"{n.Id}: choose a reaction cut or a focus pull");
                if (dir.ReactionAt != null && dir.ReactionLead != null)
                    throw new UsageException($"{n.Id}: choose either reactionAt or reactionLead");
                // An explicit edit can leave a brief reaction after a pause in the dialogue.
                float t = MathF.Round(dir.ReactionAt ?? (np.SpeechEnd - dir.ReactionLead.Value), 3);
                if (t <= 0 || t >= L) throw new UsageException($"{n.Id}: reaction cut at {t:0.000}s must be inside the node");
                if (dir.ReactionLead != null && (t < 0.8f || L - t < 0.8f))
                    throw new UsageException($"{n.Id}: reaction cut at {t:0.00}s leaves less than 0.8s per shot");
                bool jCut = string.Equals(dir.SplitEdit, "J", StringComparison.OrdinalIgnoreCase);
                cuts.Add((0, jCut ? listener : speaker, dir.Setup));
                cuts.Add((t, jCut ? speaker : listener, dir.ReactionSetup));
            }
            else cuts.Add((0, speaker, "two"));
        }
        else if (np.IsWheelHub && dir?.Focus == null)
        {
            hold = false;
            cuts.Add((0, speaker, "wheel"));
        }
        else if (longLeadIn && dir?.Focus == null && dir?.Setup == null)
        {
            // Long visual lead-in before speech starts (e.g., an entrance or quiet pause): establish both actors first,
            // then cut cleanly onto the speaker just before they speak.
            hold = false;
            cuts.Add((0, speaker, "two"));
            float cutT = MathF.Round(Math.Clamp(np.SpeechStart - 0.35f, 1.4f, L - 1.4f), 3);
            cuts.Add((cutT, speaker, null));
        }
        else if (hold)
        {
            cuts.Add((0, st.EndSubject, null));
            // If we held on the listener into a substantive line, cut to the speaker after a short reaction beat!
            if (st.EndSubject != speaker && L >= 2.6f && !string.IsNullOrWhiteSpace(n.Text))
            {
                float tSpk = SnapToGap(n, Math.Clamp(L * 0.36f, 1.15f, 1.85f), L);
                if (tSpk >= 1.0f && tSpk <= L - 1.2f) cuts.Add((tSpk, speaker, null));
            }
            else if (L >= cutThresh + 0.8f && !string.IsNullOrWhiteSpace(n.Text))
            {
                float tLst = SnapToGap(n, L * 0.52f, L);
                if (tLst > 1.5f && tLst < L - 1.4f) cuts.Add((tLst, listener, null));
            }
        }
        else
        {
            string openSubj = dir?.Focus?.ToLowerInvariant() switch
            {
                "listener" => listener,
                "speaker" => speaker,
                _ when dir?.Setup != null => speaker,
                _ => string.IsNullOrWhiteSpace(n.Text)
                    ? (st.EndSubject == speaker ? listener : speaker)
                    // Player wheel-choice replies always frame the speaker delivering the chosen line; other short lines
                    // still open on the speaker ~85-90% of the time so the audience sees who is talking.
                    : (!np.AfterWheel && L < 2.6f && rng.Chance(0.16f) ? listener : speaker),
            };
            string forcedCls = dir?.Setup ?? (dir?.Focus?.ToLowerInvariant() is "two" or "ots" ? dir.Focus.ToLowerInvariant() : null);
            cuts.Add((0, openSubj, forcedCls));

            if (dir?.Setup == null && !string.IsNullOrWhiteSpace(n.Text) && (dir?.Focus == null || L >= 5.8f))
            {
                if (openSubj != speaker && L >= 2.6f)
                {
                    float tSpk = SnapToGap(n, Math.Clamp(L * 0.38f, 1.15f, 1.8f), L);
                    if (tSpk >= 1.0f && tSpk <= L - 1.2f) cuts.Add((tSpk, speaker, null));
                }
                else if (L >= 7.2f || (L >= cutThresh && rng.Chance(0.55f)))
                {
                    float tCut = SnapToGap(n, L * (0.48f + rng.Gauss() * 0.04f), L);
                    if (tCut > 1.6f && tCut < L - 1.4f) cuts.Add((tCut, listener, null));
                    if (L >= 8.2f && cuts.Count == 2)
                    {
                        float tBack = SnapToGap(n, L * 0.76f, L);
                        if (tBack > cuts[^1].T + 1.5f && tBack < L - 1.2f) cuts.Add((tBack, speaker, null));
                    }
                }
            }
        }

        bool beforeWheel = LeadsToWheelHub(n);
        string prevId = st.EndSetup;
        string prevState = st.EndState;
        int consecSingles = st.ConsecutiveSingles;
        string camMotion = (beat.CameraMotion ?? (np.Mood is "tender" or "warm" || np.Intimacy is "intimate" or "close" ? "calm" : "normal")).ToLowerInvariant();
        for (int i = 0; i < cuts.Count; i++)
        {
            float t0 = cuts[i].T, t1 = i + 1 < cuts.Count ? cuts[i + 1].T : L;
            string role = cuts[i].Subject == speaker ? "speaker" : "listener";
            ShotPlan shot;
            if (i == 0 && hold)
            {
                shot = HeldShot(st, t0, t1, bodiesAt);
                shot.Held = true;
            }
            else if (cuts[i].ForcedClass == "walk")
            {
                shot = SolveWalkShot(bank, cuts[i].Subject, cuts[i].Subject == speaker ? listener : speaker, t0, t1, bodiesAt, arrive);
                prevId = shot.Setup;
            }
            else if (cuts[i].ForcedClass == "wheel")
            {
                string other = cuts[i].Subject == speaker ? listener : speaker;
                shot = SolveWheelShot(bank, cuts[i].Subject, other, settled, np.Intimacy, t0, t1, st.EndCam);
                prevId = shot.Setup;
            }
            else
            {
                string wantClass = cuts[i].ForcedClass;
                // On the final shot immediately before a dialogue wheel, end on a tighter OTS/single rather than a
                // standard two-shot so opening the wider two-shot dialogue wheel is a crisp cut instead of a jump cut.
                if (wantClass == null && beforeWheel && i == cuts.Count - 1 && dir?.Focus == null)
                {
                    if (bank.Setups.Any(s => s.Subject == cuts[i].Subject && s.Class == "ots")) wantClass = "ots";
                    else if (bank.Setups.Any(s => s.Subject == cuts[i].Subject && s.Class == "inside")) wantClass = "inside";
                }
                string wantSize = i == 0 ? dir?.Size : null;
                var setup = PickSetup(bank, cuts[i].Subject, role, prevId, prevState, intraNode: i > 0, opening: np.Beat != st.Beat && i == 0, intensity, consecSingles, allowedSizes, np.Mood, wantClass, wantSize);
                if (wantClass != null && !wantClass.Equals(setup.Class, StringComparison.OrdinalIgnoreCase))
                    np.Notes.Add($"No clear {wantClass} for {cuts[i].Subject}, using {setup.Id}");
                string forcedMove = i == 0 ? dir?.Move : null;
                shot = MoveShot(setup, t0, t1, bodiesAt, camMotion, np.Intimacy, intensity, forcedMove);
                setupUse[setup.Id] = setupUse.GetValueOrDefault(setup.Id) + 1;
                prevId = setup.Id;
            }
            shot.Role = shot.Subject == speaker ? "speaker" : "listener";
            prevState = Shots.State(shot.Role, shot.Type, shot.Size);
            consecSingles = shot.Type == "single" ? consecSingles + 1 : 0;
            np.Shots.Add(shot);
        }

        DirectCamera(np, dir, bodiesAt);
        // Carry end-of-node camera state so the next node can hold smoothly when desired.
        var last = np.Shots[^1];
        st.EndHeld = np.Shots.Count == 1 && last.Held;
        st.EndSetup = last.Setup; st.EndSubject = last.Subject; st.EndLength = L;
        st.EndKeys = last.Keys.Select(k => new CamKey { T = k.T, Pos = k.Pos, Rot = k.Rot, Fov = k.Fov }).ToList();
        st.EndShot = last;
        var lk = Scene.CamAt(last, L);
        st.EndCam = lk;
        st.EndState = Shots.State(last.Role, last.Type, last.Size);
        st.ConsecutiveSingles = consecSingles;
        if (dir?.DualFocus != true && dir?.FocusKeys == null) FinishDof(np, bodiesAt);
    }

    /// <summary>
    /// Frames a walk cleanly across the ENTIRE walk path [t0, t1]: finds a wide/two camera position that has clear
    /// visibility of both actors from start to arrival, and smoothly pans with the walker so they stay in frame.
    /// </summary>
    ShotPlan SolveWalkShot(Bank bank, string walker, string partner, float t0, float t1, Func<float, Bodies> bodiesAt, float arrive)
    {
        var b0 = bodiesAt(t0);
        var b1 = bodiesAt(MathF.Min(t1, arrive));
        Vector3 eW0 = b0.Eye(walker), eW1 = b1.Eye(walker), eP0 = b0.Eye(partner), eP1 = b1.Eye(partner);
        Vector3 mid0 = (eW0 + eP0) / 2, mid1 = (eW1 + eP1) / 2;
        Vector3 eP = eP1;
        bool bothMove = MathX.FlatDist(eP0, eP1) > 20f;

        // Candidate camera positions: wide bank setups first; when both actors walk, prefer wide room-side masters
        // before tight two-shots so neither walker drifts to the frame edge during the follow-walk.
        var candidates = new List<(Vector3 Pos, float Fov, string Id, string Type)>();
        foreach (var s in bank.Setups.Where(s => s.Class == "wide" || (!bothMove && s.Class == "two")).OrderBy(s => s.Class == "wide" ? 0 : 1))
            candidates.Add((s.Pose.Pos, MathF.Max(s.Pose.Fov, 44f), s.Id, "two"));

        Vector3 x = MathX.Flat(eW1 - eP);
        if (x.LengthSquared() > 1)
        {
            x = Vector3.Normalize(x);
            Vector3 v = new Vector3(-x.Y, x.X, 0) * bank.Side;
            float baseZ = MathF.Max(eW1.Z, eP.Z) - 6f;
            Vector3 midWalk = (mid0 + mid1) / 2;
            foreach (int sd in new[] { 1, -1 })
                foreach (float dist in bothMove ? new[] { 270f, 330f, 390f, 230f } : new[] { 220f, 270f, 330f, 390f, 180f })
                    foreach (float shift in new[] { 0f, -65f, 65f, -125f, 125f })
                        foreach (float fov in bothMove ? new[] { 48f, 52f, 56f } : new[] { 46f, 52f, 56f })
                            candidates.Add((new Vector3(midWalk.X + v.X * sd * dist + x.X * shift, midWalk.Y + v.Y * sd * dist + x.Y * shift, baseZ), fov, "walk_master@" + walker, "two"));
            // 3/4 front-corridor two-shot ahead of the destination (using settled facing so cameras sit in the open room).
            var bSet = bodiesAt(t1);
            Vector3 wFwd = MathX.Dir(bSet.Yaw.TryGetValue(walker, out float wy0) ? wy0 : MathX.YawOf(eP - eW1));
            Vector3 wLat = new(-wFwd.Y, wFwd.X, 0);
            foreach (int sd in new[] { 1, -1 })
                foreach (float dist in new[] { 225f, 275f, 185f, 325f })
                    foreach (float latOff in new[] { 95f, 145f, 55f, 190f })
                        foreach (float fov in new[] { 48f, 52f, 56f })
                            candidates.Add((new Vector3(eW1.X + wFwd.X * dist + wLat.X * sd * latOff, eW1.Y + wFwd.Y * dist + wLat.Y * sd * latOff, baseZ), fov, "walk_master@" + walker, "two"));
            if (bothMove)
                foreach (var s in bank.Setups.Where(s => s.Class == "two"))
                    candidates.Add((s.Pose.Pos, MathF.Max(s.Pose.Fov, 48f), s.Id, "two"));
            // Fallback: medium-wide tracking single in front of the walker's actual facing direction.
            foreach (int sd in new[] { 1, -1 })
                foreach (float dist in new[] { 195f, 235f, 165f, 275f })
                    foreach (float latOff in new[] { 70f, 115f, 35f, 155f })
                        foreach (float fov in new[] { 42f, 48f, 54f })
                            candidates.Add((new Vector3(eW1.X + wFwd.X * dist + wLat.X * sd * latOff, eW1.Y + wFwd.Y * dist + wLat.Y * sd * latOff, eW1.Z - 4f), fov, "walk_track@" + walker, "single"));
            foreach (int sd in new[] { 1, -1 })
                foreach (float dist in new[] { 230f, 270f, 195f })
                    foreach (float shift in new[] { -80f, -40f, -130f, 0f })
                        foreach (float fov in new[] { 48f, 54f })
                            candidates.Add((new Vector3(eW1.X + v.X * sd * dist + x.X * shift, eW1.Y + v.Y * sd * dist + x.Y * shift, eW1.Z - 5f), fov, "walk_track@" + walker, "single"));
        }

        var bMid = bodiesAt((t0 + MathF.Min(t1, arrive)) / 2);
        var bEnd = bodiesAt(t1);
        float walkFaceMid = bMid.Yaw.TryGetValue(walker, out float wym) ? wym : MathX.YawOf(eW1 - eW0);
        float walkFaceEnd = bEnd.Yaw.TryGetValue(walker, out float wye) ? wye : walkFaceMid;
        float partnerFaceMid = bMid.Yaw.TryGetValue(partner, out float pym) ? pym : MathX.YawOf(eW1 - eP);
        float partnerFaceEnd = bEnd.Yaw.TryGetValue(partner, out float pye) ? pye : partnerFaceMid;

        // Pan finishes when the walkers arrive (not at t1 if the walker spends the last 2s turning in place),
        // so the camera never lags behind the walker during the walk!
        float panEnd = MathF.Min(t1, MathF.Max(t0 + 0.6f, arrive));

        // Pass 0: strict cinematic framing (generous margins, minimal overlap). Pass 1: relaxed valid fallback that
        // still passes solver.Valid at every 0.25s sample so we never drop back to an empty-room destination camera.
        for (int pass = 0; pass < 2; pass++)
        {
            float maxAngTwo = pass == 0 ? 125f : 165f;
            float maxAngSingle = pass == 0 ? 85f : 135f;
            float maxPanTwo = pass == 0 ? (bothMove ? 48f : 32f) : 65f;
            float maxPanSingle = pass == 0 ? 42f : 60f;
            float maxWx = pass == 0 ? 0.74f : 0.84f;
            float maxPx = pass == 0 ? (bothMove ? 0.76f : 0.80f) : 0.84f;

            foreach (var (camPos, fov, id, shotType) in candidates)
            {
                float camFromW = MathX.YawOf(camPos - eW1), camFromP = MathX.YawOf(camPos - eP1);
                float wAng = MathF.Min(MathF.Abs(MathX.Wrap(walkFaceMid - camFromW)), MathF.Abs(MathX.Wrap(walkFaceEnd - camFromW)));
                float pAng = MathF.Min(MathF.Abs(MathX.Wrap(partnerFaceMid - camFromP)), MathF.Abs(MathX.Wrap(partnerFaceEnd - camFromP)));
                if (shotType == "two")
                {
                    if (MathF.Min(wAng, pAng) > maxAngTwo) continue;
                }
                else if (wAng > maxAngSingle) continue;
                Vector3 tStart = shotType == "two" ? (bothMove ? mid0 : Vector3.Lerp(eW0, mid0, 0.55f)) : Vector3.Lerp(eW0, eW1, 0.20f);
                Vector3 tEnd = shotType == "two" ? (bothMove ? mid1 : Vector3.Lerp(eW1, mid1, 0.55f)) : eW1;
                Pose pStart = CameraSolver.Aim(camPos, tStart, 0, 0.14f, fov);
                Pose pEnd = CameraSolver.Aim(camPos, tEnd, 0, 0.14f, fov);
                float panDeg = MathF.Abs(MathX.Wrap(pEnd.Yaw - pStart.Yaw));
                if (panDeg > (shotType == "two" ? maxPanTwo : maxPanSingle)) continue;
                bool valid = true;
                int totalSamples = 0, overlapSamples = 0;
                for (float t = t0; t <= t1 - 0.05f; t += 0.25f)
                {
                    float u = Math.Clamp((t - t0) / MathF.Max(0.05f, panEnd - t0), 0, 1);
                    var pose = Extrapolate(pStart, pEnd, u);
                    var bt = bodiesAt(t);
                    if (!solver.Valid(pose, walker, partner, shotType, bt, out _, allowTurning: true)) { valid = false; break; }
                    if (MathX.Project(pose.Pos, pose.Pitch, pose.Yaw, pose.Fov, bt.Eye(walker)) is not { } wp || MathF.Abs(wp.X) > maxWx)
                    { valid = false; break; }
                    if (shotType == "two")
                    {
                        if (MathX.Project(pose.Pos, pose.Pitch, pose.Yaw, pose.Fov, bt.Eye(partner)) is not { } pp || MathF.Abs(pp.X) > maxPx)
                        { valid = false; break; }
                        totalSamples++;
                        if (bothMove && MathF.Abs(wp.X - pp.X) < 0.14f) overlapSamples++;
                    }
                }
                if (pass == 0 && valid && bothMove && shotType == "two" && totalSamples > 0 && overlapSamples > totalSamples / 5) valid = false;
                if (!valid) continue;

                float dist = Vector3.Distance(camPos, eW1);
                bool pans = panDeg > 1.5f;
                var shot = new ShotPlan
                {
                    Start = MathF.Round(t0, 3), End = MathF.Round(t1, 3), Subject = walker, Type = shotType, Setup = id,
                    Move = pans ? "pan" : "static", Size = SizeOf(fov, dist), Screen = [0, 0.14f], Fov = fov, FovEnd = fov,
                };
                if (pans)
                {
                    shot.Keys.Add(Key(t0, pStart));
                    shot.Keys.Add(Key(panEnd, pEnd));
                    if (t1 > panEnd + 0.15f) shot.Keys.Add(Key(t1, pEnd));
                }
                else shot.Keys.Add(Key(t0, pEnd));
                return shot;
            }
        }

        // Fallback: best available bank wide/two/single setup (never OTS for a walk).
        var fb = bank.Setups.FirstOrDefault(s => s.Class == "wide")
                 ?? bank.Setups.FirstOrDefault(s => s.Class == "two")
                 ?? bank.Setups.FirstOrDefault(s => s.Type == "single" && s.Subject == walker)
                 ?? bank.Setups[0];
        return MoveShot(fb, t0, t1, bodiesAt, "static", "social", 0.35f, "static");
    }

    bool LeadsToWheelHub(NodeInfo n)
    {
        foreach (var nx in n.Next)
        {
            var next = doc.Node(nx);
            if (next == null) continue;
            if (next.Next.Count > 1) return true;
            if (next.Length <= 0.1f && string.IsNullOrWhiteSpace(next.Text))
                foreach (var nx2 in next.Next)
                    if (doc.Node(nx2)?.Next.Count > 1) return true;
        }
        return false;
    }

    float MinWallClearance(Vector3 pos)
    {
        if (geo == null) return 150f;
        float minD = 200f;
        foreach (float dz in new[] { 0f, -20f })
        {
            var o = new Vector3(pos.X, pos.Y, pos.Z + dz);
            for (int a = 0; a < 360; a += 22)
            {
                var hit = geo.Raycast(o, o + MathX.Dir(a) * 200f);
                if (hit is { } h && h.Dist < minD) minD = h.Dist;
            }
        }
        return minD;
    }

    /// <summary>
    /// Solves an open-space, cinematic two-shot specifically for a dialogue wheel hub (backed by BioStage static
    /// cameras): prioritizes generous 360-degree wall/prop clearance (so co-loaded room props never occlude the
    /// BioStage camera and trigger ME3's Shepard-face fallback) and a distinct angle/scale relative to standard
    /// dialogue two-shots (eliminating awkward jump cuts when the wheel opens).
    /// </summary>
    ShotPlan SolveWheelShot(Bank bank, string subject, string other, Bodies bodies, string intimacy, float t0, float t1, Pose prevCam)
    {
        Vector3 eS = bodies.Eye(subject), eO = bodies.Eye(other);
        float spacing = MathX.FlatDist(eS, eO);
        Vector3 mid = (eS + eO) / 2f;
        float topZ = MathF.Max(eS.Z, eO.Z);
        string pair = string.Join("|", new[] { subject, other }.Order(StringComparer.Ordinal));
        string lineA = pair.Split('|')[0];
        Vector3 xAxis = MathX.Flat(eS - eO);
        Vector3 canon = xAxis.LengthSquared() > 1 ? Vector3.Normalize(lineA == subject ? -xAxis : xAxis) : Vector3.UnitX;
        Vector3 perp = new Vector3(-canon.Y, canon.X, 0) * bank.Side;

        var markPts = plan.Marks.Values.Select(m => new Vector3(m.Pos[0], m.Pos[1], m.Pos[2])).ToList();
        Vector3 roomCenter = markPts.Count > 0 ? markPts.Aggregate(Vector3.Zero, (a, b) => a + b) / markPts.Count : mid;
        var bankTwos = bank.Setups.Where(s => s.Class == "two").ToList();

        var candidates = new List<(Pose Pose, string Id, float Score)>();

        void Eval(Pose pose, string id)
        {
            if (!solver.Valid(pose, subject, other, "two", bodies, out _)) return;
            var pS = MathX.Project(pose.Pos, pose.Pitch, pose.Yaw, pose.Fov, eS);
            var pO = MathX.Project(pose.Pos, pose.Pitch, pose.Yaw, pose.Fov, eO);
            if (pS == null || pO == null) return;
            if (MathF.Abs(pS.Value.X) > 0.72f || MathF.Abs(pO.Value.X) > 0.72f) return;

            float clear = MinWallClearance(pose.Pos);
            float roomDist = MathX.FlatDist(pose.Pos, roomCenter);
            float camYawFromMid = MathX.YawOf(pose.Pos - mid);

            // Measure separation from standard bank "two" cameras and the preceding line's ending camera.
            float minBankAng = bankTwos.Count > 0
                ? bankTwos.Min(bt => MathF.Abs(MathX.Wrap(camYawFromMid - MathX.YawOf(bt.Pose.Pos - mid))))
                : 45f;
            float minBankPos = bankTwos.Count > 0
                ? bankTwos.Min(bt => MathX.FlatDist(pose.Pos, bt.Pose.Pos))
                : 100f;
            float prevAng = prevCam != null ? MathF.Abs(MathX.Wrap(camYawFromMid - MathX.YawOf(prevCam.Pos - mid))) : 45f;

            // Strong wall/prop clearance preference so BioStage never rejects the camera against wall props.
            float score = MathF.Min(clear, 145f) * 2.4f;
            if (clear < 75f) score -= (75f - clear) * 6.5f;
            score -= roomDist * 0.35f;

            // Distinctness: reward wider breathing framing (FOV 36-41) and clear angular/distance separation.
            if (pose.Fov >= 36f && pose.Fov <= 42f) score += 28f;
            score += MathF.Min(minBankAng, 45f) * 1.1f;
            score += MathF.Min(prevAng, 55f) * 0.9f;
            if (minBankPos < 45f && MathF.Abs(pose.Fov - 34f) < 3f) score -= 55f; // avoid 10cm jump cut!

            // Balanced horizontal framing of both actors.
            float span = MathF.Abs(pS.Value.X - pO.Value.X);
            if (span >= 0.45f && span <= 1.20f) score += 20f;
            candidates.Add((pose, id, score));
        }

        // 1. Dedicated open-space wheel two-shots across the bank's side (preserving the 180-degree line).
        Vector3 aimPt = mid - new Vector3(0, 0, 5f);
        foreach (float angOff in new[] { 0f, -18f, 18f, -34f, 34f, -48f, 48f })
        {
            float rad = angOff * MathX.Rad;
            Vector3 dir = perp * MathF.Cos(rad) + canon * MathF.Sin(rad);
            float baseDist = Math.Clamp(165f + 1.05f * spacing, 220f, 330f);
            foreach (float dist in new[] { baseDist * 1.12f, baseDist * 1.28f, baseDist * 0.98f, baseDist * 1.42f })
                foreach (float fov in new[] { 38f, 36f, 40f, 34f })
                    foreach (float dz in new[] { -4f, 2f, -10f })
                    {
                        var pos = new Vector3(mid.X + dir.X * dist, mid.Y + dir.Y * dist, topZ + dz);
                        Eval(CameraSolver.Aim(pos, aimPt, 0f, 0.16f, fov), "wheel_two@" + subject);
                    }
        }

        // 2. Also include valid bank wide/two setups so we always have a safe fallback.
        foreach (var s in bank.Setups.Where(s => s.Class is "wide" or "two"))
            Eval(s.Pose, "wheel_" + s.Id);

        if (candidates.Count > 0)
        {
            var best = candidates.OrderByDescending(c => c.Score).First();
            float dist = Vector3.Distance(best.Pose.Pos, mid);
            var shot = new ShotPlan
            {
                Start = MathF.Round(t0, 3), End = MathF.Round(t1, 3), Subject = subject, Type = "two",
                Size = SizeOf(best.Pose.Fov, dist), Move = "static", Setup = best.Id,
                Screen = [0f, 0.16f], Fov = best.Pose.Fov, FovEnd = best.Pose.Fov,
            };
            shot.Keys.Add(Key(t0, best.Pose));
            return shot;
        }

        var fallback = bank.Setups.FirstOrDefault(s => s.Class == "two") ?? bank.Setups[0];
        return MoveShot(fallback, t0, t1, bodiesAt: _ => bodies, "static", intimacy, 0.4f, "static");
    }

    float SnapToGap(NodeInfo n, float t, float L)
    {
        var ph = n.Phrases ?? [];
        float best = t, bestD = 0.7f;
        for (int k = 0; k + 1 < ph.Count; k++)
        {
            float g = ph[k].End + 0.15f;
            if (g < ph[k + 1].Start + 0.05f && MathF.Abs(g - t) < bestD) { bestD = MathF.Abs(g - t); best = g; }
        }
        return MathF.Round(Math.Clamp(best, 0, L), 3);
    }

    BankSetup PickSetup(Bank bank, string subject, string role, string prevId, string prevState, bool intraNode, bool opening, float intensity, int consecSingles, HashSet<string> allowedSizes, string mood, string wantClass, string wantSize)
    {
        var mine = bank.Setups.Where(s => s.Subject == subject).ToList();
        if (mine.Count == 0) mine = bank.Setups.ToList();

        // Filter by explicit per-node class/size intent first, then beat allow/avoid sizes.
        if (wantClass != null && mine.Where(s => s.Class.Equals(wantClass, StringComparison.OrdinalIgnoreCase)).ToList() is { Count: > 0 } byCls)
            mine = byCls;
        if (wantSize != null && mine.Where(s => s.Size.Equals(wantSize, StringComparison.OrdinalIgnoreCase)).ToList() is { Count: > 0 } bySz)
            mine = bySz;
        else if (allowedSizes.Count > 0 && mine.Where(s => allowedSizes.Contains(s.Size)).ToList() is { Count: > 0 } byAllow)
            mine = byAllow;

        var w = ClassWeights(bank.D, opening, mood);
        string prevClass = prevId?.Split('@')[0];
        string prevSubject = prevId?.Split('@').ElementAtOrDefault(1);
        bool needSharedFrame = wantClass == null && consecSingles >= director.MaxConsecutiveSingles;
        var weights = mine.Select(s =>
        {
            float x = w.GetValueOrDefault(s.Class, 0.02f);
            if (s.Id == prevId && mine.Count > 1) return 0f;
            // Avoid cutting between identical wide masters, but allow reverse two-shots (two@A <-> two@B) which sit ~50 deg apart.
            if (prevClass == "wide" && s.Class == "wide" && mine.Count > 1) return 0.01f;
            if (prevClass == "two" && s.Class == "two" && prevSubject == subject && mine.Count > 1) return 0.01f;
            // Avoid axial jump-cuts between similar singles on the same subject without a genuine type change.
            if (prevSubject == subject && prevClass is "inside" or "clean" or "side" && s.Class is "inside" or "clean" or "side" && mine.Count > 1) return 0.01f;
            // BioWare corpus Markov transition probability + DirectorProfile intensity arc.
            string nextState = Shots.State(role, s.Type, s.Size);
            x *= DirectorStyle.MarkovMultiplier(style, director, prevState, nextState, intraNode);
            x *= DirectorStyle.ArcMultiplier(director, intensity, opening, s.Class, s.Size);
            // Break long runs of isolated singles by bringing both characters back into a shared two-shot/OTS.
            if (needSharedFrame) x *= s.Type is "two" or "ots" ? 3.2f : 0.25f;
            // Strong shot/reverse-shot symmetry (mirrored OTS or mirrored singles across the line).
            if (prevClass != null && prevSubject != subject && s.Class == prevClass) x *= 2.3f;
            // Lean on the scene's main setups like BioWare's 50% setup reuse.
            x *= 1 + 0.32f * MathF.Min(4, setupUse.GetValueOrDefault(s.Id));
            if (opening && s.Class is "two" or "ots") x *= 1.55f;
            return x;
        }).ToList();
        if (weights.Sum() <= 0) return mine[0];
        return mine[rng.Weighted(weights)];
    }

    /// <summary>
    /// BioWare-calm camera motion: ~65-70% static for dialogue, with slow, restrained push-ins (2.5-5 cm/s), subtle
    /// drifts and gentle arcs on emotional moments. No manic cranes on close-ups and no unmotivated static pans.
    /// Every extrapolated key is validated against geometry and bodies.
    /// </summary>
    ShotPlan MoveShot(BankSetup s, float t0, float t1, Func<float, Bodies> bodiesAt, string camMotion, string intimacy, float intensity, string forcedMove = null)
    {
        float dur = t1 - t0;
        string size = s.Size;
        bool tight = size is "ECU" or "CU";

        string move;
        if (forcedMove != null) move = forcedMove.ToLowerInvariant();
        else if (camMotion == "static" || dur < 1.8f) move = "static";
        else
        {
            float baseRate = camMotion switch
            {
                "calm" => tight ? 0.32f : 0.36f,
                "gentle" => tight ? 0.38f : 0.44f,
                "dynamic" => tight ? 0.45f : 0.58f,
                _ => tight ? 0.28f : 0.35f, // normal: matches BioWare Normandy ~28-35%
            };
            float moveRate = Math.Clamp(baseRate * director.MotionMult * (0.85f + 0.35f * intensity), 0.12f, 0.72f);
            if (!rng.Chance(moveRate)) move = "static";
            else if (s.Type == "ots")
                // On OTS shots, prefer gentle lateral drift/arc rather than pushing into the foreground shoulder.
                move = Pick(("drift", 0.55f), ("arc", 0.45f));
            else if (tight)
                move = Pick(("push", intensity >= 0.7f ? 0.58f : 0.48f), ("drift", 0.30f), ("arc", 0.18f));
            else if (camMotion is "calm" or "gentle")
                move = Pick(("push", 0.45f), ("drift", 0.30f), ("arc", 0.25f));
            else
                move = Pick(("push", 0.38f), ("drift", 0.26f), ("arc", 0.24f), ("crane", 0.12f));
        }

        var shot = new ShotPlan
        {
            Start = MathF.Round(t0, 3), End = MathF.Round(t1, 3), Subject = s.Subject, Type = s.Type, Setup = s.Id, Move = move,
            Size = size, Screen = [MathF.Round(s.Sx, 3), MathF.Round(s.Sy, 3)],
        };

        var bodies = bodiesAt((t0 + t1) / 2);
        Vector3 eye = bodies.Eye(s.Subject);
        Vector3 aimTarget = s.Class is "wide" or "two"
            ? Vector3.Lerp(eye, bodies.Eye(s.Partner), s.Class == "wide" ? 0.5f : 0.44f)
            : eye;
        float aimSx = s.Class is "wide" or "two" ? 0f : s.Sx;
        float aimSy = s.Class is "wide" or "two" ? (s.Class == "wide" ? 0.18f : 0.22f) : s.Sy;

        Pose a = s.Pose.Clone(), b = s.Pose.Clone();
        float fovStart = s.Pose.Fov, fovEnd = s.Pose.Fov;
        if (move != "static")
        {
            Vector3 toS = Vector3.Normalize(aimTarget - s.Pose.Pos);
            Vector3 side = Vector3.Normalize(new Vector3(-toS.Y, toS.X, 0));
            float prefDir = rng.Chance(0.5f) ? 1 : -1;
            // Smooth BioWare speeds: 3.0-5.4 cm/s on CU/ECU, 4.5-8.2 cm/s on MCU/MS/two-shots.
            float speed = tight ? rng.Range(3.0f, 5.4f) : rng.Range(4.5f, 8.2f);
            float baseTravel = Math.Clamp(speed * dur, 8f, tight ? 18f : 32f);

            // Resilient move search: try preferred move first, then safe fallback moves, both lateral directions,
            // centered & asymmetric anchorings (so tight cabin walls or partner clearance don't force static!).
            string[] tryMoves = move switch
            {
                "push" => ["push", "pusharc", "drift", "arc"],
                "pusharc" => ["pusharc", "arc", "drift", "push"],
                "arc" => ["arc", "drift", "push"],
                "drift" => ["drift", "arc", "push"],
                "crane" => ["crane", "drift", "arc"],
                _ => [move, "drift", "arc"],
            };

            bool ok = false;
            string solvedMove = move;
            foreach (var mv in tryMoves)
            {
                foreach (float scale in new[] { 1.0f, 0.70f, 0.45f })
                {
                    float travel = baseTravel * scale;
                    foreach (float dir in mv == "push" ? new[] { 1f, -1f } : new[] { prefDir, -prefDir })
                    {
                        Vector3 delta = mv switch
                        {
                            "push" => toS * MathF.Min(travel, s.Dist * 0.14f) * dir,
                            "pusharc" => toS * MathF.Min(travel * 0.65f, s.Dist * 0.10f) + side * dir * (travel * 0.72f),
                            "arc" => side * dir * travel,
                            "crane" => new Vector3(0, 0, dir * MathF.Min(travel * 0.65f, 14f)),
                            "drift" => side * dir * (travel * 0.65f) + new Vector3(0, 0, dir * 1.8f),
                            _ => Vector3.Zero,
                        };
                        if (delta.LengthSquared() < 9f) continue;
                        // Try symmetric (-0.5..+0.5), forward-from-pose (0..+1), and into-pose (-1..0).
                        foreach (var (f0, f1) in new[] { (-0.5f, 0.5f), (0f, 1f), (-1f, 0f) })
                        {
                            var candA = CameraSolver.Aim(s.Pose.Pos + delta * f0, aimTarget, aimSx, aimSy, s.Pose.Fov);
                            var candB = CameraSolver.Aim(s.Pose.Pos + delta * f1, aimTarget, aimSx, aimSy, s.Pose.Fov);
                            bool allOk = true;
                            for (int k = 0; k <= 4; k++)
                                if (!solver.Valid(Extrapolate(candA, candB, k / 4f), s.Subject, s.Partner, s.Type, bodies, out _)) { allOk = false; break; }
                            if (allOk)
                            {
                                a = candA; b = candB; solvedMove = mv; ok = true; break;
                            }
                        }
                        if (ok) break;
                    }
                    if (ok) break;
                }
                if (ok) break;
            }

            // Final ultra-safe fallback in cramped cabin corners: gentle optical lens push (FOV -2.5 deg) at fixed camera pos.
            if (!ok && dur >= 2.0f && s.Pose.Fov >= 28f)
            {
                float fEnd = MathF.Max(26f, s.Pose.Fov - Math.Clamp(dur * 0.75f, 1.8f, 3.0f));
                var candA = s.Pose.Clone();
                var candB = CameraSolver.Aim(s.Pose.Pos, aimTarget, aimSx, aimSy, fEnd);
                bool allOk = true;
                for (int k = 0; k <= 4; k++)
                    if (!solver.Valid(Extrapolate(candA, candB, k / 4f), s.Subject, s.Partner, s.Type, bodies, out _)) { allOk = false; break; }
                if (allOk)
                {
                    a = candA; b = candB; fovEnd = fEnd; solvedMove = "zoom_push"; ok = true;
                }
            }

            if (!ok)
            {
                shot.Move = "static";
            }
            else
            {
                shot.Move = solvedMove;
                shot.Keys.Add(Key(t0, a));
                shot.Keys.Add(Key(t1, b));
            }
        }
        if (shot.Move == "static")
            shot.Keys.Add(Key(t0, s.Pose));

        shot.Fov = MathF.Round(fovStart, 2);
        shot.FovEnd = MathF.Round(fovEnd, 2);
        return shot;

        string Pick(params (string K, float W)[] opts) => opts[rng.Weighted(opts.Select(o => o.W).ToList())].K;
    }

    static Pose Extrapolate(Pose a, Pose b, float f) => new()
    {
        Pos = a.Pos + (b.Pos - a.Pos) * f,
        Pitch = a.Pitch + (b.Pitch - a.Pitch) * f,
        Yaw = a.Yaw + MathX.Wrap(b.Yaw - a.Yaw) * f,
        Fov = a.Fov + (b.Fov - a.Fov) * f,
    };

    static CamKey Key(float t, Pose p) => new()
    {
        T = MathF.Round(t, 3), Pos = MathX.A(p.Pos), Rot = [0, MathF.Round(p.Pitch, 2), MathF.Round(p.Yaw, 2)], Fov = MathF.Round(p.Fov, 2),
    };

    /// <summary>
    /// Continues the previous line's last shot smoothly across the node boundary: if it was moving, extends its gentle
    /// motion across [t0, t1] (when still valid) so the camera never abruptly freezes mid-line.
    /// </summary>
    ShotPlan HeldShot(FlowState st, float t0, float t1, Func<float, Bodies> bodiesAt)
    {
        var p = st.EndShot;
        var shot = new ShotPlan
        {
            Start = MathF.Round(t0, 3), End = MathF.Round(t1, 3), Subject = p.Subject, Type = p.Type, Size = p.Size,
            Setup = p.Setup, Move = p.Move, Screen = p.Screen, Fov = p.Fov, FovEnd = p.FovEnd,
        };
        var endPose = Scene.CamAt(p, st.EndLength);
        if (st.EndKeys.Count > 1 && t1 - t0 > 0.5f)
        {
            var prev = Scene.CamAt(p, MathF.Max(p.Start, st.EndLength - 0.5f));
            float dt = MathF.Max(0.1f, st.EndLength - MathF.Max(p.Start, st.EndLength - 0.5f));
            Vector3 vel = (endPose.Pos - prev.Pos) / dt;
            float speed = vel.Length();
            if (speed is > 0.5f and < 8f)
            {
                float dur = t1 - t0;
                // Gentle continuation at 70% speed so the camera stays alive without drifting far.
                var nextEnd = new Pose
                {
                    Pos = endPose.Pos + vel * (dur * 0.7f),
                    Pitch = endPose.Pitch + (endPose.Pitch - prev.Pitch) / dt * (dur * 0.7f),
                    Yaw = endPose.Yaw + MathX.Wrap(endPose.Yaw - prev.Yaw) / dt * (dur * 0.7f),
                    Fov = endPose.Fov,
                };
                var bodies = bodiesAt((t0 + t1) / 2);
                string partner = cast.FirstOrDefault(c => c != p.Subject);
                bool ok = true;
                for (int k = 0; k <= 4; k++)
                    if (!solver.Valid(Extrapolate(endPose, nextEnd, k / 4f), p.Subject, partner, p.Type, bodies, out _)) { ok = false; break; }
                if (ok)
                {
                    // Start at exact endPose on t0 with CIM_Linear so there is zero jump across the node boundary.
                    shot.Keys.Add(Key(t0, endPose));
                    shot.Keys.Add(Key(t1, nextEnd));
                    return shot;
                }
            }
        }
        shot.Move = "static";
        shot.Keys = [Key(t0, endPose)];
        return shot;
    }

    void FinishDof(NodePlan np, Func<float, Bodies> bodiesAt)
    {
        spec.Directions.TryGetValue(np.Id, out var dir);
        foreach (var s in np.Shots)
        {
            // Resample the validated path, keeping the engine's linear interpolation and exact endpoints.
            // Walk pans have their own tracking timing. A held shot already has an incoming velocity.
            if (dir?.Ease == true && !s.Held && s.Keys.Count == 2 && s.Move != "pan"
                && s.Keys[0].T == s.Start && s.Keys[1].T == s.End && s.End - s.Start > 1f)
            {
                var a = Scene.CamAt(s, s.Start);
                var b = Scene.CamAt(s, s.End);
                for (int i = 1; i < 12; ++i)
                {
                    float u = i / 12f;
                    s.Keys.Insert(i, Key(MathX.Lerp(s.Start, s.End, u), Extrapolate(a, b, u * u * (3 - 2 * u))));
                }
            }
            if (!style.Dof.TryGetValue(s.Size, out var d) && !style.Dof.TryGetValue("any", out d)) continue;
            if (d.Enabled < 0.5f) continue;
            if (dir?.FocusPullLead is float lead && np.Shots.Count == 1)
            {
                float pull = MathF.Round(np.SpeechEnd - lead, 3);
                const float seconds = 0.75f;
                if (pull < 0.5f || pull + seconds > s.End - 0.35f)
                    throw new UsageException($"{np.Id}: focus pull needs time to settle before the cut");
                float DistanceAt(string tag, float t) => Vector3.Distance(Scene.CamAt(s, t).Pos, bodiesAt(t).Eye(tag));
                float separation = MathF.Abs(DistanceAt(np.Speaker, pull) - DistanceAt(np.Listener, pull));
                if (s.Type == "two" && separation >= 38f)
                {
                    float innerRadius = MathF.Round(Math.Clamp(separation * 0.4f, 20f, 40f), 1);
                    DofKey FocusOn(string tag, float time, float sample, float duration) => new()
                    {
                        T = time, Focus = MathF.Round(DistanceAt(tag, sample), 1), Inner = innerRadius,
                        Blur = Nz(d.BlurKernel, 2.9f), Falloff = Nz(d.Falloff, 2f),
                        MaxNear = Nz(d.MaxNear, 1f), MaxFar = Nz(d.MaxFar, 0.9f), InterpolateSeconds = duration,
                    };
                    np.Dof.Add(FocusOn(np.Speaker, s.Start, (s.Start + pull) / 2, 0));
                    np.Dof.Add(FocusOn(np.Listener, pull, (pull + seconds + s.End) / 2, seconds));
                    np.Notes.Add($"Focus to {np.Listener} at {pull:0.00}s over {seconds:0.00}s");
                    continue;
                }
                np.Notes.Add("Focus pull skipped because the two faces lack depth separation");
            }
            float tMid = (s.Start + s.End) / 2;
            var camMid = Scene.CamAt(s, tMid);
            var bodies = bodiesAt(tMid);
            Vector3 target = bodies.Eye(s.Subject);
            if (s.Type == "two" && cast.FirstOrDefault(c => c != s.Subject) is { } other && bodies.At.ContainsKey(other))
                target = (target + bodies.Eye(other)) / 2;
            float focus = Vector3.Distance(camMid.Pos, target);
            // BioWare's Normandy DOF uses InnerRatio ~1.0 (min ~110 cm on singles, wider on two-shots) so faces and
            // shoulders remain crisp while the cabin background softens naturally.
            float ratio = MathF.Max(Nz(d.InnerRatio, 1.0f), s.Type == "two" ? 1.25f : 0.95f);
            float inner = MathF.Max(s.Type == "two" ? 150f : 110f, focus * ratio);
            np.Dof.Add(new DofKey
            {
                T = s.Start,
                Focus = MathF.Round(focus, 1),
                Inner = MathF.Round(inner, 1),
                Blur = Nz(d.BlurKernel, 2.9f),
                Falloff = Nz(d.Falloff, 2f),
                MaxNear = Nz(d.MaxNear, 1f),
                MaxFar = Nz(d.MaxFar, 0.9f),
            });
        }
    }
}
