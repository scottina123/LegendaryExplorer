using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using BinarySerialization;
using LegendaryExplorer.Tools.WwiseEditor;
using LegendaryExplorer.UnrealExtensions;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorerCore.Unreal;
using ME3Tweaks.Wwiser;
using ME3Tweaks.Wwiser.Formats;
using ME3Tweaks.Wwiser.Model;
using ME3Tweaks.Wwiser.Model.Action;
using ME3Tweaks.Wwiser.Model.Hierarchy;
using ME3Tweaks.Wwiser.Model.Hierarchy.Enums;
using ME3Tweaks.Wwiser.Model.ParameterNode;
using ME3Tweaks.Wwiser.Model.ParameterNode.Positioning;
using ME3Tweaks.Wwiser.Model.RTPC;
using CoreWwiseBank = LegendaryExplorerCore.Unreal.BinaryConverters.WwiseBank;
using WwiserAction = ME3Tweaks.Wwiser.Model.Hierarchy.Action;
using WwiserBank = ME3Tweaks.Wwiser.WwiseBank;
using WwiserEvent = ME3Tweaks.Wwiser.Model.Hierarchy.Event;
using WwiserSound = ME3Tweaks.Wwiser.Model.Hierarchy.Sound;

namespace LegendaryExplorer.Dialogs;

public enum WwiseAudioEffectKind
{
    KeepCustom,
    InheritParent,
    Dry,
    BuiltInPreset,
    DialoguePreset
}

public enum WwiseHelmetFilterMode
{
    Off,
    ToggleableRtpc,
    AlwaysOn
}

public enum WwiseTriStateOption
{
    NoChange,
    Enable,
    Disable
}

public enum WwiseNodeCategoryFilter
{
    All,
    EventsAndTargets,
    Sounds,
    ActorMixers,
    Containers,
    Music,
    ModifiedOnly
}

public sealed class WwiseAudioBusChoice
{
    public uint Id { get; init; }
    public string Name { get; init; }
    public string Category { get; init; }
    public bool IsMusicBus { get; init; }
    public string Display => Id == 0 ? Name : $"{Name} ({Id})";
    public string SearchKey { get; init; }

    public static WwiseAudioBusChoice Create(uint id, string name, string category, MEGame game)
    {
        bool isMusic = id != 0 && WwiseOutputBusOptions.SupportsMusicDucking(game, name);
        return new WwiseAudioBusChoice
        {
            Id = id,
            Name = name,
            Category = category,
            IsMusicBus = isMusic,
            SearchKey = $"{name} {category} {id} 0x{id:X8}".ToLowerInvariant()
        };
    }
}

public sealed class WwiseAudioEffectChoice
{
    public const string InheritKey = "__inherit__";
    public const string DryKey = "__dry__";
    public const string KeepCustomKey = "__custom__";

    public string Key { get; init; }
    public WwiseAudioEffectKind Kind { get; init; }
    public string Name { get; init; }
    public string Category { get; init; }
    public string ChainDescription { get; init; }
    internal IReadOnlyList<WwiseBankEffect> BuiltInChain { get; init; }
    public WwiseDialogueEffect DialoguePreset { get; init; }
    public string Display => string.IsNullOrEmpty(ChainDescription) ? Name : $"{Name} — {ChainDescription}";
    public string SearchKey { get; init; }

    internal static WwiseAudioEffectChoice Create(
        string key,
        WwiseAudioEffectKind kind,
        string name,
        string category,
        string chainDescription,
        IReadOnlyList<WwiseBankEffect> builtInChain = null,
        WwiseDialogueEffect dialoguePreset = null)
    {
        return new WwiseAudioEffectChoice
        {
            Key = key,
            Kind = kind,
            Name = name,
            Category = category,
            ChainDescription = chainDescription,
            BuiltInChain = builtInChain,
            DialoguePreset = dialoguePreset,
            SearchKey = $"{name} {category} {chainDescription} {dialoguePreset?.Game}".ToLowerInvariant()
        };
    }
}

public sealed class WwiseAttenuationOption
{
    public uint Id { get; init; }
    public string Display { get; init; }
}

public sealed class WwiseAudioNodeEditItem : INotifyPropertyChanged
{
    public ExportEntry BankExport { get; }
    public string BankName => BankExport.ObjectName.Instanced;
    public MEGame Game => BankExport.Game;
    public uint NodeId { get; }
    public HircType NodeType { get; }
    public string TypeLabel { get; }
    public IReadOnlyList<string> TriggeringEventNames { get; }
    public IReadOnlyList<uint> TriggeringEventIds { get; }
    public bool IsInitialTarget { get; }
    public int? TlkId { get; }
    public string TlkSubtitle { get; }
    public string TlkDisplayText => TlkId.HasValue
        ? string.IsNullOrWhiteSpace(TlkSubtitle)
            ? $"TLK {TlkId.Value}: subtitle not found"
            : $"TLK {TlkId.Value}: {TlkSubtitle}"
        : string.Empty;

    public string DisplayTitle { get; }
    public string IdDisplay => $"{NodeId} (0x{NodeId:X8})";
    public string EventSummary => TriggeringEventNames.Count > 0
        ? string.Join(", ", TriggeringEventNames)
        : string.Empty;

    public string InheritedBusSummary { get; }
    public string InheritedFxSummary { get; }
    public bool HasExistingStopEvent { get; }
    public bool IsRandSeqContainer => NodeType == HircType.RandomSequenceContainer;
    public bool IsMusicNode => NodeType is HircType.MusicTrack or HircType.MusicSegment
        or HircType.MusicRandomSequence or HircType.MusicSwitch;
    public bool IsContainerNode => NodeType is HircType.RandomSequenceContainer
        or HircType.SwitchContainer or HircType.LayerContainer;
    public bool HasCustomFxOriginally { get; }
    public string OriginalCustomFxSummary { get; }

    private readonly Snapshot original;
    private bool suppressModifiedCheck;

    private uint overrideBusId;
    public uint OverrideBusId
    {
        get => overrideBusId;
        set => SetField(ref overrideBusId, value, nameof(EffectiveBusSummary));
    }

    private string effectChoiceKey;
    public string EffectChoiceKey
    {
        get => effectChoiceKey;
        set => SetField(ref effectChoiceKey, value);
    }

    private WwiseHelmetFilterMode helmetFilterMode;
    public WwiseHelmetFilterMode HelmetFilterMode
    {
        get => helmetFilterMode;
        set => SetField(ref helmetFilterMode, value);
    }

    private bool duckAudio;
    public bool DuckAudio
    {
        get => duckAudio;
        set => SetField(ref duckAudio, value);
    }

    private bool applyBioWareAttenuation;
    public bool ApplyBioWareAttenuation
    {
        get => applyBioWareAttenuation;
        set
        {
            if (applyBioWareAttenuation == value) return;
            applyBioWareAttenuation = value;
            OnPropertyChanged();
            if (value && customAttenuationId != 0)
            {
                customAttenuationId = 0;
                OnPropertyChanged(nameof(CustomAttenuationId));
            }
            RecomputeModified();
        }
    }

    private double attenuationScalePercent = 100d;
    public double AttenuationScalePercent
    {
        get => attenuationScalePercent;
        set => SetField(ref attenuationScalePercent, Math.Clamp(value, 10d, 500d), nameof(AttenuationScaleDisplay));
    }

    public string AttenuationScaleDisplay =>
        $"{AttenuationScalePercent:0}% ({WwiseBankEffectPresets.StandardAttenuationOriginalMaxDistance * AttenuationScalePercent / 100d:0.#} max)";

    private uint customAttenuationId;
    public uint CustomAttenuationId
    {
        get => customAttenuationId;
        set
        {
            if (customAttenuationId == value) return;
            customAttenuationId = value;
            OnPropertyChanged();
            if (value != 0 && applyBioWareAttenuation)
            {
                applyBioWareAttenuation = false;
                OnPropertyChanged(nameof(ApplyBioWareAttenuation));
            }
            RecomputeModified();
        }
    }

    private bool loopInfinitely;
    public bool LoopInfinitely
    {
        get => loopInfinitely;
        set => SetField(ref loopInfinitely, value);
    }

    private bool createStopEvent;
    public bool CreateStopEvent
    {
        get => createStopEvent;
        set => SetField(ref createStopEvent, value);
    }

    private string volumeDbText = string.Empty;
    public string VolumeDbText
    {
        get => volumeDbText;
        set => SetField(ref volumeDbText, value ?? string.Empty);
    }

    private string pitchCentsText = string.Empty;
    public string PitchCentsText
    {
        get => pitchCentsText;
        set => SetField(ref pitchCentsText, value ?? string.Empty);
    }

    private string lpfText = string.Empty;
    public string LpfText
    {
        get => lpfText;
        set => SetField(ref lpfText, value ?? string.Empty);
    }

    private string hpfText = string.Empty;
    public string HpfText
    {
        get => hpfText;
        set => SetField(ref hpfText, value ?? string.Empty);
    }

    private string busVolumeDbText = string.Empty;
    public string BusVolumeDbText
    {
        get => busVolumeDbText;
        set => SetField(ref busVolumeDbText, value ?? string.Empty);
    }

    private string makeUpGainDbText = string.Empty;
    public string MakeUpGainDbText
    {
        get => makeUpGainDbText;
        set => SetField(ref makeUpGainDbText, value ?? string.Empty);
    }

    private string initialDelayMsText = string.Empty;
    public string InitialDelayMsText
    {
        get => initialDelayMsText;
        set => SetField(ref initialDelayMsText, value ?? string.Empty);
    }

    private string priorityText = string.Empty;
    public string PriorityText
    {
        get => priorityText;
        set => SetField(ref priorityText, value ?? string.Empty);
    }

    private bool bypassAllFx;
    public bool BypassAllFx
    {
        get => bypassAllFx;
        set => SetField(ref bypassAllFx, value);
    }

    private bool overrideParentPositioning;
    public bool OverrideParentPositioning
    {
        get => overrideParentPositioning;
        set => SetField(ref overrideParentPositioning, value);
    }

    private bool enable3DSpatialization;
    public bool Enable3DSpatialization
    {
        get => enable3DSpatialization;
        set => SetField(ref enable3DSpatialization, value);
    }

    private PositioningChunk.SpeakerPanningType speakerPanning;
    public PositioningChunk.SpeakerPanningType SpeakerPanning
    {
        get => speakerPanning;
        set => SetField(ref speakerPanning, value);
    }

    private bool positionAndOrientation;
    public bool PositionAndOrientation
    {
        get => positionAndOrientation;
        set => SetField(ref positionAndOrientation, value);
    }

    private bool enableAttenuationFlag;
    public bool EnableAttenuationFlag
    {
        get => enableAttenuationFlag;
        set => SetField(ref enableAttenuationFlag, value);
    }

    private bool enableDiffraction;
    public bool EnableDiffraction
    {
        get => enableDiffraction;
        set => SetField(ref enableDiffraction, value);
    }

    private bool holdEmitterPosAndOrient;
    public bool HoldEmitterPosAndOrient
    {
        get => holdEmitterPosAndOrient;
        set => SetField(ref holdEmitterPosAndOrient, value);
    }

    private ushort maxInstances;
    public ushort MaxInstances
    {
        get => maxInstances;
        set => SetField(ref maxInstances, value);
    }

    private bool overrideParentMaxInstances;
    public bool OverrideParentMaxInstances
    {
        get => overrideParentMaxInstances;
        set => SetField(ref overrideParentMaxInstances, value);
    }

    private bool killNewest;
    public bool KillNewest
    {
        get => killNewest;
        set => SetField(ref killNewest, value);
    }

    private bool useVirtualVoice;
    public bool UseVirtualVoice
    {
        get => useVirtualVoice;
        set => SetField(ref useVirtualVoice, value);
    }

    private AdvSettingsParams.VirtualQueueBehavior virtualQueueBehavior;
    public AdvSettingsParams.VirtualQueueBehavior VirtualQueueBehavior
    {
        get => virtualQueueBehavior;
        set => SetField(ref virtualQueueBehavior, value);
    }

    private AdvSettingsParams.BelowThresholdBehavior belowThresholdBehavior;
    public AdvSettingsParams.BelowThresholdBehavior BelowThresholdBehavior
    {
        get => belowThresholdBehavior;
        set => SetField(ref belowThresholdBehavior, value);
    }

    private uint directParentId;
    public uint DirectParentId
    {
        get => directParentId;
        set => SetField(ref directParentId, value);
    }

    private ContainerMode randSeqMode;
    public ContainerMode RandSeqMode
    {
        get => randSeqMode;
        set => SetField(ref randSeqMode, value);
    }

    private ushort randSeqLoopCount;
    public ushort RandSeqLoopCount
    {
        get => randSeqLoopCount;
        set => SetField(ref randSeqLoopCount, value);
    }

    private ushort randSeqAvoidRepeat;
    public ushort RandSeqAvoidRepeat
    {
        get => randSeqAvoidRepeat;
        set => SetField(ref randSeqAvoidRepeat, value);
    }

    private bool randSeqIsContinuous;
    public bool RandSeqIsContinuous
    {
        get => randSeqIsContinuous;
        set => SetField(ref randSeqIsContinuous, value);
    }

    private string userLabel = string.Empty;
    public string UserLabel
    {
        get => userLabel;
        set => SetField(ref userLabel, value ?? string.Empty);
    }

    private bool showAdvanced;
    public bool ShowAdvanced
    {
        get => showAdvanced;
        set
        {
            if (showAdvanced == value) return;
            showAdvanced = value;
            OnPropertyChanged();
        }
    }

    private bool isModified;
    public bool IsModified
    {
        get => isModified;
        private set
        {
            if (isModified == value) return;
            isModified = value;
            OnPropertyChanged();
            ModifiedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string EffectiveBusSummary => OverrideBusId == 0
        ? $"Inherit ({InheritedBusSummary})"
        : BusNameLookup?.Invoke(OverrideBusId) ?? $"Bus {OverrideBusId}";

    internal Func<uint, string> BusNameLookup { get; set; }

    public event EventHandler ModifiedChanged;
    public event PropertyChangedEventHandler PropertyChanged;

    internal WwiseAudioNodeEditItem(
        ExportEntry bankExport,
        HircItemContainer container,
        IReadOnlyList<string> triggeringEventNames,
        IReadOnlyList<uint> triggeringEventIds,
        bool isInitialTarget,
        int? tlkId,
        string tlkSubtitle,
        string inheritedBusSummary,
        string inheritedFxSummary,
        bool hasExistingStopEvent,
        string userLabel,
        string effectChoiceKey,
        bool hasCustomFxOriginally,
        string originalCustomFxSummary,
        WwiseHelmetFilterMode helmetFilterMode,
        bool duckAudio,
        bool applyBioWareAttenuation,
        double attenuationScalePercent,
        uint customAttenuationId,
        Func<uint, string> busNameLookup)
    {
        BankExport = bankExport;
        NodeId = container.Item.Id;
        NodeType = container.Type.Value;
        TypeLabel = WwiseHircSemanticFormatter.GetTypeName(NodeType);
        TriggeringEventNames = triggeringEventNames ?? [];
        TriggeringEventIds = triggeringEventIds ?? [];
        IsInitialTarget = isInitialTarget;
        TlkId = tlkId;
        TlkSubtitle = tlkSubtitle;
        InheritedBusSummary = inheritedBusSummary;
        InheritedFxSummary = inheritedFxSummary;
        HasExistingStopEvent = hasExistingStopEvent;
        HasCustomFxOriginally = hasCustomFxOriginally;
        OriginalCustomFxSummary = originalCustomFxSummary;
        BusNameLookup = busNameLookup;

        string primaryLabel = TriggeringEventNames.Count > 0
            ? string.Join(", ", TriggeringEventNames)
            : !string.IsNullOrWhiteSpace(userLabel)
                ? userLabel
                : $"{TypeLabel} {NodeId}";
        DisplayTitle = primaryLabel;

        var node = (IHasNode)container.Item;
        var nbp = node.NodeBaseParameters;
        var ip = nbp.InitialParams62;
        var pos = nbp.PositioningChunk;
        var adv = nbp.AdvSettingsParams;

        suppressModifiedCheck = true;
        overrideBusId = nbp.OverrideBusId;
        this.effectChoiceKey = effectChoiceKey;
        this.helmetFilterMode = helmetFilterMode;
        this.duckAudio = duckAudio;
        this.applyBioWareAttenuation = applyBioWareAttenuation;
        this.attenuationScalePercent = Math.Clamp(attenuationScalePercent, 10d, 500d);
        this.customAttenuationId = customAttenuationId;
        loopInfinitely = WwiseBankOperations.IsLoopingIndefinitely(node);
        createStopEvent = false;

        volumeDbText = FormatFloatParam(ip, PropId.Volume);
        pitchCentsText = FormatFloatParam(ip, PropId.Pitch);
        lpfText = FormatFloatParam(ip, PropId.LPF);
        hpfText = FormatFloatParam(ip, PropId.HPF);
        busVolumeDbText = FormatFloatParam(ip, PropId.BusVolume);
        makeUpGainDbText = FormatFloatParam(ip, PropId.MakeUpGain);
        initialDelayMsText = FormatIntParam(ip, PropId.InitialDelay);
        priorityText = FormatFloatParam(ip, PropId.Priority);

        bypassAllFx = (nbp.FxParams.BitsFxBypass & 0x10) != 0;
        overrideParentPositioning = pos.HasPositioning;
        enable3DSpatialization = pos.Has3DPositioning;
        speakerPanning = pos.PanningType;
        positionAndOrientation = pos.Mode.HasFlag(SpatializationMode.PositionAndOrientation);
        enableAttenuationFlag = pos.Mode.HasFlag(SpatializationMode.EnableAttenuation);
        enableDiffraction = pos.Mode.HasFlag(SpatializationMode.EnableDiffraction);
        holdEmitterPosAndOrient = pos.Mode.HasFlag(SpatializationMode.HoldEmitterPosAndOrient);

        maxInstances = adv.MaxNumInstance;
        overrideParentMaxInstances = adv.IsMaxNumInstOverrideParent;
        killNewest = adv.KillNewest;
        useVirtualVoice = adv.UseVirtualBehavior;
        virtualQueueBehavior = adv.QueueBehavior;
        belowThresholdBehavior = adv.ThresholdBehavior;
        directParentId = nbp.DirectParentId;

        if (container.Item is RandSeqContainer rs)
        {
            randSeqMode = rs.Mode;
            randSeqLoopCount = rs.LoopCount;
            randSeqAvoidRepeat = rs.AvoidRepeatCount;
            randSeqIsContinuous = rs.RanSeqFlags.IsContinuous;
        }

        this.userLabel = userLabel ?? string.Empty;
        original = CaptureSnapshot();
        suppressModifiedCheck = false;
    }

    public void ResetToOriginal()
    {
        suppressModifiedCheck = true;
        OverrideBusId = original.OverrideBusId;
        EffectChoiceKey = original.EffectChoiceKey;
        HelmetFilterMode = original.HelmetFilterMode;
        DuckAudio = original.DuckAudio;
        ApplyBioWareAttenuation = original.ApplyBioWareAttenuation;
        AttenuationScalePercent = original.AttenuationScalePercent;
        CustomAttenuationId = original.CustomAttenuationId;
        LoopInfinitely = original.LoopInfinitely;
        CreateStopEvent = false;
        VolumeDbText = original.VolumeDbText;
        PitchCentsText = original.PitchCentsText;
        LpfText = original.LpfText;
        HpfText = original.HpfText;
        BusVolumeDbText = original.BusVolumeDbText;
        MakeUpGainDbText = original.MakeUpGainDbText;
        InitialDelayMsText = original.InitialDelayMsText;
        PriorityText = original.PriorityText;
        BypassAllFx = original.BypassAllFx;
        OverrideParentPositioning = original.OverrideParentPositioning;
        Enable3DSpatialization = original.Enable3DSpatialization;
        SpeakerPanning = original.SpeakerPanning;
        PositionAndOrientation = original.PositionAndOrientation;
        EnableAttenuationFlag = original.EnableAttenuationFlag;
        EnableDiffraction = original.EnableDiffraction;
        HoldEmitterPosAndOrient = original.HoldEmitterPosAndOrient;
        MaxInstances = original.MaxInstances;
        OverrideParentMaxInstances = original.OverrideParentMaxInstances;
        KillNewest = original.KillNewest;
        UseVirtualVoice = original.UseVirtualVoice;
        VirtualQueueBehavior = original.VirtualQueueBehavior;
        BelowThresholdBehavior = original.BelowThresholdBehavior;
        DirectParentId = original.DirectParentId;
        RandSeqMode = original.RandSeqMode;
        RandSeqLoopCount = original.RandSeqLoopCount;
        RandSeqAvoidRepeat = original.RandSeqAvoidRepeat;
        RandSeqIsContinuous = original.RandSeqIsContinuous;
        UserLabel = original.UserLabel;
        suppressModifiedCheck = false;
        RecomputeModified();
    }

    internal bool HasFxOrHelmetChanged =>
        EffectChoiceKey != original.EffectChoiceKey || HelmetFilterMode != original.HelmetFilterMode;

    internal bool HasAttenuationChanged =>
        ApplyBioWareAttenuation != original.ApplyBioWareAttenuation ||
        Math.Abs(AttenuationScalePercent - original.AttenuationScalePercent) > 0.05d ||
        CustomAttenuationId != original.CustomAttenuationId;

    internal bool HasPositioningChanged =>
        OverrideParentPositioning != original.OverrideParentPositioning ||
        Enable3DSpatialization != original.Enable3DSpatialization ||
        SpeakerPanning != original.SpeakerPanning ||
        PositionAndOrientation != original.PositionAndOrientation ||
        EnableAttenuationFlag != original.EnableAttenuationFlag ||
        EnableDiffraction != original.EnableDiffraction ||
        HoldEmitterPosAndOrient != original.HoldEmitterPosAndOrient;

    internal bool HasUserLabelChanged => !string.Equals(UserLabel.Trim(), original.UserLabel.Trim(), StringComparison.Ordinal);

    private Snapshot CaptureSnapshot() => new(
        overrideBusId, effectChoiceKey, helmetFilterMode, duckAudio,
        applyBioWareAttenuation, attenuationScalePercent, customAttenuationId,
        loopInfinitely, createStopEvent,
        volumeDbText, pitchCentsText, lpfText, hpfText, busVolumeDbText, makeUpGainDbText,
        initialDelayMsText, priorityText, bypassAllFx,
        overrideParentPositioning, enable3DSpatialization, speakerPanning,
        positionAndOrientation, enableAttenuationFlag, enableDiffraction, holdEmitterPosAndOrient,
        maxInstances, overrideParentMaxInstances, killNewest, useVirtualVoice,
        virtualQueueBehavior, belowThresholdBehavior, directParentId,
        randSeqMode, randSeqLoopCount, randSeqAvoidRepeat, randSeqIsContinuous, userLabel);

    private void RecomputeModified()
    {
        if (suppressModifiedCheck) return;
        var current = CaptureSnapshot();
        IsModified = current != original;
    }

    private void SetField<T>(ref T field, T value, string dependentProperty = null, [CallerMemberName] string name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnPropertyChanged(name);
        if (dependentProperty != null) OnPropertyChanged(dependentProperty);
        RecomputeModified();
    }

    private void OnPropertyChanged([CallerMemberName] string name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private static string FormatFloatParam(InitialParamsV62 ip, PropId propId)
    {
        int idx = ip.ParameterIds.FindIndex(p => p.PropValue == propId);
        if (idx < 0 || idx >= ip.ParameterValues.Count) return string.Empty;
        return ip.ParameterValues[idx].RawFloat.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static string FormatIntParam(InitialParamsV62 ip, PropId propId)
    {
        int idx = ip.ParameterIds.FindIndex(p => p.PropValue == propId);
        if (idx < 0 || idx >= ip.ParameterValues.Count) return string.Empty;
        return ip.ParameterValues[idx].RawInt.ToString(CultureInfo.InvariantCulture);
    }

    private sealed record Snapshot(
        uint OverrideBusId,
        string EffectChoiceKey,
        WwiseHelmetFilterMode HelmetFilterMode,
        bool DuckAudio,
        bool ApplyBioWareAttenuation,
        double AttenuationScalePercent,
        uint CustomAttenuationId,
        bool LoopInfinitely,
        bool CreateStopEvent,
        string VolumeDbText,
        string PitchCentsText,
        string LpfText,
        string HpfText,
        string BusVolumeDbText,
        string MakeUpGainDbText,
        string InitialDelayMsText,
        string PriorityText,
        bool BypassAllFx,
        bool OverrideParentPositioning,
        bool Enable3DSpatialization,
        PositioningChunk.SpeakerPanningType SpeakerPanning,
        bool PositionAndOrientation,
        bool EnableAttenuationFlag,
        bool EnableDiffraction,
        bool HoldEmitterPosAndOrient,
        ushort MaxInstances,
        bool OverrideParentMaxInstances,
        bool KillNewest,
        bool UseVirtualVoice,
        AdvSettingsParams.VirtualQueueBehavior VirtualQueueBehavior,
        AdvSettingsParams.BelowThresholdBehavior BelowThresholdBehavior,
        uint DirectParentId,
        ContainerMode RandSeqMode,
        ushort RandSeqLoopCount,
        ushort RandSeqAvoidRepeat,
        bool RandSeqIsContinuous,
        string UserLabel);
}

public sealed class WwiseBatchEditSpec
{
    public uint? OverrideBusId { get; set; }
    public string EffectChoiceKey { get; set; }
    public WwiseHelmetFilterMode? HelmetFilterMode { get; set; }
    public WwiseTriStateOption DuckAudio { get; set; } = WwiseTriStateOption.NoChange;
    public WwiseTriStateOption BioWareAttenuation { get; set; } = WwiseTriStateOption.NoChange;
    public double? AttenuationScalePercent { get; set; }
    public WwiseTriStateOption LoopInfinitely { get; set; } = WwiseTriStateOption.NoChange;
    public bool? CreateStopEvent { get; set; }
    public string VolumeDbText { get; set; }
    public bool ClearVolumeDb { get; set; }
    public string PitchCentsText { get; set; }
    public bool ClearPitchCents { get; set; }
    public string LpfText { get; set; }
    public bool ClearLpf { get; set; }
    public string HpfText { get; set; }
    public bool ClearHpf { get; set; }
    public string BusVolumeDbText { get; set; }
    public bool ClearBusVolumeDb { get; set; }
    public string MakeUpGainDbText { get; set; }
    public bool ClearMakeUpGainDb { get; set; }
    public string InitialDelayMsText { get; set; }
    public bool ClearInitialDelayMs { get; set; }
    public string PriorityText { get; set; }
    public bool ClearPriority { get; set; }
    public WwiseTriStateOption BypassAllFx { get; set; } = WwiseTriStateOption.NoChange;
    public WwiseTriStateOption OverrideParentPositioning { get; set; } = WwiseTriStateOption.NoChange;
    public WwiseTriStateOption Enable3DSpatialization { get; set; } = WwiseTriStateOption.NoChange;
    public PositioningChunk.SpeakerPanningType? SpeakerPanning { get; set; }
    public WwiseTriStateOption EnableDiffraction { get; set; } = WwiseTriStateOption.NoChange;
    public ushort? MaxInstances { get; set; }
    public WwiseTriStateOption OverrideParentMaxInstances { get; set; } = WwiseTriStateOption.NoChange;
    public WwiseTriStateOption KillNewest { get; set; } = WwiseTriStateOption.NoChange;
    public WwiseTriStateOption UseVirtualVoice { get; set; } = WwiseTriStateOption.NoChange;

    public bool HasAnyChange =>
        OverrideBusId.HasValue ||
        EffectChoiceKey != null ||
        HelmetFilterMode.HasValue ||
        DuckAudio != WwiseTriStateOption.NoChange ||
        BioWareAttenuation != WwiseTriStateOption.NoChange ||
        LoopInfinitely != WwiseTriStateOption.NoChange ||
        CreateStopEvent.HasValue ||
        !string.IsNullOrWhiteSpace(VolumeDbText) || ClearVolumeDb ||
        !string.IsNullOrWhiteSpace(PitchCentsText) || ClearPitchCents ||
        !string.IsNullOrWhiteSpace(LpfText) || ClearLpf ||
        !string.IsNullOrWhiteSpace(HpfText) || ClearHpf ||
        !string.IsNullOrWhiteSpace(BusVolumeDbText) || ClearBusVolumeDb ||
        !string.IsNullOrWhiteSpace(MakeUpGainDbText) || ClearMakeUpGainDb ||
        !string.IsNullOrWhiteSpace(InitialDelayMsText) || ClearInitialDelayMs ||
        !string.IsNullOrWhiteSpace(PriorityText) || ClearPriority ||
        BypassAllFx != WwiseTriStateOption.NoChange ||
        OverrideParentPositioning != WwiseTriStateOption.NoChange ||
        Enable3DSpatialization != WwiseTriStateOption.NoChange ||
        SpeakerPanning.HasValue ||
        EnableDiffraction != WwiseTriStateOption.NoChange ||
        MaxInstances.HasValue ||
        OverrideParentMaxInstances != WwiseTriStateOption.NoChange ||
        KillNewest != WwiseTriStateOption.NoChange ||
        UseVirtualVoice != WwiseTriStateOption.NoChange;

    public void ApplyTo(IEnumerable<WwiseAudioNodeEditItem> items)
    {
        foreach (var item in items)
        {
            if (OverrideBusId.HasValue) item.OverrideBusId = OverrideBusId.Value;
            if (EffectChoiceKey != null) item.EffectChoiceKey = EffectChoiceKey;
            if (HelmetFilterMode.HasValue) item.HelmetFilterMode = HelmetFilterMode.Value;
            if (DuckAudio != WwiseTriStateOption.NoChange) item.DuckAudio = DuckAudio == WwiseTriStateOption.Enable;
            if (BioWareAttenuation != WwiseTriStateOption.NoChange)
            {
                bool enableAtt = BioWareAttenuation == WwiseTriStateOption.Enable;
                item.ApplyBioWareAttenuation = enableAtt;
                if (enableAtt)
                {
                    item.CustomAttenuationId = 0;
                    if (AttenuationScalePercent.HasValue)
                        item.AttenuationScalePercent = AttenuationScalePercent.Value;
                }
                else
                {
                    item.CustomAttenuationId = 0;
                    item.EnableAttenuationFlag = false;
                }
            }
            if (LoopInfinitely != WwiseTriStateOption.NoChange)
                item.LoopInfinitely = LoopInfinitely == WwiseTriStateOption.Enable;
            if (CreateStopEvent == true && !item.HasExistingStopEvent)
                item.CreateStopEvent = true;
            else if (CreateStopEvent == false)
                item.CreateStopEvent = false;

            if (ClearVolumeDb) item.VolumeDbText = string.Empty;
            else if (!string.IsNullOrWhiteSpace(VolumeDbText)) item.VolumeDbText = VolumeDbText.Trim();

            if (ClearPitchCents) item.PitchCentsText = string.Empty;
            else if (!string.IsNullOrWhiteSpace(PitchCentsText)) item.PitchCentsText = PitchCentsText.Trim();

            if (ClearLpf) item.LpfText = string.Empty;
            else if (!string.IsNullOrWhiteSpace(LpfText)) item.LpfText = LpfText.Trim();

            if (ClearHpf) item.HpfText = string.Empty;
            else if (!string.IsNullOrWhiteSpace(HpfText)) item.HpfText = HpfText.Trim();

            if (ClearBusVolumeDb) item.BusVolumeDbText = string.Empty;
            else if (!string.IsNullOrWhiteSpace(BusVolumeDbText)) item.BusVolumeDbText = BusVolumeDbText.Trim();

            if (ClearMakeUpGainDb) item.MakeUpGainDbText = string.Empty;
            else if (!string.IsNullOrWhiteSpace(MakeUpGainDbText)) item.MakeUpGainDbText = MakeUpGainDbText.Trim();

            if (ClearInitialDelayMs) item.InitialDelayMsText = string.Empty;
            else if (!string.IsNullOrWhiteSpace(InitialDelayMsText)) item.InitialDelayMsText = InitialDelayMsText.Trim();

            if (ClearPriority) item.PriorityText = string.Empty;
            else if (!string.IsNullOrWhiteSpace(PriorityText)) item.PriorityText = PriorityText.Trim();

            if (BypassAllFx != WwiseTriStateOption.NoChange)
                item.BypassAllFx = BypassAllFx == WwiseTriStateOption.Enable;
            if (OverrideParentPositioning != WwiseTriStateOption.NoChange)
                item.OverrideParentPositioning = OverrideParentPositioning == WwiseTriStateOption.Enable;
            if (Enable3DSpatialization != WwiseTriStateOption.NoChange)
                item.Enable3DSpatialization = Enable3DSpatialization == WwiseTriStateOption.Enable;
            if (SpeakerPanning.HasValue)
                item.SpeakerPanning = SpeakerPanning.Value;
            if (EnableDiffraction != WwiseTriStateOption.NoChange)
                item.EnableDiffraction = EnableDiffraction == WwiseTriStateOption.Enable;
            if (MaxInstances.HasValue)
                item.MaxInstances = MaxInstances.Value;
            if (OverrideParentMaxInstances != WwiseTriStateOption.NoChange)
                item.OverrideParentMaxInstances = OverrideParentMaxInstances == WwiseTriStateOption.Enable;
            if (KillNewest != WwiseTriStateOption.NoChange)
                item.KillNewest = KillNewest == WwiseTriStateOption.Enable;
            if (UseVirtualVoice != WwiseTriStateOption.NoChange)
                item.UseVirtualVoice = UseVirtualVoice == WwiseTriStateOption.Enable;
        }
    }
}

public sealed record WwiseAudioApplyResult(int ModifiedBankCount, int ModifiedNodeCount, int CreatedStopEvents);

/// <summary>
/// Loads, inspects, filters, and saves WwiseBank / WwiseEvent HIRC audio settings directly from Package Editor.
/// </summary>
public sealed class WwiseAudioSettingsSession
{
    public const string Le2RadioKey = "builtin:le2_radio";
    public const string Le2HologramKey = "builtin:le2_hologram";
    public const string Le3RadioKey = "builtin:le3_radio";
    public const string Le3QecKey = "builtin:le3_qec";
    public const string FactoryRadioKey = "builtin:factory_radio";

    private sealed class LoadedBank
    {
        public ExportEntry Export { get; init; }
        public CoreWwiseBank OriginalCoreBank { get; init; }
        public WwiserBank BeforeSnapshot { get; init; }
        public WwiserBank WorkingBank { get; init; }
        public Dictionary<WwiseHircKey, string> Labels { get; init; }
    }

    public IMEPackage Package { get; }
    public MEGame Game => Package.Game;
    public bool StartedFromEvents { get; }
    public IReadOnlyList<ExportEntry> SourceExports { get; }
    public IReadOnlyList<ExportEntry> TargetBanks { get; }
    public IReadOnlyList<string> Warnings { get; }
    public IReadOnlyList<WwiseAudioBusChoice> BusChoices { get; }
    public IReadOnlyList<WwiseAudioEffectChoice> EffectChoices { get; }
    public IReadOnlyList<WwiseAudioEffectChoice> RowEffectChoices { get; }
    public IReadOnlyList<WwiseAttenuationOption> BankAttenuations { get; }
    public IReadOnlyList<WwiseAudioNodeEditItem> AllItems { get; }

    private readonly Dictionary<int, LoadedBank> loadedBanks;
    private readonly Dictionary<uint, string> busNamesById;
    private readonly Dictionary<string, WwiseAudioEffectChoice> effectsByKey;

    private WwiseAudioSettingsSession(
        IMEPackage package,
        bool startedFromEvents,
        IReadOnlyList<ExportEntry> sourceExports,
        Dictionary<int, LoadedBank> loadedBanks,
        IReadOnlyList<string> warnings,
        IReadOnlyList<WwiseAudioBusChoice> busChoices,
        Dictionary<uint, string> busNamesById,
        IReadOnlyList<WwiseAudioEffectChoice> effectChoices,
        IReadOnlyList<WwiseAttenuationOption> bankAttenuations,
        IReadOnlyList<WwiseAudioNodeEditItem> allItems)
    {
        Package = package;
        StartedFromEvents = startedFromEvents;
        SourceExports = sourceExports;
        this.loadedBanks = loadedBanks;
        TargetBanks = loadedBanks.Values.Select(b => b.Export).OrderBy(e => e.UIndex).ToList();
        Warnings = warnings;
        BusChoices = busChoices;
        this.busNamesById = busNamesById;
        EffectChoices = effectChoices;
        RowEffectChoices = [WwiseAudioEffectChoice.Create(WwiseAudioEffectChoice.KeepCustomKey,
            WwiseAudioEffectKind.KeepCustom, "Custom FX (keep existing)", "Existing", null), .. effectChoices];
        effectsByKey = RowEffectChoices.ToDictionary(e => e.Key, StringComparer.Ordinal);
        BankAttenuations = bankAttenuations;
        AllItems = allItems;
    }

    public static bool CanOpenForExports(IEnumerable<ExportEntry> exports)
    {
        if (exports == null) return false;
        return exports.Any(IsSupportedTargetExport);
    }

    public static bool IsSupportedTargetExport(ExportEntry export) =>
        export is { IsDefaultObject: false, FileRef: not null } &&
        export.ClassName is "WwiseBank" or "WwiseEvent" &&
        export.Game is MEGame.LE2 or MEGame.LE3;

    public static WwiseAudioSettingsSession Create(IMEPackage package, IReadOnlyList<ExportEntry> selectedExports)
    {
        if (package == null) throw new ArgumentNullException(nameof(package));
        var validExports = (selectedExports ?? [])
            .Where(e => e != null && ReferenceEquals(e.FileRef, package) && !e.IsDefaultObject && e.ClassName is "WwiseBank" or "WwiseEvent")
            .Distinct()
            .ToList();

        var warnings = new List<string>();
        var selectedBanks = validExports.Where(e => e.ClassName == "WwiseBank").ToList();
        var selectedEvents = validExports.Where(e => e.ClassName == "WwiseEvent").ToList();
        bool startedFromEvents = selectedEvents.Count > 0 && selectedBanks.Count == 0;

        // Index all WwiseEvent exports in the package by HIRC Event ID
        var eventExportsById = new Dictionary<uint, List<ExportEntry>>();
        foreach (var evExp in package.Exports.Where(e => e.ClassName == "WwiseEvent" && !e.IsDefaultObject))
        {
            uint evId = WwisePackageSync.GetEventId(evExp);
            if (evId == 0) evId = WwiseHelper.GetId(evExp.ObjectName.Name);
            if (evId == 0) continue;
            if (!eventExportsById.TryGetValue(evId, out var list))
            {
                list = [];
                eventExportsById[evId] = list;
            }
            list.Add(evExp);
        }

        // Resolve bank exports to load
        var bankExportsToLoad = new List<ExportEntry>(selectedBanks);
        var bankUIndexes = bankExportsToLoad.Select(b => b.UIndex).ToHashSet();
        var targetEventIdsByBank = new Dictionary<int, HashSet<uint>>();

        // Lazy cache of package banks if we need to scan for events whose Bank ref is missing or external
        List<(ExportEntry Export, CoreWwiseBank Core, WwiserBank Bank)> scannedPackageBanks = null;
        List<(ExportEntry Export, CoreWwiseBank Core, WwiserBank Bank)> GetAllPackageBanks()
        {
            if (scannedPackageBanks != null) return scannedPackageBanks;
            scannedPackageBanks = [];
            foreach (var bExp in package.Exports.Where(e => e.ClassName == "WwiseBank" && !e.IsDefaultObject))
            {
                try
                {
                    var core = bExp.GetBinaryData<CoreWwiseBank>();
                    if (core.BnkFile is { Length: > 0 } && !core.IsLegacyLE2(package.Game))
                    {
                        using var ms = new MemoryStream(core.BnkFile, writable: false);
                        var parsed = WwiseBankParser.Deserialize(ms);
                        scannedPackageBanks.Add((bExp, core, parsed));
                    }
                }
                catch
                {
                    // Skip unreadable banks during fallback scan
                }
            }
            return scannedPackageBanks;
        }

        foreach (var evExp in selectedEvents)
        {
            uint evId = WwisePackageSync.GetEventId(evExp);
            if (evId == 0) evId = WwiseHelper.GetId(evExp.ObjectName.Name);

            ExportEntry resolvedBank = null;
            int? bankIdx = WwisePackageSync.GetEventBankIndex(evExp);
            if (bankIdx is > 0 && package.IsUExport(bankIdx.Value))
            {
                var candidate = package.GetUExport(bankIdx.Value);
                if (candidate.ClassName == "WwiseBank" && !candidate.IsDefaultObject)
                    resolvedBank = candidate;
            }

            if (resolvedBank == null && evId != 0)
            {
                var scanMatch = GetAllPackageBanks().FirstOrDefault(b =>
                    WwiseBankOperations.FindItem(b.Bank, evId, WwiseHircNamespace.Event) != null);
                resolvedBank = scanMatch.Export;
            }

            if (resolvedBank == null)
            {
                warnings.Add($"Could not locate a local WwiseBank export in this package for WwiseEvent '{evExp.ObjectName.Instanced}'.");
                continue;
            }

            if (bankUIndexes.Add(resolvedBank.UIndex))
                bankExportsToLoad.Add(resolvedBank);
            if (evId != 0)
            {
                if (!targetEventIdsByBank.TryGetValue(resolvedBank.UIndex, out var idSet))
                {
                    idSet = [];
                    targetEventIdsByBank[resolvedBank.UIndex] = idSet;
                }
                idSet.Add(evId);
            }
        }

        var loadedBanks = new Dictionary<int, LoadedBank>();
        foreach (var bankExport in bankExportsToLoad)
        {
            try
            {
                var core = bankExport.GetBinaryData<CoreWwiseBank>();
                if (core.IsLegacyLE2(package.Game))
                {
                    warnings.Add($"WwiseBank '{bankExport.ObjectName.Instanced}' is a legacy LE2 v38 bank and cannot be edited.");
                    continue;
                }
                if (core.BnkFile is not { Length: > 0 })
                {
                    warnings.Add($"WwiseBank '{bankExport.ObjectName.Instanced}' has no bank binary data.");
                    continue;
                }

                WwiserBank working;
                WwiserBank before;
                using (var ms = new MemoryStream(core.BnkFile, writable: false))
                    working = WwiseBankParser.Deserialize(ms);
                using (var ms = new MemoryStream(core.BnkFile, writable: false))
                    before = WwiseBankParser.Deserialize(ms);

                if (working.BKHD.BankGeneratorVersion != WwiseBankFactory.LEWwiseVersion)
                {
                    warnings.Add($"WwiseBank '{bankExport.ObjectName.Instanced}' uses unsupported Wwise version {working.BKHD.BankGeneratorVersion} (expected {WwiseBankFactory.LEWwiseVersion}).");
                    continue;
                }

                working.HIRC ??= new HierarchyChunk { Items = [] };
                var labels = WwiseNodeLabels.Read(bankExport).ToDictionary(kv => kv.Key, kv => kv.Value);
                loadedBanks[bankExport.UIndex] = new LoadedBank
                {
                    Export = bankExport,
                    OriginalCoreBank = core,
                    BeforeSnapshot = before,
                    WorkingBank = working,
                    Labels = labels
                };
            }
            catch (Exception ex)
            {
                warnings.Add($"Failed to load WwiseBank '{bankExport.ObjectName.Instanced}': {ex.Message}");
            }
        }

        var (busChoices, busNamesById) = BuildBusCatalog(package.Game, loadedBanks.Values.Select(b => b.WorkingBank));
        var effectChoices = BuildEffectCatalog(package.Game);
        var bankAttenuations = BuildAttenuationCatalog(loadedBanks.Values.Select(b => b.WorkingBank));
        var tlkCache = new Dictionary<int, string>();
        var items = new List<WwiseAudioNodeEditItem>();

        foreach (var loaded in loadedBanks.Values.OrderBy(b => b.Export.UIndex))
        {
            var bank = loaded.WorkingBank;
            var routing = WwiseBusRouting.FromBank(bank);
            var hircItems = bank.HIRC?.Items ?? [];

            // Map AudioNode ID -> triggering Events + Stop presence
            var eventsByTarget = new Dictionary<uint, List<(uint EventId, string Name)>>();
            var stopTargetIds = new HashSet<uint>();
            var actionsById = hircItems.Select(c => c.Item).OfType<WwiserAction>()
                .GroupBy(a => a.Id).ToDictionary(g => g.Key, g => g.First());

            foreach (var ev in hircItems.Select(c => c.Item).OfType<WwiserEvent>())
            {
                string evName = ResolveEventName(ev.Id, loaded.Export, loaded.Labels, eventExportsById);
                foreach (uint actId in ev.ActionIds)
                {
                    if (!actionsById.TryGetValue(actId, out var act) || act.TargetId == 0) continue;
                    if (act.Type.Value == ActionTypeValue.Stop)
                    {
                        if (WwisePackageSync.IsDirectStopAction(act, WwiseActionScope.GameObject))
                            stopTargetIds.Add(act.TargetId);
                        continue;
                    }
                    if (act.Type.Value is ActionTypeValue.Play or ActionTypeValue.PlayAndContinue)
                    {
                        if (!eventsByTarget.TryGetValue(act.TargetId, out var list))
                        {
                            list = [];
                            eventsByTarget[act.TargetId] = list;
                        }
                        if (!list.Any(x => x.EventId == ev.Id))
                            list.Add((ev.Id, evName));
                    }
                }
            }

            // Determine initial target node IDs when opened from WwiseEvent(s)
            var initialTargetNodeIds = new HashSet<uint>();
            if (targetEventIdsByBank.TryGetValue(loaded.Export.UIndex, out var selectedEvIds))
            {
                foreach (uint selEvId in selectedEvIds)
                {
                    if (WwiseBankOperations.FindItem(bank, selEvId, WwiseHircNamespace.Event)?.Item is not WwiserEvent ev)
                        continue;
                    foreach (uint actId in ev.ActionIds)
                    {
                        if (actionsById.TryGetValue(actId, out var act) && act.TargetId != 0)
                        {
                            if (WwiseBankOperations.FindItem(bank, act.TargetId, WwiseHircNamespace.AudioNode)?.Item is IHasNode)
                                initialTargetNodeIds.Add(act.TargetId);
                        }
                    }
                }
            }

            var nodesById = hircItems
                .Where(c => c.Item is IHasNode)
                .GroupBy(c => c.Item.Id)
                .ToDictionary(g => g.Key, g => g.First());

            var attById = hircItems
                .Select(c => c.Item)
                .OfType<Attenuation>()
                .GroupBy(a => a.Id)
                .ToDictionary(g => g.Key, g => g.First());

            foreach (var container in hircItems)
            {
                if (container.Item is not IHasNode node) continue;
                uint nodeId = container.Item.Id;

                var evList = eventsByTarget.GetValueOrDefault(nodeId) ?? [];
                var evNames = evList.Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var evIds = evList.Select(e => e.EventId).Distinct().ToList();

                loaded.Labels.TryGetValue(new WwiseHircKey(nodeId, WwiseHircNamespace.AudioNode), out string userLabel);

                // Resolve TLK ID & subtitle from event name, user label, or stream name
                int? tlkId = null;
                foreach (string name in evNames)
                {
                    tlkId = WwiseTlkLookup.TryGetTlkId(name);
                    if (tlkId.HasValue) break;
                }
                if (!tlkId.HasValue && !string.IsNullOrWhiteSpace(userLabel))
                    tlkId = WwiseTlkLookup.TryGetTlkId(userLabel);
                string tlkSubtitle = tlkId.HasValue ? WwiseTlkLookup.Resolve(tlkId.Value, package, tlkCache) : null;

                // Resolve inherited bus & FX from parent chain
                uint parentId = node.NodeBaseParameters.DirectParentId;
                string inheritedBusSummary = ResolveInheritedBusSummary(routing, parentId, busNamesById);
                string inheritedFxSummary = ResolveInheritedFxSummary(bank, nodesById, parentId, package.Game);

                // Inspect current FX & Helmet state on this node
                var (effectKey, helmetMode, hasCustomFx, customFxSummary) = InspectNodeFxAndHelmet(
                    node.NodeBaseParameters, package.Game, effectChoices);

                // Inspect current BioWare Ducking state
                bool hasDucking = package.Game == MEGame.LE2
                    ? WwiseBankEffectPresets.HasLe2MusicDuckingOnAllTargets(bank, [nodeId])
                    : WwiseBankEffectPresets.HasMusicDuckingOnAllScopes([node]);

                // Inspect current Attenuation state
                var (applyStdAtt, attScalePct, customAttId) = InspectNodeAttenuation(
                    node.NodeBaseParameters, bank, attById, package.Game);

                bool isInitial = !startedFromEvents || initialTargetNodeIds.Contains(nodeId);

                items.Add(new WwiseAudioNodeEditItem(
                    loaded.Export,
                    container,
                    evNames,
                    evIds,
                    isInitial,
                    tlkId,
                    tlkSubtitle,
                    inheritedBusSummary,
                    inheritedFxSummary,
                    stopTargetIds.Contains(nodeId),
                    userLabel,
                    effectKey,
                    hasCustomFx,
                    customFxSummary,
                    helmetMode,
                    hasDucking,
                    applyStdAtt,
                    attScalePct,
                    customAttId,
                    id => busNamesById.TryGetValue(id, out string bName) ? bName : $"Bus {id}"));
            }
        }

        // Order: initial targets first, then events/sounds, then containers, then actor-mixers, then music
        items = items
            .OrderByDescending(i => i.IsInitialTarget)
            .ThenBy(i => i.BankExport.UIndex)
            .ThenBy(i => NodeSortOrder(i))
            .ThenBy(i => i.DisplayTitle, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.NodeId)
            .ToList();

        return new WwiseAudioSettingsSession(
            package,
            startedFromEvents,
            validExports,
            loadedBanks,
            warnings,
            busChoices,
            busNamesById,
            effectChoices,
            bankAttenuations,
            items);
    }

    public static bool MatchesBusFilter(WwiseAudioBusChoice bus, string filterText)
    {
        if (bus == null) return false;
        return MatchesTokens(bus.SearchKey, filterText);
    }

    public static bool MatchesEffectFilter(WwiseAudioEffectChoice effect, string filterText)
    {
        if (effect == null) return false;
        return MatchesTokens(effect.SearchKey, filterText);
    }

    public static bool MatchesNodeFilter(
        WwiseAudioNodeEditItem item,
        string filterText,
        WwiseNodeCategoryFilter category,
        bool showAllBankNodes,
        IReadOnlyDictionary<string, WwiseAudioEffectChoice> effectLookup = null)
    {
        if (item == null) return false;
        if (!showAllBankNodes && !item.IsInitialTarget) return false;

        bool matchesCategory = category switch
        {
            WwiseNodeCategoryFilter.EventsAndTargets => item.TriggeringEventNames.Count > 0 || item.IsInitialTarget,
            WwiseNodeCategoryFilter.Sounds => item.NodeType == HircType.Sound,
            WwiseNodeCategoryFilter.ActorMixers => item.NodeType == HircType.ActorMixer,
            WwiseNodeCategoryFilter.Containers => item.IsContainerNode,
            WwiseNodeCategoryFilter.Music => item.IsMusicNode,
            WwiseNodeCategoryFilter.ModifiedOnly => item.IsModified,
            _ => true
        };
        if (!matchesCategory) return false;

        if (string.IsNullOrWhiteSpace(filterText)) return true;

        string effectName = effectLookup != null && effectLookup.TryGetValue(item.EffectChoiceKey, out var eff)
            ? eff.Name
            : item.EffectChoiceKey;

        string haystack = string.Join(' ',
            item.DisplayTitle,
            item.EventSummary,
            item.TypeLabel,
            item.BankName,
            item.NodeId.ToString(CultureInfo.InvariantCulture),
            $"0x{item.NodeId:X8}",
            item.TlkDisplayText,
            item.EffectiveBusSummary,
            effectName,
            item.HelmetFilterMode.ToString(),
            item.UserLabel).ToLowerInvariant();

        return MatchesTokens(haystack, filterText);
    }

    public bool MatchesNodeFilter(
        WwiseAudioNodeEditItem item,
        string filterText,
        WwiseNodeCategoryFilter category,
        bool showAllBankNodes) =>
        MatchesNodeFilter(item, filterText, category, showAllBankNodes, effectsByKey);

    public WwiseAudioEffectChoice GetEffectChoice(string key) =>
        key != null && effectsByKey.TryGetValue(key, out var choice) ? choice : null;

    public string FormatBusName(uint busId) =>
        busId == 0
            ? "(Inherit parent)"
            : busNamesById.TryGetValue(busId, out string name) ? name : $"Bus {busId}";

    /// <summary>
    /// Applies all modified rows to the package's WwiseBank exports (and syncs/creates UE WwiseEvent exports).
    /// Loads any selected shipped <see cref="WwiseDialogueEffect"/> donor ShareSets off the UI thread first.
    /// </summary>
    public async Task<WwiseAudioApplyResult> ApplyToPackageAsync()
    {
        var modifiedItems = AllItems.Where(i => i.IsModified).ToList();
        if (modifiedItems.Count == 0)
            return new WwiseAudioApplyResult(0, 0, 0);

        // 1. Validate numeric inputs on all modified items up front before mutating anything.
        foreach (var item in modifiedItems)
        {
            ValidateFloatOrBlank(item.VolumeDbText, "Volume (dB)", item.DisplayTitle);
            ValidateFloatOrBlank(item.PitchCentsText, "Pitch (cents)", item.DisplayTitle);
            ValidateFloatOrBlank(item.LpfText, "LPF", item.DisplayTitle);
            ValidateFloatOrBlank(item.HpfText, "HPF", item.DisplayTitle);
            ValidateFloatOrBlank(item.BusVolumeDbText, "Bus Volume (dB)", item.DisplayTitle);
            ValidateFloatOrBlank(item.MakeUpGainDbText, "Make-Up Gain (dB)", item.DisplayTitle);
            ValidateIntOrBlank(item.InitialDelayMsText, "Initial Delay (ms)", item.DisplayTitle);
            ValidateFloatOrBlank(item.PriorityText, "Priority", item.DisplayTitle);
        }

        // 2. Prepare any needed WwiseDialogueEffect presets off the UI thread (loads ShareSets from installed game).
        var preparedDialogueEffects = new Dictionary<string, Action<WwiserBank, NodeBaseParameters>>(StringComparer.Ordinal);
        foreach (var item in modifiedItems.Where(i => i.HasFxOrHelmetChanged))
        {
            if (effectsByKey.TryGetValue(item.EffectChoiceKey, out var choice) &&
                choice.Kind == WwiseAudioEffectKind.DialoguePreset &&
                choice.DialoguePreset != null &&
                !preparedDialogueEffects.ContainsKey(choice.Key))
            {
                var preset = choice.DialoguePreset;
                preparedDialogueEffects[choice.Key] = await Task.Run(preset.Prepare);
            }
        }

        // 3. Apply edits bank by bank onto cloned working copies so a failure leaves the package untouched.
        int modifiedBanks = 0;
        int createdStopEvents = 0;
        var reservedStopEventIds = new HashSet<uint>();
        var reservedStopPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stagedBanks = new List<(LoadedBank Loaded, WwiserBank EditedBank, Dictionary<WwiseHircKey, string> EditedLabels,
            List<(uint EventId, string EventName)> NewStopEvents)>();

        foreach (var bankGroup in modifiedItems.GroupBy(i => i.BankExport.UIndex))
        {
            var loaded = loadedBanks[bankGroup.Key];
            WwiserBank editedBank;
            using (var ms = new MemoryStream(loaded.OriginalCoreBank.BnkFile, writable: false))
                editedBank = WwiseBankParser.Deserialize(ms);
            editedBank.HIRC ??= new HierarchyChunk { Items = [] };

            var editedLabels = new Dictionary<WwiseHircKey, string>(loaded.Labels);
            var newStopEvents = new List<(uint EventId, string EventName)>();
            var bankItems = AllItems.Where(i => i.BankExport.UIndex == bankGroup.Key).ToList();
            bool anyLe2DuckChange = false;

            foreach (var item in bankGroup)
            {
                var container = WwiseBankOperations.FindItem(editedBank, item.NodeId, WwiseHircNamespace.AudioNode);
                if (container?.Item is not IHasNode node)
                    throw new InvalidOperationException($"HIRC node {item.NodeId} no longer exists in bank '{loaded.Export.ObjectName.Instanced}'.");

                var nbp = node.NodeBaseParameters;

                // Bus override
                nbp.OverrideBusId = item.OverrideBusId;

                // Direct parent reparenting (only if changed)
                if (nbp.DirectParentId != item.DirectParentId)
                {
                    if (!WwiseBankOperations.SetDirectParent(editedBank, item.NodeId, item.DirectParentId))
                        throw new InvalidOperationException($"Cannot reparent node {item.NodeId} to parent {item.DirectParentId} (cycle or invalid container).");
                }

                // Effects & Helmet Filter
                if (item.HasFxOrHelmetChanged)
                {
                    ApplyEffectAndHelmet(editedBank, node, item, preparedDialogueEffects);
                }

                // Bypass All FX flag
                if (item.BypassAllFx)
                    nbp.FxParams.BitsFxBypass |= 0x10;
                else
                    nbp.FxParams.BitsFxBypass &= unchecked((byte)~0x10);

                // InitialParamsV62 properties
                var ip = nbp.InitialParams62;
                SetOrRemoveFloatParam(ip, PropId.Volume, ParseFloatOrNull(item.VolumeDbText));
                SetOrRemoveFloatParam(ip, PropId.Pitch, ParseFloatOrNull(item.PitchCentsText));
                SetOrRemoveFloatParam(ip, PropId.LPF, ParseFloatOrNull(item.LpfText));
                SetOrRemoveFloatParam(ip, PropId.HPF, ParseFloatOrNull(item.HpfText));
                SetOrRemoveFloatParam(ip, PropId.BusVolume, ParseFloatOrNull(item.BusVolumeDbText));
                SetOrRemoveFloatParam(ip, PropId.MakeUpGain, ParseFloatOrNull(item.MakeUpGainDbText));
                SetOrRemoveIntParam(ip, PropId.InitialDelay, ParseIntOrNull(item.InitialDelayMsText));
                SetOrRemoveFloatParam(ip, PropId.Priority, ParseFloatOrNull(item.PriorityText));

                // Looping
                WwiseBankOperations.SetNodeVolumeAndLoop(node, loopIndefinitely: item.LoopInfinitely);

                // Positioning (before BioWare attenuation so BioWare attenuation enforces its required 3D flags)
                if (item.HasPositioningChanged)
                {
                    var pos = nbp.PositioningChunk;
                    pos.HasPositioning = item.OverrideParentPositioning;
                    pos.Has3DPositioning = item.Enable3DSpatialization;
                    pos.PanningType = item.SpeakerPanning;
                    if (item.PositionAndOrientation)
                    {
                        pos.Mode &= ~SpatializationMode.PositionOnly;
                        pos.Mode |= SpatializationMode.PositionAndOrientation;
                    }
                    else
                    {
                        pos.Mode &= ~SpatializationMode.PositionAndOrientation;
                    }
                    SetSpatialFlag(pos, SpatializationMode.EnableAttenuation, item.EnableAttenuationFlag);
                    SetSpatialFlag(pos, SpatializationMode.EnableDiffraction, item.EnableDiffraction);
                    SetSpatialFlag(pos, SpatializationMode.HoldEmitterPosAndOrient, item.HoldEmitterPosAndOrient);
                }

                // Attenuation
                if (item.HasAttenuationChanged)
                {
                    if (item.ApplyBioWareAttenuation)
                    {
                        float scale = (float)(item.AttenuationScalePercent / 100d);
                        if (!WwiseBankEffectPresets.EnsureStandardAttenuationDataForScope(
                                editedBank, Game, scale, item.NodeId, out uint attId))
                        {
                            throw new InvalidOperationException(
                                $"Could not add BioWare attenuation ShareSet for node {item.NodeId} in '{loaded.Export.ObjectName.Instanced}'.");
                        }
                        WwiseBankEffectPresets.SetStandardAttenuationOnScopes(
                            [node], attId, enabled: true, enableDiffraction: Game == MEGame.LE2 || item.EnableDiffraction);
                    }
                    else if (item.CustomAttenuationId != 0)
                    {
                        WwiseBankEffectPresets.SetStandardAttenuationOnScopes(
                            [node], item.CustomAttenuationId, enabled: true, enableDiffraction: item.EnableDiffraction);
                    }
                    else
                    {
                        WwiseBankEffectPresets.SetStandardAttenuationOnScopes([node], 0, enabled: false);
                    }
                }

                // BioWare Ducking (LE3 per-node state; LE2 handled bank-wide after loop)
                if (Game == MEGame.LE3)
                {
                    bool currentlyDucking = WwiseBankEffectPresets.HasMusicDuckingOnAllScopes([node]);
                    if (item.DuckAudio != currentlyDucking)
                    {
                        if (item.DuckAudio && !WwiseBankEffectPresets.EnsureMusicDuckingData(editedBank))
                            throw new InvalidOperationException(
                                $"Bank '{loaded.Export.ObjectName.Instanced}' already uses the LE3 music ducking State ID for another object.");
                        WwiseBankEffectPresets.SetMusicDuckingOnScopes([node], item.DuckAudio);
                    }
                }
                else if (Game == MEGame.LE2)
                {
                    bool currentlyDucking = WwiseBankEffectPresets.HasLe2MusicDuckingOnAllTargets(editedBank, [item.NodeId]);
                    if (item.DuckAudio != currentlyDucking)
                        anyLe2DuckChange = true;
                }

                // Advanced voice limiting
                var adv = nbp.AdvSettingsParams;
                adv.MaxNumInstance = item.MaxInstances;
                adv.IsMaxNumInstOverrideParent = item.OverrideParentMaxInstances;
                adv.KillNewest = item.KillNewest;
                adv.UseVirtualBehavior = item.UseVirtualVoice;
                adv.QueueBehavior = item.VirtualQueueBehavior;
                adv.ThresholdBehavior = item.BelowThresholdBehavior;

                // RandSeqContainer settings
                if (container.Item is RandSeqContainer rs)
                {
                    rs.Mode = item.RandSeqMode;
                    rs.LoopCount = item.RandSeqLoopCount;
                    rs.AvoidRepeatCount = item.RandSeqAvoidRepeat;
                    rs.RanSeqFlags.IsContinuous = item.RandSeqIsContinuous;
                }

                // Keep InitialParams62 count accurate
                ip.ParamLength = checked((byte)ip.ParameterIds.Count);

                // Stop Event creation
                if (item.CreateStopEvent)
                {
                    string baseStopName = DeriveStopEventName(item);
                    var (stopName, _) = WwisePackageSync.ResolveUniqueEventName(
                        Package, loaded.Export.Parent, editedBank, baseStopName, reservedStopEventIds, reservedStopPaths);
                    var (stopEv, _) = WwiseBankOperations.CreateEventForTarget(
                        editedBank, item.NodeId, ActionTypeValue.Stop, stopName, WwiseActionScope.GameObject, allowAppendToExisting: false);
                    newStopEvents.Add((stopEv.Item.Id, stopName));
                    createdStopEvents++;
                }

                // Node label metadata
                if (item.HasUserLabelChanged)
                {
                    var key = new WwiseHircKey(item.NodeId, WwiseHircNamespace.AudioNode);
                    if (string.IsNullOrWhiteSpace(item.UserLabel))
                        editedLabels.Remove(key);
                    else
                        editedLabels[key] = item.UserLabel.Trim();
                }
            }

            // Reconcile LE2 Omega music ducking across the complete final set of ducked targets in this bank
            if (Game == MEGame.LE2 && anyLe2DuckChange)
            {
                var allBankNodeIds = bankItems.Select(i => i.NodeId).ToList();
                WwiseBankEffectPresets.SetLe2MusicDuckingOnTargets(editedBank, allBankNodeIds, enabled: false);
                var finalDuckTargets = bankItems.Where(i => i.DuckAudio).Select(i => i.NodeId).ToList();
                if (finalDuckTargets.Count > 0 &&
                    !WwiseBankEffectPresets.EnsureLe2MusicDuckingDataForTargets(editedBank, finalDuckTargets))
                {
                    throw new InvalidOperationException(
                        $"Bank '{loaded.Export.ObjectName.Instanced}' already uses one of the LE2 Omega music ducking Action or Event IDs for another object.");
                }
            }

            editedBank.HIRC.ItemCount = checked((uint)editedBank.HIRC.Items.Count);
            stagedBanks.Add((loaded, editedBank, editedLabels, newStopEvents));
        }

        // 4. Write all modified banks and synced UE WwiseEvent exports inside a single PackageEditScope.
        using (var scope = PackageEditScope.Begin(Package))
        {
            foreach (var (loaded, editedBank, editedLabels, newStopEvents) in stagedBanks)
            {
                var updatedCore = new CoreWwiseBank
                {
                    Unk1 = loaded.OriginalCoreBank.Unk1,
                    Unk2 = loaded.OriginalCoreBank.Unk2,
                    Bank = editedBank
                };

                bool labelsChanged = !DictionariesEqual(loaded.Labels, editedLabels);
                if (labelsChanged)
                {
                    var props = loaded.Export.GetProperties();
                    WwiseNodeLabels.Set(props, editedLabels);
                    loaded.Export.WritePropertiesAndBinary(props, updatedCore);
                }
                else
                {
                    loaded.Export.WriteBinary(updatedCore);
                }

                // Sync existing UE WwiseEvent exports (for example, remove/restore LE3 DurationSeconds when looping changes)
                WwisePackageSync.SyncChangedEventAudio(loaded.Export, loaded.BeforeSnapshot, editedBank, new HashSet<uint>());

                // Create UE WwiseEvent exports for any newly added Stop events
                foreach (var (evId, evName) in newStopEvents)
                {
                    WwisePackageSync.CreateOrUpdateWwiseEventExport(
                        Package, loaded.Export, evName, evId, linkedStreams: [], durationSeconds: null);
                }

                modifiedBanks++;
            }
            scope.Complete();
        }

        return new WwiseAudioApplyResult(modifiedBanks, modifiedItems.Count, createdStopEvents);
    }

    private void ApplyEffectAndHelmet(
        WwiserBank bank,
        IHasNode node,
        WwiseAudioNodeEditItem item,
        Dictionary<string, Action<WwiserBank, NodeBaseParameters>> preparedDialogueEffects)
    {
        var nbp = node.NodeBaseParameters;
        var choice = GetEffectChoice(item.EffectChoiceKey);

        // Remove any prior helmet RTPCs first; re-add below at the exact slot indices if ToggleableRtpc is requested.
        RemoveHelmetRtpcs(nbp, Game);

        // Step A: Apply base effect choice (unless KeepCustom)
        if (choice == null || choice.Kind == WwiseAudioEffectKind.InheritParent)
        {
            nbp.FxParams = new InitialFxParams { IsOverrideParentFx = false, NumFx = 0, FxChunks = [] };
        }
        else if (choice.Kind == WwiseAudioEffectKind.Dry)
        {
            nbp.FxParams = new InitialFxParams { IsOverrideParentFx = true, NumFx = 0, FxChunks = [] };
        }
        else if (choice.Kind == WwiseAudioEffectKind.BuiltInPreset)
        {
            if (!WwiseBankEffectPresets.EnsureEffectData(bank, choice.BuiltInChain))
                throw new InvalidOperationException($"Bank already uses a ShareSet ID from '{choice.Name}' for another object.");

            nbp.FxParams = new InitialFxParams
            {
                IsOverrideParentFx = true,
                NumFx = checked((byte)choice.BuiltInChain.Count),
                FxChunks = choice.BuiltInChain.Select((fx, idx) => new FxChunk
                {
                    FxIndex = checked((byte)idx),
                    Id = fx.Id,
                    IsShareSet = true
                }).ToList()
            };
        }
        else if (choice.Kind == WwiseAudioEffectKind.DialoguePreset)
        {
            if (!preparedDialogueEffects.TryGetValue(choice.Key, out var applyDialogue))
                throw new InvalidOperationException($"Dialogue effect '{choice.Name}' was not prepared.");
            applyDialogue(bank, nbp);
        }
        else if (choice.Kind == WwiseAudioEffectKind.KeepCustom)
        {
            // Strip any standalone helmet chunks if the user is changing HelmetFilterMode to Off on a custom node
            if (item.HelmetFilterMode == WwiseHelmetFilterMode.Off)
            {
                var helmetIds = GetHelmetShareSetIds(Game);
                nbp.FxParams.FxChunks.RemoveAll(c => c.IsShareSet && helmetIds.Contains(c.Id));
                ReindexFxChunks(nbp.FxParams);
            }
        }

        // Step B: Apply Helmet Filter mode (standalone or appended after another effect)
        if (item.HelmetFilterMode is WwiseHelmetFilterMode.ToggleableRtpc or WwiseHelmetFilterMode.AlwaysOn)
        {
            var helmetChain = Game == MEGame.LE2
                ? WwiseBankEffectPresets.Le2HelmetFilter
                : WwiseBankEffectPresets.HelmetFilter;

            if (!WwiseBankEffectPresets.EnsureEffectData(bank, helmetChain))
                throw new InvalidOperationException("Bank already uses a Helmet Filter ShareSet ID for another object.");

            // Reuse existing helmet slots only for KeepCustom or Helmet-category presets; otherwise append after the chosen effect.
            bool reuseExistingHelmet = choice?.Kind == WwiseAudioEffectKind.KeepCustom ||
                                       (choice?.Category?.Contains("Helmet", StringComparison.OrdinalIgnoreCase) ?? false);
            var helmetSlotIndices = reuseExistingHelmet
                ? FindContiguousChainSlotIndices(nbp.FxParams.FxChunks, helmetChain)
                : null;
            if (helmetSlotIndices == null)
            {
                int currentCount = nbp.FxParams.FxChunks.Count;
                if (currentCount + helmetChain.Count > 4)
                {
                    throw new InvalidOperationException(
                        $"Cannot combine '{choice?.Name ?? "Custom FX"}' ({currentCount} slots) with Helmet Filter ({helmetChain.Count} slot(s)) on '{item.DisplayTitle}': Wwise allows at most 4 FX slots per node.");
                }

                helmetSlotIndices = new List<int>(helmetChain.Count);
                for (int i = 0; i < helmetChain.Count; i++)
                {
                    byte slotIdx = checked((byte)(currentCount + i));
                    nbp.FxParams.FxChunks.Add(new FxChunk
                    {
                        FxIndex = slotIdx,
                        Id = helmetChain[i].Id,
                        IsShareSet = true
                    });
                    helmetSlotIndices.Add(slotIdx);
                }
                nbp.FxParams.IsOverrideParentFx = true;
                nbp.FxParams.NumFx = checked((byte)nbp.FxParams.FxChunks.Count);
            }

            if (item.HelmetFilterMode == WwiseHelmetFilterMode.ToggleableRtpc)
            {
                uint rtpcId = Game == MEGame.LE2
                    ? WwiseBankEffectPresets.Le2HelmetRtpcId
                    : WwiseBankEffectPresets.HelmetRtpcId;
                AddHelmetRtpcsForSlots(nbp, ((HircItem)node).Id, rtpcId, helmetSlotIndices);
            }
        }
    }

    private static (string EffectKey, WwiseHelmetFilterMode HelmetMode, bool HasCustom, string CustomSummary)
        InspectNodeFxAndHelmet(NodeBaseParameters nbp, MEGame game, IReadOnlyList<WwiseAudioEffectChoice> choices)
    {
        uint rtpcId = game == MEGame.LE2
            ? WwiseBankEffectPresets.Le2HelmetRtpcId
            : WwiseBankEffectPresets.HelmetRtpcId;

        var helmetRtpcSlots = new HashSet<int>();
        foreach (var r in nbp.Rtpc.Rtpcs.Where(r => r.RtpcId == rtpcId))
        {
            if (r.ParamId.ParamId is ParameterId.RtpcParameterId.BypassFX0) helmetRtpcSlots.Add(0);
            else if (r.ParamId.ParamId is ParameterId.RtpcParameterId.BypassFX1) helmetRtpcSlots.Add(1);
            else if (r.ParamId.ParamId is ParameterId.RtpcParameterId.BypassFX2) helmetRtpcSlots.Add(2);
            else if (r.ParamId.ParamId is ParameterId.RtpcParameterId.BypassFX3) helmetRtpcSlots.Add(3);
        }

        var orderedChunks = nbp.FxParams.FxChunks.OrderBy(c => c.FxIndex).ToList();
        if (orderedChunks.Count == 0)
        {
            string emptyKey = nbp.FxParams.IsOverrideParentFx
                ? WwiseAudioEffectChoice.DryKey
                : WwiseAudioEffectChoice.InheritKey;
            return (emptyKey, WwiseHelmetFilterMode.Off, false, null);
        }

        var helmetChain = game == MEGame.LE2
            ? WwiseBankEffectPresets.Le2HelmetFilter
            : WwiseBankEffectPresets.HelmetFilter;
        var helmetIds = helmetChain.Select(h => h.Id).ToHashSet();

        // Check if helmet RTPC controls a subset (or all) of the FX slots
        WwiseHelmetFilterMode helmetMode = WwiseHelmetFilterMode.Off;
        var remainingChunks = new List<FxChunk>(orderedChunks);

        if (helmetRtpcSlots.Count > 0 && orderedChunks.Any(c => helmetRtpcSlots.Contains(c.FxIndex) && helmetIds.Contains(c.Id)))
        {
            helmetMode = WwiseHelmetFilterMode.ToggleableRtpc;
            remainingChunks = orderedChunks.Where(c => !(helmetRtpcSlots.Contains(c.FxIndex) && helmetIds.Contains(c.Id))).ToList();
        }
        else if (orderedChunks.Count == helmetChain.Count &&
                 orderedChunks.Select(c => c.Id).SequenceEqual(helmetChain.Select(h => h.Id)) &&
                 orderedChunks.All(c => c.IsShareSet && !c.IsRendered))
        {
            return (WwiseAudioEffectChoice.InheritKey, WwiseHelmetFilterMode.AlwaysOn, false, null);
        }

        if (remainingChunks.Count == 0)
        {
            return (WwiseAudioEffectChoice.InheritKey, helmetMode, false, null);
        }

        // Match remaining chunks against built-in presets first, then WwiseDialogueEffect presets
        var remainingIds = remainingChunks.Select(c => c.Id).ToList();
        bool allLiveShareSets = remainingChunks.All(c => c.IsShareSet && !c.IsRendered);
        if (allLiveShareSets)
        {
            foreach (var choice in choices.Where(c => c.Kind == WwiseAudioEffectKind.BuiltInPreset))
            {
                if (choice.BuiltInChain.Count == remainingIds.Count &&
                    choice.BuiltInChain.Select(x => x.Id).SequenceEqual(remainingIds))
                {
                    return (choice.Key, helmetMode, false, null);
                }
            }

            var syntheticFx = new InitialFxParams
            {
                IsOverrideParentFx = true,
                NumFx = (byte)remainingChunks.Count,
                FxChunks = remainingChunks.Select((c, i) => new FxChunk
                {
                    FxIndex = (byte)i,
                    Id = c.Id,
                    IsShareSet = c.IsShareSet,
                    IsRendered = c.IsRendered
                }).ToList()
            };
            foreach (var choice in choices.Where(c => c.Kind == WwiseAudioEffectKind.DialoguePreset && c.DialoguePreset != null))
            {
                if (choice.DialoguePreset.Matches(syntheticFx))
                    return (choice.Key, helmetMode, false, null);
            }
        }

        string summary = string.Join(" + ", remainingChunks.Select(c =>
            WwiseHircSemanticFormatter.GetKnownEffectName(c.Id) ?? $"0x{c.Id:X8}"));
        return (WwiseAudioEffectChoice.KeepCustomKey, helmetMode, true, summary);
    }

    private static (bool ApplyBioWareAttenuation, double ScalePercent, uint CustomAttenuationId)
        InspectNodeAttenuation(NodeBaseParameters nbp, WwiserBank bank, Dictionary<uint, Attenuation> attById, MEGame game)
    {
        uint attId = 0;
        var ip = nbp.InitialParams62;
        int idx = ip.ParameterIds.FindIndex(p => p.PropValue == PropId.AttenuationID);
        if (idx >= 0 && idx < ip.ParameterValues.Count)
            attId = ip.ParameterValues[idx].RawUInt;

        if (attId == 0)
            return (false, 100d, 0);

        bool enabled = nbp.PositioningChunk.Has3DPositioning &&
                       nbp.PositioningChunk.Mode.HasFlag(SpatializationMode.EnableAttenuation);
        if (!enabled)
            return (false, 100d, attId);

        // Check if this is a BioWare standard attenuation (either shipped 0x13ED5249 or generated lex_standard_attenuation_*)
        bool isStandardId = attId == WwiseBankEffectPresets.StandardAttenuationSourceId ||
                            attId == WwiseHelper.GetId($"lex_standard_attenuation_{bank.BKHD.SoundBankId:X8}") ||
                            (attById.TryGetValue(attId, out var att) &&
                             att.Curves.Count == (game == MEGame.LE2 ? 5 : 4));

        if (isStandardId && attById.TryGetValue(attId, out var stdAtt))
        {
            float maxDist = stdAtt.Curves.SelectMany(c => c.Graph).Select(p => p.From).DefaultIfEmpty(70f).Max();
            double scale = maxDist > 0
                ? Math.Clamp(Math.Round(maxDist / WwiseBankEffectPresets.StandardAttenuationOriginalMaxDistance * 100d), 10d, 500d)
                : 100d;
            return (true, scale, 0);
        }

        return (false, 100d, attId);
    }

    private static (List<WwiseAudioBusChoice> Choices, Dictionary<uint, string> NamesById)
        BuildBusCatalog(MEGame game, IEnumerable<WwiserBank> banks)
    {
        var choices = new List<WwiseAudioBusChoice>
        {
            WwiseAudioBusChoice.Create(0, "(Inherit parent / default)", "Default", game)
        };
        var seen = new HashSet<uint> { 0 };
        var namesById = new Dictionary<uint, string>();

        // Explicit Master Audio Bus (for overriding a child node back to Master Audio Bus)
        uint masterBusId = WwiseHelper.GetId(WwiseOutputBusOptions.MasterAudioBus);
        seen.Add(masterBusId);
        namesById[masterBusId] = WwiseOutputBusOptions.MasterAudioBus;
        choices.Add(WwiseAudioBusChoice.Create(masterBusId, WwiseOutputBusOptions.MasterAudioBus, "Master", game));

        // Game-native output buses from WwiseOutputBusOptions
        foreach (string busName in WwiseOutputBusOptions.GetOutputBuses(game))
        {
            if (string.Equals(busName, WwiseOutputBusOptions.MasterAudioBus, StringComparison.Ordinal))
                continue;
            uint id = WwiseHelper.GetId(busName);
            if (!seen.Add(id)) continue;
            namesById[id] = busName;
            choices.Add(WwiseAudioBusChoice.Create(id, busName, CategorizeBus(busName), game));
        }

        // Additional known buses from WwiseBusNames (e.g. Mus-1-Moderate Ducking, Ducker-*, etc.)
        foreach (var (id, busName) in WwiseBusNames.ForGame(game).OrderBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase))
        {
            if (!seen.Add(id)) continue;
            namesById[id] = busName;
            choices.Add(WwiseAudioBusChoice.Create(id, busName, CategorizeBus(busName), game));
        }

        // Any Bus HIRC items or OverrideBusIds present in the loaded banks
        foreach (var bank in banks)
        {
            if (bank?.HIRC?.Items == null) continue;
            foreach (var hirc in bank.HIRC.Items)
            {
                uint busId = hirc.Item switch
                {
                    Bus b => b.Id,
                    IHasNode n when n.NodeBaseParameters.OverrideBusId != 0 => n.NodeBaseParameters.OverrideBusId,
                    _ => 0
                };
                if (busId == 0 || !seen.Add(busId)) continue;
                string label = $"Custom Bus 0x{busId:X8}";
                namesById[busId] = label;
                choices.Add(WwiseAudioBusChoice.Create(busId, label, "Bank", game));
            }
        }

        return (choices, namesById);
    }

    private static string CategorizeBus(string name)
    {
        if (name.Contains("VO", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Dialog", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Conversation", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("SoundSet", StringComparison.OrdinalIgnoreCase))
            return "Dialogue / VO";
        if (name.Contains("Music", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("Mus-", StringComparison.OrdinalIgnoreCase))
            return "Music";
        if (name.Contains("Duck", StringComparison.OrdinalIgnoreCase))
            return "Ducking";
        return "SFX / Env";
    }

    private static List<WwiseAudioEffectChoice> BuildEffectCatalog(MEGame game)
    {
        var choices = new List<WwiseAudioEffectChoice>
        {
            WwiseAudioEffectChoice.Create(WwiseAudioEffectChoice.InheritKey, WwiseAudioEffectKind.InheritParent,
                "Inherit parent FX", "Default", "Use parent mixer's insert effects"),
            WwiseAudioEffectChoice.Create(WwiseAudioEffectChoice.DryKey, WwiseAudioEffectKind.Dry,
                "Dry · No insert FX", "Default", "Suppress inherited insert effects")
        };

        if (game == MEGame.LE2)
        {
            choices.Add(WwiseAudioEffectChoice.Create(Le2RadioKey, WwiseAudioEffectKind.BuiltInPreset,
                "BioWare Radio (LE2 built-in)", "Quick BioWare Presets", "Parametric EQ → Peak Limiter",
                builtInChain: WwiseBankEffectPresets.Le2Radio));
            choices.Add(WwiseAudioEffectChoice.Create(Le2HologramKey, WwiseAudioEffectKind.BuiltInPreset,
                "Illusive Man Hologram / QEC (LE2 built-in)", "Quick BioWare Presets", "Parametric EQ → Compressor",
                builtInChain: WwiseBankEffectPresets.Le2Hologram));
        }
        else if (game == MEGame.LE3)
        {
            choices.Add(WwiseAudioEffectChoice.Create(Le3RadioKey, WwiseAudioEffectKind.BuiltInPreset,
                "BioWare Radio (LE3 built-in)", "Quick BioWare Presets", "FutzBox → Parametric EQ",
                builtInChain: WwiseBankEffectPresets.BioWareRadio));
            choices.Add(WwiseAudioEffectChoice.Create(Le3QecKey, WwiseAudioEffectKind.BuiltInPreset,
                "Hackett QEC (LE3 built-in)", "Quick BioWare Presets", "FutzBox → Flanger",
                builtInChain: WwiseBankEffectPresets.HackettQec));
            choices.Add(WwiseAudioEffectChoice.Create(FactoryRadioKey, WwiseAudioEffectKind.BuiltInPreset,
                "Dual Filters Radio Comm (EQ)", "Quick BioWare Presets", "Parametric EQ",
                builtInChain: WwiseBankEffectPresets.FactoryRadio));
        }

        // Full catalog of 41 shipped LE2/LE3 voice effect presets from WwiseDialogueEffect
        int idx = 0;
        foreach (var preset in WwiseDialogueEffect.ForGame(game))
        {
            choices.Add(WwiseAudioEffectChoice.Create(
                $"dialogue:{idx++}:{preset.Game}:{preset.Name}",
                WwiseAudioEffectKind.DialoguePreset,
                preset.DisplayName(game),
                preset.Purpose,
                preset.Chain,
                dialoguePreset: preset));
        }

        return choices;
    }

    private static List<WwiseAttenuationOption> BuildAttenuationCatalog(IEnumerable<WwiserBank> banks)
    {
        var list = new List<WwiseAttenuationOption>
        {
            new() { Id = 0, Display = "(None / BioWare preset)" }
        };
        var seen = new HashSet<uint> { 0 };
        foreach (var bank in banks)
        {
            if (bank?.HIRC?.Items == null) continue;
            foreach (var att in bank.HIRC.Items.Select(c => c.Item).OfType<Attenuation>())
            {
                if (!seen.Add(att.Id)) continue;
                float maxDist = att.Curves.SelectMany(c => c.Graph).Select(p => p.From).DefaultIfEmpty(0f).Max();
                list.Add(new WwiseAttenuationOption
                {
                    Id = att.Id,
                    Display = $"Attenuation {att.Id} ({att.Curves.Count} curves, {maxDist:0.#} max)"
                });
            }
        }
        return list;
    }

    private static string ResolveEventName(
        uint eventId,
        ExportEntry bankExport,
        IReadOnlyDictionary<WwiseHircKey, string> labels,
        Dictionary<uint, List<ExportEntry>> eventExportsById)
    {
        if (eventExportsById.TryGetValue(eventId, out var exports))
        {
            var matched = exports.FirstOrDefault(e => WwisePackageSync.GetEventBankIndex(e) == bankExport.UIndex)
                          ?? exports[0];
            return matched.ObjectName.Instanced;
        }
        if (labels.TryGetValue(new WwiseHircKey(eventId, WwiseHircNamespace.Event), out string label))
            return label;
        return $"Event {eventId}";
    }

    private static string ResolveInheritedBusSummary(
        WwiseBusRouting routing, uint parentId, Dictionary<uint, string> busNamesById)
    {
        if (parentId == 0) return WwiseOutputBusOptions.MasterAudioBus;
        var (busId, _) = routing.ResolveBus(parentId);
        if (busId == 0) return WwiseOutputBusOptions.MasterAudioBus;
        return busNamesById.TryGetValue(busId, out string name) ? name : $"Bus {busId}";
    }

    private static string ResolveInheritedFxSummary(
        WwiserBank bank, Dictionary<uint, HircItemContainer> nodesById, uint parentId, MEGame game)
    {
        var visited = new HashSet<uint>();
        uint cur = parentId;
        var shareNames = WwiseDialogueEffect.ShareSetNames(game);
        while (cur != 0 && visited.Add(cur) && nodesById.TryGetValue(cur, out var container) && container.Item is IHasNode n)
        {
            var fx = n.NodeBaseParameters.FxParams;
            if (fx.FxChunks.Count > 0)
            {
                return string.Join(" + ", fx.FxChunks.OrderBy(c => c.FxIndex).Select(c =>
                    WwiseHircSemanticFormatter.GetKnownEffectName(c.Id) ??
                    (shareNames.TryGetValue(c.Id, out string sn) ? sn : $"0x{c.Id:X8}")));
            }
            if (fx.IsOverrideParentFx) return "None (parent overrides dry)";
            cur = n.NodeBaseParameters.DirectParentId;
        }
        return "None";
    }

    private static int NodeSortOrder(WwiseAudioNodeEditItem item) => item.NodeType switch
    {
        HircType.Sound => 0,
        HircType.RandomSequenceContainer or HircType.SwitchContainer or HircType.LayerContainer => 1,
        HircType.ActorMixer => 2,
        _ => 3
    };

    private static bool MatchesTokens(string haystack, string filterText)
    {
        if (string.IsNullOrWhiteSpace(filterText)) return true;
        if (string.IsNullOrEmpty(haystack)) return false;
        string[] tokens = filterText.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (string token in tokens)
        {
            if (!haystack.Contains(token, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private static HashSet<uint> GetHelmetShareSetIds(MEGame game) => game == MEGame.LE2
        ? [WwiseBankEffectPresets.Le2HelmetEqEffectId, WwiseBankEffectPresets.Le2HelmetFilterEffectId]
        : [WwiseBankEffectPresets.HelmetFilterEffectId];

    private static void RemoveHelmetRtpcs(NodeBaseParameters nbp, MEGame game)
    {
        uint rtpcId = game == MEGame.LE2
            ? WwiseBankEffectPresets.Le2HelmetRtpcId
            : WwiseBankEffectPresets.HelmetRtpcId;
        nbp.Rtpc.Rtpcs.RemoveAll(r => r.RtpcId == rtpcId);
        nbp.Rtpc.RTPCCount.Value = checked((ushort)nbp.Rtpc.Rtpcs.Count);
    }

    private static void AddHelmetRtpcsForSlots(NodeBaseParameters nbp, uint nodeId, uint rtpcId, IReadOnlyList<int> slotIndices)
    {
        foreach (int slotIndex in slotIndices)
        {
            var bypassParam = slotIndex switch
            {
                0 => ParameterId.RtpcParameterId.BypassFX0,
                1 => ParameterId.RtpcParameterId.BypassFX1,
                2 => ParameterId.RtpcParameterId.BypassFX2,
                3 => ParameterId.RtpcParameterId.BypassFX3,
                _ => throw new InvalidOperationException($"Helmet RTPC cannot target FX slot {slotIndex} (must be 0..3).")
            };
            string curveName = rtpcId == WwiseBankEffectPresets.HelmetRtpcId
                ? $"{nodeId:X8}_helmet_bypass_fx{slotIndex}"
                : $"{nodeId:X8}_{rtpcId:X8}_helmet_bypass_fx{slotIndex}";
            nbp.Rtpc.Rtpcs.Add(new Rtpc
            {
                RtpcId = rtpcId,
                RtpcType = new RtpcType(RtpcType.RtpcTypeInner.GameParameter),
                RtpcAccum = new AccumType(AccumType.AccumTypeInner.Boolean),
                ParamId = new ParameterId { ParamId = bypassParam },
                RtpcCurveId = WwiseHelper.GetId(curveName),
                RtpcConversionTable = new RtpcConversionTable
                {
                    Scaling = new CurveScaling { Value = CurveScaling.CurveScalingInner.None },
                    GraphPointCount = new V36ShortCount { Value = 2 },
                    Graph =
                    [
                        new RtpcGraphItem { From = 0, To = 1, Interp = CurveInterpolation.Constant },
                        new RtpcGraphItem { From = 1, To = 0, Interp = CurveInterpolation.Constant }
                    ]
                }
            });
        }
        nbp.Rtpc.RTPCCount.Value = checked((ushort)nbp.Rtpc.Rtpcs.Count);
    }

    private static List<int> FindContiguousChainSlotIndices(List<FxChunk> chunks, IReadOnlyList<WwiseBankEffect> chain)
    {
        if (chunks.Count < chain.Count) return null;
        var ordered = chunks.OrderBy(c => c.FxIndex).ToList();
        for (int start = ordered.Count - chain.Count; start >= 0; start--)
        {
            bool match = true;
            for (int j = 0; j < chain.Count; j++)
            {
                var c = ordered[start + j];
                if (!c.IsShareSet || c.IsRendered || c.Id != chain[j].Id)
                {
                    match = false;
                    break;
                }
            }
            if (match)
                return Enumerable.Range(start, chain.Count).Select(i => (int)ordered[i].FxIndex).ToList();
        }
        return null;
    }

    private static void ReindexFxChunks(InitialFxParams fx)
    {
        for (int i = 0; i < fx.FxChunks.Count; i++)
            fx.FxChunks[i].FxIndex = (byte)i;
        fx.NumFx = checked((byte)fx.FxChunks.Count);
    }

    private static string DeriveStopEventName(WwiseAudioNodeEditItem item)
    {
        string baseName = item.TriggeringEventNames.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(baseName))
            return $"Stop_{item.BankName}_{item.NodeId}";
        return WwisePackageSync.DeriveStopEventName(baseName);
    }

    private static void SetSpatialFlag(PositioningChunk pos, SpatializationMode flag, bool enabled)
    {
        if (enabled) pos.Mode |= flag;
        else pos.Mode &= ~flag;
    }

    private static void ValidateFloatOrBlank(string text, string fieldName, string itemTitle)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (!float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float val) || !float.IsFinite(val))
            throw new FormatException($"'{itemTitle}': {fieldName} must be a finite number (got '{text}').");
    }

    private static void ValidateIntOrBlank(string text, string fieldName, string itemTitle)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            throw new FormatException($"'{itemTitle}': {fieldName} must be a whole number (got '{text}').");
    }

    private static float? ParseFloatOrNull(string text) =>
        string.IsNullOrWhiteSpace(text) ? null : float.Parse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);

    private static int? ParseIntOrNull(string text) =>
        string.IsNullOrWhiteSpace(text) ? null : int.Parse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture);

    private static void SetOrRemoveFloatParam(InitialParamsV62 ip, PropId propId, float? value)
    {
        int idx = ip.ParameterIds.FindIndex(p => p.PropValue == propId);
        if (!value.HasValue)
        {
            if (idx >= 0)
            {
                ip.ParameterIds.RemoveAt(idx);
                if (idx < ip.ParameterValues.Count) ip.ParameterValues.RemoveAt(idx);
            }
            return;
        }
        var pv = InitialParamsV62.ParameterValue.FromRawFloat(value.Value);
        if (idx >= 0 && idx < ip.ParameterValues.Count)
            ip.ParameterValues[idx] = pv;
        else
            ip.AddParameter(propId, pv);
    }

    private static void SetOrRemoveIntParam(InitialParamsV62 ip, PropId propId, int? value)
    {
        int idx = ip.ParameterIds.FindIndex(p => p.PropValue == propId);
        if (!value.HasValue)
        {
            if (idx >= 0)
            {
                ip.ParameterIds.RemoveAt(idx);
                if (idx < ip.ParameterValues.Count) ip.ParameterValues.RemoveAt(idx);
            }
            return;
        }
        var pv = InitialParamsV62.ParameterValue.FromRawInt(value.Value);
        if (idx >= 0 && idx < ip.ParameterValues.Count)
            ip.ParameterValues[idx] = pv;
        else
            ip.AddParameter(propId, pv);
    }

    private static bool DictionariesEqual(Dictionary<WwiseHircKey, string> a, Dictionary<WwiseHircKey, string> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (key, val) in a)
        {
            if (!b.TryGetValue(key, out string other) || !string.Equals(val, other, StringComparison.Ordinal))
                return false;
        }
        return true;
    }
}
