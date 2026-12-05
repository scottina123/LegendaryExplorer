using System.Numerics;
using LexCutscene.Dialogue;
using LexCutscene.Style;
using LexCutscene.Util;

namespace LexCutscene.Gen;

/// <summary>
/// Scene-level camera coverage, the way BioWare covers a two-person conversation (scene_research, 530 conversations):
/// a small bank of setups is solved once per staging from the measured setup formulas and the scene cuts between them;
/// one side of the line holds for the scene; reverses mirror their partner; moves are two-key curves that run past the
/// cuts so the visible part moves at a near-constant speed. Nothing re-aims per frame, so nothing jitters.
/// </summary>
sealed partial class Planner
{
    /// <summary>One measured BioWare setup class. Distances in cm, d = spacing between the eyes.</summary>
    sealed record SetupClass(string Name, string Type, float Fov, float Sx, float Sy, Func<float, (float Fx, float Perp, float Up)> Place);

    // Subject frame: x runs from the other actor O to the subject S (S at +d/2, O at -d/2 from the midpoint), perp is
    // the camera's offset to the scene's side of the line, up is the height against the subject's eyes.
    static readonly SetupClass[] Classes =
    [
        new("ots", "ots", 35, 0.43f, 0.28f, d => (-d / 2 - (39 + 0.32f * d), 34 + 0.07f * d, 0.5f)),
        new("two", "two", 38, 0.41f, 0.34f, d => (-1.33f * d, 38 + 0.93f * d, -10)),
        new("inside", "single", 35, 0.29f, 0.09f, d => (float.NaN, float.NaN, -8)), // placed by distance and angle below
        new("side", "single", 32, 0.40f, 0.30f, d => (-0.28f * d, 104, -19)),
        new("clean", "single", 30, 0.34f, 0.32f, d => (-0.70f * d, 45, -23)),
        new("wide", "two", 45, 0.29f, 0.33f, d => (-1.46f * d, 376, -21)),
    ];

    sealed class BankSetup
    {
        public string Class, Type, Subject, Partner; public Pose Pose; public float Sx, Sy; public float Dist;
        public string Id => Class + "@" + Subject;
    }

    sealed class Bank { public string Where; public int Side; public float D; public List<BankSetup> Setups = new(); }

    readonly Dictionary<string, Bank> banks = new();
    readonly Dictionary<string, int> sceneSide = new();               // pair -> side of the line for the whole scene
    readonly Dictionary<string, int> setupUse = new();
    readonly Dictionary<string, string> lastReject = new();          // class@subject@side -> why the formula's setup failed                // setup id -> shots so far (the top setups carry the scene)

    /// <summary>Long lenses for the closer beats, as the cabin romance scenes shoot (FOV 23-28 at ECU/CU).</summary>
    static float LensFov(string cls, string intimacy, float fov) => cls == "wide" ? fov : intimacy switch
    {
        "intimate" => 25, "close" => 27, "personal" => MathF.Min(fov, 32), _ => fov,
    };

    Bank SolveBank(string where, string a, string b, Bodies bodies, string intimacy)
    {
        string key = where + "|" + intimacy;
        if (banks.TryGetValue(key, out var bank)) return bank;
        string pair = string.Join("|", new[] { a, b }.Order(StringComparer.Ordinal));
        Vector3 eA = bodies.Eye(a), eB = bodies.Eye(b);
        float d = MathX.FlatDist(eA, eB);
        // The line's side: kept for the scene once chosen; the first staging takes the side with more valid setups.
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
            bank = n.Setups.Count > p.Setups.Count ? n : p;
            sceneSide[pair] = bank.Side;
        }
        banks[key] = bank;
        var missing = Classes.SelectMany(c => new[] { a, b }.Where(x => !bank.Setups.Any(st => st.Class == c.Name && st.Subject == x)).Select(x => $"{c.Name}@{x} ({lastReject.GetValueOrDefault(c.Name + "@" + x + "@" + bank.Side) ?? "?"})")).ToList();
        plan.Notes.Add($"camera bank for {where} ({intimacy}, {d:0} cm apart, side {bank.Side}): {bank.Setups.Count} setups" + (missing.Count > 0 ? "; none for " + string.Join(", ", missing) : ""));
        return bank;
    }

    /// <summary>The setup from its formula, then the nearest valid variation (geometry, bodies, framing rules).</summary>
    BankSetup SolveSetup(SetupClass c, string subject, string other, int side, string pair, Bodies bodies, string intimacy)
    {
        Vector3 eS = bodies.Eye(subject), eO = bodies.Eye(other);
        float d = MathX.FlatDist(eS, eO);
        Vector3 x = MathX.Flat(eS - eO); if (x.LengthSquared() < 1) return null; x = Vector3.Normalize(x);
        // The side is defined on the pair's canonical line (first tag -> second tag) so reverses stay on the same side.
        string lineA = pair.Split('|')[0];
        Vector3 canon = lineA == subject ? -x : x;   // direction lineA -> lineB
        Vector3 v = new Vector3(-canon.Y, canon.X, 0) * side;
        Vector3 mid = (eS + eO) / 2;
        float fov0 = LensFov(c.Name, intimacy, c.Fov);
        float lens = MathF.Tan(c.Fov * MathX.Rad / 2) / MathF.Tan(fov0 * MathX.Rad / 2); // keep the framing on a longer lens
        string type = c.Type;
        // Variations, nearest first: scale the offsets, shift along the line, raise or lower.
        foreach (var (k, kp, along, up) in Variations())
        {
            Vector3 cam;
            if (c.Name == "inside")
            {
                float dist = (77 + 0.24f * MathF.Min(d, 260)) * k * lens;
                // 24 degrees off the sight line toward the scene's side.
                Vector3 toO = MathX.Flat(eO - eS); toO = Vector3.Normalize(toO);
                float sgn = MathF.Sign(Vector3.Dot(v, new Vector3(-toO.Y, toO.X, 0))); if (sgn == 0) sgn = 1;
                float yaw = MathX.YawOf(toO) + sgn * (24 * kp + along * 20);
                cam = eS + MathX.Dir(yaw) * dist + new Vector3(0, 0, c.Place(d).Up + up);
            }
            else
            {
                var (fx, perp, h) = c.Place(d);
                // From the subject's eye: the measured offset (wider off the line when kp > 1), stretched by the lens
                // change and the variation.
                Vector3 rel = mid + x * (fx + along * d * 0.25f) + v * perp * kp - eS;
                rel = new Vector3(rel.X, rel.Y, 0) * k * (c.Name == "wide" ? 1 : lens);
                cam = eS + rel + new Vector3(0, 0, h + up);
            }
            float fov = fov0;
            // Composition: the subject sits away from where they look (the other actor), as BioWare frames.
            var probe = CameraSolver.Aim(cam, eS, 0, 0, fov);
            Vector3 right = new(-MathF.Sin(probe.Yaw * MathX.Rad), MathF.Cos(probe.Yaw * MathX.Rad), 0);
            float lat = Vector3.Dot(eO - eS, right);
            float sx = -MathF.Sign(lat == 0 ? 1 : lat) * c.Sx;
            Pose pose = c.Name == "wide"
                ? CameraSolver.Aim(cam, (eS + eO) / 2 - new Vector3(0, 0, 10), 0, 0.15f, fov)
                : CameraSolver.Aim(cam, eS, sx, c.Sy, fov);
            if (!solver.Valid(pose, subject, other, type, bodies, out string why))
            {
                if (k == 1 && kp == 1 && along == 0 && up == 0) lastReject[c.Name + "@" + subject + "@" + side] = why;
                continue;
            }
            return new BankSetup { Class = c.Name, Type = type, Subject = subject, Partner = other, Pose = pose, Sx = sx, Sy = c.Sy, Dist = Vector3.Distance(cam, eS) };
        }
        return null;

        // Nearest first: distance, then angle off the line (an operator widens the angle to clear a shoulder), then
        // along the line and height.
        static IEnumerable<(float K, float Kp, float Along, float Up)> Variations()
        {
            yield return (1, 1, 0, 0);
            foreach (float kp in new[] { 1f, 1.3f, 1.6f, 0.8f, 2f })
                foreach (float k in new[] { 1f, 0.9f, 1.12f, 1.25f, 0.8f })
                    foreach (float along in new[] { 0f, 0.4f, -0.4f })
                        foreach (float up in new[] { 0f, 8f, -8f })
                            yield return (k, kp, along, up);
        }
    }

    static string SizeOf(float fov, float dist)
    {
        float h = MathX.FrameHeight(fov, dist);
        return h < 38 ? "ECU" : h < 60 ? "CU" : h < 95 ? "MCU" : h < 150 ? "MS" : h < 220 ? "MWS" : h < 330 ? "FS" : "WS";
    }

    /// <summary>Which setup classes carry the coverage at this spacing (scene_research section 1).</summary>
    static Dictionary<string, float> ClassWeights(float d, bool opening) => d switch
    {
        < 90 => new() { ["two"] = 0.34f, ["side"] = 0.2f, ["ots"] = 0.2f, ["inside"] = 0.1f, ["clean"] = 0.1f, ["wide"] = opening ? 0.1f : 0.02f },
        < 130 => new() { ["ots"] = 0.34f, ["two"] = 0.28f, ["inside"] = 0.14f, ["side"] = 0.1f, ["clean"] = 0.08f, ["wide"] = opening ? 0.1f : 0.03f },
        < 200 => new() { ["ots"] = 0.34f, ["inside"] = 0.26f, ["two"] = 0.14f, ["clean"] = 0.1f, ["side"] = 0.08f, ["wide"] = opening ? 0.1f : 0.04f },
        _ => new() { ["inside"] = 0.4f, ["ots"] = 0.26f, ["clean"] = 0.14f, ["side"] = 0.1f, ["two"] = 0.04f, ["wide"] = opening ? 0.1f : 0.05f },
    };

    /// <summary>
    /// The node's shots: keep the previous shot on about 44% of lines; otherwise open on the speaker (81%) at t = 0,
    /// with at most one cut inside a line at about 0.44 of it, usually to the listener.
    /// </summary>
    void PlanCoverage(NodeInfo n, NodePlan np, FlowState st, Func<float, Bodies> bodiesAt, Dictionary<string, WalkPlan> walks)
    {
        float L = np.Length;
        string speaker = n.Speaker, listener = n.Listener != n.Speaker ? n.Listener : null;
        listener ??= cast.FirstOrDefault(c => c != speaker);
        if (listener == null) throw new InvalidOperationException($"{n.Id}: coverage needs two actors");
        float arrive = walks.Count > 0 ? walks.Values.Max(w => w.Arrive) : 0;
        // Solve on where everyone stands once any walk is done (BioWare frames the walk from the end staging).
        var settled = bodiesAt(MathF.Min(L, arrive + 0.6f));
        string where = string.Join(";", cast.Select(c => st.At[c]));
        var bank = SolveBank(where, cast[0], cast.Count > 1 ? cast[1] : listener, settled, np.Intimacy);
        if (bank.Setups.Count == 0) throw new InvalidOperationException($"{n.Id}: no camera setup is valid for this staging (marks too close to walls?)");
        bool newBank = st.EndSetup == null || !bank.Setups.Any(s => s.Id == st.EndSetup);

        // Cut plan.
        var plan = new List<(float T, string Subject)>();
        bool hold = !newBank && walks.Count == 0 && !st.EndHeld && rng.Chance(0.44f) && st.EndSubject is { } es && (es == speaker || es == listener);
        if (hold) plan.Add((0, st.EndSubject));
        else plan.Add((0, rng.Chance(0.81f) || walks.Count > 0 ? speaker : listener));
        if (walks.Count > 0 && arrive + 0.3f < L - 1.0f)
            plan.Add((MathF.Round(arrive + 0.3f, 3), plan[0].Subject == speaker ? listener : speaker));
        else if (L >= 7f || L >= 4.2f && rng.Chance(0.5f) || hold && plan[0].Subject != speaker && L >= 2.6f)
        {
            float t = SnapToGap(n, L * (0.44f + rng.Gauss() * 0.05f), L);
            if (t > 1.2f && t < L - 1.2f) plan.Add((t, plan[0].Subject == speaker ? listener : speaker));
            if (L >= 10f)
            {
                float t2 = SnapToGap(n, L * 0.76f, L);
                if (t2 > plan[^1].T + 1.6f && t2 < L - 1.2f) plan.Add((t2, speaker));
            }
        }

        string prevId = st.EndSetup;
        for (int i = 0; i < plan.Count; i++)
        {
            float t0 = plan[i].T, t1 = i + 1 < plan.Count ? plan[i + 1].T : L;
            ShotPlan shot;
            if (i == 0 && hold)
            {
                shot = HeldShot(st, t0, t1);
                shot.Held = true;
            }
            else
            {
                bool walkShot = walks.Count > 0 && t0 < arrive;
                var setup = PickSetup(bank, plan[i].Subject, prevId, opening: np.Beat != st.Beat && i == 0, walkShot);
                shot = MoveShot(setup, t0, t1, bodiesAt, still: walkShot, np.Intimacy);
                setupUse[setup.Id] = setupUse.GetValueOrDefault(setup.Id) + 1;
                prevId = setup.Id;
            }
            shot.Role = shot.Subject == speaker ? "speaker" : "listener";
            np.Shots.Add(shot);
        }
        // What the next line can hold on.
        var last = np.Shots[^1];
        st.EndHeld = np.Shots.Count == 1 && last.Held;
        st.EndSetup = last.Setup; st.EndSubject = last.Subject; st.EndLength = L;
        st.EndKeys = last.Keys.Select(k => new CamKey { T = k.T, Pos = k.Pos, Rot = k.Rot, Fov = k.Fov }).ToList();
        st.EndShot = last;
        var lk = last.Keys[^1];
        st.EndCam = new Pose { Pos = V(lk.Pos), Pitch = lk.Rot[1], Yaw = lk.Rot[2], Fov = lk.Fov };
        st.EndState = Shots.State(last.Role, last.Type, last.Size);
        FinishDof(np, bodiesAt);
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

    BankSetup PickSetup(Bank bank, string subject, string prevId, bool opening, bool walkShot)
    {
        var mine = bank.Setups.Where(s => s.Subject == subject).ToList();
        if (mine.Count == 0) mine = bank.Setups.ToList();
        if (walkShot)
            return mine.FirstOrDefault(s => s.Class == "wide") ?? mine.FirstOrDefault(s => s.Class == "two") ?? mine[0];
        var w = ClassWeights(bank.D, opening);
        string prevClass = prevId?.Split('@')[0];
        string prevSubject = prevId?.Split('@').ElementAtOrDefault(1);
        var weights = mine.Select(s =>
        {
            float x = w.GetValueOrDefault(s.Class, 0.02f);
            if (s.Id == prevId) return 0f;                                     // never cut to the same frame
            if (prevClass != null && prevSubject != subject && s.Class == prevClass) x *= 2.2f; // the mirrored reverse
            x *= 1 + 0.35f * MathF.Min(4, setupUse.GetValueOrDefault(s.Id));   // the scene leans on its main setups
            if (opening && s.Class is "two" or "ots") x *= 1.5f;
            return x;
        }).ToList();
        if (weights.Sum() <= 0) return mine[0];
        return mine[rng.Weighted(weights)];
    }

    /// <summary>
    /// A shot on a bank setup with a BioWare move: static 28%, pan 21%, push-in, lateral arc with a pan, crane or
    /// drift. Two CurveAutoClamped keys a little before and after the shot, so the visible part never eases in or out.
    /// </summary>
    ShotPlan MoveShot(BankSetup s, float t0, float t1, Func<float, Bodies> bodiesAt, bool still, string intimacy)
    {
        float dur = t1 - t0;
        string move = still || dur < 1.4f ? "static" : Pick(("static", 0.28f), ("pan", 0.21f), ("push", 0.12f), ("pushArc", 0.12f), ("arc", 0.09f), ("crane", 0.08f), ("drift", 0.10f));
        var shot = new ShotPlan
        {
            Start = MathF.Round(t0, 3), End = MathF.Round(t1, 3), Subject = s.Subject, Type = s.Type, Setup = s.Id, Move = move,
            Size = SizeOf(s.Pose.Fov, s.Dist), Screen = [MathF.Round(s.Sx, 3), MathF.Round(s.Sy, 3)],
        };
        Vector3 eye = bodiesAt(t1).Eye(s.Subject);
        Pose a = s.Pose.Clone(), b = s.Pose.Clone();
        if (move != "static")
        {
            Vector3 toS = Vector3.Normalize(eye - s.Pose.Pos);
            Vector3 side = Vector3.Normalize(new Vector3(-toS.Y, toS.X, 0));
            float dir = rng.Chance(0.5f) ? 1 : -1;
            float tScale = Math.Clamp(dur / 3.2f, 0.5f, 1.4f);
            Vector3 delta = move switch
            {
                "push" => toS * s.Dist * (0.08f + 0.05f * rng.Float()) * tScale,
                "pushArc" => toS * s.Dist * 0.1f * tScale + side * dir * 22 * tScale,
                "arc" => side * dir * 23 * tScale,
                "crane" => new Vector3(0, 0, dir * (9 + 10 * rng.Float())) * tScale,
                "drift" => side * dir * 7 * tScale + new Vector3(0, 0, 3 * rng.Gauss()),
                _ => Vector3.Zero,
            };
            a.Pos = s.Pose.Pos - delta / 2; b.Pos = s.Pose.Pos + delta / 2;
            if (move == "pan")
            {
                float pan = dir * (2 + rng.Float()) * tScale;
                a = CameraSolver.Aim(s.Pose.Pos, eye, s.Sx, s.Sy, s.Pose.Fov); b = a.Clone();
                a.Yaw -= pan / 2; b.Yaw += pan / 2;
            }
            else
            {
                // Re-aim only at the two keys: an arc pans the same way, a push keeps the face where it was.
                a = CameraSolver.Aim(a.Pos, eye, s.Sx, s.Sy, s.Pose.Fov);
                b = CameraSolver.Aim(b.Pos, eye, s.Sx, s.Sy, s.Pose.Fov);
            }
            var bodies = bodiesAt(t1);
            if (!solver.Valid(a, s.Subject, s.Partner, s.Type, bodies, out _) || !solver.Valid(b, s.Subject, s.Partner, s.Type, bodies, out _))
            { a = s.Pose.Clone(); b = s.Pose.Clone(); shot.Move = "static"; }
        }
        if (shot.Move == "static")
        {
            shot.Keys.Add(Key(t0, s.Pose));
        }
        else
        {
            // The track runs past both cuts (BioWare: 57% start before the shot, 76% end after it).
            float ext = 0.2f * dur;
            shot.Keys.Add(Key(t0 - ext, Extrapolate(a, b, -ext / dur)));
            shot.Keys.Add(Key(t1 + ext, Extrapolate(a, b, 1 + ext / dur)));
        }
        shot.Fov = shot.FovEnd = s.Pose.Fov;
        return shot;

        string Pick(params (string K, float W)[] opts) => opts[rng.Weighted(opts.Select(o => o.W).ToList())].K;
    }

    /// <summary>Pose a fraction f along a -> b, extended linearly outside [0, 1].</summary>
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

    /// <summary>The previous line's last shot running on: the same curve, its times shifted into this node.</summary>
    ShotPlan HeldShot(FlowState st, float t0, float t1)
    {
        var p = st.EndShot;
        var shot = new ShotPlan
        {
            Start = t0, End = t1, Subject = p.Subject, Type = p.Type, Size = p.Size, Setup = p.Setup, Move = p.Move, Screen = p.Screen,
            Fov = p.Fov, FovEnd = p.FovEnd,
        };
        shot.Keys = st.EndKeys.Select(k => new CamKey { T = MathF.Round(k.T - st.EndLength, 3), Pos = k.Pos, Rot = k.Rot, Fov = k.Fov }).ToList();
        if (shot.Keys.Count > 1 && shot.Keys[^1].T < t0 + 0.05f) shot.Keys = [shot.Keys[^1]]; // the move has finished: hold its end
        if (shot.Keys.Count == 1) shot.Keys[0].T = t0;
        return shot;
    }

    void FinishDof(NodePlan np, Func<float, Bodies> bodiesAt)
    {
        foreach (var s in np.Shots)
        {
            if (!style.Dof.TryGetValue(s.Size, out var d) && !style.Dof.TryGetValue("any", out d)) continue;
            if (d.Enabled < 0.5f) continue;
            var k = s.Keys[0];
            float focus = Vector3.Distance(V(k.Pos), bodiesAt(s.Start).Eye(s.Subject));
            np.Dof.Add(new DofKey
            {
                T = s.Start, Focus = MathF.Round(focus, 1), Inner = MathF.Round(focus * Nz(d.InnerRatio, 0.25f), 1), Blur = Nz(d.BlurKernel, 2),
                Falloff = Nz(d.Falloff, 1), MaxNear = Nz(d.MaxNear, 1), MaxFar = Nz(d.MaxFar, 1),
            });
        }
    }
}
