using System.Text;
using LexCutscene.Dialogue;
using LexCutscene.Util;

namespace LexCutscene;

/// <summary>Verb dispatch shared by the CLI and the MCP server.</summary>
static class Verbs
{
    public const string Usage = """
        lexcut <verb> [options]          (global: --game <ME3 game root> --data <data dir>)

          read-dialogue --pcc <LOC package> --conv <conversation> [--main <main package>] [--format json|script] [--out file]
              The whole conversation: every node and branch, speakers, text, wheel slots, lengths, speech phrases.
          style build [--corpus <dir>] [--out <style.json>]
              Learn BioWare's cutscene style from the cutscene corpus (one-off).
          style report [--section framing|editing|motion|performance|blocking]
              Human-readable summary of the learned style.
          probe-level --level <pcc>[,<pcc>...] --around x,y,z [--radius 900] [--out <dir>]
              Walkable floor, clearance and candidate marks, plus a labelled top-down PNG.
          plan --spec <spec.json> [--seed n] [--variants k] [--out plan.json]
              Generate a new cutscene for the spec (no package writes).
          compile --plan <plan.json> [--out-dir <dir> | --in-place]
              Write the plan into the packages (backs them up first).
          check --plan <plan.json>
              Hard + style + novelty validation of a plan.
          preview --plan <plan.json> [--node E3] --out <dir>
              Rendered view per shot (geometry + actors) and a contact sheet.
          capture --scene <scene.json> [--out <dir>] [--seconds 120] [--fps 8] | capture --cleanup
              Play the scene in LE3 (test DLC + LEX interop ASI) and record the game window: frames and a sheet per node.
          capture-sheet --capture <capture dir> --from <s> --to <s> [--step 0.5] [--width 320] [--out <png>]
              Contact sheet of a recorded capture between two times.
          clip --set <AnimSet> --anim <Sequence> [--step 0.25]
              Root-bone path and yaw of a clip over time (cm, degrees; x forward, y right), for planning walks.
          mcp
              Serve these verbs as MCP tools on stdio.
        """;

    public static string Run(string verb, Args a)
    {
        switch (verb)
        {
            case "read-dialogue":
            {
                var doc = DialogueReader.Read(a.Require("pcc"), a.Require("conv"), a.Get("main"));
                string text = a.Get("format") == "script" ? Screenplay(doc) : Json.Write(doc);
                return Emit(a, text);
            }
            case "style":
            {
                string sub = a.Positional.FirstOrDefault() ?? "report";
                if (sub == "build")
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var model = Style.StyleBuilder.Build(a.Get("corpus") ?? Env.CorpusDir, !a.Flag("no-speech"), m => Console.Error.WriteLine(m));
                    string outPath = a.Get("out") ?? Env.StylePath;
                    Directory.CreateDirectory(Path.GetDirectoryName(outPath));
                    File.WriteAllText(outPath, Json.Write(model, indented: false));
                    return Json.Write(new { written = outPath, seconds = (int)sw.Elapsed.TotalSeconds, model.Counts });
                }
                if (sub == "report") return Emit(a, Style.StyleReport.Write(Style.StyleModel.Load(), a.Get("section")));
                throw new UsageException("style build | style report");
            }
            case "probe-level":
            {
                var packages = a.Require("level").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                Dialogue.StageInfo stage = null;
                if (a.Get("pcc") is { } pcc && a.Get("conv") is { } conv) stage = Dialogue.DialogueReader.Read(pcc, conv, a.Get("main")).Stage;
                System.Numerics.Vector3 around = a.Get("around") is { } s ? ParseVec(s)
                    : stage != null ? stage.Bones.Where(b => b.IsNode).Select(b => b.World).Aggregate(System.Numerics.Vector3.Zero, (x, y) => x + y) / Math.Max(1, stage.Bones.Count(b => b.IsNode))
                    : throw new UsageException("--around x,y,z (or --pcc/--conv to centre on the conversation's stage)");
                var excludes = (a.Get("exclude") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(Level.GeoExclude.Parse).ToList();
                string outDir = a.Get("out") ?? Path.Combine(Env.DataDir, "probe");
                var res = Level.LevelProbe.Run(packages, around, a.Float("radius", 900), excludes, outDir, stage);
                File.WriteAllText(Path.Combine(outDir, "probe.json"), Json.Write(res));
                return Json.Write(res);
            }
            case "plan":
            {
                string specPath = a.Require("spec");
                var spec = Json.ReadFile<Gen.Spec>(specPath);
                ulong seed = a.Get("seed") is { } sd ? ulong.Parse(sd) : spec.Seed;
                int variants = a.Int("variants", spec.Variants);
                var plans = Gen.Planner.Generate(spec, seed, variants, m => Console.Error.WriteLine(m));
                string outPath = Path.GetFullPath(a.Get("out") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(specPath)), "plan.json"));
                var written = new List<object>();
                for (int i = 0; i < plans.Count; i++)
                {
                    string path = i == 0 ? outPath : Path.Combine(Path.GetDirectoryName(outPath), $"{Path.GetFileNameWithoutExtension(outPath)}_v{i + 1}.json");
                    Json.WriteFile(path, plans[i]);
                    string report = Gen.PlanReport.Write(plans[i]);
                    File.WriteAllText(Path.ChangeExtension(path, ".txt"), report);
                    written.Add(new { plan = path, beatSheet = Path.ChangeExtension(path, ".txt"), seed = plans[i].Seed, nodes = plans[i].Nodes.Count, shots = plans[i].Nodes.Sum(n => n.Shots.Count) });
                }
                return a.Flag("report") ? Gen.PlanReport.Write(plans[0]) : Json.Write(written);
            }
            case "compile":
            {
                var plan = Json.ReadFile<Gen.Plan>(a.Require("plan"));
                bool inPlace = a.Flag("in-place");
                string outDir = a.Get("out-dir") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(a.Require("plan"))), "out");
                var res = Gen.Compiler.Run(plan, outDir, inPlace);
                return Json.Write(new { res.Loc, res.Main, res.Backups, res.Nodes, res.Shots, res.Gestures, res.MatineesCreated, res.ClipsImported, res.ClipsListed, res.Trashed, res.Warnings });
            }
            case "check":
            {
                string planPath = a.Require("plan");
                var plan = Json.ReadFile<Gen.Plan>(planPath);
                // The compiled package: given, else the compile verb's default output next to the plan.
                string outDir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(planPath)), "out");
                string loc = a.Get("pcc") ?? (File.Exists(Path.Combine(outDir, Path.GetFileName(plan.Pcc))) ? Path.Combine(outDir, Path.GetFileName(plan.Pcc)) : null);
                string main = a.Get("main") ?? (loc != null && File.Exists(Path.Combine(Path.GetDirectoryName(loc), Path.GetFileName(plan.Main))) ? Path.Combine(Path.GetDirectoryName(loc), Path.GetFileName(plan.Main)) : null);
                return Json.Write(Gen.Checker.Run(plan, loc, main));
            }
            case "preview":
            {
                string planPath = a.Require("plan");
                var plan = Json.ReadFile<Gen.Plan>(planPath);
                string outDir = a.Get("out") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(planPath)), "preview");
                return Json.Write(Gen.Preview.Run(plan, outDir, a.Get("node")));
            }
            case "capture":
            {
                if (a.Flag("cleanup")) return Json.Write(new { removed = Capture.TestDlc.Remove() });
                string scenePath = a.Require("scene");
                var scene = Json.ReadFile<Capture.CaptureScene>(scenePath);
                if (a.Flag("build-only")) return Json.Write(Capture.TestDlc.Build(scene));
                string outDir = a.Get("out") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(scenePath)), "capture");
                var res = Capture.Capturer.Run(scene, outDir, a.Float("seconds", 120), a.Float("fps", 8), m => Console.Error.WriteLine(m));
                File.WriteAllText(Path.Combine(outDir, "capture.json"), Json.Write(res));
                return Json.Write(res);
            }
            case "capture-sheet":
            {
                string dir = a.Require("capture");
                string outPath = a.Get("out") ?? Path.Combine(dir, $"sheet_{a.Float("from", 0):0}_{a.Float("to", 10):0}.png");
                Capture.Capturer.SheetRange(dir, a.Float("from", 0), a.Float("to", 10), a.Float("step", 0.5f), (int)a.Float("width", 320), outPath);
                return Json.Write(new { sheet = outPath });
            }
            case "clip":
                return Json.Write(Gen.Clips.Describe(a.Require("set"), a.Require("anim"), a.Float("step", 0.25f)));
            default:
                throw new UsageException($"unknown verb '{verb}'");
        }
    }

    public static System.Numerics.Vector3 ParseVec(string s)
    {
        var p = s.Split(',').Select(x => float.Parse(x.Trim(), System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        return new System.Numerics.Vector3(p[0], p[1], p.Length > 2 ? p[2] : 0);
    }

    /// <summary>Writes to --out when given (returning a short note), else returns the text for stdout.</summary>
    public static string Emit(Args a, string text)
    {
        if (a.Get("out") is not { } path) return text;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        File.WriteAllText(path, text);
        return Json.Write(new { written = Path.GetFullPath(path), bytes = text.Length });
    }

    /// <summary>Readable script in branch order: who says what, how long, where it goes next.</summary>
    public static string Screenplay(DialogueDoc doc)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {doc.Conversation}  ({Path.GetFileName(doc.LocPackage)})");
        sb.AppendLine($"owner {doc.OwnerTag}; stage {doc.Stage?.Tag ?? "?"}; links {string.Join(", ", doc.Links.Select(k => $"{k.Key}={k.Value}"))}");
        foreach (var w in doc.Warnings) sb.AppendLine("! " + w);
        var seen = new HashSet<string>();
        var queue = new Queue<string>(doc.StartNodes);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!seen.Add(id)) continue;
            var n = doc.Node(id);
            string cat = n.Category != null ? $" [{n.Category.Replace("REPLY_CATEGORY_", "")}]" : "";
            string len = n.InterpData == null ? "no matinee" : $"{n.Length:0.0}s";
            string speech = n.Phrases is { Count: > 0 } ? $" speech {string.Join(" ", n.Phrases.Select(p => $"{p.Start:0.0}-{p.End:0.0}"))}" : "";
            sb.AppendLine($"{n.Id,-5} {n.Speaker,-14} -> {n.Listener,-14} {len,-10}{cat} \"{n.Text}\"{speech}");
            if (n.Paraphrase != null && n.IsReply) sb.AppendLine($"      wheel: \"{n.Paraphrase}\"");
            if (n.Next.Count > 0) sb.AppendLine($"      next: {string.Join(", ", n.Next)}{(n.LoopsBack ? "  (loops back)" : "")}");
            foreach (var nx in n.Next) queue.Enqueue(nx);
        }
        var unreached = doc.Nodes.Where(n => !seen.Contains(n.Id)).Select(n => n.Id).ToList();
        if (unreached.Count > 0) sb.AppendLine("unreachable from start nodes: " + string.Join(", ", unreached));
        return sb.ToString();
    }
}
