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
          probe-level --level <pcc>[,<pcc>...] --around x,y,z [--radius 900] [--include-siblings] [--out <dir>]
              Walkable floor, clearance and candidate marks, sibling dressing & SceneCapture2DActor scan, plus a top-down PNG.
          plan --spec <spec.json> [--seed n] [--variants k] [--out plan.json]
              Generate a new cutscene for the spec (no package writes).
          compile --plan <plan.json> [--out-dir <dir> | --in-place]
              Write the plan into the packages (backs them up first).
          deploy --plan <plan.json> --dlc <DLC name or dir> [--from <out dir>] [--backup] [--dry-run]
              Copy compiled main + LOC packages into a target DLC folder (auto-locates existing files, verifies SHA-256).
          pacing --plan <plan.json> [--dialogue <read-dialogue.json>]
              Recheck visible shot durations and camera motion without writing packages.
          check --plan <plan.json>
              Hard + style + novelty validation of a plan.
          preview --plan <plan.json> [--node E3] --out <dir>
              Rendered view per shot (geometry + articulated 3D actors) + contact sheet + interactive storyboard.html.
          storyboard --plan <plan.json> [--preview <dir>] [--capture <dir>] [--check] [--out storyboard.html]
              Generate an interactive HTML storyboard with shots, measured animation kinematics, and 5% polish overrides.
          capture --scene <scene.json> [--node E44|R69] [--count n] [--gender female|male] [--keys "6.5:enter,12:space"] [--out <dir>] [--seconds auto] [--fps 8] | capture --cleanup
              Play the scene (or a fast single-node slice) in LE3 and record frames + contact sheets.
          capture-sheet --capture <capture dir> --from <s> --to <s> [--step 0.5] [--width 320] [--out <png>]
              Contact sheet of a recorded capture between two times.
          clip --set <AnimSet> --anim <Sequence> [--step 0.25]
              Root-bone path and yaw of a clip over time (cm, degrees; x forward, y right), for planning walks.
          anim-catalog build [--limit 350] | anim-catalog query [--tag ...] [--mood ...] [--role ...] [--max-arm-energy ...] [--no-nod]
              Build or query measured bone-kinematics + BioWare corpus metadata for LE3 animations.
          search-anims --query <keywords> [--skeleton HMM|HMF] [--min-length 0] [--limit 50]
              Search all indexed LE3 AnimSequences across the entire game so any clip can be imported and used.
          assets --pcc <file or name> [--query text] [--bones]
          profile --actor <tag> (--corpus <dir> | --pcc <loc> --conv <name> [--main file]) [--out profile.json]
          voice --pcc <loc> --conv <name> --node E3 [--main file] [--gender female|male] [--stream index | --wave file] [--words json]
          anim-catalog query --description "gentle stationary listener, minimal head movement"
          sample --plan file --node E3 --time 1.2 [--pcc compiledLoc --main compiledMain --cast json]
          rig-preview --plan file --node E3 --out preview.html [--pcc compiledLoc --main compiledMain --cast json --geometry --fps 24]
          audit --plan file [--node E3 --pcc compiledLoc --main compiledMain --cast json --fps 24 --out audit.json]
          controls
          session --scene file --out dir [--node E3 --count 1 --gender female --commands file --fps 30]
          branches --scene file [--node E3 --limit 8 --count 4] [--capture --out dir --fps 8]
          compare --before captureDir --after captureDir --out review.html [--offset seconds]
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
                var res = Level.LevelProbe.Run(packages, around, a.Float("radius", 900), excludes, outDir, stage, includeSiblings: a.Flag("include-siblings"));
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
                    written.Add(new { plan = path, beatSheet = Path.ChangeExtension(path, ".txt"), seed = plans[i].Seed, nodes = plans[i].Nodes.Count,
                        shots = plans[i].Nodes.Sum(n => n.Shots.Count), pacingIssues = plans[i].Pacing.Issues.Count });
                }
                return a.Flag("report") ? Gen.PlanReport.Write(plans[0]) : Json.Write(written);
            }
            case "compile":
            {
                var plan = Json.ReadFile<Gen.Plan>(a.Require("plan"));
                bool inPlace = a.Flag("in-place");
                string outDir = a.Get("out-dir") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(a.Require("plan"))), "out");
                var res = Gen.Compiler.Run(plan, outDir, inPlace);
                return Json.Write(new { res.Loc, res.Main, res.Backups, res.Nodes, res.Shots, res.Gestures, res.MatineesCreated, res.ClipsImported, res.ClipsListed, res.Trashed, res.Warnings, res.Pacing });
            }
            case "deploy":
            {
                string planPath = Path.GetFullPath(a.Require("plan"));
                var plan = Json.ReadFile<Gen.Plan>(planPath);
                string fromDir = a.Get("from") ?? Path.Combine(Path.GetDirectoryName(planPath), "out");
                string dlcArg = a.Require("dlc");
                string dlcDir = Directory.Exists(dlcArg) ? Path.GetFullPath(dlcArg)
                    : Directory.Exists(Path.Combine(Env.BioGame, "DLC", dlcArg)) ? Path.GetFullPath(Path.Combine(Env.BioGame, "DLC", dlcArg))
                    : throw new UsageException($"deploy: DLC folder '{dlcArg}' not found");
                bool backup = a.Flag("backup");
                bool dryRun = a.Flag("dry-run");
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                var deployed = new List<object>();
                foreach (var rawName in new[] { plan.Main, plan.Pcc }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    string src = Path.Combine(fromDir, rawName);
                    if (!File.Exists(src)) throw new UsageException($"deploy: compiled package not found: {src}");
                    string dst = Directory.GetFiles(dlcDir, rawName, SearchOption.AllDirectories).FirstOrDefault();
                    if (dst == null)
                    {
                        string cooked = Path.Combine(dlcDir, "CookedPCConsole");
                        dst = Directory.Exists(cooked) ? Path.Combine(cooked, rawName) : Path.Combine(dlcDir, rawName);
                    }
                    string bakPath = null;
                    string srcHash = Sha256(src);
                    if (!dryRun)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(dst));
                        if (backup && File.Exists(dst))
                        {
                            bakPath = $"{dst}.lexcut-{stamp}.bak";
                            File.Copy(dst, bakPath, overwrite: true);
                        }
                        File.Copy(src, dst, overwrite: true);
                        string dstHash = Sha256(dst);
                        if (!string.Equals(srcHash, dstHash, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException($"deploy: SHA-256 mismatch after copying {rawName}");
                    }
                    deployed.Add(new
                    {
                        name = rawName,
                        source = src,
                        destination = dst,
                        bytes = new FileInfo(src).Length,
                        sha256 = srcHash,
                        verified = !dryRun,
                        backup = bakPath,
                    });
                }
                return Json.Write(new { dlc = dlcDir, dryRun, files = deployed });
            }
            case "pacing":
            {
                var plan = Json.ReadFile<Gen.Plan>(a.Require("plan"));
                var doc = a.Get("dialogue") is { } path ? Json.ReadFile<DialogueDoc>(path)
                    : DialogueReader.Read(plan.Pcc, plan.Conversation, plan.Main);
                return Json.Write(Gen.CameraPacing.Review(plan, doc));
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
            case "storyboard":
            {
                string planPath = a.Require("plan");
                var plan = Json.ReadFile<Gen.Plan>(planPath);
                string baseDir = Path.GetDirectoryName(Path.GetFullPath(planPath));
                string previewDir = a.Get("preview") ?? (Directory.Exists(Path.Combine(baseDir, "preview")) ? Path.Combine(baseDir, "preview") : null);
                string captureDir = a.Get("capture");
                string outPath = a.Get("out") ?? Path.Combine(baseDir, "storyboard.html");
                Gen.CheckResult chk = a.Flag("check") ? Gen.Checker.Run(plan) : null;
                return Json.Write(Gen.Storyboard.Generate(plan, outPath, previewDir, captureDir, chk));
            }
            case "capture":
            {
                if (a.Flag("cleanup")) return Json.Write(new { removed = Capture.TestDlc.Remove() });
                string scenePath = a.Require("scene");
                var scene = Json.ReadFile<Capture.CaptureScene>(scenePath);
                if (a.Get("node") is { } nodeId) scene.StartNode = nodeId;
                if (a.Get("count") is { } cnt) scene.MaxNodes = int.Parse(cnt);
                if (a.Get("gender") is { } gen) scene.Gender = gen;
                if (a.Get("keys") is { } keysArg)
                {
                    foreach (var tok in keysArg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var kv = tok.Split(':', 2);
                        if (kv.Length == 2 && double.TryParse(kv[0], System.Globalization.CultureInfo.InvariantCulture, out double atSec))
                            scene.Inputs.Add(new Capture.TimedInput { At = atSec, Key = kv[1].Trim() });
                    }
                }
                if (a.Flag("build-only")) return Json.Write(Capture.TestDlc.Build(scene));
                string outDir = a.Get("out") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(scenePath)), "capture");
                var res = Capture.Capturer.Run(scene, outDir, a.Float("seconds", 0), a.Float("fps", 8), m => Console.Error.WriteLine(m));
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
            case "anim-catalog":
            {
                string sub = a.Positional.FirstOrDefault() ?? "query";
                if (sub == "build")
                    return Json.Write(Gen.AnimCatalog.Build(m => Console.Error.WriteLine(m), a.Int("limit", 350)));
                if (sub == "query")
                {
                    float? maxArm = a.Get("max-arm-energy") is { } hi ? float.Parse(hi, System.Globalization.CultureInfo.InvariantCulture) : null;
                    float? minArm = a.Get("min-arm-energy") is { } lo ? float.Parse(lo, System.Globalization.CultureInfo.InvariantCulture) : null;
                    return Json.Write(Gen.AnimCatalog.Query(
                        tag: a.Get("tag"),
                        mood: a.Get("mood"),
                        role: a.Get("role"),
                        maxArmEnergy: maxArm,
                        minArmEnergy: minArm,
                        noNod: a.Flag("no-nod"),
                        inPlaceOnly: !a.Flag("all-motion"),
                        limit: a.Int("limit", 30), description: a.Get("description")));
                }
                throw new UsageException("anim-catalog build | anim-catalog query");
            }
            case "search-anims":
                return Json.Write(Gen.Clips.SearchCatalog(a.Require("query"), a.Get("skeleton"), a.Float("min-length", 0), (int)a.Float("limit", 50)));
            default:
                return Studio.Run(verb, a);
        }
    }

    public static System.Numerics.Vector3 ParseVec(string s)
    {
        var p = s.Split(',').Select(x => float.Parse(x.Trim(), System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        return new System.Numerics.Vector3(p[0], p[1], p.Length > 2 ? p[2] : 0);
    }

    static string Sha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs));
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
            string lead = n.Phrases is { Count: > 0 } && n.Phrases[0].Start >= 1.2f ? $" [lead-in {n.Phrases[0].Start:0.0}s]" : "";
            string dirNote = !string.IsNullOrWhiteSpace(n.StageDirection) ? $"  ({n.StageDirection.Trim()})" : "";
            sb.AppendLine($"{n.Id,-5} {n.Speaker,-14} -> {n.Listener,-14} {len,-10}{cat}{lead} \"{n.Text}\"{speech}{dirNote}");
            if (n.Paraphrase != null && n.IsReply) sb.AppendLine($"      wheel: \"{n.Paraphrase}\"");
            if (n.Next.Count > 0) sb.AppendLine($"      next: {string.Join(", ", n.Next)}{(n.LoopsBack ? "  (loops back)" : "")}");
            foreach (var nx in n.Next) queue.Enqueue(nx);
        }
        var unreached = doc.Nodes.Where(n => !seen.Contains(n.Id)).Select(n => n.Id).ToList();
        if (unreached.Count > 0) sb.AppendLine("unreachable from start nodes: " + string.Join(", ", unreached));
        return sb.ToString();
    }
}
