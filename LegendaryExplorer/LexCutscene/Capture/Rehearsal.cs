using System.Diagnostics;
using System.Globalization;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LexCutscene.Dialogue;
using LexCutscene.Util;

namespace LexCutscene.Capture;

static class Rehearsal
{
    public static object Controls()
    {
        var names = new HashSet<string>(["Slomo", "Pause", "ToggleDebugCamera", "FOV", "FreezeFrame", "PlayersOnly", "SetViewTarget", "SetCameraMode", "SetFOV", "SetCameraLocation", "SetCameraRotation"], StringComparer.OrdinalIgnoreCase);
        var commands = new List<string>();
        foreach (var pcc in new[] { "Engine", "SFXGame", "BioGame" })
        {
            if (Env.TryResolvePackage(pcc) is not { } path) continue;
            using var p = Env.Open(path);
            commands.AddRange(p.Exports.Where(e => e.ClassName == "Function" && names.Contains(e.ObjectName.Instanced) &&
                ObjectBinary.From<UFunction>(e).FunctionFlags.HasFlag(UnrealFlags.EFunctionFlags.Exec)).Select(e => e.InstancedFullPath));
        }
        return new
        {
            interop = GameRunner.InteropInstalled,
            running = Process.GetProcessesByName(GameRunner.ProcessName).Length > 0,
            commands,
            timing = "Timed steps and seeks use the host clock. Use rig-preview for exact sampled frames."
        };
    }

    static CaptureScene Scene(Args a)
    {
        var scene = Json.ReadFile<CaptureScene>(a.Require("scene"));
        scene.StartNode = a.Get("node") ?? scene.StartNode;
        scene.Gender = a.Get("gender") ?? scene.Gender;
        scene.MaxNodes = a.Int("count", scene.MaxNodes);
        return scene;
    }

    // Silent wheel hubs and their replies may never enter dialogue mode when used
    // as the starting entry. Retain a real spoken lead-in without changing the route.
    static CaptureScene WithLeadIn(CaptureScene source, DialogueDoc doc)
    {
        if (source.StartNode == null) return source;
        var requested = doc.Node(source.StartNode) ?? throw new UsageException($"Unknown start node {source.StartNode}");
        bool SpokenEntry(NodeInfo n) => !n.IsReply && n.InterpData != null && n.Length > .05f && !string.IsNullOrWhiteSpace(n.Text);
        if (SpokenEntry(requested)) return source;
        var pending = new Queue<List<string>>();
        var seen = new HashSet<string> { requested.Id };
        pending.Enqueue([requested.Id]);
        while (pending.TryDequeue(out var path))
        {
            var n = doc.Node(path[0]);
            if (SpokenEntry(n))
            {
                // Copy the mutable choices so one take cannot redirect the next.
                var copy = Json.Read<CaptureScene>(Json.Write(source, false));
                // A synthetic reply with no export may end the conversation in a
                // fresh world. For an explicitly selected silent wheel, splice its
                // chosen reply directly onto the spoken lead only in the test copy.
                string reply = requested.IsReply ? requested.Id : source.Choices.GetValueOrDefault(requested.Id);
                if (path.Count > 2 && reply != null && doc.Node(reply) is { IsReply: true, ExportId: > 0 } &&
                    (requested.IsReply || requested.Next.Contains(reply)))
                {
                    copy.StartNode = reply;
                    copy.PreviewLead = int.Parse(n.Id.AsSpan(1));
                    if (!requested.IsReply && copy.MaxNodes > 1) copy.MaxNodes--;
                    return copy;
                }
                copy.StartNode = n.Id;
                if (copy.MaxNodes > 0) copy.MaxNodes += path.Count - 1;
                for (int i = 0; i + 1 < path.Count; i++)
                    if (doc.Node(path[i]).Next.Count > 1) copy.Choices[path[i]] = path[i + 1];
                return copy;
            }
            foreach (string id in n.Prev.OrderBy(x => doc.Node(x).LoopsBack).ThenBy(x => x))
            {
                if (!seen.Add(id)) continue;
                var prior = doc.Node(id);
                if (prior.IsReply && prior.Length > .1f && !string.IsNullOrWhiteSpace(prior.Text)) continue;
                // An explicit reply jump overrides a saved choice at its preceding wheel.
                if (!requested.IsReply && source.Choices.ContainsKey(id)) continue;
                pending.Enqueue([id, .. path]);
            }
        }
        return source;
    }

    public static object Branches(Args a)
    {
        var s = Scene(a);
        var doc = DialogueReader.Read(s.Loc, s.Conversation, s.Main);
        int limit = Math.Clamp(a.Int("limit", 8), 1, 100);
        var paths = new List<string[]>();
        void Visit(string id, List<string> path)
        {
            if (paths.Count >= limit || path.Contains(id)) return;
            var n = doc.Node(id) ?? throw new UsageException($"Missing branch node {id}");
            path.Add(id);
            var next = n.Next.Where(x => !path.Contains(x)).Distinct().ToList();
            if (next.Count == 0 || s.MaxNodes > 0 && path.Count >= s.MaxNodes) paths.Add(path.ToArray());
            else foreach (var x in next) Visit(x, path);
            path.RemoveAt(path.Count - 1);
        }
        foreach (string id in s.StartNode == null ? doc.StartNodes : [s.StartNode]) Visit(id, []);
        var routes = new List<object>();
        foreach (var path in paths)
        {
            var choices = new Dictionary<string, string>();
            for (int i = 0; i + 1 < path.Length; i++)
                if (doc.Node(path[i]).Next.Count > 1) choices[path[i]] = path[i + 1];
            s.StartNode = path[0]; s.Choices = choices; s.MaxNodes = path.Length;
            var playback = WithLeadIn(s, doc);
            Capturer.Result capture = null;
            if (a.Flag("capture"))
            {
                string dir = Path.Combine(a.Require("out"), $"route-{routes.Count + 1:00}");
                if (Directory.Exists(dir)) throw new UsageException($"Choose a fresh output folder, {dir} exists");
                capture = Capturer.Run(playback, dir, a.Float("seconds", 0), Math.Clamp(a.Float("fps", 8), 1, 60), Console.Error.WriteLine);
                Json.WriteFile(Path.Combine(dir, "capture.json"), capture);
            }
            routes.Add(new { path, choices, start = playback.PreviewLead is int e ? $"E{e}" : playback.StartNode, capture });
        }
        return new { limit, routes };
    }

    public static object Run(Args a)
    {
        var scene = Scene(a);
        if (!GameRunner.InteropInstalled || Process.GetProcessesByName(GameRunner.ProcessName).Length > 0 || Directory.Exists(TestDlc.Root))
            throw new UsageException("Session requires LE3 interop, a closed game and no existing LexCutTest DLC");
        string dir = Path.GetFullPath(a.Require("out"));
        Directory.CreateDirectory(dir);
        var doc = DialogueReader.Read(scene.Loc, scene.Conversation, scene.Main);
        var commands = a.Get("commands") is { } path ? File.ReadAllLines(path) : null;
        int fps = Math.Clamp(a.Int("fps", 30), 1, 60), image = 0;
        var log = new List<string>();
        void Log(string msg) { Console.Error.WriteLine(msg); log.Add(msg); }
        void Command(string cmd) => GameRunner.Send("CONSOLECOMMAND " + cmd);
        bool paused = false, free = false;
        void Pause(bool value)
        {
            if (paused != value) Command("pause");
            paused = value;
        }
        try
        {
            var test = TestDlc.Build(WithLeadIn(scene, doc), session: true);
            using var game = new GameRunner(Log);
            game.Launch(TestDlc.Map, scene.Gender);
            void Load(string map)
            {
                Command("at " + map);
                Thread.Sleep(3500);
                // An empty holding map can be completely black. Wait for the package handles instead.
                if (map == TestDlc.HoldingMap)
                {
                    foreach (var name in new[] { scene.Main, scene.Loc })
                        for (int i = 0; ; i++)
                        {
                            try
                            {
                                using var handle = File.Open(Path.Combine(TestDlc.Cooked, Path.GetFileName(name)), FileMode.Open, FileAccess.Read, FileShare.None);
                                break;
                            }
                            catch (IOException) when (i < 40) { Thread.Sleep(250); }
                        }
                }
                else game.WaitForWorld(settleSec: 4);
            }
            void Play(bool reload = false)
            {
                if (reload)
                {
                    Pause(false);
                    if (free) Command("toggledebugcamera");
                    free = false;
                    Command("slomo 1");
                    Load(TestDlc.HoldingMap);
                    test = TestDlc.Refresh(WithLeadIn(scene, doc));
                    Load(TestDlc.Map);
                }
                else game.WaitForWorld();
                if (scene.Gender != null) Command("setbool 66 " + (scene.Gender.StartsWith("f", StringComparison.OrdinalIgnoreCase) ? "1" : "0"));
                Thread.Sleep(250);
                GameRunner.Send("REMOTEEVENT " + TestDlc.PlayEvent);
                Log("Playing " + string.Join(" ", test.Path));
            }
            Play();
            Log("pause / resume / step [frames] / wait seconds / speed factor / free / fov degrees / snap / jump node [seconds] / replay / reload / quit");
            int index = 0;
            while (true)
            {
                string line = commands == null ? Console.ReadLine() : commands.ElementAtOrDefault(index++);
                if (line == null || line.Trim() == "quit") break;
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0 || parts[0].StartsWith('#')) continue;
                double Number(int i, double min, double max, double fallback)
                {
                    if (parts.Length <= i) return fallback;
                    if (!double.TryParse(parts[i], CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value) || value < min || value > max)
                        throw new UsageException($"Expected {min} to {max} in {line}");
                    return value;
                }
                Log(line);
                switch (parts[0])
                {
                    case "wait": Thread.Sleep(TimeSpan.FromSeconds(Number(1, 0, 300, 1))); break;
                    case "pause": Pause(true); break;
                    case "resume": Pause(false); break;
                    case "free": Command("toggledebugcamera"); free = !free; break;
                    case "speed": Command("slomo " + Number(1, .01, 8, 1).ToString(CultureInfo.InvariantCulture)); break;
                    case "fov": Command("fov " + Number(1, 10, 130, 60).ToString(CultureInfo.InvariantCulture)); break;
                    case "step":
                        Pause(true); Command("slomo 0.1"); Pause(false);
                        Thread.Sleep(TimeSpan.FromSeconds(10 * Number(1, 1, 120, 1) / fps));
                        Pause(true); Command("slomo 1"); break;
                    case "snap":
                        var f = game.Grab() ?? throw new InvalidOperationException("No frame available");
                        var file = Path.Combine(dir, $"take-{image++:0000}.png");
                        f.ToCanvas(f.W).Save(file); Log(file); break;
                    case "jump":
                        if (parts.Length < 2 || doc.Node(parts[1]) is not { } n) throw new UsageException("jump needs a valid entry or reply ID");
                        scene.StartNode = n.Id;
                        double t = Number(2, 0, n.Length, 0);
                        Play(true);
                        if (parts.Length > 2)
                        {
                            string target = test.Path.Contains(n.Id) ? n.Id : scene.Choices.GetValueOrDefault(n.Id) ?? n.Id;
                            double lead = test.Path.TakeWhile(id => id != target).Where(id => !test.ZeroLength.Contains(id)).Sum(id => doc.Node(id)?.Length ?? 0);
                            Log($"Seeking {n.Id} +{t:0.00}s after {lead:0.00}s lead-in");
                            Thread.Sleep(TimeSpan.FromSeconds(lead + t));
                            Pause(true);
                        }
                        break;
                    case "reload": case "replay": Play(true); break;
                    default: throw new UsageException("Unknown session command " + line);
                }
            }
        }
        finally
        {
            if (TestDlc.Remove()) Log("Removed preview DLC");
            File.WriteAllLines(Path.Combine(dir, "session.log"), log);
        }
        return new { dir, frames = image, log };
    }

    sealed record FrameInfo(string File, double T);
    public static object Compare(Args a)
    {
        string file = Path.GetFullPath(a.Require("out"));
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        object[] Read(string key)
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(a.Require(key)));
            var list = Json.ReadFile<List<FrameInfo>>(Path.Combine(root, "frames.json"));
            if (list.Count == 0) throw new UsageException($"Empty {key} capture");
            return list.OrderBy(i => i.T).Select(i =>
            {
                string full = Path.GetFullPath(i.File, root);
                if (!File.Exists(full) || !Path.GetExtension(full).Equals(".png", StringComparison.OrdinalIgnoreCase) ||
                    !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new UsageException($"Invalid frame {i.File}");
                return (object)new { t = i.T, src = new Uri(full).AbsoluteUri };
            }).ToArray();
        }
        var data = new { before = Read("before"), after = Read("after"), offset = a.Float("offset", 0) };
        File.WriteAllText(file, """
<!doctype html><meta charset="utf-8"><title>LexCutscene · Compare takes</title>
<style>body{margin:4%;background:#10151b;color:#e2e9f2;font:16px system-ui}main{display:flex;gap:1%}div{width:49.5%}img{width:100%;display:block;margin:12px 0}input[type=range]{width:100%;accent-color:#65cad6}button,input{padding:6px}output{color:#98d7ee}</style>
<main><div>Before <output id="left"></output><img id="a"></div><div>After <output id="right"></output><img id="b"></div></main>
<input id="frames" type="range" min="0" value="0" aria-label="Before frame"><button id="back">−1</button> <button id="next">+1</button>
<label>After offset in seconds <input type="number" id="shift" step=".01"></label>
<script>
const d=/*DATA*/,el=k=>document.getElementById(k),s=el('frames');s.max=d.before.length-1;el('shift').value=d.offset;
function draw(){const a=d.before[+s.value],t=a.t+Number(el('shift').value),b=d.after.reduce((l,r)=>Math.abs(l.t-t)<=Math.abs(r.t-t)?l:r);el('a').src=a.src;el('b').src=b.src;el('left').value=a.t.toFixed(3)+' s';el('right').value=b.t.toFixed(3)+' s'}
el('back').onclick=()=>{s.stepDown();draw()};el('next').onclick=()=>{s.stepUp();draw()};document.oninput=draw;draw()
</script>
""".Replace("/*DATA*/", Json.Write(data, false).Replace("<", "\\u003c")));
        return new { file, before = data.before.Length, after = data.after.Length };
    }
}
