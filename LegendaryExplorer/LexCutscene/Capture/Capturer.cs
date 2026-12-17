using System.Collections.Concurrent;
using LexCutscene.Dialogue;
using LexCutscene.Util;

namespace LexCutscene.Capture;

/// <summary>
/// One in-game capture: build the test DLC, run the game, play the scene, record frames, then always remove the DLC
/// and close the game. Writes frames/, frames.json and one contact sheet per node along the played path.
/// </summary>
static class Capturer
{
    public sealed class Result
    {
        public string OutDir;
        public List<string> Path;
        public int Frames;
        public double Seconds;
        public List<string> Sheets = new();
        public List<object> Nodes = new();
        public List<string> Notes = new();
    }

    public static Result Run(CaptureScene scene, string outDir, double seconds, double fps, Action<string> log)
    {
        if (System.Diagnostics.Process.GetProcessesByName(GameRunner.ProcessName).Length > 0)
            throw new InvalidOperationException("LE3 is already running: close it before capturing");
        if (Directory.Exists(TestDlc.Root))
            throw new InvalidOperationException($"Test DLC already exists at {TestDlc.Root}. Check it before running capture --cleanup.");
        Directory.CreateDirectory(outDir);
        string framesDir = Path.Combine(outDir, "frames");
        if (Directory.Exists(framesDir)) Directory.Delete(framesDir, true);
        Directory.CreateDirectory(framesDir);

        var doc = DialogueReader.Read(scene.Loc, scene.Conversation, scene.Main);
        var res = new Result { OutDir = outDir };
        var times = new ConcurrentBag<(int I, double T)>();
        HashSet<string> zeroLen = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            var dlc = TestDlc.Build(scene);
            res.Path = dlc.Path; res.Notes.AddRange(dlc.Notes);
            zeroLen = dlc.ZeroLength;
            if (seconds <= 0)
            {
                double pathLen = dlc.Path.Where(id => !zeroLen.Contains(id)).Sum(id => doc.Node(id)?.Length ?? 0);
                bool fast = !string.IsNullOrWhiteSpace(scene.StartNode) || scene.MaxNodes > 0;
                seconds = fast ? Math.Clamp(Math.Ceiling(pathLen + 4), 8, 300) : Math.Clamp(Math.Ceiling(pathLen + 6), 15, 300);
            }
            log($"test DLC written: {string.Join(", ", dlc.Files.Select(Path.GetFileName))}");
            using var game = new GameRunner(log);
            game.Launch(TestDlc.Map, scene.Gender);
            game.WaitForWorld();
            if (!string.IsNullOrWhiteSpace(scene.Gender))
            {
                bool female = scene.Gender.StartsWith("f", StringComparison.OrdinalIgnoreCase);
                GameRunner.Send($"CONSOLECOMMAND setbool 66 {(female ? 1 : 0)}");
                res.Notes.Add($"set player gender plot bool 66={(female ? 1 : 0)} ({scene.Gender})");
                Thread.Sleep(250);
            }
            GameRunner.Send("REMOTEEVENT " + TestDlc.PlayEvent);
            var inputs = (scene.Inputs ?? []).OrderBy(x => x.At).ToList();
            int nextInput = 0;
            log($"sent {TestDlc.PlayEvent}; recording {seconds:0}s at {fps} fps" + (inputs.Count > 0 ? $" with {inputs.Count} scripted input(s)" : ""));
            // PNG encoding runs beside the grabbing so the frame rate holds.
            var queue = new BlockingCollection<(int I, double T, Frame F)>(64);
            var writers = Enumerable.Range(0, 3).Select(_ => Task.Run(() =>
            {
                foreach (var (i, t, f) in queue.GetConsumingEnumerable())
                {
                    f.ToCanvas(scene.NativeFrames ? f.W : 960).Save(Path.Combine(framesDir, $"{i:00000}.png"));
                    times.Add((i, t));
                }
            })).ToArray();
            int n = 0;
            game.Record(seconds, fps, (t, f) => queue.Add((n++, t, f)), t =>
            {
                while (nextInput < inputs.Count && t >= inputs[nextInput].At)
                {
                    var inp = inputs[nextInput++];
                    if (!string.IsNullOrWhiteSpace(inp.Command))
                    {
                        GameRunner.Send("CONSOLECOMMAND " + inp.Command);
                        res.Notes.Add($"input @{t:0.2}s: cmd '{inp.Command}'");
                    }
                    if (!string.IsNullOrWhiteSpace(inp.Key))
                    {
                        game.SendKey(inp.Key);
                        res.Notes.Add($"input @{t:0.2}s: key '{inp.Key}'");
                    }
                }
            });
            queue.CompleteAdding();
            Task.WaitAll(writers);
            res.Frames = n;
        }
        finally
        {
            Thread.Sleep(1000);
            if (TestDlc.Remove()) log("test DLC removed");
        }

        var ordered = times.OrderBy(x => x.I).ToList();
        File.WriteAllText(Path.Combine(outDir, "frames.json"), Json.Write(ordered.Select(x => new { file = $"frames/{x.I:00000}.png", t = Math.Round(x.T, 3) })));
        res.Seconds = ordered.Count > 0 ? ordered[^1].T : 0;

        // Overview: one thumbnail every 1.5 s, the whole recording on a few pages.
        if (ordered.Count > 0)
        {
            var picks = new List<(int I, double T)>();
            for (double t = 0; t <= ordered[^1].T; t += 1.5) picks.Add(ordered.MinBy(x => Math.Abs(x.T - t)));
            for (int page = 0; page * 24 < picks.Count; page++)
            {
                string path = Path.Combine(outDir, $"overview_{page:00}.png");
                Grid(framesDir, picks.Skip(page * 24).Take(24).ToList(), 6, 320, $"overview {page + 1}", path);
                res.Sheets.Add(path);
            }
        }

        // Contact sheet per node: the path's nodes laid end to end from the moment the play event was sent (the
        // recording starts right after it).
        var byId = doc.Nodes.ToDictionary(x => x.Id);
        double at = 0;
        foreach (var id in res.Path ?? [])
        {
            if (zeroLen.Contains(id)) continue;
            float len = byId.TryGetValue(id, out var node) ? node.Length : 0;
            res.Nodes.Add(new { node = id, start = Math.Round(at, 2), length = len, text = node?.Text });
            if (len > 0.05f && ordered.Count > 0)
            {
                var pick = Enumerable.Range(0, 6).Select(k => at + len * (k + 0.5) / 6).Select(t => ordered.MinBy(x => Math.Abs(x.T - t))).ToList();
                string sheet = Path.Combine(outDir, $"node_{res.Sheets.Count:000}_{id}.png");
                Sheet(framesDir, pick, $"{id} {node?.Text}", sheet);
                res.Sheets.Add(sheet);
            }
            at += len;
        }
        return res;
    }

    /// <summary>Contact sheet of an existing capture (frames.json) between two times.</summary>
    public static void SheetRange(string captureDir, double from, double to, double step, int width, string outPath)
    {
        var all = Json.ReadFile<List<FrameRec>>(Path.Combine(captureDir, "frames.json"))
            .Select(f => (I: int.Parse(Path.GetFileNameWithoutExtension(f.file)), T: f.t)).OrderBy(x => x.I).ToList();
        var pick = new List<(int I, double T)>();
        for (double t = from; t <= to + 1e-6; t += step) pick.Add(all.MinBy(x => Math.Abs(x.T - t)));
        Grid(Path.Combine(captureDir, "frames"), pick, 6, width, $"{from:0.0}-{to:0.0}s", outPath);
    }

    sealed class FrameRec { public string file; public double t; }

    static void Grid(string dir, List<(int I, double T)> pick, int cols, int thumbW, string title, string path)
    {
        var imgs = pick.Select(p => Downscale(Canvas.Load(Path.Combine(dir, $"{p.I:00000}.png")), thumbW)).ToList();
        int w = imgs[0].W, h = imgs[0].H, rows = (imgs.Count + cols - 1) / cols;
        var sheet = new Canvas(w * cols, h * rows + 16, (16, 16, 20));
        sheet.Text(4, 4, title, (240, 240, 240), 1);
        for (int k = 0; k < imgs.Count; k++)
        {
            sheet.Paste(imgs[k], (k % cols) * w, 16 + (k / cols) * h);
            sheet.Text((k % cols) * w + 4, 20 + (k / cols) * h + h - 14, $"{pick[k].T:0.0}s", (255, 255, 0), 1);
        }
        sheet.Save(path);
    }

    static Canvas Downscale(Canvas c, int w)
    {
        if (c.W <= w) return c;
        int h = c.H * w / c.W; var o = new Canvas(w, h);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int sx = x * c.W / w, sy = y * c.H / h, i = (sy * c.W + sx) * 3;
                o.Set(x, y, (c.Px[i], c.Px[i + 1], c.Px[i + 2]));
            }
        return o;
    }

    static void Sheet(string dir, List<(int I, double T)> pick, string title, string path)
    {
        var imgs = pick.Select(p => Canvas.Load(Path.Combine(dir, $"{p.I:00000}.png"))).ToList();
        int w = imgs[0].W, h = imgs[0].H, cols = 3, rows = (imgs.Count + cols - 1) / cols;
        var sheet = new Canvas(w * cols, h * rows + 16, (16, 16, 20));
        sheet.Text(4, 4, title.Length > 150 ? title[..150] : title, (240, 240, 240), 1);
        for (int k = 0; k < imgs.Count; k++)
        {
            sheet.Paste(imgs[k], (k % cols) * w, 16 + (k / cols) * h);
            sheet.Text((k % cols) * w + 4, 20 + (k / cols) * h, $"t={pick[k].T:0.0}", (255, 255, 0), 1);
        }
        sheet.Save(path);
    }
}
