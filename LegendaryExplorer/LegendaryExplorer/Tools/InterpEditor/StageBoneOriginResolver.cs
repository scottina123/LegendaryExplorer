using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.Tools.InterpEditor;

internal sealed record StageCameraDefinition(
    CameraOrigin Origin,
    float? FovDegrees,
    float NearPlane,
    bool DisableHeightAdjustment,
    bool DofEnabled = false,
    float FocusDistance = 0f,
    float FocusInnerRadius = 0f);

internal sealed record StageCameraSettings(
    float HeightDelta,
    float PitchDelta,
    float YawDelta,
    float? FovDegrees,
    float NearPlane,
    bool DisableHeightAdjustment,
    bool DofEnabled = false,
    float FocusDistance = 0f,
    float FocusInnerRadius = 0f);

internal sealed class StageConversationContext : IDisposable
{
    private readonly bool ownsMainPackage;

    public IMEPackage MainPackage { get; }
    public ExportEntry StartConversation { get; }
    public ExportEntry Stage { get; }
    public CameraOrigin StageOrigin { get; private set; }
    public IReadOnlyDictionary<string, CameraOrigin> StageNodeOrigins { get; private set; }
    public IReadOnlyDictionary<string, StageCameraDefinition> StageCameras { get; private set; }
    public IReadOnlyList<NameReference> StageCameraNames { get; private set; }
    public IReadOnlyDictionary<string, CameraOrigin> ActorOrigins { get; private set; }
    public IReadOnlyDictionary<string, IReadOnlyList<ExportEntry>> ActorBindings { get; }
    public IReadOnlyDictionary<string, string> VariableLinkSubtitles { get; }

    public StageConversationContext(IMEPackage mainPackage, bool ownsMainPackage, ExportEntry startConversation,
        ExportEntry stage, CameraOrigin stageOrigin, IReadOnlyDictionary<string, CameraOrigin> stageNodeOrigins,
        IReadOnlyDictionary<string, StageCameraDefinition> stageCameras,
        IReadOnlyList<NameReference> stageCameraNames,
        IReadOnlyDictionary<string, CameraOrigin> actorOrigins,
        IReadOnlyDictionary<string, IReadOnlyList<ExportEntry>> actorBindings,
        IReadOnlyDictionary<string, string> variableLinkSubtitles)
    {
        MainPackage = mainPackage;
        this.ownsMainPackage = ownsMainPackage;
        StartConversation = startConversation;
        Stage = stage;
        StageOrigin = stageOrigin;
        StageNodeOrigins = stageNodeOrigins;
        StageCameras = stageCameras;
        StageCameraNames = stageCameraNames;
        ActorOrigins = actorOrigins;
        ActorBindings = actorBindings;
        VariableLinkSubtitles = variableLinkSubtitles;
    }

    internal void RefreshStageData() => StageBoneOriginResolver.RefreshStageData(this);

    internal void UpdateStageData(CameraOrigin stageOrigin,
        IReadOnlyDictionary<string, CameraOrigin> stageNodeOrigins,
        IReadOnlyDictionary<string, StageCameraDefinition> stageCameras,
        IReadOnlyList<NameReference> stageCameraNames,
        IReadOnlyDictionary<string, CameraOrigin> actorOrigins)
    {
        StageOrigin = stageOrigin;
        StageNodeOrigins = stageNodeOrigins;
        StageCameras = stageCameras;
        StageCameraNames = stageCameraNames;
        ActorOrigins = actorOrigins;
    }

    public void Dispose()
    {
        if (ownsMainPackage)
        {
            MainPackage.Dispose();
        }
    }
}

internal static class StageBoneOriginResolver
{
    internal const float StuntActorBodyMeshRelativeZ = -88f;
    private const float PlayerStageBoneActorZOffset = -StuntActorBodyMeshRelativeZ;

    private sealed record StageOption(ExportEntry Stage, ExportEntry StartConversation,
        IReadOnlyDictionary<string, string> VariableLinkSubtitles)
    {
        public string StageSubtitle => VariableLinkSubtitles.GetValueOrDefault("Stage");
        public override string ToString() => $"{Stage.ObjectName.Instanced} ({Stage.InstancedFullPath}, StartConversation #{StartConversation.UIndex})";
    }

    private sealed record BoneOption(ExportEntry Mesh, int Index, MeshBone Bone, string AttachmentSubtitle)
    {
        public override string ToString()
        {
            string attachment = string.IsNullOrWhiteSpace(AttachmentSubtitle) ? null : $" — {AttachmentSubtitle}";
            return $"{Bone.Name.Instanced}{attachment} [{Index}] — {Mesh.InstancedFullPath} ({Bone.Position.X:0.###}, {Bone.Position.Y:0.###}, {Bone.Position.Z:0.###})";
        }
    }

    public static bool TrySelectOrigin(Window owner, IMEPackage sourcePackage, ExportEntry contextExport,
        ConversationExtended conversation, out CameraOrigin origin, out string message, string actorLabel = null)
    {
        origin = default;
        if (!TrySelectContext(owner, sourcePackage, contextExport, conversation, out StageConversationContext context,
                out message, actorLabel))
        {
            return false;
        }

        using (context)
        {
            try
            {
            using var cache = new PackageCache();
            List<BoneOption> bones = FindBones(context.Stage, context.VariableLinkSubtitles, cache);
            if (bones.Count == 0)
            {
                message = $"No skeletal mesh RefSkeleton could be resolved from '{context.Stage.InstancedFullPath}'.";
                return false;
            }

            string selectionSuffix = string.IsNullOrWhiteSpace(actorLabel) ? string.Empty : $" for {actorLabel}";
            BoneOption selectedBone = Select(owner, bones, $"Choose Stage Origin Bone{selectionSuffix}",
                $"Choose the RefSkeleton bone whose raw Position and orientation will place {actorLabel ?? "the actor"}.");
            if (selectedBone is null)
            {
                return false;
            }

            origin = ResolveBoneOrigin(selectedBone.Mesh, selectedBone.Index, context.StageOrigin, cache);
            message = $"Origin set to {context.Stage.ObjectName.Instanced} transform plus {selectedBone.Bone.Name.Instanced} position and orientation.";
            return true;
            }
            catch (Exception exception)
            {
                message = $"Stage origin resolution failed: {exception.Message}";
                return false;
            }
        }
    }

    public static bool TrySelectContext(Window owner, IMEPackage sourcePackage, ExportEntry contextExport,
        ConversationExtended conversation, out StageConversationContext context, out string message,
        string actorLabel = null)
    {
        context = null;
        message = null;
        if (sourcePackage is null)
        {
            message = "No package is available for stage resolution.";
            return false;
        }

        string conversationName = conversation?.Export?.ObjectName.Instanced
                                  ?? FindConversationNameViaInterpData(FindOwningInterpData(contextExport));
        if (string.IsNullOrWhiteSpace(conversationName))
        {
            message = "The BioConversation associated with the selected dialogue sequence could not be determined.";
            return false;
        }

        string mainPackagePath = FindMainPackagePath(sourcePackage);
        if (mainPackagePath is null)
        {
            message = $"The non-localized PCC corresponding to '{Path.GetFileName(sourcePackage.FilePath)}' could not be found.";
            return false;
        }

        bool ownsMainPackage = !PathsEqual(mainPackagePath, sourcePackage.FilePath);
        IMEPackage mainPackage = null;
        try
        {
            mainPackage = ownsMainPackage ? MEPackageHandler.OpenMEPackage(mainPackagePath) : sourcePackage;
            using var cache = new PackageCache();
            List<StageOption> stages = FindStages(mainPackage, conversationName, cache);
            if (stages.Count == 0)
            {
                message = $"No StartConversation referencing '{conversationName}' has a linked BioStage in '{Path.GetFileName(mainPackagePath)}'.";
                return false;
            }

            string selectionSuffix = string.IsNullOrWhiteSpace(actorLabel) ? string.Empty : $" for {actorLabel}";
            StageOption selectedStage = SelectStage(owner, stages, $"Choose Linked BioStage{selectionSuffix}",
                $"Choose the BioStage linked to the matching StartConversation{selectionSuffix}.");
            if (selectedStage is null)
            {
                return false;
            }

            PropertyCollection stageProperties = GetPropertiesIncludingArchetypes(selectedStage.Stage, cache);
            StructProperty locationProperty = stageProperties.GetProp<StructProperty>("location")
                                               ?? stageProperties.GetProp<StructProperty>("Location");
            StructProperty rotationProperty = stageProperties.GetProp<StructProperty>("Rotation");
            Vector3 stageLocation = locationProperty is null ? Vector3.Zero : CommonStructs.GetVector3(locationProperty);
            Vector3 stageRotation = rotationProperty is null
                ? Vector3.Zero
                : CommonStructs.GetRotator(rotationProperty).GetDegreesVector();
            var stageOrigin = new CameraOrigin(stageLocation, stageRotation);
            List<BoneOption> stageBones = FindBones(selectedStage.Stage, new Dictionary<string, string>(), cache);
            IReadOnlyDictionary<string, CameraOrigin> stageNodeOrigins = ResolveStageNodeOrigins(stageBones,
                stageOrigin, cache);
            IReadOnlyDictionary<string, StageCameraDefinition> stageCameras = ResolveStageCameras(
                selectedStage.Stage, stageBones, stageOrigin, cache, out IReadOnlyList<NameReference> stageCameraNames);
            List<VarLinkInfo> startConversationLinks = KismetHelper.GetVariableLinks(
                selectedStage.StartConversation.GetProperties(), mainPackage);
            IReadOnlyDictionary<string, IReadOnlyList<ExportEntry>> actorBindings = ResolveLinkedActorBindings(
                startConversationLinks, cache);
            IReadOnlyDictionary<string, CameraOrigin> actorOrigins = ResolveLinkedActorOrigins(stageNodeOrigins,
                startConversationLinks, actorBindings, cache);
            context = new StageConversationContext(mainPackage, ownsMainPackage, selectedStage.StartConversation,
                selectedStage.Stage, stageOrigin, stageNodeOrigins, stageCameras, stageCameraNames, actorOrigins, actorBindings,
                selectedStage.VariableLinkSubtitles);
            mainPackage = null;
            return true;
        }
        catch (Exception exception)
        {
            message = $"Stage context resolution failed: {exception.Message}";
            return false;
        }
        finally
        {
            if (ownsMainPackage)
            {
                mainPackage?.Dispose();
            }
        }
    }

    private static T Select<T>(Window owner, IReadOnlyList<T> options, string title, string prompt) where T : class
    {
        if (options.Count == 1)
        {
            return options[0];
        }

        string[] labels = options.Select(option => option.ToString()).ToArray();
        string selected = StringSelectorDialog.GetValue(owner, prompt, title, labels, labels[0]);
        int index = Array.IndexOf(labels, selected);
        return index >= 0 ? options[index] : null;
    }

    private static StageOption SelectStage(Window owner, IReadOnlyList<StageOption> options, string title, string prompt)
    {
        if (options.Count == 1)
        {
            return options[0];
        }

        StringSelectorItem[] items = options.Select((option, index) => new StringSelectorItem(
            index.ToString(), option.ToString(), option.StageSubtitle)).ToArray();
        string selected = StringSelectorDialog.GetValue(owner, prompt, title, items, items[0].Value);
        return int.TryParse(selected, out int index) && index >= 0 && index < options.Count ? options[index] : null;
    }

    private static List<StageOption> FindStages(IMEPackage package, string conversationName, PackageCache cache)
    {
        var stages = new List<StageOption>();
        foreach (ExportEntry startConversation in package.Exports.Where(export =>
                     export.ClassName is "BioSeqAct_StartConversation" or "SFXSeqAct_StartConversation" or "SFXSeqAct_StartAmbientConv"))
        {
            IEntry conversationEntry = startConversation.GetProperty<ObjectProperty>("Conv")?.ResolveToEntry(package);
            if (!string.Equals(conversationEntry?.ObjectName.Instanced, conversationName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            List<VarLinkInfo> variableLinks = KismetHelper.GetVariableLinks(startConversation.GetProperties(), package);
            VarLinkInfo stageLink = variableLinks
                .FirstOrDefault(link => string.Equals(link.LinkDesc, "Stage", StringComparison.OrdinalIgnoreCase));
            IReadOnlyDictionary<string, string> variableLinkSubtitles = ResolveVariableLinkSubtitles(variableLinks, cache);
            foreach (IEntry linkedNode in stageLink?.LinkedNodes ?? [])
            {
                ExportEntry stage = ResolveLinkedStage(linkedNode, cache);
                if (stage is not null && stages.All(option => option.Stage != stage))
                {
                    stages.Add(new StageOption(stage, startConversation, variableLinkSubtitles));
                }
            }
        }

        return stages;
    }

    private static IReadOnlyDictionary<string, string> ResolveVariableLinkSubtitles(IEnumerable<VarLinkInfo> variableLinks,
        PackageCache cache)
    {
        var subtitles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (VarLinkInfo variableLink in variableLinks.Where(link => !string.IsNullOrWhiteSpace(link.LinkDesc)))
        {
            string[] values = variableLink.LinkedNodes
                .Select(linkedNode => ResolveVariableAttachment(linkedNode, cache))
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (values.Length > 0)
            {
                subtitles[variableLink.LinkDesc] = string.Join(" • ", values);
            }
        }
        return subtitles;
    }

    private static IReadOnlyDictionary<string, CameraOrigin> ResolveStageNodeOrigins(IEnumerable<BoneOption> bones,
        CameraOrigin stageOrigin, PackageCache cache)
    {
        var origins = new Dictionary<string, CameraOrigin>(StringComparer.OrdinalIgnoreCase);
        var boneTransformCache = new Dictionary<ExportEntry, Matrix4x4[]>();
        Matrix4x4 stageTransform = BuildStageTransform(stageOrigin);
        foreach (BoneOption option in bones)
        {
            string boneName = option.Bone.Name.Instanced;
            if (origins.ContainsKey(boneName))
            {
                continue;
            }
            origins[boneName] = ResolveBoneOriginCached(option.Mesh, option.Index, stageOrigin, stageTransform,
                boneTransformCache, cache);
        }
        return origins;
    }

    private static IReadOnlyDictionary<string, StageCameraDefinition> ResolveStageCameras(ExportEntry stage,
        IReadOnlyList<BoneOption> bones, CameraOrigin stageOrigin, PackageCache cache,
        out IReadOnlyList<NameReference> cameraNames)
    {
        var cameras = new Dictionary<string, StageCameraDefinition>(StringComparer.OrdinalIgnoreCase);
        var resolvedCameraNames = new List<NameReference>();
        cameraNames = resolvedCameraNames;
        var boneTransformCache = new Dictionary<ExportEntry, Matrix4x4[]>();
        Matrix4x4 stageTransform = BuildStageTransform(stageOrigin);

        if (stage.Game.IsGame3())
        {
            foreach ((NameReference cameraName, List<PropertyCollection> propertyLayers) in
                     ResolveStageCameraPropertyLayers(stage, cache).Values)
            {
                BoneOption bone = bones.FirstOrDefault(option =>
                    option.Bone.Name == cameraName
                    || option.Bone.Name.Instanced.Equals(cameraName.Instanced,
                        StringComparison.OrdinalIgnoreCase));
                if (bone is null)
                {
                    continue;
                }

                CameraOrigin boneOrigin = ResolveBoneOriginCached(bone.Mesh, bone.Index, stageOrigin, stageTransform,
                    boneTransformCache, cache);
                StageCameraSettings settings = ResolveStageCameraSettings(propertyLayers);
                CameraOrigin origin = ApplyStageCameraOffsets(boneOrigin, settings.HeightDelta,
                    settings.PitchDelta, settings.YawDelta);
                NameReference boneName = bone.Bone.Name;
                cameras[boneName.Instanced] = new StageCameraDefinition(
                    origin,
                    settings.FovDegrees,
                    settings.NearPlane,
                    settings.DisableHeightAdjustment,
                    settings.DofEnabled,
                    settings.FocusDistance,
                    settings.FocusInnerRadius);
                if (!resolvedCameraNames.Contains(boneName))
                {
                    resolvedCameraNames.Add(boneName);
                }
            }
            return cameras;
        }

        // Game 1 & Game 2 (ported from ME3_Blender me3_io/stage.py):
        // Stage cameras live on BioStage.Type (BioStageType.m_CameraList) and are customized per camera
        // by BioStage.m_CameraCustomList (m_sCameraName and m_fCamera*Delta).
        foreach ((string cameraTag, StageCameraSettings settings) in ResolveGame1Or2StageCameraSettings(stage, cache))
        {
            BoneOption bone = bones.FirstOrDefault(option =>
                option.Bone.Name.Instanced.Equals(cameraTag, StringComparison.OrdinalIgnoreCase));
            if (bone is null)
            {
                continue;
            }

            CameraOrigin boneOrigin = ResolveBoneOriginCached(bone.Mesh, bone.Index, stageOrigin, stageTransform,
                boneTransformCache, cache);
            CameraOrigin origin = ApplyStageCameraOffsets(boneOrigin, settings.HeightDelta,
                settings.PitchDelta, settings.YawDelta);
            NameReference boneName = bone.Bone.Name;
            cameras[boneName.Instanced] = new StageCameraDefinition(
                origin,
                settings.FovDegrees,
                settings.NearPlane,
                settings.DisableHeightAdjustment,
                settings.DofEnabled,
                settings.FocusDistance,
                settings.FocusInnerRadius);
            if (!resolvedCameraNames.Contains(boneName))
            {
                resolvedCameraNames.Add(boneName);
            }
        }
        return cameras;
    }

    internal static IReadOnlyList<(string CameraTag, StageCameraSettings Settings)> ResolveGame1Or2StageCameraSettings(
        ExportEntry stage, PackageCache cache)
    {
        var result = new List<(string CameraTag, StageCameraSettings Settings)>();
        if (stage is null)
        {
            return result;
        }

        ExportEntry stageType = null;
        ArrayProperty<StructProperty> customList = null;
        var visited = new HashSet<ExportEntry>();
        for (ExportEntry current = stage; current is not null && visited.Add(current);
             current = ResolveExport(current.Archetype, cache))
        {
            PropertyCollection props = current.GetProperties();
            if (stageType is null && props.GetProp<ObjectProperty>("Type") is { Value: not 0 } typeProp)
            {
                stageType = ResolveExport(typeProp.ResolveToEntry(current.FileRef), cache);
            }
            customList ??= props.GetProp<ArrayProperty<StructProperty>>("m_CameraCustomList");
            if (stageType is not null && customList is not null)
            {
                break;
            }
        }

        if (stageType is null)
        {
            return result;
        }

        PropertyCollection typeProps = GetPropertiesIncludingArchetypes(stageType, cache);
        var cameraList = typeProps.GetProp<ArrayProperty<StructProperty>>("m_CameraList");
        if (cameraList is null)
        {
            return result;
        }

        var customByTag = new Dictionary<string, PropertyCollection>(StringComparer.OrdinalIgnoreCase);
        if (customList is not null)
        {
            foreach (StructProperty customEntry in customList)
            {
                string customName = GetNameOrStringValue(customEntry.Properties, "m_sCameraName");
                if (!string.IsNullOrWhiteSpace(customName))
                {
                    customByTag[customName] = customEntry.Properties;
                }
            }
        }

        foreach (StructProperty cameraStruct in cameraList)
        {
            PropertyCollection p = cameraStruct.Properties;
            string tag = GetNameOrStringValue(p, "sCameraTag") ?? GetNameOrStringValue(p, "nmCameraTag");
            if (string.IsNullOrWhiteSpace(tag) || tag.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            float fov = p.GetProp<FloatProperty>("fFov")?.Value ?? 70f;
            float nearPlane = p.GetProp<FloatProperty>("fNearPlane")?.Value ?? 10f;
            float heightDelta = p.GetProp<FloatProperty>("fHeightDelta")?.Value ?? 0f;
            float pitchDelta = p.GetProp<FloatProperty>("fPitchDelta")?.Value ?? 0f;
            float yawDelta = p.GetProp<FloatProperty>("fYawDelta")?.Value ?? 0f;
            bool disableHeightAdjust = p.GetProp<BoolProperty>("bDisableHeightAdjustment")?.Value == true;
            StructProperty dof = p.GetProp<StructProperty>("tDOFData");
            bool dofEnabled = dof?.GetProp<BoolProperty>("bEnable")?.Value == true;
            float focusDistance = dof?.GetProp<FloatProperty>("fFocusDistance")?.Value ?? 0f;
            float focusRadius = dof?.GetProp<FloatProperty>("fFocusInnerRadius")?.Value ?? 0f;

            if (customByTag.TryGetValue(tag, out PropertyCollection custom))
            {
                fov += custom.GetProp<FloatProperty>("m_fCameraFOVDelta")?.Value ?? 0f;
                nearPlane += custom.GetProp<FloatProperty>("m_fCameraNearPlaneDelta")?.Value ?? 0f;
                focusDistance += custom.GetProp<FloatProperty>("m_fCameraFocusDistanceDelta")?.Value ?? 0f;
                focusRadius += custom.GetProp<FloatProperty>("m_fCameraFocusInnerRadiusDelta")?.Value ?? 0f;
                heightDelta += custom.GetProp<FloatProperty>("m_fCameraHeightDelta")?.Value ?? 0f;
                pitchDelta += custom.GetProp<FloatProperty>("m_fCameraPitchDelta")?.Value ?? 0f;
                yawDelta += custom.GetProp<FloatProperty>("m_fCameraYawDelta")?.Value ?? 0f;
                disableHeightAdjust |= custom.GetProp<BoolProperty>("m_bDisableHeightAdjust")?.Value == true;
            }

            result.Add((tag, new StageCameraSettings(
                heightDelta,
                pitchDelta,
                yawDelta,
                fov is > 0 and < 180 ? fov : null,
                nearPlane > 0 ? nearPlane : 10f,
                disableHeightAdjust,
                dofEnabled,
                focusDistance,
                focusRadius)));
        }
        return result;
    }

    private static IReadOnlyDictionary<string, (NameReference Name, List<PropertyCollection> Layers)>
        ResolveStageCameraPropertyLayers(ExportEntry stage, PackageCache cache)
    {
        var cameraLayers = new Dictionary<string, (NameReference Name, List<PropertyCollection> Layers)>(
            StringComparer.OrdinalIgnoreCase);
        var archetypeChain = new List<ExportEntry>();
        var visited = new HashSet<ExportEntry>();
        for (ExportEntry current = stage; current is not null && visited.Add(current);
             current = ResolveExport(current.Archetype, cache))
        {
            archetypeChain.Add(current);
        }

        foreach (ExportEntry layer in archetypeChain.AsEnumerable().Reverse())
        {
            if (layer.GetProperty<ArrayProperty<StructProperty>>("m_aCameraList") is { } defaultCameras)
            {
                foreach (StructProperty camera in defaultCameras)
                {
                    if (camera.GetProp<NameProperty>("nmCameraTag")?.Value is { } cameraName)
                    {
                        AddStageCameraPropertyLayer(cameraLayers, cameraName, camera.Properties);
                    }
                }
            }

            LegendaryExplorerCore.Unreal.BinaryConverters.BioStage stageBinary =
                ObjectBinary.From<LegendaryExplorerCore.Unreal.BinaryConverters.BioStage>(layer, cache);
            foreach ((NameReference cameraName, PropertyCollection cameraProperties) in
                     stageBinary?.CameraList ?? [])
            {
                AddStageCameraPropertyLayer(cameraLayers, cameraName, cameraProperties);
            }
        }
        return cameraLayers;
    }

    private static void AddStageCameraPropertyLayer(
        IDictionary<string, (NameReference Name, List<PropertyCollection> Layers)> cameras,
        NameReference cameraName, PropertyCollection properties)
    {
        if (string.IsNullOrWhiteSpace(cameraName.Name) || cameraName.Name.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        if (!cameras.TryGetValue(cameraName.Instanced, out var camera))
        {
            camera = (cameraName, []);
            cameras.Add(cameraName.Instanced, camera);
        }
        camera.Layers.Add(properties);
    }

    internal static StageCameraSettings ResolveStageCameraSettings(
        IEnumerable<PropertyCollection> propertyLayers)
    {
        float heightDelta = 0;
        float pitchDelta = 0;
        float yawDelta = 0;
        float fov = 0;
        float nearPlane = 10f;
        bool disableHeightAdjustment = false;
        bool dofEnabled = false;
        float focusDistance = 0f;
        float focusInnerRadius = 0f;
        foreach (PropertyCollection properties in propertyLayers ?? [])
        {
            if (properties.GetProp<FloatProperty>("fHeightDelta") is { } heightProperty)
            {
                heightDelta = heightProperty.Value;
            }
            if (properties.GetProp<FloatProperty>("fPitchDelta") is { } pitchProperty)
            {
                pitchDelta = pitchProperty.Value;
            }
            if (properties.GetProp<FloatProperty>("fYawDelta") is { } yawProperty)
            {
                yawDelta = yawProperty.Value;
            }
            if (properties.GetProp<FloatProperty>("fFov") is { } fovProperty)
            {
                fov = fovProperty.Value;
            }
            if (properties.GetProp<FloatProperty>("fNearPlane") is { } nearPlaneProperty)
            {
                nearPlane = nearPlaneProperty.Value;
            }
            if (properties.GetProp<BoolProperty>("bDisableHeightAdjustment") is { } heightAdjustmentProperty)
            {
                disableHeightAdjustment = heightAdjustmentProperty.Value;
            }
            if (properties.GetProp<StructProperty>("tDOFData") is { } dofProperty)
            {
                if (dofProperty.GetProp<BoolProperty>("bEnable") is { } enableProp)
                {
                    dofEnabled = enableProp.Value;
                }
                if (dofProperty.GetProp<FloatProperty>("fFocusDistance") is { } distProp)
                {
                    focusDistance = distProp.Value;
                }
                if (dofProperty.GetProp<FloatProperty>("fFocusInnerRadius") is { } radiusProp)
                {
                    focusInnerRadius = radiusProp.Value;
                }
            }
        }

        return new StageCameraSettings(heightDelta, pitchDelta, yawDelta,
            fov is > 0 and < 180 ? fov : null, nearPlane, disableHeightAdjustment,
            dofEnabled, focusDistance, focusInnerRadius);
    }

    internal static CameraOrigin ApplyStageCameraOffsets(CameraOrigin boneOrigin, float heightDelta,
        float pitchDelta, float yawDelta)
    {
        Vector3 location = boneOrigin.Location;
        location.Z += heightDelta;
        Vector3 rotation = boneOrigin.Rotation;
        rotation.Y += pitchDelta;
        rotation.Z += yawDelta;
        return new CameraOrigin(location, rotation);
    }

    private static IReadOnlyDictionary<string, CameraOrigin> ResolveLinkedActorOrigins(
        IReadOnlyDictionary<string, CameraOrigin> slotOrigins, IEnumerable<VarLinkInfo> variableLinks,
        IReadOnlyDictionary<string, IReadOnlyList<ExportEntry>> actorBindings, PackageCache cache)
    {
        var origins = new Dictionary<string, CameraOrigin>(StringComparer.OrdinalIgnoreCase);
        List<VarLinkInfo> links = variableLinks.ToList();
        foreach (VarLinkInfo variableLink in links.Where(link =>
                     !string.IsNullOrWhiteSpace(link.LinkDesc)
                     && slotOrigins.ContainsKey(link.LinkDesc)))
        {
            CameraOrigin slotOrigin = slotOrigins[variableLink.LinkDesc];
            foreach (IEntry linkedNode in variableLink.LinkedNodes)
            {
                ExportEntry variable = ResolveExport(linkedNode, cache);
                if (variable is null)
                {
                    continue;
                }

                if (variable.ClassName.EndsWith("SeqVar_Hench", StringComparison.OrdinalIgnoreCase))
                {
                    // A hench variable deliberately has no fixed actor tag. Preserve its
                    // StartConversation NodeN slot so the selected squadmate can use the authored
                    // stage bone through its retained NodeN alias.
                    origins[variableLink.LinkDesc] = slotOrigin;
                }
                string actorTag = ResolveLinkedActorTag(variable, cache);
                if (!string.IsNullOrWhiteSpace(actorTag))
                {
                    origins[actorTag] = GetActorSlotOrigin(actorTag, slotOrigin, actorBindings, cache);
                }
                if (variableLink.LinkDesc.Equals("Owner", StringComparison.OrdinalIgnoreCase)
                    || variableLink.LinkDesc.Equals("Player", StringComparison.OrdinalIgnoreCase))
                {
                    origins[variableLink.LinkDesc] = GetActorSlotOrigin(variableLink.LinkDesc, slotOrigin,
                        actorBindings, cache);
                }
            }
        }

        VarLinkInfo ownerLink = links.FirstOrDefault(link =>
            string.Equals(link.LinkDesc, "Owner", StringComparison.OrdinalIgnoreCase));
        VarLinkInfo ownerSlot = links.FirstOrDefault(link =>
            !string.Equals(link.LinkDesc, "Owner", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(link.LinkDesc, "Stage", StringComparison.OrdinalIgnoreCase)
            && slotOrigins.ContainsKey(link.LinkDesc)
            && LinksReferToSameVariable(ownerLink, link, cache));
        if (ownerSlot is not null)
        {
            origins["Owner"] = GetActorSlotOrigin("Owner", slotOrigins[ownerSlot.LinkDesc], actorBindings, cache);
        }
        return origins;
    }

    private static CameraOrigin GetActorSlotOrigin(string actorTag, CameraOrigin slotOrigin,
        IReadOnlyDictionary<string, IReadOnlyList<ExportEntry>> actorBindings, PackageCache cache)
    {
        if (actorTag.Equals("Player", StringComparison.OrdinalIgnoreCase))
        {
            Vector3 playerLocation = slotOrigin.Location;
            playerLocation.Z += PlayerStageBoneActorZOffset;
            return new CameraOrigin(playerLocation, slotOrigin.Rotation);
        }

        if (actorBindings.TryGetValue(actorTag, out IReadOnlyList<ExportEntry> actors)
            && actors.FirstOrDefault(actor => actor is not null) is { } actor
            && FindActorBodyMeshComponent(actor, cache) is { } bodyComponent)
        {
            PropertyCollection componentProperties = GetPropertiesIncludingArchetypes(bodyComponent, cache);
            Matrix4x4 componentLocalTransform = ComposeDialogueActorComponentLocalTransform(actor,
                isBodyComponent: true, componentProperties);
            return ResolveActorOriginFromStageSlot(slotOrigin, componentLocalTransform);
        }

        return slotOrigin;
    }

    /// <summary>
    /// Stage attachment bones describe the visible component transform. Convert that transform back to the
    /// owning actor transform instead of applying a package-specific height adjustment.
    /// </summary>
    internal static CameraOrigin ResolveActorOriginFromStageSlot(CameraOrigin slotOrigin,
        Matrix4x4 componentLocalTransform)
    {
        if (!Matrix4x4.Invert(componentLocalTransform, out Matrix4x4 componentToActor))
        {
            return slotOrigin;
        }

        Matrix4x4 slotTransform = ActorUtils.ComposeLocalToWorld(slotOrigin.Location,
            Rotator.FromDegreesVector(slotOrigin.Rotation), Vector3.One);
        (Vector3 translation, _, Rotator rotation) = (componentToActor * slotTransform).UnrealDecompose();
        return new CameraOrigin(translation, rotation.GetDegreesVector());
    }

    internal static Matrix4x4 ComposeDialogueActorComponentLocalTransform(ExportEntry sourceActor,
        bool isBodyComponent, PropertyCollection componentProperties)
    {
        Vector3 translation = componentProperties.GetProp<StructProperty>("Translation") is { } translationProperty
            ? CommonStructs.GetVector3(translationProperty)
            : Vector3.Zero;
        if (isBodyComponent && translation == Vector3.Zero && sourceActor.IsA("SFXStuntActor"))
        {
            // SFXStuntActor::OnTeleport maintains its skeletal component at this pawn-relative pivot.
            translation = new Vector3(0, 0, StuntActorBodyMeshRelativeZ);
        }
        Rotator rotation = componentProperties.GetProp<StructProperty>("Rotation") is { } rotationProperty
            ? CommonStructs.GetRotator(rotationProperty)
            : new Rotator(0, 0, 0);
        Vector3 scale3D = componentProperties.GetProp<StructProperty>("Scale3D") is { } scaleProperty
            ? CommonStructs.GetVector3(scaleProperty)
            : Vector3.One;
        float scale = componentProperties.GetProp<FloatProperty>("Scale")?.Value ?? 1f;
        return ActorUtils.ComposeLocalToWorld(translation, rotation, scale * scale3D);
    }

    private static ExportEntry FindActorBodyMeshComponent(ExportEntry actor, PackageCache cache)
    {
        string[] propertyNames = ["BodyMesh", "SkeletalMeshComponent", "Mesh"];
        var visited = new HashSet<ExportEntry>();
        for (ExportEntry current = actor; current is not null && visited.Add(current);
             current = ResolveExport(current.Archetype, cache))
        {
            PropertyCollection properties = current.GetProperties();
            foreach (string propertyName in propertyNames)
            {
                ObjectProperty componentProperty = properties.GetProp<ObjectProperty>(propertyName);
                if (componentProperty is { Value: not 0 }
                    && ResolveExport(componentProperty.ResolveToEntry(current.FileRef), cache) is { } component)
                {
                    return component;
                }
            }
        }
        return null;
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<ExportEntry>> ResolveLinkedActorBindings(
        IEnumerable<VarLinkInfo> variableLinks, PackageCache cache)
    {
        var bindings = new Dictionary<string, List<ExportEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (VarLinkInfo variableLink in variableLinks.Where(link =>
                     !string.IsNullOrWhiteSpace(link.LinkDesc)
                     && !link.LinkDesc.Equals("Stage", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (IEntry linkedNode in variableLink.LinkedNodes)
            {
                ExportEntry variable = ResolveSequenceVariable(linkedNode, cache);
                if (variable is null)
                {
                    continue;
                }

                ObjectProperty objectValue = GetPropertiesIncludingArchetypes(variable, cache)
                    .GetProp<ObjectProperty>("ObjValue");
                ExportEntry actor = objectValue is null
                    ? null
                    : ResolveExport(objectValue.ResolveToEntry(variable.FileRef), cache);
                if (actor is null || !ActorProxy.CanCreate(actor))
                {
                    continue;
                }

                AddBinding(variableLink.LinkDesc, actor);
                AddBinding(ResolveLinkedActorTag(variable, cache), actor);
            }
        }
        return bindings.ToDictionary(pair => pair.Key,
            pair => (IReadOnlyList<ExportEntry>)pair.Value,
            StringComparer.OrdinalIgnoreCase);

        void AddBinding(string key, ExportEntry actor)
        {
            if (string.IsNullOrWhiteSpace(key) || key.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            if (!bindings.TryGetValue(key, out List<ExportEntry> actors))
            {
                actors = [];
                bindings.Add(key, actors);
            }
            if (!actors.Contains(actor))
            {
                actors.Add(actor);
            }
        }
    }

    private static bool LinksReferToSameVariable(VarLinkInfo first, VarLinkInfo second, PackageCache cache)
    {
        if (first is null || second is null)
        {
            return false;
        }

        return first.LinkedNodes.Any(firstNode => second.LinkedNodes.Any(secondNode =>
            VariablesReferToSameObject(firstNode, secondNode, cache)));
    }

    private static bool VariablesReferToSameObject(IEntry first, IEntry second, PackageCache cache)
    {
        ExportEntry firstVariable = ResolveSequenceVariable(first, cache);
        ExportEntry secondVariable = ResolveSequenceVariable(second, cache);
        if (firstVariable is null || secondVariable is null)
        {
            return false;
        }
        if (firstVariable == secondVariable)
        {
            return true;
        }

        PropertyCollection firstProperties = GetPropertiesIncludingArchetypes(firstVariable, cache);
        PropertyCollection secondProperties = GetPropertiesIncludingArchetypes(secondVariable, cache);
        HashSet<string> firstReferents = ResolveVariableReferents(firstVariable, firstProperties, cache);
        HashSet<string> secondReferents = ResolveVariableReferents(secondVariable, secondProperties, cache);
        return firstReferents.Overlaps(secondReferents);
    }

    private static ExportEntry ResolveSequenceVariable(IEntry entry, PackageCache cache)
    {
        ExportEntry variable = ResolveExport(entry, cache);
        var visited = new HashSet<int>();
        while (variable is not null && visited.Add(variable.UIndex))
        {
            ExportEntry resolved = variable.ClassName switch
            {
                "SeqVar_Named" or "SeqVar_ScopedNamed" => KismetHelper.ResolveSeqVar_Named(variable),
                "SeqVar_External" => KismetHelper.ResolveSeqVar_External(variable),
                _ => null
            };
            if (resolved is null)
            {
                break;
            }
            variable = ResolveExport(resolved, cache) ?? resolved;
        }
        return variable;
    }

    private static HashSet<string> ResolveVariableReferents(ExportEntry variable, PropertyCollection properties,
        PackageCache cache)
    {
        var referents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddReferent(referents, GetNameOrStringValue(properties, "m_sObjectTagToFind"));
        AddReferent(referents, GetNameOrStringValue(properties, "m_sActorTagToFind"));
        AddReferent(referents, GetNameOrStringValue(properties, "FindVarName"));
        AddReferent(referents, GetNameOrStringValue(properties, "VarName"));

        IEntry value = properties.GetProp<ObjectProperty>("ObjValue")?.ResolveToEntry(variable.FileRef);
        ExportEntry target = ResolveExport(value, cache);
        if (target is not null)
        {
            AddReferent(referents, target.InstancedFullPath);
            AddReferent(referents, target.ObjectName.Instanced);
            PropertyCollection targetProperties = GetPropertiesIncludingArchetypes(target, cache);
            AddReferent(referents, GetNameOrStringValue(targetProperties, "Tag"));
        }
        return referents;
    }

    private static string GetNameOrStringValue(PropertyCollection properties, NameReference propertyName) =>
        properties.FirstOrDefault(property => property.Name == propertyName) switch
        {
            NameProperty nameProperty => nameProperty.Value.Instanced,
            StrProperty stringProperty => stringProperty.Value,
            _ => null
        };

    private static void AddReferent(ISet<string> referents, string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && !value.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            referents.Add(value);
        }
    }

    private static string ResolveLinkedActorTag(ExportEntry variable, PackageCache cache)
    {
        if (variable.ClassName == "SeqVar_Player")
        {
            return "Player";
        }

        PropertyCollection variableProperties = GetPropertiesIncludingArchetypes(variable, cache);
        string actorTag = variableProperties.GetProp<NameProperty>("m_sObjectTagToFind")?.Value.Instanced
                          ?? variableProperties.GetProp<StrProperty>("m_sObjectTagToFind")?.Value;
        if (!string.IsNullOrWhiteSpace(actorTag))
        {
            return actorTag;
        }

        ExportEntry actor = variableProperties.GetProp<ObjectProperty>("ObjValue") is { } objectValue
            ? ResolveExport(objectValue.ResolveToEntry(variable.FileRef), cache)
            : null;
        return actor is null
            ? null
            : GetPropertiesIncludingArchetypes(actor, cache).GetProp<NameProperty>("Tag")?.Value.Instanced
              ?? actor.ObjectName.Instanced;
    }

    private static Matrix4x4 BuildStageTransform(CameraOrigin stageOrigin) =>
        Rotator.FromDegreesVector(stageOrigin.Rotation).ToRotationMatrix()
        * Matrix4x4.CreateTranslation(stageOrigin.Location);

    private static Matrix4x4[] ComputeAllBoneComponentTransforms(ExportEntry mesh, PackageCache cache)
    {
        SkeletalMesh skeletalMesh = ObjectBinary.From<SkeletalMesh>(mesh, cache);
        MeshBone[] bones = skeletalMesh?.RefSkeleton;
        if (bones is null || bones.Length == 0)
        {
            return [];
        }

        var componentTransforms = new Matrix4x4[bones.Length];
        for (int index = 0; index < bones.Length; index++)
        {
            MeshBone bone = bones[index];
            Matrix4x4 localTransform = Matrix4x4.CreateFromQuaternion(bone.Orientation)
                                       * Matrix4x4.CreateTranslation(bone.Position);
            componentTransforms[index] = bone.ParentIndex >= 0 && bone.ParentIndex < index
                ? localTransform * componentTransforms[bone.ParentIndex]
                : localTransform;
        }
        return componentTransforms;
    }

    private static CameraOrigin ResolveBoneOriginCached(ExportEntry mesh, int boneIndex, CameraOrigin stageOrigin,
        Matrix4x4 stageTransform, Dictionary<ExportEntry, Matrix4x4[]> boneTransformCache, PackageCache cache)
    {
        if (!boneTransformCache.TryGetValue(mesh, out Matrix4x4[] componentTransforms))
        {
            componentTransforms = ComputeAllBoneComponentTransforms(mesh, cache);
            boneTransformCache[mesh] = componentTransforms;
        }

        if (boneIndex < 0 || boneIndex >= componentTransforms.Length)
        {
            return stageOrigin;
        }

        Matrix4x4 worldTransform = componentTransforms[boneIndex] * stageTransform;
        Quaternion worldRotation = Quaternion.CreateFromRotationMatrix(worldTransform);
        return new CameraOrigin(worldTransform.Translation,
            Rotator.FromQuaternion(worldRotation).GetDegreesVector());
    }

    private static CameraOrigin ResolveBoneOrigin(ExportEntry mesh, int boneIndex, CameraOrigin stageOrigin,
        PackageCache cache)
    {
        var cacheDict = new Dictionary<ExportEntry, Matrix4x4[]>();
        return ResolveBoneOriginCached(mesh, boneIndex, stageOrigin, BuildStageTransform(stageOrigin), cacheDict, cache);
    }

    private static string ResolveVariableAttachment(IEntry linkedNode, PackageCache cache)
    {
        ExportEntry linkedExport = ResolveExport(linkedNode, cache);
        if (linkedExport is null)
        {
            return null;
        }
        if (linkedExport.ClassName == "SeqVar_Player")
        {
            return "Player";
        }

        PropertyCollection properties = GetPropertiesIncludingArchetypes(linkedExport, cache);
        if (properties.GetProp<NameProperty>("m_sObjectTagToFind") is { } nameTag)
        {
            return nameTag.Value.Instanced;
        }
        if (properties.GetProp<StrProperty>("m_sObjectTagToFind") is { } stringTag)
        {
            return stringTag.Value;
        }
        if (properties.GetProp<ObjectProperty>("ObjValue") is { } objectValue)
        {
            return FormatObjectAttachment(objectValue.ResolveToEntry(linkedExport.FileRef), cache);
        }
        if (linkedExport.ClassName == "BioStage")
        {
            return FormatObjectAttachment(linkedExport, cache);
        }

        return $"{linkedExport.ObjectName.Instanced} ({linkedExport.ClassName})";
    }

    private static string FormatObjectAttachment(IEntry entry, PackageCache cache)
    {
        ExportEntry export = ResolveExport(entry, cache);
        if (export is null)
        {
            return entry?.ObjectName.Instanced;
        }

        string subtitle = $"#{export.UIndex} {export.ObjectName.Instanced}";
        NameProperty tag = GetPropertiesIncludingArchetypes(export, cache).GetProp<NameProperty>("Tag");
        return tag is not null && tag.Value != export.ObjectName
            ? $"{subtitle} — Tag: {tag.Value.Instanced}"
            : subtitle;
    }

    private static ExportEntry ResolveLinkedStage(IEntry linkedNode, PackageCache cache)
    {
        ExportEntry linkedExport = ResolveExport(linkedNode, cache);
        if (linkedExport is null)
        {
            return null;
        }
        if (linkedExport.ClassName == "BioStage")
        {
            return linkedExport;
        }

        ObjectProperty objectValue = GetPropertiesIncludingArchetypes(linkedExport, cache).GetProp<ObjectProperty>("ObjValue");
        return objectValue is null ? null : ResolveExport(objectValue.ResolveToEntry(linkedExport.FileRef), cache);
    }

    private static List<BoneOption> FindBones(ExportEntry stage,
        IReadOnlyDictionary<string, string> variableLinkSubtitles, PackageCache cache)
    {
        var meshes = new HashSet<ExportEntry>();
        var visited = new HashSet<ExportEntry>();
        foreach (ExportEntry descendant in stage.FileRef.Exports.Where(export => export == stage || export.IsDescendantOf(stage)))
        {
            AddMeshesFromExport(descendant, cache, meshes, visited);
        }

        var bones = new List<BoneOption>();
        foreach (ExportEntry mesh in meshes.OrderBy(entry => entry.InstancedFullPath, StringComparer.OrdinalIgnoreCase))
        {
            SkeletalMesh skeletalMesh = ObjectBinary.From<SkeletalMesh>(mesh, cache);
            if (skeletalMesh?.RefSkeleton is null)
            {
                continue;
            }
            bones.AddRange(skeletalMesh.RefSkeleton.Select((bone, index) =>
            {
                string subtitle = variableLinkSubtitles.GetValueOrDefault(bone.Name.Instanced);
                if (index == 0 && string.IsNullOrWhiteSpace(subtitle))
                {
                    subtitle = variableLinkSubtitles.GetValueOrDefault("Stage");
                }
                return new BoneOption(mesh, index, bone, subtitle);
            }));
        }
        return bones;
    }

    private static void AddMeshesFromExport(ExportEntry export, PackageCache cache, ISet<ExportEntry> meshes,
        ISet<ExportEntry> visited)
    {
        if (!visited.Add(export))
        {
            return;
        }
        if (export.ClassName == "SkeletalMesh")
        {
            meshes.Add(export);
        }

        var visitedArchetypes = new HashSet<ExportEntry>();
        for (ExportEntry current = export; current is not null && visitedArchetypes.Add(current);
             current = ResolveExport(current.Archetype, cache))
        {
            PropertyCollection properties = current.GetProperties();
            foreach (ObjectProperty objectProperty in properties.OfType<ObjectProperty>())
            {
                if (objectProperty.Value == 0) continue;
                ExportEntry referenced = ResolveExport(objectProperty.ResolveToEntry(current.FileRef), cache);
                if (referenced?.ClassName == "SkeletalMesh")
                {
                    meshes.Add(referenced);
                }
                else if (referenced?.ClassName == "SkeletalMeshComponent")
                {
                    AddMeshesFromExport(referenced, cache, meshes, visited);
                }
            }
        }
    }

    internal static PropertyCollection GetPropertiesIncludingArchetypes(ExportEntry export, PackageCache cache)
    {
        PropertyCollection properties = export.GetProperties();
        var visitedArchetypes = new HashSet<ExportEntry> { export };
        for (ExportEntry archetype = ResolveExport(export.Archetype, cache);
             archetype is not null && visitedArchetypes.Add(archetype);
             archetype = ResolveExport(archetype.Archetype, cache))
        {
            foreach (Property property in archetype.GetProperties())
            {
                if (!properties.ContainsNamedProp(property.Name, property.StaticArrayIndex))
                {
                    properties.Add(property);
                }
            }
        }
        return properties;
    }

    private static ExportEntry ResolveExport(IEntry entry, PackageCache cache) => entry switch
    {
        ExportEntry export => export,
        ImportEntry import => EntryImporter.ResolveImport(import, cache),
        _ => null
    };

    private static string FindMainPackagePath(IMEPackage package)
    {
        if (string.IsNullOrWhiteSpace(package.FilePath))
        {
            return null;
        }
        if (Path.GetFileName(package.FilePath).GetUnrealLocalization() == MELocalization.None)
        {
            return package.FilePath;
        }

        string baseFileName = Path.GetFileName(package.FilePath).StripUnrealLocalization();
        if (MELoadedFiles.TryGetHighestMountedFile(package.Game, baseFileName, out string mountedPath))
        {
            return mountedPath;
        }

        string dir = Path.GetDirectoryName(package.FilePath);
        if (string.IsNullOrEmpty(dir))
        {
            return null;
        }
        string siblingPath = Path.Combine(dir, baseFileName);
        return File.Exists(siblingPath) ? siblingPath : null;
    }

    /// <summary>
    /// Headless stage geometry for a BioStage: its world origin, every RefSkeleton bone resolved to world space,
    /// the resolved stage cameras, and the raw camera property layers (archetype defaults first, instance binary last).
    /// Used by batch tools that cannot show selection dialogs.
    /// </summary>
    internal sealed record HeadlessStageGeometry(
        ExportEntry Stage,
        CameraOrigin StageOrigin,
        IReadOnlyList<(string Name, int Index, int ParentIndex, string MeshPath)> Bones,
        IReadOnlyDictionary<string, CameraOrigin> BoneOrigins,
        IReadOnlyDictionary<string, StageCameraDefinition> Cameras,
        IReadOnlyDictionary<string, List<PropertyCollection>> CameraPropertyLayers);

    /// <summary>
    /// A StartConversation action with one linked BioStage, resolved without UI.
    /// </summary>
    internal sealed record HeadlessStageConversationContext(
        ExportEntry StartConversation,
        string ConversationName,
        string ConversationPath,
        HeadlessStageGeometry Geometry,
        IReadOnlyDictionary<string, CameraOrigin> ActorOrigins,
        IReadOnlyDictionary<string, string> VariableLinkSubtitles);

    internal static readonly string[] StartConversationClassNames =
        ["BioSeqAct_StartConversation", "SFXSeqAct_StartConversation", "SFXSeqAct_StartAmbientConv"];

    internal static HeadlessStageGeometry ResolveStageGeometryHeadless(ExportEntry stage, PackageCache cache)
    {
        CameraOrigin stageOrigin = ResolveStageOrigin(stage, cache);
        List<BoneOption> stageBones = FindBones(stage, new Dictionary<string, string>(), cache);
        IReadOnlyDictionary<string, CameraOrigin> boneOrigins = ResolveStageNodeOrigins(stageBones, stageOrigin, cache);
        IReadOnlyDictionary<string, StageCameraDefinition> cameras =
            ResolveStageCameras(stage, stageBones, stageOrigin, cache, out _);
        var layers = new Dictionary<string, List<PropertyCollection>>(StringComparer.OrdinalIgnoreCase);
        if (stage.Game.IsGame3())
        {
            foreach ((NameReference name, List<PropertyCollection> cameraLayers) in ResolveStageCameraPropertyLayers(stage, cache).Values)
            {
                layers[name.Instanced] = cameraLayers;
            }
        }

        var bones = stageBones
            .Select(option => (option.Bone.Name.Instanced, option.Index, option.Bone.ParentIndex, option.Mesh.InstancedFullPath))
            .ToList();
        return new HeadlessStageGeometry(stage, stageOrigin, bones, boneOrigins, cameras, layers);
    }

    /// <summary>
    /// Resolves every StartConversation in <paramref name="package"/> that links a BioStage, without UI.
    /// Failures for individual actions are reported through <paramref name="onError"/> and skipped.
    /// </summary>
    internal static List<HeadlessStageConversationContext> ResolveAllStageContextsHeadless(IMEPackage package,
        PackageCache cache, Action<string> onError = null)
    {
        var contexts = new List<HeadlessStageConversationContext>();
        var geometryCache = new Dictionary<ExportEntry, HeadlessStageGeometry>();
        foreach (ExportEntry startConversation in package.Exports.Where(export =>
                     StartConversationClassNames.Contains(export.ClassName) && !export.IsDefaultObject))
        {
            try
            {
                IEntry conversationEntry = startConversation.GetProperty<ObjectProperty>("Conv")?.ResolveToEntry(package);
                List<VarLinkInfo> variableLinks = KismetHelper.GetVariableLinks(startConversation.GetProperties(), package);
                VarLinkInfo stageLink = variableLinks
                    .FirstOrDefault(link => string.Equals(link.LinkDesc, "Stage", StringComparison.OrdinalIgnoreCase));
                if (stageLink is null)
                {
                    continue;
                }

                IReadOnlyDictionary<string, string> subtitles = ResolveVariableLinkSubtitles(variableLinks, cache);
                IReadOnlyDictionary<string, IReadOnlyList<ExportEntry>> actorBindings =
                    ResolveLinkedActorBindings(variableLinks, cache);
                foreach (IEntry linkedNode in stageLink.LinkedNodes)
                {
                    ExportEntry stage = ResolveLinkedStage(linkedNode, cache);
                    if (stage is null)
                    {
                        continue;
                    }

                    if (!geometryCache.TryGetValue(stage, out HeadlessStageGeometry geometry))
                    {
                        geometry = ResolveStageGeometryHeadless(stage, cache);
                        geometryCache[stage] = geometry;
                    }

                    IReadOnlyDictionary<string, CameraOrigin> actorOrigins = ResolveLinkedActorOrigins(
                        geometry.BoneOrigins, variableLinks, actorBindings, cache);
                    contexts.Add(new HeadlessStageConversationContext(startConversation,
                        conversationEntry?.ObjectName.Instanced, conversationEntry?.InstancedFullPath,
                        geometry, actorOrigins, subtitles));
                }
            }
            catch (Exception exception)
            {
                onError?.Invoke($"{startConversation.InstancedFullPath}: {exception.Message}");
            }
        }
        return contexts;
    }

    private static CameraOrigin ResolveStageOrigin(ExportEntry stage, PackageCache cache)
    {
        PropertyCollection stageProperties = GetPropertiesIncludingArchetypes(stage, cache);
        StructProperty locationProperty = stageProperties.GetProp<StructProperty>("location")
                                           ?? stageProperties.GetProp<StructProperty>("Location");
        StructProperty rotationProperty = stageProperties.GetProp<StructProperty>("Rotation");
        Vector3 stageLocation = locationProperty is null ? Vector3.Zero : CommonStructs.GetVector3(locationProperty);
        Vector3 stageRotation = rotationProperty is null
            ? Vector3.Zero
            : CommonStructs.GetRotator(rotationProperty).GetDegreesVector();
        return new CameraOrigin(stageLocation, stageRotation);
    }

    internal static void RefreshStageData(StageConversationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        using var cache = new PackageCache();
        PropertyCollection stageProperties = GetPropertiesIncludingArchetypes(context.Stage, cache);
        StructProperty locationProperty = stageProperties.GetProp<StructProperty>("location")
                                           ?? stageProperties.GetProp<StructProperty>("Location");
        StructProperty rotationProperty = stageProperties.GetProp<StructProperty>("Rotation");
        Vector3 stageLocation = locationProperty is null ? Vector3.Zero : CommonStructs.GetVector3(locationProperty);
        Vector3 stageRotation = rotationProperty is null
            ? Vector3.Zero
            : CommonStructs.GetRotator(rotationProperty).GetDegreesVector();
        var stageOrigin = new CameraOrigin(stageLocation, stageRotation);
        List<BoneOption> stageBones = FindBones(context.Stage, new Dictionary<string, string>(), cache);
        IReadOnlyDictionary<string, CameraOrigin> stageNodeOrigins = ResolveStageNodeOrigins(stageBones,
            stageOrigin, cache);
        IReadOnlyDictionary<string, StageCameraDefinition> stageCameras = ResolveStageCameras(
            context.Stage, stageBones, stageOrigin, cache, out IReadOnlyList<NameReference> stageCameraNames);
        List<VarLinkInfo> startConversationLinks = KismetHelper.GetVariableLinks(
            context.StartConversation.GetProperties(), context.MainPackage);
        IReadOnlyDictionary<string, CameraOrigin> actorOrigins = ResolveLinkedActorOrigins(stageNodeOrigins,
            startConversationLinks, context.ActorBindings, cache);
        context.UpdateStageData(stageOrigin, stageNodeOrigins, stageCameras, stageCameraNames, actorOrigins);
    }

    private static bool PathsEqual(string first, string second) =>
        !string.IsNullOrWhiteSpace(first) && !string.IsNullOrWhiteSpace(second)
        && string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);

    private static ExportEntry FindOwningInterpData(ExportEntry export)
    {
        for (IEntry current = export; current is ExportEntry currentExport; current = current.Parent)
        {
            if (currentExport.ClassName == "InterpData")
            {
                return currentExport;
            }
        }
        return export?.ClassName == "InterpData" ? export : null;
    }

    private static string FindConversationNameViaInterpData(ExportEntry interpData)
    {
        if (interpData is null)
        {
            return null;
        }

        IMEPackage package = interpData.FileRef;
        string sequencePropertyName = package.Game.IsGame1() ? "m_pEvtSystemSeq" : "MatineeSequence";
        HashSet<int> owningSequenceUIndexes = [];
        for (IEntry current = interpData.Parent; current is ExportEntry currentExport; current = current.Parent)
        {
            if (currentExport.ClassName == "Sequence")
            {
                owningSequenceUIndexes.Add(currentExport.UIndex);
            }
        }

        foreach (ExportEntry conversation in package.Exports.Where(export => export.ClassName == "BioConversation"))
        {
            IEntry linkedSequence = conversation.GetProperty<ObjectProperty>(sequencePropertyName)?.ResolveToEntry(package);
            if (linkedSequence is not null && owningSequenceUIndexes.Contains(linkedSequence.UIndex))
            {
                return conversation.ObjectName.Instanced;
            }
        }

        foreach (ExportEntry interpAction in package.Exports.Where(export => export.ClassName == "SeqAct_Interp"))
        {
            VarLinkInfo dataLink = KismetHelper.GetVariableLinks(interpAction.GetProperties(), package)
                .FirstOrDefault(link => string.Equals(link.LinkDesc, "Data", StringComparison.OrdinalIgnoreCase));
            if (dataLink?.LinkedNodes.All(entry => entry?.UIndex != interpData.UIndex) != false
                || interpAction.Parent is not ExportEntry sequence)
            {
                continue;
            }

            foreach (ExportEntry conversation in package.Exports.Where(export => export.ClassName == "BioConversation"))
            {
                IEntry linkedSequence = conversation.GetProperty<ObjectProperty>(sequencePropertyName)?.ResolveToEntry(package);
                if (linkedSequence?.UIndex == sequence.UIndex
                    || string.Equals(linkedSequence?.ObjectName.Instanced, sequence.ObjectName.Instanced, StringComparison.OrdinalIgnoreCase))
                {
                    return conversation.ObjectName.Instanced;
                }
            }
        }
        return null;
    }
}
