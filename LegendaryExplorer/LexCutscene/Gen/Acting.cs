using System.Numerics;
using System.Text.RegularExpressions;
using LexCutscene.Dialogue;
using LexCutscene.Util;

namespace LexCutscene.Gen;

static class Acting
{
    public static IEnumerable<(NodePlan Before, NodePlan After)> Edges(Plan plan, DialogueDoc doc)
    {
        var byId = plan.Nodes.ToDictionary(n => n.Id);
        foreach (var n in plan.Nodes.Where(n => !n.Keep && n.Shots.Count > 0))
        {
            var pending = new Queue<string>(doc.Node(n.Id)?.Next ?? []);
            var seen = new HashSet<string> { n.Id };
            while (pending.TryDequeue(out var next))
            {
                if (!seen.Add(next) || !byId.TryGetValue(next, out var p)) continue;
                if (!p.Keep && !p.IsWheelHub && p.Shots.Count > 0) yield return (n, p);
                else if (p.Length <= .05f || p.IsWheelHub)
                    foreach (string id in doc.Node(next)?.Next ?? []) pending.Enqueue(id);
            }
        }
    }

    public static bool DialogueKey(GestureKey g) => !g.Pose && g.Why is not ("walk" or "turn" or "walk_settle" or "action");
    static bool Tilt(GestureKey g) => g.Anim.Contains("HeadTilt", StringComparison.OrdinalIgnoreCase);
    static bool Negative(string text) => Regex.IsMatch(text ?? "", @"\b(no|never|can't|don't|won't|not|nothing|isn't)\b", RegexOptions.IgnoreCase);

    public static IEnumerable<(NodePlan Node, string Actor, GestureKey Key, string Reason)> Problems(Plan plan, DialogueDoc doc)
    {
        foreach (var n in plan.Nodes.Where(n => !n.Keep && n.Moment == null))
            foreach (var (actor, g) in n.Gestures)
                foreach (var k in g.Keys.Where(DialogueKey))
                {
                    var m = AnimCatalog.Get(k.Set, k.Anim);
                    if (m == null) continue;
                    bool nod = m.NodCycles > 0 || k.Anim.Contains("Nod", StringComparison.OrdinalIgnoreCase);
                    if (nod && !k.Anim.Contains("Nod", StringComparison.OrdinalIgnoreCase) && m.HeadPitchRange * k.Weight >= 9)
                        yield return (n, actor, k, "secondary nod in " + k.Anim);
                    if (m.HeadRollRange * k.Weight >= 10 && m.Reversals >= 2)
                        yield return (n, actor, k, "sideways head reversals in " + k.Anim);
                    if (actor != n.Speaker && (nod || Tilt(k)) && (Negative(n.Text) || n.Text?.Contains('?') == true || n.Mood == "sad"))
                        yield return (n, actor, k, "review listener agreement during a question, negative or vulnerable line");
                    if (actor == n.Speaker && nod && n.Text?.Contains('?') == true) yield return (n, actor, k, "nod on a question");
                    if (m.PeakHeadSpeed * k.Weight * k.Rate > 100 || m.Reversals >= 3 && k.Weight > .5f)
                        yield return (n, actor, k, "rapid head movement inside " + k.Anim);
                }
        foreach (var (a, b) in Edges(plan, doc))
            foreach (var (actor, g) in a.Gestures)
            {
                if (a.Moment != null || b.Moment != null || !b.Gestures.TryGetValue(actor, out var next)) continue;
                var x = g.Keys.LastOrDefault(DialogueKey);
                var y = next.Keys.FirstOrDefault(DialogueKey);
                if (x == null || y == null) continue;
                if (x.Anim == y.Anim || Tilt(x) && Tilt(y))
                    yield return (b, actor, y, $"{a.Id} to {b.Id} repeats or reverses {x.Anim} with {y.Anim}");
            }
    }

    public static void Restrain(Plan plan, DialogueDoc doc)
    {
        foreach (var issue in Problems(plan, doc).ToList().DistinctBy(x => x.Key))
        {
            var (n, actor, k, reason) = issue;
            if (k.Why?.StartsWith("directed") == true) continue;
            if (actor != n.Speaker || reason.Contains("repeats") || reason.Contains("question"))
                n.Gestures[actor].Keys.Remove(k);
            else { k.Rate = Math.Min(.73f, k.Rate); k.Weight = Math.Min(.35f, k.Weight); }
            n.Notes.Add($"Adjusted {actor} {k.Anim}: {reason}");
        }
    }

    public static float Score(AnimMeta m, string description)
    {
        string query = description.ToLowerInvariant();
        float score = 0;
        bool Wants(string pattern) => Regex.IsMatch(query, pattern);
        if (Wants("listen|speaker|romantic|tender|quiet|gentle|restrained|subtle|vulnerable"))
        {
            if (Regex.IsMatch(m.Set + "." + m.Anim, "death|dead|eyenoise|injur|wound|ragdoll|combat|cover|rifle|weapon|desk|pistol|drunk|seated|sitdown", RegexOptions.IgnoreCase)) return -1;
            if (m.Set.Contains("_DL_")) score += 1;
            if (m.Anim.Contains("Eyes_") && !Wants("eye|gaze|glance")) score -= 4;
            if (m.Anim.Contains("Look") && !Wants("look|glance|turn")) score -= 1.5f;
            if (m.Anim.Contains("Idle") && !Wants("idle|still")) score -= 2;
            if (m.CorpusCount > 0) score += .12f * MathF.Log(1 + m.CorpusCount);
        }
        if (Wants("no nod|without nod") && (m.NodCycles > 0 || m.Anim.Contains("Nod", StringComparison.OrdinalIgnoreCase))) return -1;
        if (Wants("no tilt|no sideways") && m.HeadRollRange > 7) return -1;
        if (Wants("subtle|gentle|restrained|quiet")) score += 2 / (1 + m.ArmEnergy / 20 + m.PeakHeadSpeed / 80);
        if (Wants("affection|warm|romantic|tender")) score += m.TopMoods.Any(t => t is "warm" or "tender") || Regex.IsMatch(m.Anim, "Attract|Flirt|Kiss|Hug", RegexOptions.IgnoreCase) ? 2 : 0;
        if (Wants("hesita|uncertain|vulnerable|sad")) score += m.HeadLookDown > 4 || m.TopMoods.Contains("sad") ? 1.5f : 0;
        if (Wants("minimal head|still head|no nod|calm")) score += 3 / (1 + (m.HeadPitchRange + m.HeadYawRange + m.HeadRollRange) / 12);
        if (Wants("stationary|feet|in place")) score += m.IsInPlace ? 2 / (1 + m.Drift / 3) : -10;
        if (Wants("listener|listen")) score += m.CorpusListener / (float)Math.Max(1, m.CorpusCount);
        foreach (var token in Regex.Split(query, @"[\s,]+").Where(t => t.Length > 2))
            if (m.Anim.Contains(token, StringComparison.OrdinalIgnoreCase) || m.Tags.Contains(token)) score += 1;
        return score;
    }

    public static void Measure(AnimMeta m, float[] pitch, float[] yaw, float[] roll)
    {
        float step = Math.Max(.001f, m.Length / (pitch.Length - 1));
        m.EndPitch = pitch[^1]; m.EndYawDelta = yaw[^1]; m.EndRoll = roll[^1];
        m.PeakPitch = pitch.MaxBy(Math.Abs); m.PeakYaw = yaw.MaxBy(Math.Abs); m.PeakRoll = roll.MaxBy(Math.Abs);
        var last = Vector3.Zero;
        for (int i = 1; i < pitch.Length; i++)
        {
            var d = new Vector3(pitch[i] - pitch[i - 1], yaw[i] - yaw[i - 1], roll[i] - roll[i - 1]);
            m.PeakHeadSpeed = Math.Max(m.PeakHeadSpeed, d.Length() / step);
            if (d.Length() / step < 20 || d.Length() < .6f) continue;
            if (Vector3.Dot(d, last) < -.5f * d.Length() * last.Length()) m.Reversals++;
            last = d;
        }
        m.PeakHeadSpeed = MathF.Round(m.PeakHeadSpeed, 1);
    }
}
