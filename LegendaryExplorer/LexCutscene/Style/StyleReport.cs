using System.Text;

namespace LexCutscene.Style;

/// <summary>Readable summary of the learned style ("what BioWare style means in numbers").</summary>
static class StyleReport
{
    public static string Write(StyleModel m, string section = null)
    {
        var sb = new StringBuilder();
        bool Want(string s) => section == null || section == s;
        sb.AppendLine($"BioWare LE3 conversation style (built {m.BuiltUtc})");
        sb.AppendLine("counts: " + string.Join(", ", m.Counts.Select(k => $"{k.Key} {k.Value}")));

        if (Want("editing"))
        {
            var e = m.Editing;
            sb.AppendLine("\n## Editing");
            sb.AppendLine($"shot length (s): {P(m.Metrics.GetValueOrDefault("shotLength"))}; cuts per second in nodes that cut: {P(m.Metrics.GetValueOrDefault("cutsPerSecond"))}");
            sb.AppendLine($"next node opens on the previous camera: {e.HoldAcrossNodes:P0}; shots reusing an earlier setup in the same conversation: {e.SetupReuse:P0}; 180-degree line crossed between nodes: {e.LineCross:P0}");
            sb.AppendLine($"internal cuts: in a speech pause {e.GapCutRate:P0}, after the line ends {e.AfterSpeechCutRate:P0}, mid-phrase {1 - e.GapCutRate - e.AfterSpeechCutRate:P0}");
            foreach (var kind in new[] { "E", "R" })
            {
                sb.Append(kind == "E" ? "NPC lines" : "player lines").Append(", shots per node by length: ");
                for (int b = 0; b < e.LengthBins.Length; b++)
                {
                    if (!e.ShotCounts.TryGetValue($"{kind}|{b}", out var h)) continue;
                    float total = h.Sum(); float mean = total == 0 ? 0 : h.Select((c, i) => c * i).Sum() / total;
                    sb.Append($"<{e.LengthBins[b]:0.#}s {mean:0.0}; ");
                }
                sb.AppendLine();
            }
            sb.AppendLine("most common shots: " + string.Join(", ", e.States.OrderByDescending(k => k.Value).Take(10).Select(k => $"{k.Key} {k.Value}")));
            foreach (var (size, p) in e.ShotLength.OrderBy(k => Array.IndexOf(Shots.Sizes, k.Key))) sb.AppendLine($"  {size} length {P(p)}");
        }
        if (Want("framing"))
        {
            sb.AppendLine("\n## Framing");
            foreach (var g in m.Framing.GroupBy(f => (f.Role, f.Type)).OrderByDescending(g => g.Count()))
            {
                var list = g.ToList();
                sb.AppendLine($"{g.Key.Role} {g.Key.Type}: {list.Count} samples; size mix {string.Join(" ", list.GroupBy(f => f.Size).OrderByDescending(x => x.Count()).Select(x => $"{x.Key} {100f * x.Count() / list.Count:0}%"))}");
                sb.AppendLine($"   fov {P(Pct.Of(list.Select(f => f.Fov)))}; camera height above eyes {P(Pct.Of(list.Select(f => f.Up)))}; eyes on screen x {P(Pct.Of(list.Select(f => f.Sx)))} y {P(Pct.Of(list.Select(f => f.Sy)))}");
            }
        }
        if (Want("motion"))
        {
            sb.AppendLine("\n## Camera motion");
            sb.AppendLine($"speed cm/s {P(m.Metrics.GetValueOrDefault("cameraLinearSpeed"))}; turn deg/s {P(m.Metrics.GetValueOrDefault("cameraAngularSpeed"))}; fov change deg/s {P(m.Metrics.GetValueOrDefault("fovRate"))}");
            sb.AppendLine("share of shots that move (size | duration bin): " + string.Join(", ", m.Motion.MoveRate.OrderBy(k => k.Key).Select(k => $"{k.Key} {k.Value:P0}")));
            for (int i = 0; i < m.Motion.Profiles.Count; i++)
                sb.AppendLine($"  profile {i}: {m.Motion.ProfileWeights[i]:P0} of moves, typical {m.Motion.ProfileDurations[i]:0.0}s, progress at 25/50/75%: {m.Motion.Profiles[i][5]:0.00}/{m.Motion.Profiles[i][10]:0.00}/{m.Motion.Profiles[i][15]:0.00}");
        }
        if (Want("performance"))
        {
            var p = m.Performance;
            sb.AppendLine("\n## Performance");
            foreach (var (role, d) in p.Density) sb.AppendLine($"{role} gestures per second {P(d)}; gap between gestures {P(m.Metrics.GetValueOrDefault($"gestureInterval.{role}"))}");
            sb.AppendLine($"speaker gestures within 0.5 s of a stressed beat: {p.StressAligned:P0}; onset vs stress {P(Pct.Of(p.StressOffsets))}");
            sb.AppendLine("listener gestures at all, by mood: " + string.Join(", ", p.ListenerGestureRate.Select(k => $"{k.Key} {k.Value:P0}")));
            sb.AppendLine("most used clips: " + string.Join(", ", p.Clips.Where(c => c.Value.Pose == 0).OrderByDescending(c => c.Value.Count).Take(15).Select(c => $"{c.Key} ({c.Value.Count})")));
        }
        if (Want("blocking"))
        {
            sb.AppendLine("\n## Blocking");
            foreach (var g in m.Blocking.Samples.GroupBy(b => b.Romance ? "romance" : b.Intimacy > 0 ? $"intimacy {b.Intimacy}" : "stage slots").OrderBy(g => g.Key))
                sb.AppendLine($"{g.Key}: distance {P(Pct.Of(g.Select(b => b.D)))}; facing offset {P(Pct.Of(g.Select(b => MathF.Abs(b.FaceA))))} ({g.Count()} samples)");
        }
        return sb.ToString();
    }

    static string P(Pct p) => p == null || p.N == 0 ? "n/a" : $"median {p.P50:0.##} (5-95%: {p.P5:0.##}-{p.P95:0.##}, n {p.N})";
}
