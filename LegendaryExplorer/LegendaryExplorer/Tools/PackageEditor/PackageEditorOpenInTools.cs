using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Windows;
using System.Windows.Media;
using LegendaryExplorer.Tools.MaterialEditor;
using LegendaryExplorer.Tools.PathfindingEditor;
using LegendaryExplorer.Tools.PlotEditor;
using LegendaryExplorer.Tools.SFXGalaxyEditor;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorer.UserControls.ExportLoaderControls.Soundpanel;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.Tools.PackageEditor;

public sealed class ExportOpenInToolAction
{
    public string ToolName { get; }
    public string ToolTip { get; }
    public string IconResourceKey { get; }

    public ImageSource Icon => Application.Current?.TryFindResource(IconResourceKey) as ImageSource;

    internal IReadOnlyList<ExportOpenInToolAction> AsSingleList { get; }

    internal ExportOpenInToolAction(string toolName, string toolTip, string iconResourceKey)
    {
        ToolName = toolName;
        ToolTip = toolTip;
        IconResourceKey = iconResourceKey;
        AsSingleList = [this];
    }
}

public static class PackageEditorOpenInTools
{
    public const string AnimationImporterTool = "AnimationImporter";
    public const string DialogueEditorTool = "DialogueEditor";
    public const string FaceFXEditorTool = "FaceFXEditor";
    public const string MeshplorerTool = "Meshplorer";
    public const string PlotEditorTool = "PlotEditor";
    public const string SoundplorerTool = "Soundplorer";
    public const string SequenceEditorTool = "SequenceEditor";
    public const string InterpViewerTool = "InterpViewer";
    public const string GestureImporterTool = "GestureImporter";
    public const string PathfindingEditorTool = "PathfindingEditor";
    public const string WwiseEditorTool = "WwiseEditor";
    public const string LevelEditorTool = "LevelEditor";
    public const string SFXGalaxyEditorTool = "SFXGalaxyEditor";
    public const string MaterialEditorTool = "MaterialEditor";
    public const string VfxCreatorTool = "VfxCreator";

    private static readonly ExportOpenInToolAction[] AllActions =
    [
        new(AnimationImporterTool, "Open in Animation Importer/Exporter", "iconAnimationImporter16"),
        new(DialogueEditorTool, "Open in Dialogue Editor", "iconDialogueEditor16"),
        new(FaceFXEditorTool, "Open in FaceFX Editor", "iconFaceFXEditor16"),
        new(MeshplorerTool, "Open in Mesh Explorer", "iconMeshplorer16"),
        new(PlotEditorTool, "Open in Plot Editor", "iconPlotEditor16"),
        new(SoundplorerTool, "Open in Sound Explorer", "iconSoundplorer16"),
        new(SequenceEditorTool, "Open in Sequence Editor", "iconSequenceEditor16"),
        new(InterpViewerTool, "Open in Interp Editor", "iconInterpEditor16"),
        new(GestureImporterTool, "Open Gesture Animation Importer", "iconAnimationImporter16"),
        new(PathfindingEditorTool, "Open in Pathfinding Editor", "iconPathfindingEditor16"),
        new(WwiseEditorTool, "Open in Wwise Bank Editor", "iconWwiseEditor16"),
        new(LevelEditorTool, "Open in Level Editor", "iconLevelEditor"),
        new(SFXGalaxyEditorTool, "Open in SFXGalaxy Editor", "iconSFXGalaxyEditor"),
        new(MaterialEditorTool, "Open in Material Editor", "iconMaterialEditor16"),
        new(VfxCreatorTool, "Open in VFX Creator", "iconMaterialEditor16"),
    ];

    public static bool CanOpenExportIn(ExportEntry export, string toolName)
    {
        if (export is null || export.IsDefaultObject || string.IsNullOrEmpty(toolName))
        {
            return false;
        }

        return toolName switch
        {
            AnimationImporterTool => export.ClassName == "AnimSequence",
            DialogueEditorTool => export.ClassName == "BioConversation",
            FaceFXEditorTool => export.ClassName == "FaceFXAnimSet",
            MeshplorerTool => MeshRenderer.CanParseStatic(export),
            PlotEditorTool => PlotEditorWindow.CanOpenExport(export),
            SoundplorerTool => Soundpanel.CanParseStatic(export),
            SequenceEditorTool => CanOpenInSequenceEditor(export),
            InterpViewerTool => export.ClassName == "InterpData",
            GestureImporterTool => CanOpenGestureImporter(export),
            PathfindingEditorTool => PathfindingEditorWindow.CanParseStatic(export),
            WwiseEditorTool => TryGetWwiseEditorTargetExport(export, out _),
            LevelEditorTool => export.ClassName is "Level" or "World"
                               || export.IsA("Actor")
                               || (export.ClassName is "StaticMeshComponent" && export.Parent?.ClassName is "StaticMeshCollectionActor"),
            SFXGalaxyEditorTool => TryGetSFXGalaxyEditorTargetExport(export, out _),
            MaterialEditorTool => MaterialGraphDocument.Supports(export),
            VfxCreatorTool => ParticleSystemExportLoader.ResolveParticleSystemEntry(export) is ExportEntry,
            _ => false
        };
    }

    public static bool CanOpenGestureImporter(ExportEntry export)
    {
        return export is { IsDefaultObject: false }
               && export.ClassName is "BioEvtSysTrackGesture" or "SFXModule_Gestures" or "SFXSkeletalMeshActor" or "SFXSeqAct_SetAmbientPerformance";
    }

    public static bool CanOpenInSequenceEditor(ExportEntry export)
    {
        return TryGetSequenceEditorTargetExport(export, out _);
    }

    public static bool TryGetSequenceEditorTargetExport(ExportEntry export, [NotNullWhen(true)] out ExportEntry sequenceTarget)
    {
        if (export is null)
        {
            sequenceTarget = null;
            return false;
        }

        if (export.IsA("Sequence"))
        {
            if (export.Parent is ExportEntry parent && parent.IsA("SequenceReference"))
            {
                sequenceTarget = parent;
                return true;
            }

            sequenceTarget = export;
            return true;
        }

        if (export.IsA("SequenceObject") || export.IsA("SFXSceneShopGameData"))
        {
            sequenceTarget = export;
            return true;
        }

        var visited = new HashSet<ExportEntry> { export };
        for (ExportEntry current = export.Parent as ExportEntry; current is not null && visited.Add(current); current = current.Parent as ExportEntry)
        {
            if (current.IsA("SFXSceneShopGameData"))
            {
                sequenceTarget = export;
                return true;
            }
        }

        sequenceTarget = null;
        return false;
    }

    public static bool TryGetSFXGalaxyEditorTargetExport(ExportEntry export, [NotNullWhen(true)] out ExportEntry galaxyMapTarget)
    {
        if (export is not null
            && export.Game is MEGame.LE2 or MEGame.LE3
            && SFXGalaxyEditorWindow.TryGetGalaxyObject(export, out ExportEntry mapObject))
        {
            galaxyMapTarget = mapObject;
            return true;
        }

        galaxyMapTarget = null;
        return false;
    }

    public static bool TryGetWwiseEditorTargetExport(ExportEntry export, [NotNullWhen(true)] out ExportEntry bankTarget)
    {
        if (export is null || export.IsDefaultObject)
        {
            bankTarget = null;
            return false;
        }

        if (export.ClassName == "WwiseBank")
        {
            bankTarget = export;
            return true;
        }

        if (export.ClassName == "WwiseEvent")
        {
            bankTarget = FindLocalWwiseBankForEvent(export);
            return bankTarget is not null;
        }

        bankTarget = null;
        return false;
    }

    private static ExportEntry FindLocalWwiseBankForEvent(ExportEntry eventExport)
    {
        IMEPackage package = eventExport.FileRef;
        if (package is null)
        {
            return null;
        }

        static ExportEntry AsLocalBank(IMEPackage pkg, int uIndex) =>
            uIndex > 0
            && pkg.IsUExport(uIndex)
            && pkg.GetUExport(uIndex) is { ClassName: "WwiseBank", IsDefaultObject: false } bank
            && !bank.IsTrash()
                ? bank
                : null;

        if (WwisePackageSync.GetLinkedBankExport(eventExport) is { ClassName: "WwiseBank", IsDefaultObject: false } linkedBank
            && !linkedBank.IsTrash())
        {
            return linkedBank;
        }

        if (eventExport.Game == MEGame.LE2
            && eventExport.GetProperty<ArrayProperty<StructProperty>>("References") is { } references)
        {
            ExportEntry fallbackBank = null;
            foreach (StructProperty reference in references)
            {
                int bankIndex = reference.GetProp<StructProperty>("Relationships")?.GetProp<ObjectProperty>("Bank")?.Value ?? 0;
                ExportEntry candidate = AsLocalBank(package, bankIndex);
                if (candidate is null)
                {
                    continue;
                }

                if (reference.GetProp<IntProperty>("Platform")?.Value == 1)
                {
                    return candidate;
                }

                fallbackBank ??= candidate;
            }

            if (fallbackBank is not null)
            {
                return fallbackBank;
            }
        }
        else if (eventExport.Game == MEGame.ME2)
        {
            try
            {
                WwiseEvent wwiseEvent = eventExport.GetBinaryData<WwiseEvent>();
                if (wwiseEvent?.Links is not null)
                {
                    foreach (WwiseEvent.WwiseEventLink link in wwiseEvent.Links)
                    {
                        if (link.WwiseBanks is null)
                        {
                            continue;
                        }

                        foreach (int bankIndex in link.WwiseBanks)
                        {
                            if (AsLocalBank(package, bankIndex) is { } candidate)
                            {
                                return candidate;
                            }
                        }
                    }
                }
            }
            catch
            {
                // Ignore malformed ME2 WwiseEvent binaries when evaluating inline actions.
            }
        }

        return null;
    }

    public static IReadOnlyList<ExportOpenInToolAction> GetAvailableActions(IEntry entry)
    {
        if (entry is not ExportEntry { IsDefaultObject: false } export)
        {
            return Array.Empty<ExportOpenInToolAction>();
        }

        ExportOpenInToolAction firstMatch = null;
        List<ExportOpenInToolAction> matches = null;
        foreach (ExportOpenInToolAction action in AllActions)
        {
            if (!CanOpenExportIn(export, action.ToolName))
            {
                continue;
            }

            if (firstMatch is null)
            {
                firstMatch = action;
            }
            else
            {
                matches ??= [firstMatch];
                matches.Add(action);
            }
        }

        if (matches is not null)
        {
            return matches;
        }

        return firstMatch is not null ? firstMatch.AsSingleList : Array.Empty<ExportOpenInToolAction>();
    }

    internal static bool DependsOnExportData(ExportEntry export)
    {
        return export is not null
               && (export.ClassName.Equals("StaticMeshComponent", StringComparison.OrdinalIgnoreCase)
                   || export.ClassName.Equals("BrushComponent", StringComparison.OrdinalIgnoreCase)
                   || export.ClassName == "WwiseEvent");
    }
}
