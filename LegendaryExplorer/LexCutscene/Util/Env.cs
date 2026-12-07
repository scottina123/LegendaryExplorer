using LegendaryExplorerCore;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;

namespace LexCutscene.Util;

/// <summary>Paths and one-time library setup shared by every verb.</summary>
static class Env
{
    public const string DefaultGameRoot = @"C:\Steam\steamapps\common\Mass Effect Legendary Edition\Game\ME3";

    /// <summary>Game root (the folder holding BioGame and Binaries).</summary>
    public static string GameRoot { get; private set; } = Environment.GetEnvironmentVariable("LEXCUT_GAME") ?? DefaultGameRoot;

    /// <summary>Data folder: corpus/, style.json, caches.</summary>
    public static string DataDir { get; private set; } = ResolveDefaultDataDir();

    static string ResolveDefaultDataDir()
    {
        if (Environment.GetEnvironmentVariable("LEXCUT_DATA") is { Length: > 0 } env) return env;
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string standard = Path.Combine(local, "LexCutscene");
        if (File.Exists(Path.Combine(standard, "style.json")) || Directory.Exists(Path.Combine(standard, "corpus")))
            return standard;
        // MSIX-packaged hosts (such as Claude Desktop) virtualize %LOCALAPPDATA% under Packages\*\LocalCache\Local.
        string pkgs = Path.Combine(local, "Packages");
        if (Directory.Exists(pkgs))
        {
            foreach (var dir in Directory.EnumerateDirectories(pkgs, "Claude_*"))
            {
                string virt = Path.Combine(dir, "LocalCache", "Local", "LexCutscene");
                if (File.Exists(Path.Combine(virt, "style.json")) || Directory.Exists(Path.Combine(virt, "corpus")))
                    return virt;
            }
        }
        return standard;
    }

    public static string CorpusDir => Path.Combine(DataDir, "corpus");
    public static string StylePath => Path.Combine(DataDir, "style.json");
    public static string BioGame => Path.Combine(GameRoot, "BioGame");

    static bool initialized;

    public static void Configure(Args args)
    {
        if (args.Get("game") is { } g) GameRoot = g;
        if (args.Get("data") is { } d) DataDir = d;
    }

    public static void InitLib()
    {
        if (initialized) return;
        initialized = true;
        LE3Directory.DefaultGamePath = GameRoot;
        LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default, null);
    }

    public static IMEPackage Open(string path)
    {
        InitLib();
        return MEPackageHandler.OpenMEPackage(path, forceLoadFromDisk: true);
    }

    static Dictionary<string, List<string>> fileIndex;

    /// <summary>Every .pcc in the game (base + DLC, mods included), by file name.</summary>
    public static IReadOnlyDictionary<string, List<string>> GameFiles
    {
        get
        {
            fileIndex ??= Directory.EnumerateFiles(BioGame, "*.pcc", SearchOption.AllDirectories)
                .GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            return fileIndex;
        }
    }

    /// <summary>Resolves a bare file name to the copy the game loads (mods win by mount priority), or returns the path as given.</summary>
    public static string ResolvePackage(string nameOrPath)
    {
        if (File.Exists(nameOrPath)) return Path.GetFullPath(nameOrPath);
        string name = nameOrPath.EndsWith(".pcc", StringComparison.OrdinalIgnoreCase) ? nameOrPath : nameOrPath + ".pcc";
        InitLib();
        var loaded = MELoadedFiles.GetFilesLoadedInGame(MEGame.LE3, includeModDLC: true);
        if (loaded.TryGetValue(name, out var path)) return path;
        if (GameFiles.TryGetValue(name, out var all)) return all[0];
        throw new FileNotFoundException($"package not found in the game: {nameOrPath}");
    }

    public static string TryResolvePackage(string nameOrPath)
    {
        try { return ResolvePackage(nameOrPath); }
        catch { return null; }
    }
}

/// <summary>Minimal --key value / --flag parser.</summary>
sealed class Args
{
    readonly Dictionary<string, string> named = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<string> Positional = new();

    public Args(IEnumerable<string> argv)
    {
        var list = argv.ToList();
        for (int i = 0; i < list.Count; i++)
        {
            string a = list[i];
            if (a.StartsWith("--"))
            {
                string key = a[2..];
                int eq = key.IndexOf('=');
                if (eq >= 0) named[key[..eq]] = key[(eq + 1)..];
                else if (i + 1 < list.Count && !list[i + 1].StartsWith("--")) named[key] = list[++i];
                else named[key] = "true";
            }
            else Positional.Add(a);
        }
    }

    public string Get(string key) => named.TryGetValue(key, out var v) ? v : null;
    public string Require(string key) => Get(key) ?? throw new UsageException($"missing --{key}");
    public bool Flag(string key) => Get(key) is "true" or "1" or "yes";
    public int Int(string key, int fallback) => int.TryParse(Get(key), out int v) ? v : fallback;
    public float Float(string key, float fallback) => float.TryParse(Get(key), System.Globalization.CultureInfo.InvariantCulture, out float v) ? v : fallback;
}

sealed class UsageException(string message) : Exception(message);
