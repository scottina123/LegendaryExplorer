using LexCutscene.Style;

namespace LexCutscene.Gen;

/// <summary>
/// Cine-AI-inspired sequence director profile combining BioWare's learned Markov editing matrices (StyleModel.Editing.Intra/Inter),
/// beat-level emotional intensity arcs, and selectable cinematography profiles (romance, dramatic, casual, default).
/// </summary>
sealed record DirectorProfile(
    string Name,
    float TwoBoost,
    float OtsBoost,
    float SingleBoost,
    int MaxConsecutiveSingles,
    float HoldBias,
    float CutThreshMult,
    float MotionMult,
    float MarkovBlend
);

static class DirectorStyle
{
    static readonly Dictionary<string, DirectorProfile> Profiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bioware_romance"] = new("bioware_romance", TwoBoost: 1.95f, OtsBoost: 1.40f, SingleBoost: 0.58f, MaxConsecutiveSingles: 1, HoldBias: 0.04f, CutThreshMult: 1.06f, MotionMult: 1.55f, MarkovBlend: 0.55f),
        ["bioware_dramatic"] = new("bioware_dramatic", TwoBoost: 1.25f, OtsBoost: 1.30f, SingleBoost: 1.00f, MaxConsecutiveSingles: 2, HoldBias: -0.05f, CutThreshMult: 0.90f, MotionMult: 1.40f, MarkovBlend: 0.65f),
        ["bioware_casual"] = new("bioware_casual", TwoBoost: 1.45f, OtsBoost: 1.25f, SingleBoost: 0.88f, MaxConsecutiveSingles: 2, HoldBias: 0.02f, CutThreshMult: 1.04f, MotionMult: 1.10f, MarkovBlend: 0.60f),
        ["bioware_default"] = new("bioware_default", TwoBoost: 1.35f, OtsBoost: 1.25f, SingleBoost: 0.92f, MaxConsecutiveSingles: 2, HoldBias: 0.00f, CutThreshMult: 1.00f, MotionMult: 1.25f, MarkovBlend: 0.60f),
    };

    public static DirectorProfile Resolve(Spec spec)
    {
        if (!string.IsNullOrWhiteSpace(spec?.Director))
        {
            string key = spec.Director.Trim().ToLowerInvariant();
            if (Profiles.TryGetValue(key, out var exact)) return exact;
            if (Profiles.TryGetValue("bioware_" + key, out var prefixed)) return prefixed;
        }
        if (spec == null) return Profiles["bioware_default"];
        if (spec.Moments.Any(m => m.Kind is "kiss" or "hug" or "embrace")) return Profiles["bioware_romance"];
        int rom = spec.Beats.Count(b => b.Mood is "tender" or "warm" && b.Intimacy is "close" or "intimate");
        int dram = spec.Beats.Count(b => b.Mood is "tense" or "angry" or "sad");
        int cas = spec.Beats.Count(b => b.Mood is "playful" or "neutral");
        if (rom > 0 && rom >= dram) return Profiles["bioware_romance"];
        if (dram > 0 && dram > cas) return Profiles["bioware_dramatic"];
        if (cas > 0) return Profiles["bioware_casual"];
        return Profiles["bioware_default"];
    }

    /// <summary>Computes a 0..1 emotional intensity value for a node inside its dramatic beat.</summary>
    public static float Intensity(Spec spec, BeatSpec beat, string nodeId, int indexInBeat, int beatLength, string mood, string intimacy)
    {
        float pos = beatLength <= 1 ? 0.5f : Math.Clamp(indexInBeat / (float)(beatLength - 1), 0f, 1f);
        float v = 0.22f + 0.36f * pos;
        v += mood switch
        {
            "angry" or "tense" => 0.24f,
            "tender" or "sad" => 0.18f,
            "warm" => 0.10f,
            _ => 0.0f,
        };
        v += intimacy switch
        {
            "intimate" => 0.22f,
            "close" => 0.12f,
            "personal" => 0.04f,
            _ => 0.0f,
        };
        if (spec?.Moments.Any(m => m.Node.Equals(nodeId, StringComparison.OrdinalIgnoreCase)) == true)
            v = MathF.Max(v, 0.92f);
        return Math.Clamp(v, 0f, 1f);
    }

    /// <summary>
    /// BioWare corpus Markov transition multiplier for transitioning from prevState to nextState
    /// (Shots.State(role, type, size), e.g. "speaker:ots:MCU" -> "listener:two:MS").
    /// Smoothly blends corpus transition likelihood with 1.0 so BioWare editing grammar guides cuts without freezing variety.
    /// </summary>
    public static float MarkovMultiplier(StyleModel style, DirectorProfile profile, string prevState, string nextState, bool intraNode)
    {
        if (style?.Editing == null || string.IsNullOrEmpty(nextState)) return 1f;
        var table = string.IsNullOrEmpty(prevState)
            ? null
            : (intraNode ? style.Editing.Intra : style.Editing.Inter);

        Dictionary<string, int> row = null;
        if (table != null && !string.IsNullOrEmpty(prevState))
            table.TryGetValue(prevState, out row);
        if (row == null || row.Count == 0)
            row = style.Editing.States;
        if (row == null || row.Count == 0) return 1f;

        float total = 0;
        foreach (var kv in row) total += kv.Value;
        if (total < 10) return 1f;

        float count = row.GetValueOrDefault(nextState, 0);
        float avg = total / MathF.Max(1, row.Count);
        float ratio = (count + avg * 0.35f) / (avg * 1.35f);
        float clamped = Math.Clamp(MathF.Pow(ratio, 0.55f), 0.48f, 2.25f);
        return 1f + (clamped - 1f) * profile.MarkovBlend;
    }

    /// <summary>Intensity-arc preference multiplier for shot size and setup class.</summary>
    public static float ArcMultiplier(DirectorProfile profile, float intensity, bool opening, string cls, string size)
    {
        float m = cls switch
        {
            "two" or "wide" => profile.TwoBoost,
            "ots" => profile.OtsBoost,
            _ => profile.SingleBoost,
        };
        if (opening || intensity < 0.34f)
        {
            if (cls is "two" or "wide") m *= 1.35f;
            if (size is "MS" or "MWS" or "MCU") m *= 1.15f;
            if (size is "ECU" or "CU") m *= 0.72f;
        }
        else if (intensity >= 0.72f)
        {
            if (size is "CU" or "MCU") m *= 1.28f;
            if (cls == "wide") m *= 0.45f;
            if (profile.Name == "bioware_romance" && cls == "two") m *= 1.22f;
        }
        return m;
    }
}
