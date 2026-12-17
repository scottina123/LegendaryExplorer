using System.Numerics;
using LexCutscene.Level;
using LexCutscene.Style;
using LexCutscene.Util;

namespace LexCutscene.Gen;

sealed class Pose
{
    public Vector3 Pos; public float Roll, Pitch, Yaw, Fov;
    public Pose Clone() => (Pose)MemberwiseClone();
}

/// <summary>Where the actors are at a moment: eyes and pawn origins by tag.</summary>
sealed class Bodies
{
    public Dictionary<string, (Vector3 Origin, Vector3 Eye)> At = new();
    public Dictionary<string, float> Yaw = new();   // facing, when known
    public Vector3 Eye(string tag) => At[tag].Eye;
}

/// <summary>A solved camera setup for a shot.</summary>
sealed class Setup
{
    public string Key;               // state + subject (for reuse)
    public Pose Start, End;          // End == null: static
    public FramingSample Sample;
    public bool Mirrored;
    public int Profile = -1;
    public float Sx, Sy;             // subject composition kept through moves
    public string Move = "static";
}

/// <summary>Turns BioWare framing samples into cameras for these actors in this level.</summary>
sealed class CameraSolver(Geometry geo, StyleModel style, Rng rng)
{
    public int Attempts, Rejected;
    readonly Dictionary<string, int> reasons = new();
    public IReadOnlyDictionary<string, int> Reasons => reasons;

    /// <summary>
    /// Finds a valid setup for (role, type, size) on subject vs partner, on the required side of the action line
    /// (side +1/-1 relative to the canonical pair lineA->lineB; 0 = either).
    /// </summary>
    public Setup Solve(string role, string type, string size, string mood, string subject, string partner, string lineA, int side,
                       Func<float, Bodies> bodiesAt, float t0, float t1, bool allowMove, HashSet<int> recentConvs = null,
                       bool mustMove = false, Func<string, bool> moveOk = null)
    {
        var b0 = bodiesAt(t0);
        Vector3 eS = b0.Eye(subject), eP = b0.Eye(partner);
        float D = MathX.FlatDist(eS, eP);
        var pool = style.Framing.Where(f => f.Role == role && f.Type == type && f.Size == size && Plausible(f)).ToList();
        if (pool.Count == 0) return null;
        // Weight: same mood x2, similar actor spacing for shots that frame both people.
        var weights = pool.Select(f =>
        {
            float w = f.Mood == mood ? 2f : Mood.Family(f.Mood) == Mood.Family(mood) ? 1.4f : 1f;
            if (type != "single") w *= MathF.Exp(-MathF.Abs(f.D - D) / 45f);
            if (recentConvs != null && recentConvs.Contains(f.Conv)) w *= 0.5f; // spread sources: never lean on one BioWare scene
            return w;
        }).ToList();

        float dur = t1 - t0;
        for (int attempt = 0; attempt < 60; attempt++)
        {
            Attempts++;
            var f = pool[rng.Weighted(weights)];
            // Mirror so the camera lands on the required side of the line.
            int canonical = MathF.Sign(f.Side) * (subject == lineA ? 1 : -1);
            bool mirror = side != 0 && canonical != 0 && canonical != side;
            int m = mirror ? -1 : 1;
            Vector3 u = MathX.Flat(eP - eS); if (u.LengthSquared() < 1) continue; u = Vector3.Normalize(u);
            Vector3 v = new(-u.Y, u.X, 0);
            // Small jitter: a framing is a starting point, not a coordinate to copy.
            float jit = 1 + rng.Gauss() * 0.04f;
            Vector3 cam = eS + f.Fwd * jit * u + m * f.Side * jit * v + new Vector3(0, 0, f.Up * jit);
            float sx = m * f.Sx, sy = f.Sy;
            float fov = Math.Clamp(f.Fov + rng.Gauss() * 1.5f, Limits.FovLo, Limits.FovHi);
            var start = Aim(cam, eS, sx, sy, fov);
            if (!Valid(start, subject, partner, type, b0, out string why)) { Reject(why); continue; }

            var setup = new Setup { Key = Shots.State(role, type, size) + "@" + subject, Start = start, Sample = f, Mirrored = mirror, Sx = sx, Sy = sy };
            if (allowMove) TryMove(setup, subject, partner, type, bodiesAt, t0, t1, m, dur, mustMove, moveOk);
            if (mustMove && setup.End == null) { Reject("no valid move"); continue; }
            if (!ValidOverTime(setup, subject, partner, type, bodiesAt, t0, t1, out why)) { Reject("over time: " + why); continue; }
            return setup;
        }
        return null;
    }

    /// <summary>
    /// Drops mis-measured corpus framings (actor not where the corpus assumed: sitting, leaning, wrong eye height):
    /// the head must fit the frame for MCU and wider; close-ups may crop the top of the head, never the eyes.
    /// </summary>
    static bool Plausible(FramingSample f)
    {
        float h = MathX.FrameHeight(f.Fov, MathF.Max(1, f.Dist));
        float top = f.Sy + 2 * 13 / h, chin = f.Sy - 2 * 15 / h;
        return f.Size switch
        {
            "ECU" => f.Sy is >= -0.35f and <= 0.6f, // lower tail: mostly eye-height mis-measures, reads as the top of a head
            "CU" => f.Sy is > -0.45f and < 0.62f && top <= 1.25f && chin >= -1.05f,
            _ => f.Sy is > -0.3f and < 0.8f && top <= 0.98f,
        } && MathF.Abs(f.Sx) <= 0.85f;
    }

    void Reject(string why) { Rejected++; reasons[why] = reasons.GetValueOrDefault(why) + 1; }

    /// <summary>Decides whether the shot moves (BioWare's move rate for this size and length) and builds the move.</summary>
    void TryMove(Setup s, string subject, string partner, string type, Func<float, Bodies> bodiesAt, float t0, float t1, int m, float dur,
                 bool mustMove = false, Func<string, bool> moveOk = null)
    {
        string key = $"{s.Sample.Size}|{Shots.Bin(style.Motion.DurationBins, dur)}";
        float rate = style.Motion.MoveRate.GetValueOrDefault(key, 0.3f);
        if (dur < 1.2f || !mustMove && !rng.Chance(rate)) return;
        // The move: this sample's own move when it had one, else one from a moving sample of the same size and type.
        bool Fits(FramingSample f) => f.Delta != null && (moveOk == null || moveOk(f.Move ?? ""));
        var src = Fits(s.Sample) ? s.Sample
            : style.Framing.Where(f => Fits(f) && f.Size == s.Sample.Size && f.Type == s.Sample.Type).OrderBy(_ => rng.Next()).FirstOrDefault();
        if (src == null) return;
        float scale = Math.Clamp(dur / Math.Max(0.5f, src.Dur), 0.5f, 1.25f);
        var lin = style.Metrics.GetValueOrDefault("cameraLinearSpeed");
        var b0 = bodiesAt(t0);
        Vector3 eS = b0.Eye(subject);
        for (int tries = 0; tries < 3; tries++, scale *= 0.5f)
        {
            float dDist = src.Delta[0] * scale, dAz = src.Delta[1] * scale, dH = src.Delta[2] * scale, dFov = src.Delta[5] * scale;
            var (dh, bearing, h) = Cyl(s.Start.Pos, eS);
            float horizShare = dh / Math.Max(1, Vector3.Distance(s.Start.Pos, eS));
            float dhEnd = Math.Max(45, dh + dDist * horizShare);
            float bearingEnd = bearing - m * dAz;
            float hEnd = h + dH;
            var b1 = bodiesAt(t1);
            Vector3 eS1 = b1.Eye(subject);
            Vector3 camEnd = eS1 + MathX.Dir(bearingEnd) * dhEnd + new Vector3(0, 0, hEnd);
            float speed = Vector3.Distance(camEnd, s.Start.Pos) / dur;
            if (lin != null && lin.N > 0 && speed > lin.P95) continue;
            var end = Aim(camEnd, eS1, s.Sx, s.Sy, Math.Clamp(s.Start.Fov + dFov, Limits.FovLo, Limits.FovHi));
            if (!Valid(end, subject, partner, type, b1, out _)) continue;
            s.End = end;
            s.Move = src.Move;
            s.Profile = rng.Weighted(style.Motion.ProfileWeights);
            return;
        }
    }

    /// <summary>Camera pose at time t of the shot (moves follow a BioWare progress profile, always re-aimed on the subject).</summary>
    public Pose PoseAt(Setup s, string subject, Func<float, Bodies> bodiesAt, float t0, float t1, float t)
    {
        var eye = bodiesAt(t).Eye(subject);
        if (s.End == null)
        {
            // Static camera; if the subject moves (walks) the camera pans with them.
            return Aim(s.Start.Pos, eye, s.Sx, s.Sy, s.Start.Fov);
        }
        float a = Math.Clamp((t - t0) / Math.Max(0.01f, t1 - t0), 0, 1);
        float p = Progress(s.Profile, a);
        var e0 = bodiesAt(t0).Eye(subject); var e1 = bodiesAt(t1).Eye(subject);
        var (dh0, b0, h0) = Cyl(s.Start.Pos, e0);
        var (dh1, b1, h1) = Cyl(s.End.Pos, e1);
        float bearing = b0 + MathX.Wrap(b1 - b0) * p;
        Vector3 cam = eye + MathX.Dir(bearing) * MathX.Lerp(dh0, dh1, p) + new Vector3(0, 0, MathX.Lerp(h0, h1, p));
        return Aim(cam, eye, s.Sx, s.Sy, MathX.Lerp(s.Start.Fov, s.End.Fov, p));
    }

    public float Progress(int profile, float a)
    {
        if (profile < 0 || profile >= style.Motion.Profiles.Count) return MathX.SmoothStep(a);
        var prof = style.Motion.Profiles[profile];
        float x = a * (prof.Length - 1); int i = Math.Min(prof.Length - 2, (int)x);
        return MathX.Lerp(prof[i], prof[i + 1], x - i);
    }

    static (float Dh, float Bearing, float H) Cyl(Vector3 cam, Vector3 eye) =>
        (MathX.FlatDist(cam, eye), MathX.YawOf(cam - eye), cam.Z - eye.Z);

    /// <summary>Camera at 'cam' turned so 'target' sits at screen (sx, sy).</summary>
    public static Pose Aim(Vector3 cam, Vector3 target, float sx, float sy, float fov)
    {
        Vector3 d = target - cam;
        float yaw0 = MathX.YawOf(d), pitch0 = MathF.Atan2(d.Z, MathF.Sqrt(d.X * d.X + d.Y * d.Y)) * MathX.Deg;
        float th = MathF.Tan(fov * MathX.Rad / 2), tv = th * 9f / 16f;
        return new Pose { Pos = cam, Yaw = MathX.Wrap(yaw0 - MathF.Atan(sx * th) * MathX.Deg), Pitch = pitch0 - MathF.Atan(sy * tv) * MathX.Deg, Fov = fov };
    }

    public bool ValidOverTime(Setup s, string subject, string partner, string type, Func<float, Bodies> bodiesAt, float t0, float t1, out string why)
    {
        why = null;
        // Every 0.25 s like the checker (a walker crosses the frame between coarser samples), plus the last frame.
        for (float t = t0; ; t += 0.25f)
        {
            bool last = t >= t1 - 0.05f;
            if (last) t = t1 - 0.05f;
            var pose = PoseAt(s, subject, bodiesAt, t0, t1, Math.Max(t0, t));
            if (!Valid(pose, subject, partner, type, bodiesAt(Math.Max(t0, t)), out why)) return false;
            if (last) return true;
        }
    }

    (float PitchLo, float PitchHi, float FovLo, float FovHi)? limits;

    /// <summary>BioWare's camera pitch and FOV range (1st-99th percentile of every measured framing).</summary>
    (float PitchLo, float PitchHi, float FovLo, float FovHi) Limits
    {
        get
        {
            if (limits is { } l) return l;
            var pitch = style.Framing.Select(f => f.Pitch).Order().ToList();
            var fov = style.Framing.Select(f => f.Fov).Order().ToList();
            float P(List<float> v, float q, float fallback) => v.Count == 0 ? fallback : v[Math.Clamp((int)(q * v.Count), 0, v.Count - 1)];
            limits = (P(pitch, 0.01f, -30), P(pitch, 0.99f, 25), P(fov, 0.01f, 15), P(fov, 0.99f, 60));
            return limits.Value;
        }
    }

    /// <summary>Hard rules: in free space, sees the subject's face, not inside or blocked by anyone, composition holds.</summary>
    public bool Valid(Pose p, string subject, string partner, string type, Bodies bodies, out string why, bool allowTurning = false)
    {
        why = null;
        // A static camera that a walker passes under or beside would pitch and spin; BioWare never frames like that.
        if (p.Pitch < Limits.PitchLo - 3 || p.Pitch > Limits.PitchHi + 3) { why = "camera pitch outside BioWare's range"; return false; }
        Vector3 eS = bodies.Eye(subject);
        if (geo != null)
        {
            if (geo.CameraClearance(p.Pos) < 18) { why = "camera inside or against geometry"; return false; }
            if (!geo.LineOfSight(p.Pos, eS)) { why = "wall between camera and face"; return false; }
            if (!geo.LineOfSight(p.Pos, eS - new Vector3(0, 0, 45))) { why = "wall across the subject's chest"; return false; }
        }
        var sScr = MathX.Project(p.Pos, p.Pitch, p.Yaw, p.Fov, eS);
        if (sScr is not { } s || MathF.Abs(s.X) > 0.85f || s.Y < -0.6f || s.Y > 0.9f) { why = "subject out of frame"; return false; }
        float dS = Vector3.Distance(p.Pos, eS);
        // Keep BioWare-accurate headroom so hair/scalp are never clipped on CU/MCU/MS/two-shots.
        float frameH = MathX.FrameHeight(p.Fov, dS);
        float maxCrownY = frameH >= 48f ? 0.93f : frameH >= 38f ? 0.98f : 1.15f;
        if (MathX.Project(p.Pos, p.Pitch, p.Yaw, p.Fov, eS + new Vector3(0, 0, 16.5f)) is { } sTop && sTop.Y > maxCrownY)
        { why = "subject's head cropped at top"; return false; }
        // The face must point at the camera: BioWare singles and over-the-shoulders sit within ~80 degrees of the face.
        // During a walk + 180-degree turn, a walking actor transiently passes through side/rear angles while the camera tracks them.
        if (bodies.Yaw.TryGetValue(subject, out float faceYaw))
        {
            float az = MathF.Abs(MathX.Wrap(faceYaw - MathX.YawOf(p.Pos - eS)));
            float maxAz = allowTurning ? 165f : (type == "two" ? 110f : 80f);
            if (az > maxAz) { why = "subject's face turned away from the camera"; return false; }
        }
        float th = MathF.Tan(p.Fov * MathX.Rad / 2);
        foreach (var (tag, (origin, eye)) in bodies.At)
        {
            float horiz = MathX.FlatDist(p.Pos, origin);
            float eyeDist = Vector3.Distance(p.Pos, eye);
            bool inBodyZ = p.Pos.Z > origin.Z - 90 && p.Pos.Z < eye.Z + 35;
            // Generous clearance accounts for near-clip plane, hair/armor volume, and idle/gesture sway.
            if (horiz < 68 && inBodyZ) { why = "camera too close to actor body"; return false; }
            if (eyeDist < 75) { why = "camera too close to actor head"; return false; }
            if (tag == subject) continue;
            // Non-subject actor clearance: generous protection against clipping through a partner's hair, shoulder, or face.
            // OTS cameras stay >= 175 cm from the foreground partner so even ME3's 170 cm wheel near-clip can never slice them.
            float minNonSubjHoriz = type == "ots" ? 175f : 112f;
            float minNonSubjEye = type == "ots" ? 178f : 118f;
            if (horiz < minNonSubjHoriz && inBodyZ) { why = "camera clips foreground partner"; return false; }
            if (eyeDist < minNonSubjEye) { why = "camera clips foreground partner's head"; return false; }
            // Another person between the camera and the subject's face or chest (head sphere, then the body column).
            foreach (var target in new[] { eS, eS - new Vector3(0, 0, 30) })
            {
                float dHead = MathX.SegmentPointDistance(p.Pos, target, eye, out float tHead);
                if (tHead < 0.97f && dHead < 22) { why = "another head covers the subject"; return false; }
                for (float h = -70; h <= eye.Z - origin.Z - 18; h += 12)
                {
                    float d = MathX.SegmentPointDistance(p.Pos, target, origin + new Vector3(0, 0, h), out float tb);
                    if (tb < 0.97f && d < 28) { why = "another body covers the subject"; return false; }
                }
            }
            // How much of the frame the other person fills when in front of the subject.
            Vector3 chest = eye - new Vector3(0, 0, 35);
            float dO = Vector3.Distance(p.Pos, chest);
            if (dO >= dS || MathX.Project(p.Pos, p.Pitch, p.Yaw, p.Fov, chest) is not { } o) continue;
            float radius = 28 / (Vector3.Dot(chest - p.Pos, MathX.Forward(p.Pitch, p.Yaw)) * th); // body half-width on screen
            if (type == "ots" && tag == partner)
            {
                float covered = MathF.Max(0, MathF.Min(1, o.X + radius) - MathF.Max(-1, o.X - radius)) / 2;
                if (covered > 0.42f) { why = "foreground shoulder fills the frame"; return false; }
                if (MathF.Abs(o.X - s.X) < radius + 0.16f) { why = "foreground shoulder over the subject's face"; return false; }
            }
            else if (type != "two" && MathF.Abs(o.X) - radius < 0.85f && o.Y > -1.4f)
            { why = "someone in the foreground of a single"; return false; }
        }
        if (partner != null && bodies.At.ContainsKey(partner))
        {
            Vector3 eP = bodies.Eye(partner);
            var pScr = MathX.Project(p.Pos, p.Pitch, p.Yaw, p.Fov, eP);
            switch (type)
            {
                case "two":
                    if (MathF.Abs(s.X) > 0.78f || pScr is not { } q || MathF.Abs(q.X) > 0.78f || q.Y < -0.7f || q.Y > 0.95f) { why = "two-shot loses the partner"; return false; }
                    // Both people whole: the partner's head must keep clean headroom.
                    if (MathX.Project(p.Pos, p.Pitch, p.Yaw, p.Fov, eP + new Vector3(0, 0, 16.5f)) is not { } top || top.Y > 0.94f) { why = "two-shot crops the partner's head"; return false; }
                    break;
                case "ots":
                    if (pScr is not { } o || MathF.Abs(o.X) > 1.35f || Vector3.Distance(p.Pos, eP) > dS) { why = "no foreground shoulder"; return false; }
                    break;
            }
        }
        return true;
    }
}
