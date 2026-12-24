using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorerCore.Sound.GameAudio;

/// <summary>
/// Manages lazy conversion and in-process loading of the LE1, LE2, and LE3 game executables as DLLs,
/// discovering relocated native Wwise plugin factories (<c>AK::PluginRegistration</c>) in LE2/LE3 and
/// exposing the loaded LE1 ISACT module.
/// </summary>
public static class GameAudioDllHost
{
    private static readonly Lock SyncRoot = new();
    private static readonly Dictionary<MEGame, GameAudioModule> LoadedModules = new();
    private static readonly Dictionary<MEGame, string> LoadErrors = new();

    /// <summary>Optional cache directory override (primarily for tests).</summary>
    public static string CacheDirectoryOverride { get; set; }

    /// <summary>
    /// Attempts to load (converting on first use) the game audio DLL for <paramref name="game"/>.
    /// </summary>
    public static bool TryGetModule(MEGame game, out GameAudioModule module, out string error)
    {
        if (game is not (MEGame.LE1 or MEGame.LE2 or MEGame.LE3))
        {
            module = null;
            error = $"Native game audio DLL conversion is only supported for LE1, LE2, and LE3 (not {game}).";
            return false;
        }

        if (!OperatingSystem.IsWindows())
        {
            module = null;
            error = "Native game audio DLL execution requires Windows x64.";
            return false;
        }

        lock (SyncRoot)
        {
            if (LoadedModules.TryGetValue(game, out module))
            {
                error = null;
                return true;
            }

            if (LoadErrors.TryGetValue(game, out error))
            {
                // Retry if the user configured the game directory after an initial missing-exe failure.
                if (GameExecutableDllConverter.ResolveGameExecutablePath(game) == null)
                {
                    module = null;
                    return false;
                }
                LoadErrors.Remove(game);
            }

            try
            {
                string dllPath = GameExecutableDllConverter.EnsureConvertedDll(game, CacheDirectoryOverride);
                module = LoadConvertedModule(game, dllPath);
                LoadedModules[game] = module;
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                LoadErrors[game] = error;
                module = null;
                return false;
            }
        }
    }

    /// <summary>Loads a specific already-converted DLL file (useful for tests).</summary>
    internal static GameAudioModule LoadConvertedModule(MEGame game, string dllPath)
    {
        nint handle = NativeLibrary.Load(dllPath);
        try
        {
            var plugins = game is MEGame.LE2 or MEGame.LE3
                ? DiscoverWwisePlugins(handle)
                : new Dictionary<uint, NativeWwisePluginRegistration>();
            return new GameAudioModule(game, dllPath, handle, plugins);
        }
        catch
        {
            NativeLibrary.Free(handle);
            throw;
        }
    }

    /// <summary>
    /// Clears cached failure states so a newly configured game directory can be picked up.
    /// </summary>
    public static void ResetFailureCache()
    {
        lock (SyncRoot)
        {
            LoadErrors.Clear();
        }
    }

    private static unsafe Dictionary<uint, NativeWwisePluginRegistration> DiscoverWwisePlugins(nint moduleBase)
    {
        byte* basePtr = (byte*)moduleBase;
        if (*(ushort*)basePtr != 0x5A4D)
            throw new InvalidDataException("Loaded module does not start with MZ header.");

        int eLfanew = *(int*)(basePtr + 0x3C);
        ushort sectionCount = *(ushort*)(basePtr + eLfanew + 6);
        ushort optSize = *(ushort*)(basePtr + eLfanew + 20);
        int secTable = eLfanew + 24 + optSize;

        nuint textStart = 0, textEnd = 0;
        nuint dataStart = 0, dataSize = 0;

        for (int i = 0; i < sectionCount; i++)
        {
            byte* sec = basePtr + secTable + i * 40;
            string name = Encoding.ASCII.GetString(new ReadOnlySpan<byte>(sec, 8)).TrimEnd('\0');
            uint vSize = *(uint*)(sec + 8);
            uint vAddr = *(uint*)(sec + 12);
            uint rSize = *(uint*)(sec + 16);
            if (name == ".text")
            {
                textStart = (nuint)(basePtr + vAddr);
                textEnd = textStart + vSize;
            }
            else if (name == ".data")
            {
                dataStart = (nuint)(basePtr + vAddr);
                // Only the initialized portion of .data holds static AK::PluginRegistration entries.
                dataSize = Math.Min(vSize, rSize);
            }
        }

        var result = new Dictionary<uint, NativeWwisePluginRegistration>();
        if (textStart == 0 || dataStart == 0 || dataSize < 32)
            return result;

        // Scan initialized .data for static AK::PluginRegistration structs (relocated by Windows loader):
        //   +0x00 uint32 eType (1..6; 3 = Effect, 2 = Source)
        //   +0x04 uint32 companyId (0 = AK, 256 = McDSP, ...)
        //   +0x08 uint32 pluginId (1..500)
        //   +0x0C uint32 padding (0)
        //   +0x10 void*  pCreateFunc (in .text)
        //   +0x18 void*  pCreateParamFunc (0 or in .text)
        byte* pData = (byte*)dataStart;
        nuint limit = dataSize - 32;
        for (nuint off = 0; off <= limit; off += 8)
        {
            uint eType = *(uint*)(pData + off);
            if (eType is < 1 or > 6)
                continue;
            uint companyId = *(uint*)(pData + off + 4);
            if (companyId != 0 && companyId is < 256 or > 266)
                continue;
            uint pluginId = *(uint*)(pData + off + 8);
            if (pluginId is < 1 or > 500)
                continue;
            uint pad = *(uint*)(pData + off + 12);
            if (pad != 0)
                continue;

            nuint createFunc = *(nuint*)(pData + off + 16);
            nuint createParamFunc = *(nuint*)(pData + off + 24);
            if (createFunc < textStart || createFunc >= textEnd)
                continue;
            if (createParamFunc != 0 && (createParamFunc < textStart || createParamFunc >= textEnd))
                continue;

            uint fullPluginId = (pluginId << 16) | (companyId << 4) | eType;
            result.TryAdd(fullPluginId, new NativeWwisePluginRegistration(
                fullPluginId, eType, companyId, pluginId, (nint)createFunc, (nint)createParamFunc));
        }

        return result;
    }
}

/// <summary>A converted LE1, LE2, or LE3 executable loaded into the current process as a DLL.</summary>
public sealed class GameAudioModule
{
    public MEGame Game { get; }
    public string DllPath { get; }
    public nint BaseAddress { get; }
    public IReadOnlyDictionary<uint, NativeWwisePluginRegistration> WwisePlugins { get; }

    internal GameAudioModule(MEGame game, string dllPath, nint baseAddress,
        IReadOnlyDictionary<uint, NativeWwisePluginRegistration> wwisePlugins)
    {
        Game = game;
        DllPath = dllPath;
        BaseAddress = baseAddress;
        WwisePlugins = wwisePlugins;
    }

    public bool TryGetWwisePlugin(uint pluginId, out NativeWwisePluginRegistration registration) =>
        WwisePlugins.TryGetValue(pluginId, out registration);
}

/// <summary>Relocated native Wwise plugin factory pointers discovered inside a loaded LE2/LE3 DLL.</summary>
public readonly record struct NativeWwisePluginRegistration(
    uint FullPluginId,
    uint PluginType,
    uint CompanyId,
    uint PluginId,
    nint CreateEffectFunc,
    nint CreateParamFunc);
