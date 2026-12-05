using System.Text.RegularExpressions;

namespace LexCutscene.Style;

/// <summary>
/// Coarse mood of a line, from its text and stage direction. Used to condition every style statistic. The agent
/// gives moods per beat with the same labels, so a beat's mood and a BioWare line's mood are comparable.
/// </summary>
static class Mood
{
    public static readonly string[] All = ["neutral", "warm", "tender", "playful", "sad", "tense", "angry", "fear"];

    static readonly (string Mood, string[] Words)[] Lexicon =
    [
        ("tender", ["love", "kiss", "hold me", "hold you", "together", "stay with", "need you", "my heart", "beautiful", "tonight", "close to", "miss you", "lose you", "touch", "romantic", "flirt", "intimate", "softly", "gently", "embrace"]),
        ("warm", ["thank", "glad", "good to", "happy", "proud", "friend", "appreciate", "means a lot", "great", "nice", "welcome", "smile", "warmly", "fondly", "grateful", "trust you"]),
        ("playful", ["haha", "ha!", "joke", "funny", "kidding", "tease", "laugh", "smirk", "grin", "wink", "sarcastic", "amused", "chuckle", "cute", "show-off", "bet you", "wise guy"]),
        ("sad", ["sorry", "lost", "died", "dead", "death", "grief", "mourn", "hurt", "tears", "cry", "regret", "never see", "gone", "funeral", "sad", "miss them", "couldn't save", "my fault", "quietly"]),
        ("tense", ["worried", "careful", "problem", "wrong", "danger", "risk", "not sure", "what if", "trouble", "threat", "warn", "suspicious", "nervous", "concern", "hesitant", "uneasy", "serious"]),
        ("angry", ["damn", "hell", "shut up", "enough", "how dare", "idiot", "angry", "furious", "get out", "bastard", "stop it", "you'll pay", "glare", "shout", "yell", "snaps", "betray"]),
        ("fear", ["afraid", "scared", "terrified", "fear", "can't do this", "panic", "help me", "run!", "frightened", "trembl"]),
    ];

    public static string Classify(string text, string direction = null)
    {
        string t = ((direction ?? "") + " " + (text ?? "")).ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(t)) return "neutral";
        var scores = new Dictionary<string, float>();
        foreach (var (mood, words) in Lexicon)
            foreach (var w in words)
                if (t.Contains(w)) scores[mood] = scores.GetValueOrDefault(mood) + (direction != null && direction.ToLowerInvariant().Contains(w) ? 2 : 1);
        int bangs = Regex.Matches(text ?? "", "!").Count;
        if (bangs >= 2) scores["angry"] = scores.GetValueOrDefault("angry") + 0.5f;
        if (scores.Count == 0) return "neutral";
        return scores.OrderByDescending(k => k.Value).ThenBy(k => Array.IndexOf(All, k.Key)).First().Key;
    }

    /// <summary>Moods that share staging habits, for backing off when a mood has little data.</summary>
    public static string Family(string mood) => mood switch
    {
        "tender" or "warm" => "soft",
        "playful" => "light",
        "sad" or "fear" => "low",
        "tense" or "angry" => "hard",
        _ => "neutral",
    };
}
