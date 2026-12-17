using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using LexCutscene.Util;

namespace LexCutscene.Capture;

/// <summary>
/// Runs LE3 on the test map, starts the scene through the LEX interop ASI's pipe (REMOTEEVENT) and grabs the game
/// window's frames while it plays. Needs the LE3 LEX interop ASI (Binaries/Win64/ASI/LE3LEXInterop-*.asi).
/// </summary>
sealed class GameRunner : IDisposable
{
    public const string ProcessName = "MassEffect3";
    Process proc;
    IntPtr hwnd;
    public int Width = 1280, Height = 720;
    readonly Action<string> log;

    public GameRunner(Action<string> log)
    {
        this.log = log;
        Frame.EnsureDpiAware();
    }

    public static string Exe => Path.Combine(Env.GameRoot, "Binaries", "Win64", "MassEffect3.exe");

    public static bool InteropInstalled =>
        Directory.Exists(Path.Combine(Env.GameRoot, "Binaries", "Win64", "ASI"))
        && Directory.GetFiles(Path.Combine(Env.GameRoot, "Binaries", "Win64", "ASI"), "LE3LEXInterop*.asi").Length > 0;

    public void Launch(string map, string gender = null)
    {
        if (Process.GetProcessesByName(ProcessName).Length > 0) throw new InvalidOperationException("LE3 is already running: close it first");
        if (!InteropInstalled) throw new InvalidOperationException("the LE3 LEX interop ASI is not installed (Binaries/Win64/ASI/LE3LEXInterop-*.asi)");
        // A map on the command line kills LE3 a few seconds in (even BioP_Nor), so start normally and load the map
        // through the interop pipe once the front end is up, as LEX's animation viewer does.
        var psi = new ProcessStartInfo(Exe, $"-nosplash -nostartupmovies -Windowed ResX={Width} ResY={Height} WindowPosX=40 WindowPosY=40")
        {
            WorkingDirectory = Path.GetDirectoryName(Exe),
            UseShellExecute = false,
        };
        proc = Process.Start(psi);
        log($"launched LE3 (pid {proc.Id})");
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < 90)
        {
            proc.Refresh();
            if (proc.HasExited) throw new InvalidOperationException($"LE3 exited during start-up (code {proc.ExitCode})");
            hwnd = proc.MainWindowHandle;
            if (hwnd != IntPtr.Zero) break;
            Thread.Sleep(500);
        }
        if (hwnd == IntPtr.Zero) throw new InvalidOperationException("LE3 opened no window within 90 s");
        log("game window found");
        // The front end needs a while before it accepts a map change; the pipe exists once the interop ASI is up.
        Thread.Sleep(20000);
        for (int i = 0; ; i++)
        {
            try
            {
                // A fresh map with no save spawns a male soldier before the plot table is available.
                // Select the female pawn in this preview process before opening the map.
                if (gender?.StartsWith("f", StringComparison.OrdinalIgnoreCase) == true)
                {
                    Send("CONSOLECOMMAND set SFXGame MSoldierArchName BioChar_Player.Archetypes.Soldier.FemaleShepard_Soldier");
                    Thread.Sleep(200);
                    Send("CONSOLECOMMAND set SFXGame MSoldierNCArchName BioChar_Player.Archetypes.Soldier.FemaleShepard_SoldierNonCombat");
                    Thread.Sleep(200);
                }
                Send($"CONSOLECOMMAND at {map}");
                break;
            }
            catch (TimeoutException) when (i < 10) { Thread.Sleep(3000); }
        }
        log($"asked the game to load {map}");
        Thread.Sleep(5000);
    }

    /// <summary>Waits until the map has loaded: frames stop being black/static loading screens for a while.</summary>
    public void WaitForWorld(int timeoutSec = 180, int settleSec = 8)
    {
        var sw = Stopwatch.StartNew();
        double lastLuma = -1; int stable = 0;
        while (sw.Elapsed.TotalSeconds < timeoutSec)
        {
            if (proc.HasExited) throw new InvalidOperationException("LE3 exited while loading");
            var f = Grab();
            double luma = f == null ? 0 : f.MeanLuma();
            // Loaded once the picture is not black and has held roughly steady for settleSec seconds.
            if (luma > 8 && lastLuma > 0 && Math.Abs(luma - lastLuma) < 6) stable++; else stable = 0;
            lastLuma = luma;
            if (stable >= settleSec) { log($"world visible after {sw.Elapsed.TotalSeconds:0}s (mean luma {luma:0})"); return; }
            Thread.Sleep(1000);
        }
        throw new InvalidOperationException($"the map did not finish loading within {timeoutSec} s");
    }

    public static void Send(string message)
    {
        using var client = new NamedPipeClientStream(".", "LEX_LE3_COMM_PIPE", PipeDirection.Out);
        client.Connect(5000);
        using var w = new StreamWriter(client);
        w.Write(message); w.Write('\0'); w.Write('\r');
        w.Flush();
    }

    /// <summary>Grabs frames for the given time, handing each (seconds since start, frame) to the sink and firing optional timed callbacks.</summary>
    public void Record(double seconds, double fps, Action<double, Frame> sink, Action<double> onTick = null)
    {
        var sw = Stopwatch.StartNew();
        double step = 1.0 / fps, next = 0;
        while (sw.Elapsed.TotalSeconds < seconds && !proc.HasExited)
        {
            double t = sw.Elapsed.TotalSeconds;
            onTick?.Invoke(t);
            if (t < next) { Thread.Sleep(Math.Max(1, Math.Min(25, (int)((next - t) * 1000) - 1))); continue; }
            next += step;
            if (Grab() is { } f) sink(t, f);
        }
    }

    /// <summary>Posts a synthetic key press (space, enter, up, down, left, right, 1-9, esc) to the LE3 game window.</summary>
    public void SendKey(string key)
    {
        if (hwnd == IntPtr.Zero || string.IsNullOrWhiteSpace(key)) return;
        ushort vk = key.Trim().ToLowerInvariant() switch
        {
            "space" or "skip" => 0x20,
            "enter" or "return" => 0x0D,
            "esc" or "escape" => 0x1B,
            "up" or "w" => 0x26,
            "down" or "s" => 0x28,
            "left" or "a" => 0x25,
            "right" or "d" => 0x27,
            "1" => 0x31, "2" => 0x32, "3" => 0x33, "4" => 0x34, "5" => 0x35, "6" => 0x36,
            _ => key.Length == 1 ? (ushort)char.ToUpperInvariant(key[0]) : (ushort)0,
        };
        if (vk == 0) return;
        uint scan = MapVirtualKey(vk, 0);
        IntPtr lDown = (IntPtr)(1 | (scan << 16));
        IntPtr lUp = (IntPtr)(1 | (scan << 16) | (1u << 30) | (1u << 31));
        PostMessage(hwnd, 0x0100, (IntPtr)vk, lDown); // WM_KEYDOWN
        Thread.Sleep(55);
        PostMessage(hwnd, 0x0101, (IntPtr)vk, lUp);   // WM_KEYUP
    }

    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint uCode, uint uMapType);

    public Frame Grab() => Frame.FromWindow(hwnd);

    public void Dispose()
    {
        if (proc == null) return;
        try
        {
            if (!proc.HasExited) proc.Kill();
            proc.WaitForExit(10000);
        }
        catch (InvalidOperationException) { } // The capture process exited between the check and Kill.
        finally { proc.Dispose(); }
    }
}

/// <summary>A captured frame (BGRA, top-down).</summary>
sealed class Frame
{
    public int W, H;
    public byte[] Bgra;

    public double MeanLuma()
    {
        long sum = 0; int n = 0;
        for (int i = 0; i < Bgra.Length; i += 4 * 97) { sum += (Bgra[i] * 29 + Bgra[i + 1] * 150 + Bgra[i + 2] * 77) >> 8; n++; }
        return n == 0 ? 0 : (double)sum / n;
    }

    /// <summary>Box-downscaled RGB canvas.</summary>
    public Canvas ToCanvas(int maxW)
    {
        int s = Math.Max(1, (W + maxW - 1) / maxW);
        int w = W / s, h = H / s;
        var c = new Canvas(w, h);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int r = 0, g = 0, b = 0;
                for (int dy = 0; dy < s; dy++)
                    for (int dx = 0; dx < s; dx++)
                    {
                        int i = ((y * s + dy) * W + x * s + dx) * 4;
                        b += Bgra[i]; g += Bgra[i + 1]; r += Bgra[i + 2];
                    }
                int n = s * s;
                c.Set(x, y, ((byte)(r / n), (byte)(g / n), (byte)(b / n)));
            }
        return c;
    }

    static bool dpiSet;
    public static void EnsureDpiAware()
    {
        if (dpiSet) return;
        dpiSet = true;
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
        catch { try { SetProcessDPIAware(); } catch { } }
    }

    public static Frame FromWindow(IntPtr hwnd)
    {
        EnsureDpiAware();
        if (hwnd == IntPtr.Zero || !GetClientRect(hwnd, out var rc)) return null;
        int w = rc.Right - rc.Left, h = rc.Bottom - rc.Top;
        if (w <= 0 || h <= 0) return null;
        IntPtr wdc = GetDC(hwnd), mdc = CreateCompatibleDC(wdc);
        var bmi = new BITMAPINFO { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        IntPtr dib = CreateDIBSection(wdc, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
        IntPtr old = SelectObject(mdc, dib);
        try
        {
            // PW_CLIENTONLY | PW_RENDERFULLCONTENT: works for DirectX windows even when partly covered.
            if (!PrintWindow(hwnd, mdc, 0x1 | 0x2)) BitBlt(mdc, 0, 0, w, h, wdc, 0, 0, 0x00CC0020);
            var f = new Frame { W = w, H = h, Bgra = new byte[w * h * 4] };
            Marshal.Copy(bits, f.Bgra, 0, f.Bgra.Length);
            return f;
        }
        finally
        {
            SelectObject(mdc, old); DeleteObject(dib); DeleteDC(mdc); ReleaseDC(hwnd, wdc);
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFO
    {
        public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        public int bmiColors;
    }
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr hdc, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
}
