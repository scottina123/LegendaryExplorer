using System.Text;

namespace LexCutscene.Gen;

/// <summary>Beat sheet the agent reads to judge a plan without opening the JSON.</summary>
static class PlanReport
{
    public static string Write(Plan p)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {p.Conversation}  seed {p.Seed}  stage {p.StageTag}");
        foreach (var (name, m) in p.Marks) sb.AppendLine($"mark {name,-14} {m.Pos[0]:0},{m.Pos[1]:0},{m.Pos[2]:0}  yaw {m.Yaw:0}  bone {m.Bone}");
        foreach (var note in p.Notes) sb.AppendLine("note: " + note);
        if (p.Pacing is { } pacing)
        {
            sb.AppendLine($"Camera pacing · {pacing.Issues.Count} for review");
            if (pacing.SkippedNodes.Count > 0)
                sb.AppendLine($"  Assumed skipped during playback: {string.Join(", ", pacing.SkippedNodes)}");
            foreach (var issue in pacing.Issues) sb.AppendLine("  ! " + issue.Reason);
        }
        var unreachable = p.Nodes.Where(n => n.Keep && n.Notes.Any(x => x.StartsWith("unreachable"))).Select(n => n.Id).ToList();
        if (unreachable.Count > 0) sb.AppendLine($"left as is (no start node leads there): {string.Join(" ", unreachable)}");
        int beat = -1;
        foreach (var n in p.Nodes.Where(n => !unreachable.Contains(n.Id)))
        {
            if (n.Beat != beat) { beat = n.Beat; sb.AppendLine($"\n## beat {beat}"); }
            if (n.Keep) { sb.AppendLine($"{n.Id,-5} {(n.Notes.Count > 0 ? n.Notes[0] : "kept as it is")}"); continue; }
            string text = n.Text is { Length: > 70 } t ? t[..69] + "…" : n.Text;
            sb.AppendLine($"{n.Id,-5} {n.Speaker} -> {n.Listener}  {n.Length:0.0}s  {n.Mood}{(n.CreateMatinee ? "  [new matinee]" : "")}  \"{text}\"");
            foreach (var s in n.Shots)
                sb.AppendLine($"      {s.Start,5:0.0}-{s.End,-5:0.0} {s.Size,-3} {s.Type,-6} on {s.Subject,-14} {s.Move}{(s.Held ? " (held from previous line)" : "")}{(s.Reused ? " (same setup as before)" : "")}  fov {s.Fov:0}{(MathF.Abs(s.FovEnd - s.Fov) > 0.5f ? $"->{s.FovEnd:0}" : "")}");
            foreach (var (actor, g) in n.Gestures)
            {
                var parts = new List<string>();
                if (g.StartPoseSet != null) parts.Add($"idle {g.StartPoseAnim}@{g.StartPoseOffset:0.0}");
                parts.AddRange(g.Keys.Select(k => $"{k.T:0.0} {(k.TransAnim != null ? k.TransAnim + " -> " : "")}{k.Anim}{(k.Why != null ? $" [{k.Why}]" : "")}"));
                if (parts.Count > 0) sb.AppendLine($"      {actor}: {string.Join(", ", parts)}");
            }
            if (n.Fade != null) sb.AppendLine($"      fade to black {n.Fade[0]:0.0}-{n.Fade[1]:0.0}s, then black screen on");
            if (n.Novelty != null) sb.AppendLine($"      novelty {n.Novelty.Distance:0.00} (nearest BioWare node: {n.Novelty.Nearest})");
            foreach (var note in n.Notes) sb.AppendLine("      ! " + note);
        }
        return sb.ToString();
    }
}
