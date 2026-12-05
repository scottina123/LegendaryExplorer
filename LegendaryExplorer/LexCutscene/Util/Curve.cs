namespace LexCutscene.Util;

/// <summary>
/// Unreal's interp curves as the game plays them: per-key modes, tangents set the way the editor's AutoSetTangents
/// does (cooked curves keep those stored tangents), and Hermite evaluation with tangents scaled by segment length.
/// Checked against the corpus: 98.5% of BioWare's stored camera tangent components match.
/// </summary>
static class Curve
{
    public const string Auto = "CIM_CurveAuto", Clamped = "CIM_CurveAutoClamped", Linear = "CIM_Linear", Constant = "CIM_Constant";

    /// <summary>Tangents per key (units per second). A constant key ends a run: no slope reaches across it.</summary>
    public static float[] Tangents(IReadOnlyList<float> t, IReadOnlyList<float> v, IReadOnlyList<string> modes)
    {
        int n = t.Count; var tan = new float[n];
        bool RunEnd(int i) => i == n - 1 || modes[i] == Constant;
        for (int i = 1; i < n - 1; i++)
        {
            if (modes[i] is not (Auto or Clamped)) continue;
            if (RunEnd(i - 1)) continue; // first key of a run: flat, like the curve's first key
            float slope = (v[i + 1] - v[i - 1]) / MathF.Max(1e-4f, t[i + 1] - t[i - 1]);
            if (modes[i] == Clamped)
            {
                float a = v[i] - v[i - 1], b = v[i + 1] - v[i];
                if (a >= 0 && b <= 0 || a <= 0 && b >= 0) slope = 0; // peak or dip: flat
                else
                {
                    // ClampFloatTangent: in the outer third of the neighbours' height range, blend toward the flatter
                    // neighbouring segment so the curve cannot overshoot.
                    const float third = 0.333f;
                    float s0 = a / MathF.Max(1e-4f, t[i] - t[i - 1]), s1 = b / MathF.Max(1e-4f, t[i + 1] - t[i]);
                    float alpha = a / (v[i + 1] - v[i - 1]);
                    bool rising = v[i + 1] - v[i - 1] > 0;
                    float c = slope;
                    if (alpha < third) { float lo = slope + (s0 - slope) * (1 - alpha / third); c = rising ? MathF.Min(c, lo) : MathF.Max(c, lo); }
                    if (alpha > 1 - third) { float hi = slope + (s1 - slope) * ((alpha - (1 - third)) / third); c = rising ? MathF.Min(c, hi) : MathF.Max(c, hi); }
                    slope = c;
                }
            }
            tan[i] = slope;
        }
        return tan;
    }

    /// <summary>Value at time x, exactly as FInterpCurve::Eval with the given tangents.</summary>
    public static float Eval(IReadOnlyList<float> t, IReadOnlyList<float> v, IReadOnlyList<string> modes, float[] tan, float x)
    {
        int n = t.Count;
        if (n == 0) return 0;
        if (n == 1 || x <= t[0]) return v[0];
        if (x >= t[n - 1]) return v[n - 1];
        int i = 0;
        while (i < n - 2 && x >= t[i + 1]) i++;
        float dt = t[i + 1] - t[i];
        if (dt <= 0) return v[i + 1];
        float a = (x - t[i]) / dt;
        switch (modes[i])
        {
            case Constant: return v[i];
            case Linear: return v[i] + (v[i + 1] - v[i]) * a;
            default:
                float a2 = a * a, a3 = a2 * a;
                return (2 * a3 - 3 * a2 + 1) * v[i] + (a3 - 2 * a2 + a) * tan[i] * dt + (a3 - a2) * tan[i + 1] * dt + (-2 * a3 + 3 * a2) * v[i + 1];
        }
    }

    /// <summary>A 3-component curve (position or rotation) with its tangents worked out once.</summary>
    public sealed class Vec3
    {
        readonly float[] t; readonly float[][] v = new float[3][]; readonly float[][] tan = new float[3][]; readonly string[] m;
        public Vec3(IReadOnlyList<float> times, IReadOnlyList<System.Numerics.Vector3> values, IReadOnlyList<string> modes)
        {
            t = times.ToArray(); m = modes.ToArray();
            v[0] = values.Select(p => p.X).ToArray(); v[1] = values.Select(p => p.Y).ToArray(); v[2] = values.Select(p => p.Z).ToArray();
            for (int c = 0; c < 3; c++) tan[c] = Tangents(t, v[c], m);
        }
        public System.Numerics.Vector3 Tangent(int i) => new(tan[0][i], tan[1][i], tan[2][i]);
        public System.Numerics.Vector3 At(float x) => new(Eval(t, v[0], m, tan[0], x), Eval(t, v[1], m, tan[1], x), Eval(t, v[2], m, tan[2], x));
    }
}
