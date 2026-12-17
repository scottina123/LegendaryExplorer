using System.Numerics;
using LexCutscene.Level;
using LexCutscene.Util;

namespace LexCutscene.Gen;

/// <summary>A plan re-evaluated in its level: where everyone and every camera is at any time (for check and preview).</summary>
sealed class Scene
{
    public Plan Plan; public Geometry Geo;
    readonly Dictionary<string, RootCurve> roots = new();

    public static Scene Load(Plan plan, bool geometry = true)
    {
        var s = new Scene { Plan = plan };
        if (geometry && plan.Spec?.Level is { Count: > 0 } level)
        {
            var marks = plan.Marks.Values.Select(m => new Vector3(m.Pos[0], m.Pos[1], m.Pos[2])).ToList();
            var centre = marks.Count > 0 ? marks.Aggregate(Vector3.Zero, (a, b) => a + b) / marks.Count : Vector3.Zero;
            s.Geo = Geometry.Load(level, centre, 1100, plan.Spec.Exclude.Select(GeoExclude.Parse));
        }
        return s;
    }

    public Bodies BodiesAt(NodePlan np, float t)
    {
        var b = new Bodies();
        foreach (var (actor, info) in Plan.Actors)
        {
            if (!np.ActorKeys.TryGetValue(actor, out var keys) || keys.Count == 0) continue;
            var k0 = keys[0];
            var walk = np.Gestures.TryGetValue(actor, out var g) ? g.Keys.FirstOrDefault(k => k.Why == "walk") : null;
            var turn = g?.Keys.FirstOrDefault(k => k.Why == "turn");
            var settle = g?.Keys.FirstOrDefault(k => k.Why is "turn" or "walk_settle");
            Vector3 o;
            float liveYaw = keys.LastOrDefault(k => k.T <= t + 1e-3f)?.Yaw ?? k0.Yaw;
            bool exitTurnWalk = walk != null && walk.Anim.Contains("ExitTurn", StringComparison.OrdinalIgnoreCase);

            if (exitTurnWalk)
            {
                float arrT = settle?.T ?? (keys.Count > 1 ? keys[1].T : np.Length);
                if (t < walk.T - 1e-3f)
                {
                    o = new(k0.Pos[0], k0.Pos[1], k0.Pos[2]);
                    liveYaw = k0.Yaw;
                }
                else if (t < arrT - 1e-3f)
                {
                    var kWalk = keys.LastOrDefault(k => k.T <= walk.T + 1e-3f) ?? k0;
                    o = new(kWalk.Pos[0], kWalk.Pos[1], kWalk.Pos[2]);
                    if (Root(walk.Set, walk.Anim) is { } c)
                    {
                        float ct = Math.Clamp((t - walk.T) * walk.Rate, 0f, c.Length);
                        ct = walk.Stride?.At(ct,walk.StartOffset) ?? ct;
                        o += MathX.Local(new Vector3(c.At(ct), 0), kWalk.Yaw);
                        liveYaw = MathX.Wrap(kWalk.Yaw + c.YawAt(ct));
                    }
                }
                else
                {
                    var kArr = keys.FirstOrDefault(k => k.T >= arrT - 1e-3f) ?? keys[^1];
                    o = new(kArr.Pos[0], kArr.Pos[1], kArr.Pos[2]);
                    var kEnd = keys[^1];
                    if (turn == null && kEnd.T > kArr.T + 1e-3f)
                    {
                        float u = Math.Clamp((t - kArr.T) / (kEnd.T - kArr.T), 0f, 1f);
                        liveYaw = MathX.Wrap(kArr.Yaw + MathX.Wrap(kEnd.Yaw - kArr.Yaw) * u);
                    }
                    else liveYaw = kArr.Yaw;
                    if (turn != null && Root(turn.TransSet ?? turn.Set, turn.TransAnim ?? turn.Anim) is { } tc)
                    {
                        float tt = (t - turn.T) * turn.Rate;
                        if (tt >= 0 && tt < tc.Length) liveYaw = MathX.Wrap(kArr.Yaw + tc.YawAt(tt));
                    }
                }
            }
            else if (walk != null && walk.T > 0.01f && t < walk.T - 1e-3f)
            {
                o = new(k0.Pos[0], k0.Pos[1], k0.Pos[2]);
                liveYaw = k0.Yaw;
            }
            else
            {
                var kBase = walk != null && walk.T > 0.01f
                    ? (keys.FirstOrDefault(k => k.T >= walk.T - 1e-3f) ?? k0)
                    : k0;
                o = new(kBase.Pos[0], kBase.Pos[1], kBase.Pos[2]);
                if (walk != null && Root(walk.Set, walk.Anim) is { } c)
                {
                    float ct = walk.StartOffset + Math.Max(0, t - walk.T) * walk.Rate;
                    ct = walk.Stride?.At(ct,walk.StartOffset) ?? ct;
                    if (ct < c.Length)
                    {
                        o += MathX.Local(new Vector3(c.At(ct), 0), kBase.Yaw);
                        liveYaw = MathX.Wrap(kBase.Yaw + c.YawAt(ct));
                    }
                }
                if (turn != null && t >= turn.T - 1e-3f && Root(turn.TransSet ?? turn.Set, turn.TransAnim ?? turn.Anim) is { } tc)
                {
                    var kTurn = keys.FirstOrDefault(k => k.T >= turn.T - 1e-3f) ?? keys[^1];
                    float tt = (t - turn.T) * turn.Rate;
                    if (tt < tc.Length) liveYaw = MathX.Wrap(kTurn.Yaw + tc.YawAt(tt));
                }
                if (walk == null && g != null && !string.IsNullOrEmpty(g.StartPoseSet) && !string.IsNullOrEmpty(g.StartPoseAnim)
                    && g.StartPoseAnim.Contains("HoldHand", StringComparison.OrdinalIgnoreCase)
                    && Root(g.StartPoseSet, g.StartPoseAnim) is { } pc)
                {
                    var off = pc.At(0);
                    if (off.Length() > 4f) o += MathX.Local(new Vector3(off, 0), liveYaw);
                }
            }
            b.At[actor] = (o, o + new Vector3(0, 0, info.Eye));
            b.Yaw[actor] = liveYaw;
        }
        return b;
    }

    RootCurve Root(string set, string anim)
    {
        string key = set + "." + anim;
        if (!roots.TryGetValue(key, out var c)) roots[key] = c = Clips.Root(set, anim);
        return c;
    }

    /// <summary>Camera of a shot at time t (keys are dense for moves, so linear interpolation is close to the game's curve).</summary>
    public static Pose CamAt(ShotPlan s, float t)
    {
        var keys = s.Keys;
        int i = 0;
        while (i < keys.Count - 1 && keys[i + 1].T <= t) i++;
        var a = keys[i];
        if (i == keys.Count - 1) return P(a);
        var b = keys[i + 1];
        float u = Math.Clamp((t - a.T) / Math.Max(1e-4f, b.T - a.T), 0, 1);
        return new Pose
        {
            Pos = Vector3.Lerp(new(a.Pos[0], a.Pos[1], a.Pos[2]), new(b.Pos[0], b.Pos[1], b.Pos[2]), u),
            Roll = a.Rot[0] + MathX.Wrap(b.Rot[0] - a.Rot[0]) * u,
            Pitch = MathX.Lerp(a.Rot[1], b.Rot[1], u), Yaw = a.Rot[2] + MathX.Wrap(b.Rot[2] - a.Rot[2]) * u, Fov = MathX.Lerp(a.Fov, b.Fov, u),
        };
        static Pose P(CamKey k) => new() { Pos = new(k.Pos[0], k.Pos[1], k.Pos[2]), Roll = k.Rot[0], Pitch = k.Rot[1], Yaw = k.Rot[2], Fov = k.Fov };
    }

    public static string Partner(NodePlan np, string subject) => subject == np.Speaker ? np.Listener : np.Speaker;
}
