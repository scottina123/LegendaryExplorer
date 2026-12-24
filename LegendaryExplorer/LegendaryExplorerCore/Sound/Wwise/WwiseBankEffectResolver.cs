using System;
using System.Collections.Generic;
using System.Linq;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Sound.GameAudio;
using LegendaryExplorerCore.Sound.Wwise.Effects;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using ME3Tweaks.Wwiser.Model;
using ME3Tweaks.Wwiser.Model.Hierarchy;
using ME3Tweaks.Wwiser.Model.Hierarchy.Enums;
using ME3Tweaks.Wwiser.Model.ParameterNode;
using ME3Tweaks.Wwiser.Model.Plugins;
using WwiseSound = ME3Tweaks.Wwiser.Model.Hierarchy.Sound;

namespace LegendaryExplorerCore.Sound.Wwise;

/// <summary>One resolved FX slot from a Wwise bank, ready for native game DLL or managed execution.</summary>
public sealed record WwiseResolvedFxSlot(
    uint PluginId,
    string Name,
    byte[] RawParams,
    IPluginParams TypedParams,
    IReadOnlyDictionary<uint, byte[]> PluginMedia,
    bool IsBusEffect = false);

/// <summary>
/// Full bank FX chain resolved for a Wwise node or media source, supporting raw binary parameter blocks,
/// embedded plugin media (e.g. Convolution Reverb IRs), sibling-bank ShareSet lookup, and Bus FX.
/// </summary>
public sealed record WwiseResolvedFxChain(
    MEGame Game,
    IReadOnlyList<WwiseResolvedFxSlot> Slots,
    IReadOnlyList<string> Notes)
{
    public bool HasEffects => Slots.Count > 0;

    public IReadOnlyList<string> Names => Slots.Select(s => s.Name).ToList();

    public string Summary => Slots.Count > 0 ? string.Join(", ", Slots.Select(s => s.Name)) : "None";

    public static WwiseResolvedFxChain Empty(MEGame game) =>
        new(game, Array.Empty<WwiseResolvedFxSlot>(), Array.Empty<string>());
}

/// <summary>
/// Resolves Wwise bank effect chains for HIRC nodes, embedded WEM IDs, and <c>WwiseStream</c> exports,
/// targeting the native LE2/LE3 game DLL harness (with fallback to managed ports).
/// </summary>
public static class WwiseBankEffectResolver
{
    /// <summary>Resolves insert and bus effects for a specific HIRC node in <paramref name="bank"/>.</summary>
    public static WwiseResolvedFxChain ResolveForNode(
        ME3Tweaks.Wwiser.WwiseBank bank,
        uint nodeId,
        MEGame game,
        IReadOnlyList<ME3Tweaks.Wwiser.WwiseBank> siblingBanks = null)
    {
        var slots = new List<WwiseResolvedFxSlot>();
        var notes = new List<string>();
        if (bank == null || nodeId == 0)
            return new WwiseResolvedFxChain(game, slots, notes);

        var allBanks = BuildBankSearchList(bank, siblingBanks);

        // 1. Walk ancestor chain for insert FX (same inheritance rule as the Wwise sound engine)
        var (owner, ownerBank) = FindItemAcrossBanks(allBanks, nodeId, WwiseHircNamespace.AudioNode);
        var current = owner?.Item as IHasNode;
        var currentBank = ownerBank ?? bank;
        uint effectiveBusId = 0;

        var visited = new HashSet<uint> { nodeId };
        IHasNode fxOwner = null;
        ME3Tweaks.Wwiser.WwiseBank fxOwnerBank = null;

        while (current != null)
        {
            if (effectiveBusId == 0 && current.NodeBaseParameters.OverrideBusId != 0)
                effectiveBusId = current.NodeBaseParameters.OverrideBusId;

            if (fxOwner == null && (current.NodeBaseParameters.FxParams.IsOverrideParentFx || current.NodeBaseParameters.DirectParentId == 0))
            {
                fxOwner = current;
                fxOwnerBank = currentBank;
            }

            uint parentId = current.NodeBaseParameters.DirectParentId;
            if (parentId == 0)
                break;

            if (!visited.Add(parentId))
            {
                if (fxOwner == null)
                    notes.Add($"Parent cycle at {parentId}");
                break;
            }

            var (parentEntry, parentBank) = FindItemAcrossBanks(allBanks, parentId, WwiseHircNamespace.AudioNode);
            current = parentEntry?.Item as IHasNode;
            currentBank = parentBank ?? currentBank;
            if (current == null && fxOwner == null)
                notes.Add($"Inherited effects from parent {parentId} in another bank");
        }

        if (fxOwner != null)
        {
            var node = fxOwner.NodeBaseParameters;
            if ((node.FxParams.BitsFxBypass & 0x10) == 0)
            {
                var bypassedBy = node.Rtpc.Rtpcs.Select(r => r.ParamId.ParamId).ToHashSet();
                ResolveFxChunks(
                    allBanks, fxOwnerBank, node.FxParams.FxChunks, node.FxParams.BitsFxBypass,
                    bypassedBy, game, isBus: false, slots, notes);
            }
        }

        // 2. Also append any Bus FX on the node's target Bus (if that Bus exists in this bank or a sibling bank)
        if (effectiveBusId != 0)
        {
            var (busEntry, busBank) = FindItemAcrossBanks(allBanks, effectiveBusId, WwiseHircNamespace.Bus);
            if (busEntry?.Item is Bus bus && bus.FxParams != null && (bus.FxParams.BitsFxBypass & 0x10) == 0 && bus.FxParams.FxChunks.Count > 0)
            {
                var busBypassedBy = bus.Rtpc?.Rtpcs.Select(r => r.ParamId.ParamId).ToHashSet() ?? [];
                ResolveFxChunks(
                    allBanks, busBank ?? bank, bus.FxParams.FxChunks, bus.FxParams.BitsFxBypass,
                    busBypassedBy, game, isBus: true, slots, notes);
            }
        }

        return new WwiseResolvedFxChain(game, slots, notes);
    }

    /// <summary>
    /// Resolves effects for a media source ID (embedded WEM or stream ID) inside <paramref name="bank"/>.
    /// </summary>
    public static WwiseResolvedFxChain ResolveForSource(
        ME3Tweaks.Wwiser.WwiseBank bank,
        uint sourceId,
        MEGame game,
        IReadOnlyList<ME3Tweaks.Wwiser.WwiseBank> siblingBanks = null)
    {
        if (bank?.HIRC?.Items == null || sourceId == 0)
            return WwiseResolvedFxChain.Empty(game);

        WwiseResolvedFxChain fallback = null;
        foreach (var hirc in bank.HIRC.Items)
        {
            if (hirc.Item is not (WwiseSound or MusicTrack))
                continue;
            bool referencesSource = WwiseBankOperations.GetMediaSources(hirc.Item)
                .Any(s => !WwiseBankOperations.IsSourcePlugin(s) && s.MediaInformation.SourceId == sourceId);
            if (!referencesSource)
                continue;

            var chain = ResolveForNode(bank, hirc.Item.Id, game, siblingBanks);
            if (chain.HasEffects)
                return chain;
            fallback ??= chain;
        }

        return fallback ?? WwiseResolvedFxChain.Empty(game);
    }

    /// <summary>
    /// Resolves effects for an embedded WEM inside a <c>WwiseBank</c> export, checking sibling banks in the
    /// same package for cross-bank ShareSets and Buses.
    /// </summary>
    public static WwiseResolvedFxChain ResolveForBankExport(ExportEntry bankExport, uint sourceId)
    {
        if (bankExport == null || sourceId == 0)
            return WwiseResolvedFxChain.Empty(bankExport?.Game ?? MEGame.Unknown);

        try
        {
            var bank = bankExport.GetBinaryData<WwiseBank>()?.Bank;
            if (bank == null)
                return WwiseResolvedFxChain.Empty(bankExport.Game);

            var siblings = LoadOtherPackageBanks(bankExport.FileRef, bankExport.UIndex);
            return ResolveForSource(bank, sourceId, bankExport.Game, siblings);
        }
        catch
        {
            return WwiseResolvedFxChain.Empty(bankExport.Game);
        }
    }

    /// <summary>
    /// Resolves effects for a <c>WwiseStream</c> export by searching <c>WwiseBank</c> exports in the same package.
    /// </summary>
    public static WwiseResolvedFxChain ResolveForStreamExport(ExportEntry streamExport)
    {
        if (streamExport?.FileRef == null)
            return WwiseResolvedFxChain.Empty(streamExport?.Game ?? MEGame.Unknown);

        uint streamId;
        try
        {
            streamId = unchecked((uint)streamExport.GetBinaryData<WwiseStream>().Id);
        }
        catch
        {
            return WwiseResolvedFxChain.Empty(streamExport.Game);
        }

        if (streamId == 0)
            return WwiseResolvedFxChain.Empty(streamExport.Game);

        var banks = LoadOtherPackageBanks(streamExport.FileRef, excludeUIndex: 0);
        if (banks.Count == 0)
            return WwiseResolvedFxChain.Empty(streamExport.Game);

        WwiseResolvedFxChain fallback = null;
        for (int i = 0; i < banks.Count; i++)
        {
            var bank = banks[i];
            var chain = ResolveForSource(bank, streamId, streamExport.Game, banks);
            if (chain.HasEffects)
                return chain;
            if (fallback == null && chain.Notes.Count > 0)
                fallback = chain;
        }

        return fallback ?? WwiseResolvedFxChain.Empty(streamExport.Game);
    }

    private static void ResolveFxChunks(
        List<ME3Tweaks.Wwiser.WwiseBank> allBanks,
        ME3Tweaks.Wwiser.WwiseBank ownerBank,
        IEnumerable<FxChunk> chunks,
        byte bitsFxBypass,
        HashSet<ParameterId.RtpcParameterId?> bypassedBy,
        MEGame game,
        bool isBus,
        List<WwiseResolvedFxSlot> slots,
        List<string> notes)
    {
        bool nativeAvailable = game is MEGame.LE2 or MEGame.LE3 && GameAudioDllHost.TryGetModule(game, out var nativeModule, out _);
        GameAudioModule module = null;
        if (nativeAvailable)
            GameAudioDllHost.TryGetModule(game, out module, out _);

        string prefix = isBus ? "Bus Slot" : "Slot";
        foreach (var chunk in chunks.OrderBy(c => c.FxIndex))
        {
            if (chunk.FxIndex < 4 && (bitsFxBypass & (1 << chunk.FxIndex)) != 0)
                continue;

            string slotLabel = $"{prefix} {chunk.FxIndex}";
            if (chunk.IsRendered)
            {
                notes.Add($"{slotLabel} is rendered into the media");
                continue;
            }

            if (bypassedBy.Contains(ParameterId.RtpcParameterId.BypassAllFX) ||
                (chunk.FxIndex < 4 && bypassedBy.Contains(ParameterId.RtpcParameterId.BypassFX0 + chunk.FxIndex)))
            {
                notes.Add($"{slotLabel} is bypassed by a game parameter");
                continue;
            }

            var ns = chunk.IsShareSet ? WwiseHircNamespace.FxShareSet : WwiseHircNamespace.FxCustom;
            var (fxEntry, fxBank) = FindItemAcrossBanks(allBanks, chunk.Id, ns);
            if (fxEntry?.Item is not FxBase fx)
            {
                notes.Add($"{slotLabel} uses {chunk.Id} from another bank");
                continue;
            }

            uint pluginId = fx.Plugin.PluginId;
            string name = PluginParamRegistry.GetKnownPluginName(pluginId) ?? $"Plugin 0x{pluginId:X8}";
            if (!WwiseGamePlugins.IsRegistered(game, pluginId))
            {
                notes.Add($"{slotLabel}: {name} is not in {game}");
                continue;
            }

            uint version = (fxBank ?? ownerBank).BKHD.BankGeneratorVersion;
            byte[] rawParams = fx.PluginParameters.GetRawBytes(version);
            IPluginParams typed = PluginParamRegistry.Deserialize(pluginId, rawParams, version);
            var mediaMap = ResolvePluginMedia(fx, fxBank ?? ownerBank, allBanks);

            if (CanInstantiate(game, module, pluginId, rawParams, mediaMap, typed, out string reason))
            {
                slots.Add(new WwiseResolvedFxSlot(pluginId, name, rawParams, typed, mediaMap, isBus));
            }
            else if (reason != null && reason.StartsWith("has no preview", StringComparison.Ordinal))
            {
                notes.Add($"{slotLabel}: {name} {reason}");
            }
            else
            {
                notes.Add($"{slotLabel}: {name} ({reason})");
            }
        }
    }

    private static bool CanInstantiate(
        MEGame game,
        GameAudioModule nativeModule,
        uint pluginId,
        byte[] rawParams,
        IReadOnlyDictionary<uint, byte[]> mediaMap,
        IPluginParams typed,
        out string reason)
    {
        if (nativeModule != null && nativeModule.TryGetWwisePlugin(pluginId, out _))
        {
            if (pluginId == 0x007F0003u && (mediaMap == null || mediaMap.Count == 0))
            {
                reason = "has no preview (missing impulse response media)";
                return false;
            }
            try
            {
                using var fx = NativeWwisePluginEffect.Create(nativeModule, pluginId, rawParams, mediaMap, 48000, 1, typed);
                reason = null;
                return true;
            }
            catch (Exception ex)
            {
                // If native Init failed (for example missing IR media on Convolution Reverb), check managed fallback.
                if (typed != null && IWwiseEffect.IsPorted(typed))
                {
                    try
                    {
                        _ = IWwiseEffect.Create(typed, 48000, 1);
                        reason = null;
                        return true;
                    }
                    catch { /* report native reason below */ }
                }
                reason = ex.Message;
                return false;
            }
        }

        if (typed == null || !IWwiseEffect.IsPorted(typed))
        {
            reason = game is MEGame.LE2 or MEGame.LE3
                ? $"no preview without installed {game} executable"
                : "has no preview";
            return false;
        }

        try
        {
            _ = IWwiseEffect.Create(typed, 48000, 1);
            reason = null;
            return true;
        }
        catch (Exception ex)
        {
            reason = ex.Message;
            return false;
        }
    }

    private static Dictionary<uint, byte[]> ResolvePluginMedia(
        FxBase fx,
        ME3Tweaks.Wwiser.WwiseBank primaryBank,
        List<ME3Tweaks.Wwiser.WwiseBank> allBanks)
    {
        if (fx.Media == null || fx.Media.Count == 0)
            return null;

        var map = new Dictionary<uint, byte[]>();
        foreach (var item in fx.Media)
        {
            byte[] data = primaryBank?.EmbeddedFiles?.FirstOrDefault(f => f.Id == item.SourceId)?.Data;
            if (data == null)
            {
                foreach (var b in allBanks)
                {
                    data = b.EmbeddedFiles?.FirstOrDefault(f => f.Id == item.SourceId)?.Data;
                    if (data != null) break;
                }
            }
            if (data is { Length: > 0 })
                map[item.Index] = data;
        }
        return map.Count > 0 ? map : null;
    }

    private static List<ME3Tweaks.Wwiser.WwiseBank> BuildBankSearchList(
        ME3Tweaks.Wwiser.WwiseBank primary,
        IReadOnlyList<ME3Tweaks.Wwiser.WwiseBank> siblings)
    {
        var list = new List<ME3Tweaks.Wwiser.WwiseBank> { primary };
        if (siblings != null)
        {
            foreach (var b in siblings)
            {
                if (b != null && !ReferenceEquals(b, primary))
                    list.Add(b);
            }
        }
        return list;
    }

    private static (HircItemContainer Entry, ME3Tweaks.Wwiser.WwiseBank Bank) FindItemAcrossBanks(
        List<ME3Tweaks.Wwiser.WwiseBank> banks, uint id, WwiseHircNamespace ns)
    {
        foreach (var bank in banks)
        {
            var found = WwiseBankOperations.FindItem(bank, id, ns);
            if (found != null)
                return (found, bank);
        }
        return (null, null);
    }

    private static List<ME3Tweaks.Wwiser.WwiseBank> LoadOtherPackageBanks(IMEPackage pcc, int excludeUIndex)
    {
        var banks = new List<ME3Tweaks.Wwiser.WwiseBank>();
        if (pcc == null)
            return banks;
        foreach (var exp in pcc.Exports)
        {
            if (exp.UIndex == excludeUIndex || exp.ClassName != "WwiseBank")
                continue;
            try
            {
                var wb = exp.GetBinaryData<WwiseBank>()?.Bank;
                if (wb != null)
                    banks.Add(wb);
            }
            catch
            {
                // Ignore corrupt or legacy unparseable banks
            }
        }
        return banks;
    }
}
