using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LegendaryExplorerCore.Matinee;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.Tools.Sequence_Editor;

internal sealed record SceneGroupCloneResult(
    ExportEntry ClonedSceneGroup,
    IReadOnlyList<ExportEntry> ClonedInterpGroups);

/// <summary>
/// Query and mutation helpers for Mass Effect 3 / LE3 SceneShop (<see cref="SFXSceneShopGameData"/>),
/// <c>SFXSceneGroup</c>, and their attached <c>InterpGroup</c> slices inside <c>InterpData.InterpGroups</c>.
/// </summary>
internal static class SceneShopHelper
{
    public const string LinkedScenePropertyName = "m_pLinkedScene";
    public const string InterpGroupsPropertyName = "InterpGroups";
    public const string InterpTracksPropertyName = "InterpTracks";
    public const string GroupNamePropertyName = "GroupName";
    public const string GroupColorPropertyName = "GroupColor";
    public const string IsParentedPropertyName = "bIsParented";
    public const string SceneLengthPropertyName = "m_fSceneLength";
    public const string PlayRatePropertyName = "m_fPlayRate";
    public const string NodesPropertyName = "m_aNodes";

    public static bool TryGetParentInterpData(ExportEntry export, out ExportEntry interpData)
    {
        interpData = null;
        if (export == null)
        {
            return false;
        }

        if (export.ClassName == "InterpData")
        {
            interpData = export;
            return true;
        }

        if (export.IsA("SFXSceneShopNodeScene")
            && GetLinkedSceneGroup(export) is { Parent: ExportEntry linkedParent }
            && linkedParent.ClassName == "InterpData")
        {
            interpData = linkedParent;
            return true;
        }

        IEntry current = export.Parent;
        for (int depth = 0; depth < 4 && current is ExportEntry parentExport; depth++)
        {
            if (parentExport.ClassName == "InterpData")
            {
                interpData = parentExport;
                return true;
            }
            current = parentExport.Parent;
        }

        return false;
    }

    public static ExportEntry GetLinkedSceneGroup(ExportEntry sceneNode)
    {
        if (sceneNode == null || !sceneNode.IsA("SFXSceneShopNodeScene"))
        {
            return null;
        }

        ObjectProperty linkedScene = sceneNode.GetProperty<ObjectProperty>(LinkedScenePropertyName);
        if (linkedScene is { Value: not 0 } && sceneNode.FileRef.TryGetUExport(linkedScene.Value, out ExportEntry target))
        {
            return target;
        }

        return null;
    }

    public static List<ExportEntry> GetReferencingSceneNodes(ExportEntry sceneShopGameData, ExportEntry sceneGroup)
    {
        var results = new List<ExportEntry>();
        if (sceneShopGameData == null || sceneGroup == null || !sceneShopGameData.IsA("SFXSceneShopGameData"))
        {
            return results;
        }

        IMEPackage pcc = sceneShopGameData.FileRef;
        var nodes = sceneShopGameData.GetProperty<ArrayProperty<ObjectProperty>>(NodesPropertyName);
        if (nodes == null)
        {
            return results;
        }

        foreach (ObjectProperty nodeRef in nodes)
        {
            if (!pcc.TryGetUExport(nodeRef.Value, out ExportEntry nodeExport)
                || !nodeExport.IsA("SFXSceneShopNodeScene"))
            {
                continue;
            }

            ObjectProperty linked = nodeExport.GetProperty<ObjectProperty>(LinkedScenePropertyName);
            if (linked is { Value: not 0 } && linked.Value == sceneGroup.UIndex)
            {
                results.Add(nodeExport);
            }
        }

        return results;
    }

    public static bool TryGetSceneGroupSlice(ArrayProperty<ObjectProperty> interpGroups, IMEPackage pcc,
        int sceneGroupUIndex, out int sceneIndex, out int sliceEndExclusive)
    {
        sceneIndex = -1;
        sliceEndExclusive = -1;
        if (interpGroups == null || pcc == null || sceneGroupUIndex == 0)
        {
            return false;
        }

        for (int i = 0; i < interpGroups.Count; i++)
        {
            if (interpGroups[i].Value == sceneGroupUIndex)
            {
                sceneIndex = i;
                break;
            }
        }

        if (sceneIndex < 0)
        {
            return false;
        }

        int end = sceneIndex + 1;
        while (end < interpGroups.Count)
        {
            if (pcc.TryGetUExport(interpGroups[end].Value, out ExportEntry nextExport)
                && nextExport.IsA("SFXSceneGroup"))
            {
                break;
            }
            end++;
        }

        sliceEndExclusive = end;
        return true;
    }

    public static List<ExportEntry> GetAttachedInterpGroups(ExportEntry sceneGroup)
    {
        if (sceneGroup == null || !sceneGroup.IsA("SFXSceneGroup")
            || !TryGetParentInterpData(sceneGroup, out ExportEntry interpData))
        {
            return [];
        }

        return GetAttachedInterpGroups(interpData, sceneGroup);
    }

    public static List<ExportEntry> GetAttachedInterpGroups(ExportEntry interpData, ExportEntry sceneGroup)
    {
        var attached = new List<ExportEntry>();
        if (interpData == null || sceneGroup == null)
        {
            return attached;
        }

        IMEPackage pcc = interpData.FileRef;
        var groupsProp = interpData.GetProperty<ArrayProperty<ObjectProperty>>(InterpGroupsPropertyName);
        if (!TryGetSceneGroupSlice(groupsProp, pcc, sceneGroup.UIndex, out int sceneIndex, out int sliceEndExclusive))
        {
            return attached;
        }

        for (int i = sceneIndex + 1; i < sliceEndExclusive; i++)
        {
            if (pcc.TryGetUExport(groupsProp[i].Value, out ExportEntry groupExport)
                && !groupExport.IsA("SFXSceneGroup"))
            {
                attached.Add(groupExport);
            }
        }

        return attached;
    }

    public static List<ExportEntry> GetSharedInterpGroups(ExportEntry interpData)
    {
        var shared = new List<ExportEntry>();
        if (interpData == null)
        {
            return shared;
        }

        IMEPackage pcc = interpData.FileRef;
        var groupsProp = interpData.GetProperty<ArrayProperty<ObjectProperty>>(InterpGroupsPropertyName);
        if (groupsProp == null)
        {
            return shared;
        }

        foreach (ObjectProperty groupRef in groupsProp)
        {
            if (!pcc.TryGetUExport(groupRef.Value, out ExportEntry groupExport))
            {
                continue;
            }

            if (groupExport.IsA("SFXSceneGroup"))
            {
                break;
            }

            shared.Add(groupExport);
        }

        return shared;
    }

    public static List<ExportEntry> GetAllSceneGroups(ExportEntry interpData)
    {
        var result = new List<ExportEntry>();
        if (interpData == null)
        {
            return result;
        }

        IMEPackage pcc = interpData.FileRef;
        var seen = new HashSet<int>();
        var groupsProp = interpData.GetProperty<ArrayProperty<ObjectProperty>>(InterpGroupsPropertyName);
        if (groupsProp != null)
        {
            foreach (ObjectProperty groupRef in groupsProp)
            {
                if (pcc.TryGetUExport(groupRef.Value, out ExportEntry groupExport)
                    && groupExport.IsA("SFXSceneGroup")
                    && seen.Add(groupExport.UIndex))
                {
                    result.Add(groupExport);
                }
            }
        }

        foreach (ExportEntry exp in pcc.Exports)
        {
            if (exp.idxLink == interpData.UIndex
                && exp.IsA("SFXSceneGroup")
                && seen.Add(exp.UIndex))
            {
                result.Add(exp);
            }
        }

        return result;
    }

    public static ExportEntry GetOwningSceneGroup(ExportEntry interpData, ExportEntry interpGroup)
    {
        if (interpData == null || interpGroup == null || interpGroup.IsA("SFXSceneGroup"))
        {
            return null;
        }

        IMEPackage pcc = interpData.FileRef;
        var groupsProp = interpData.GetProperty<ArrayProperty<ObjectProperty>>(InterpGroupsPropertyName);
        if (groupsProp == null)
        {
            return null;
        }

        ExportEntry currentScene = null;
        foreach (ObjectProperty groupRef in groupsProp)
        {
            if (!pcc.TryGetUExport(groupRef.Value, out ExportEntry candidate))
            {
                continue;
            }

            if (candidate.IsA("SFXSceneGroup"))
            {
                currentScene = candidate;
            }
            else if (candidate.UIndex == interpGroup.UIndex)
            {
                return currentScene;
            }
        }

        return null;
    }

    public static List<ExportEntry> GetInterpTracks(ExportEntry interpGroup)
    {
        var tracks = new List<ExportEntry>();
        if (interpGroup == null)
        {
            return tracks;
        }

        IMEPackage pcc = interpGroup.FileRef;
        var tracksProp = interpGroup.GetProperty<ArrayProperty<ObjectProperty>>(InterpTracksPropertyName);
        if (tracksProp == null)
        {
            return tracks;
        }

        foreach (ObjectProperty trackRef in tracksProp)
        {
            if (pcc.TryGetUExport(trackRef.Value, out ExportEntry trackExport))
            {
                tracks.Add(trackExport);
            }
        }

        return tracks;
    }

    public static string GetGroupName(ExportEntry groupExport)
    {
        if (groupExport == null)
        {
            return string.Empty;
        }

        string name = groupExport.GetProperty<NameProperty>(GroupNamePropertyName)?.Value.Instanced;
        if (!string.IsNullOrWhiteSpace(name) && !string.Equals(name, "None", StringComparison.OrdinalIgnoreCase))
        {
            return name;
        }

        return string.Empty;
    }

    public static string GetSceneGroupDisplayName(ExportEntry sceneGroup)
    {
        if (sceneGroup == null)
        {
            return string.Empty;
        }

        string groupName = GetGroupName(sceneGroup);
        return !string.IsNullOrEmpty(groupName) ? groupName : sceneGroup.ObjectName.Instanced;
    }

    public static string GetInterpGroupDisplayName(ExportEntry interpGroup)
    {
        if (interpGroup == null)
        {
            return string.Empty;
        }

        string groupName = GetGroupName(interpGroup);
        if (!string.IsNullOrEmpty(groupName))
        {
            return groupName;
        }

        if (interpGroup.ClassName == "InterpGroupDirector")
        {
            return "Director";
        }

        return interpGroup.ObjectName.Instanced;
    }

    public static float? GetSceneGroupDuration(ExportEntry sceneGroup)
    {
        if (sceneGroup == null)
        {
            return null;
        }

        FloatProperty lengthProp = sceneGroup.GetProperty<FloatProperty>(SceneLengthPropertyName);
        if (lengthProp != null && lengthProp.Value > 0f && float.IsFinite(lengthProp.Value))
        {
            return lengthProp.Value;
        }

        return null;
    }

    public static float? GetSceneGroupPlayRate(ExportEntry sceneGroup)
    {
        if (sceneGroup == null)
        {
            return null;
        }

        FloatProperty rateProp = sceneGroup.GetProperty<FloatProperty>(PlayRatePropertyName);
        if (rateProp != null && rateProp.Value > 0f && float.IsFinite(rateProp.Value)
            && Math.Abs(rateProp.Value - 1f) > 0.001f)
        {
            return rateProp.Value;
        }

        return null;
    }

    public static string FormatSceneGroupSubtitle(ExportEntry sceneGroup, bool includeAttachedCount = true)
    {
        if (sceneGroup == null)
        {
            return null;
        }

        string displayName = GetSceneGroupDisplayName(sceneGroup);
        float? duration = GetSceneGroupDuration(sceneGroup);
        int attachedCount = includeAttachedCount ? GetAttachedInterpGroups(sceneGroup).Count : -1;

        var details = new List<string>();
        if (attachedCount >= 0)
        {
            details.Add(attachedCount == 1 ? "1 group" : $"{attachedCount} groups");
        }
        if (duration.HasValue)
        {
            details.Add($"{duration.Value.ToString("0.##", CultureInfo.InvariantCulture)}s");
        }

        return details.Count > 0 ? $"{displayName} ({string.Join(", ", details)})" : displayName;
    }

    public static string GetTrackShortLabel(ExportEntry trackExport)
    {
        if (trackExport == null)
        {
            return string.Empty;
        }

        if (trackExport.IsA("SFXInterpTrackMovieBink"))
        {
            string movie = trackExport.GetProperty<StrProperty>("m_sMovieName")?.Value;
            return !string.IsNullOrWhiteSpace(movie) ? $"Bink: {movie}" : "MovieBink";
        }

        if (trackExport.ClassName == "InterpTrackFloatProp")
        {
            string propName = trackExport.GetProperty<NameProperty>("PropertyName")?.Value.Instanced;
            if (!string.IsNullOrWhiteSpace(propName) && !string.Equals(propName, "None", StringComparison.OrdinalIgnoreCase))
            {
                return propName;
            }
        }

        string className = trackExport.ClassName;
        if (className.StartsWith("SFXInterpTrack", StringComparison.Ordinal))
        {
            return className["SFXInterpTrack".Length..];
        }
        if (className.StartsWith("BioEvtSysTrack", StringComparison.Ordinal))
        {
            return className["BioEvtSysTrack".Length..];
        }
        if (className.StartsWith("BioConvNodeTrack", StringComparison.Ordinal))
        {
            return className["BioConvNodeTrack".Length..];
        }
        if (className.StartsWith("InterpTrack", StringComparison.Ordinal))
        {
            return className["InterpTrack".Length..];
        }

        return className;
    }

    public static string GetInterpGroupTrackSummary(ExportEntry interpGroup, int maxLabels = 2)
    {
        List<ExportEntry> tracks = GetInterpTracks(interpGroup);
        if (tracks.Count == 0)
        {
            return "no tracks";
        }

        var labels = new List<string>(Math.Min(tracks.Count, maxLabels));
        for (int i = 0; i < tracks.Count && labels.Count < maxLabels; i++)
        {
            string label = GetTrackShortLabel(tracks[i]);
            if (!string.IsNullOrWhiteSpace(label))
            {
                labels.Add(label);
            }
        }

        if (tracks.Count > maxLabels)
        {
            labels.Add($"+{tracks.Count - maxLabels}");
        }

        return string.Join(", ", labels);
    }

    public static string SuggestClonedName(string currentName)
    {
        if (string.IsNullOrWhiteSpace(currentName))
        {
            return "NewGroup";
        }

        return currentName.EndsWith("_Clone", StringComparison.OrdinalIgnoreCase)
            ? currentName + "2"
            : currentName + "_Clone";
    }

    public static void SetGroupName(ExportEntry groupExport, string newGroupName)
    {
        if (groupExport == null)
        {
            return;
        }

        var props = groupExport.GetProperties();
        if (string.IsNullOrWhiteSpace(newGroupName))
        {
            props.RemoveNamedProperty(GroupNamePropertyName);
        }
        else
        {
            props.AddOrReplaceProp(new NameProperty(newGroupName.Trim(), GroupNamePropertyName));
        }

        groupExport.WriteProperties(props);
    }

    public static void SetSceneLength(ExportEntry sceneGroup, float length)
    {
        if (sceneGroup == null || !float.IsFinite(length) || length < 0f)
        {
            return;
        }

        sceneGroup.WriteProperty(new FloatProperty(length, SceneLengthPropertyName));
    }

    public static void SetLinkedSceneGroup(ExportEntry sceneNode, ExportEntry targetSceneGroup)
    {
        if (sceneNode == null || !sceneNode.IsA("SFXSceneShopNodeScene"))
        {
            return;
        }

        sceneNode.WriteProperty(new ObjectProperty(targetSceneGroup?.UIndex ?? 0, LinkedScenePropertyName));
    }

    public static SceneGroupCloneResult CloneSceneGroup(ExportEntry sceneGroup, string newGroupName = null,
        bool cloneAttachedInterpGroups = true)
    {
        if (sceneGroup == null || !sceneGroup.IsA("SFXSceneGroup")
            || !TryGetParentInterpData(sceneGroup, out ExportEntry interpData))
        {
            return null;
        }

        IMEPackage pcc = interpData.FileRef;
        List<ExportEntry> sourceAttached = cloneAttachedInterpGroups
            ? GetAttachedInterpGroups(interpData, sceneGroup)
            : [];

        ExportEntry clonedSceneGroup = EntryCloner.CloneTree(sceneGroup);
        clonedSceneGroup.Parent = interpData;
        var clonedSceneProps = clonedSceneGroup.GetProperties();
        clonedSceneProps.RemoveNamedProperty(IsParentedPropertyName);
        if (!string.IsNullOrWhiteSpace(newGroupName))
        {
            clonedSceneProps.AddOrReplaceProp(new NameProperty(newGroupName.Trim(), GroupNamePropertyName));
        }
        clonedSceneGroup.WriteProperties(clonedSceneProps);

        var clonedInterpGroups = new List<ExportEntry>(sourceAttached.Count);
        foreach (ExportEntry attached in sourceAttached)
        {
            ExportEntry clonedGroup = EntryCloner.CloneTree(attached);
            clonedGroup.Parent = interpData;
            EnsureParentedProperty(clonedGroup, isParented: true);
            clonedInterpGroups.Add(clonedGroup);
        }

        var interpProps = interpData.GetProperties();
        var groupsProp = interpProps.GetProp<ArrayProperty<ObjectProperty>>(InterpGroupsPropertyName)
                         ?? new ArrayProperty<ObjectProperty>(InterpGroupsPropertyName);

        int insertIndex = TryGetSceneGroupSlice(groupsProp, pcc, sceneGroup.UIndex, out _, out int sliceEndExclusive)
            ? sliceEndExclusive
            : groupsProp.Count;

        groupsProp.Insert(insertIndex++, new ObjectProperty(clonedSceneGroup));
        foreach (ExportEntry clonedGroup in clonedInterpGroups)
        {
            groupsProp.Insert(insertIndex++, new ObjectProperty(clonedGroup));
        }

        interpProps.AddOrReplaceProp(groupsProp);
        interpData.WriteProperties(interpProps);

        return new SceneGroupCloneResult(clonedSceneGroup, clonedInterpGroups);
    }

    public static SceneGroupCloneResult CloneAndReplaceSceneGroup(ExportEntry sceneGroup,
        IEnumerable<ExportEntry> sceneNodesToRepoint, string newGroupName = null)
    {
        SceneGroupCloneResult result = CloneSceneGroup(sceneGroup, newGroupName, cloneAttachedInterpGroups: true);
        if (result == null)
        {
            return null;
        }

        if (sceneNodesToRepoint != null)
        {
            foreach (ExportEntry node in sceneNodesToRepoint)
            {
                if (node != null && node.IsA("SFXSceneShopNodeScene"))
                {
                    SetLinkedSceneGroup(node, result.ClonedSceneGroup);
                }
            }
        }

        return result;
    }

    public static ExportEntry CloneAndReplaceAttachedInterpGroup(ExportEntry interpData, ExportEntry targetSceneGroup,
        ExportEntry existingInterpGroup, ExportEntry sourceInterpGroupToClone, string newGroupName = null,
        bool trashReplacedGroup = false)
    {
        if (interpData == null || targetSceneGroup == null || existingInterpGroup == null || sourceInterpGroupToClone == null)
        {
            return null;
        }

        IMEPackage pcc = interpData.FileRef;
        var interpProps = interpData.GetProperties();
        var groupsProp = interpProps.GetProp<ArrayProperty<ObjectProperty>>(InterpGroupsPropertyName);
        if (!TryGetSceneGroupSlice(groupsProp, pcc, targetSceneGroup.UIndex, out int sceneIndex, out int sliceEndExclusive))
        {
            return null;
        }

        int existingSlot = -1;
        for (int i = sceneIndex + 1; i < sliceEndExclusive; i++)
        {
            if (groupsProp[i].Value == existingInterpGroup.UIndex)
            {
                existingSlot = i;
                break;
            }
        }

        if (existingSlot < 0)
        {
            return null;
        }

        ExportEntry clonedGroup = EntryCloner.CloneTree(sourceInterpGroupToClone);
        clonedGroup.Parent = interpData;
        var clonedProps = clonedGroup.GetProperties();
        clonedProps.AddOrReplaceProp(new BoolProperty(true, IsParentedPropertyName));
        if (!string.IsNullOrWhiteSpace(newGroupName))
        {
            clonedProps.AddOrReplaceProp(new NameProperty(newGroupName.Trim(), GroupNamePropertyName));
        }
        clonedGroup.WriteProperties(clonedProps);

        groupsProp[existingSlot] = new ObjectProperty(clonedGroup);
        interpProps.AddOrReplaceProp(groupsProp);
        interpData.WriteProperties(interpProps);

        if (trashReplacedGroup && groupsProp.All(p => p.Value != existingInterpGroup.UIndex))
        {
            EntryPruner.TrashEntryAndDescendants(existingInterpGroup);
        }

        return clonedGroup;
    }

    public static ExportEntry CloneAndAttachInterpGroup(ExportEntry interpData, ExportEntry targetSceneGroup,
        ExportEntry sourceInterpGroupToClone, string newGroupName = null, ExportEntry insertAfterGroup = null)
    {
        if (interpData == null || targetSceneGroup == null || sourceInterpGroupToClone == null)
        {
            return null;
        }

        IMEPackage pcc = interpData.FileRef;
        var interpProps = interpData.GetProperties();
        var groupsProp = interpProps.GetProp<ArrayProperty<ObjectProperty>>(InterpGroupsPropertyName)
                         ?? new ArrayProperty<ObjectProperty>(InterpGroupsPropertyName);

        if (!TryGetSceneGroupSlice(groupsProp, pcc, targetSceneGroup.UIndex, out int sceneIndex, out int sliceEndExclusive))
        {
            groupsProp.Add(new ObjectProperty(targetSceneGroup));
            sceneIndex = groupsProp.Count - 1;
            sliceEndExclusive = groupsProp.Count;
        }

        int insertIndex = sliceEndExclusive;
        if (insertAfterGroup != null)
        {
            for (int i = sceneIndex + 1; i < sliceEndExclusive; i++)
            {
                if (groupsProp[i].Value == insertAfterGroup.UIndex)
                {
                    insertIndex = i + 1;
                    break;
                }
            }
        }

        ExportEntry clonedGroup = EntryCloner.CloneTree(sourceInterpGroupToClone);
        clonedGroup.Parent = interpData;
        var clonedProps = clonedGroup.GetProperties();
        clonedProps.AddOrReplaceProp(new BoolProperty(true, IsParentedPropertyName));
        if (!string.IsNullOrWhiteSpace(newGroupName))
        {
            clonedProps.AddOrReplaceProp(new NameProperty(newGroupName.Trim(), GroupNamePropertyName));
        }
        clonedGroup.WriteProperties(clonedProps);

        groupsProp.Insert(insertIndex, new ObjectProperty(clonedGroup));
        interpProps.AddOrReplaceProp(groupsProp);
        interpData.WriteProperties(interpProps);

        return clonedGroup;
    }

    public static ExportEntry AttachNewInterpGroup(ExportEntry interpData, ExportEntry targetSceneGroup,
        string groupName, bool isDirector = false)
    {
        if (interpData == null || targetSceneGroup == null)
        {
            return null;
        }

        ExportEntry created = isDirector
            ? MatineeHelper.AddNewGroupDirectorToInterpData(interpData)
            : MatineeHelper.AddNewGroupToInterpData(interpData, groupName);
        if (created == null)
        {
            return null;
        }

        EnsureParentedProperty(created, isParented: true);
        if (isDirector && !string.IsNullOrWhiteSpace(groupName))
        {
            SetGroupName(created, groupName);
        }

        MoveAttachedInterpGroupToSceneGroup(interpData, created, targetSceneGroup);
        return created;
    }

    public static bool MoveAttachedInterpGroup(ExportEntry interpData, ExportEntry targetSceneGroup,
        ExportEntry interpGroup, int delta)
    {
        if (interpData == null || targetSceneGroup == null || interpGroup == null || delta == 0)
        {
            return false;
        }

        IMEPackage pcc = interpData.FileRef;
        var interpProps = interpData.GetProperties();
        var groupsProp = interpProps.GetProp<ArrayProperty<ObjectProperty>>(InterpGroupsPropertyName);
        if (!TryGetSceneGroupSlice(groupsProp, pcc, targetSceneGroup.UIndex, out int sceneIndex, out int sliceEndExclusive))
        {
            return false;
        }

        int sliceStart = sceneIndex + 1;
        int currentIndex = -1;
        for (int i = sliceStart; i < sliceEndExclusive; i++)
        {
            if (groupsProp[i].Value == interpGroup.UIndex)
            {
                currentIndex = i;
                break;
            }
        }

        if (currentIndex < 0)
        {
            return false;
        }

        int targetIndex = Math.Clamp(currentIndex + delta, sliceStart, sliceEndExclusive - 1);
        if (targetIndex == currentIndex)
        {
            return false;
        }

        ObjectProperty item = groupsProp[currentIndex];
        groupsProp.RemoveAt(currentIndex);
        groupsProp.Insert(targetIndex, item);

        interpProps.AddOrReplaceProp(groupsProp);
        interpData.WriteProperties(interpProps);
        return true;
    }

    public static bool MoveAttachedInterpGroupToSceneGroup(ExportEntry interpData, ExportEntry interpGroup,
        ExportEntry destinationSceneGroup)
    {
        if (interpData == null || interpGroup == null || destinationSceneGroup == null
            || interpGroup.IsA("SFXSceneGroup") || !destinationSceneGroup.IsA("SFXSceneGroup"))
        {
            return false;
        }

        IMEPackage pcc = interpData.FileRef;
        var interpProps = interpData.GetProperties();
        var groupsProp = interpProps.GetProp<ArrayProperty<ObjectProperty>>(InterpGroupsPropertyName)
                         ?? new ArrayProperty<ObjectProperty>(InterpGroupsPropertyName);

        for (int i = groupsProp.Count - 1; i >= 0; i--)
        {
            if (groupsProp[i].Value == interpGroup.UIndex)
            {
                groupsProp.RemoveAt(i);
            }
        }

        if (!TryGetSceneGroupSlice(groupsProp, pcc, destinationSceneGroup.UIndex, out _, out int sliceEndExclusive))
        {
            groupsProp.Add(new ObjectProperty(destinationSceneGroup));
            sliceEndExclusive = groupsProp.Count;
        }

        interpGroup.Parent = interpData;
        EnsureParentedProperty(interpGroup, isParented: true);
        groupsProp.Insert(sliceEndExclusive, new ObjectProperty(interpGroup));

        interpProps.AddOrReplaceProp(groupsProp);
        interpData.WriteProperties(interpProps);
        return true;
    }

    public static bool RemoveAttachedInterpGroup(ExportEntry interpData, ExportEntry targetSceneGroup,
        ExportEntry interpGroup, bool trash)
    {
        if (interpData == null || targetSceneGroup == null || interpGroup == null)
        {
            return false;
        }

        IMEPackage pcc = interpData.FileRef;
        var interpProps = interpData.GetProperties();
        var groupsProp = interpProps.GetProp<ArrayProperty<ObjectProperty>>(InterpGroupsPropertyName);
        if (!TryGetSceneGroupSlice(groupsProp, pcc, targetSceneGroup.UIndex, out int sceneIndex, out int sliceEndExclusive))
        {
            return false;
        }

        bool removed = false;
        for (int i = sliceEndExclusive - 1; i > sceneIndex; i--)
        {
            if (groupsProp[i].Value == interpGroup.UIndex)
            {
                groupsProp.RemoveAt(i);
                removed = true;
            }
        }

        if (!removed)
        {
            return false;
        }

        interpProps.AddOrReplaceProp(groupsProp);
        interpData.WriteProperties(interpProps);

        if (trash && groupsProp.All(p => p.Value != interpGroup.UIndex))
        {
            EntryPruner.TrashEntryAndDescendants(interpGroup);
        }

        return true;
    }

    public static bool RemoveSceneGroup(ExportEntry interpData, ExportEntry sceneGroup,
        bool removeAttachedInterpGroups, bool trash)
    {
        if (interpData == null || sceneGroup == null || !sceneGroup.IsA("SFXSceneGroup"))
        {
            return false;
        }

        IMEPackage pcc = interpData.FileRef;
        var interpProps = interpData.GetProperties();
        var groupsProp = interpProps.GetProp<ArrayProperty<ObjectProperty>>(InterpGroupsPropertyName);
        var attachedToTrash = new List<ExportEntry>();

        if (TryGetSceneGroupSlice(groupsProp, pcc, sceneGroup.UIndex, out int sceneIndex, out int sliceEndExclusive))
        {
            if (removeAttachedInterpGroups)
            {
                for (int i = sliceEndExclusive - 1; i > sceneIndex; i--)
                {
                    if (pcc.TryGetUExport(groupsProp[i].Value, out ExportEntry attached))
                    {
                        attachedToTrash.Add(attached);
                    }
                    groupsProp.RemoveAt(i);
                }
                groupsProp.RemoveAt(sceneIndex);
            }
            else
            {
                // Keep attached InterpGroups by promoting them before the first SFXSceneGroup (shared)
                // so removing this SFXSceneGroup never silently merges them into the previous scene group.
                var promoted = new List<ObjectProperty>();
                for (int i = sliceEndExclusive - 1; i > sceneIndex; i--)
                {
                    if (pcc.TryGetUExport(groupsProp[i].Value, out ExportEntry attached))
                    {
                        EnsureParentedProperty(attached, isParented: false);
                    }
                    promoted.Insert(0, groupsProp[i]);
                    groupsProp.RemoveAt(i);
                }
                groupsProp.RemoveAt(sceneIndex);

                int firstSceneIndex = 0;
                while (firstSceneIndex < groupsProp.Count)
                {
                    if (pcc.TryGetUExport(groupsProp[firstSceneIndex].Value, out ExportEntry g) && g.IsA("SFXSceneGroup"))
                    {
                        break;
                    }
                    firstSceneIndex++;
                }

                foreach (ObjectProperty prop in promoted)
                {
                    groupsProp.Insert(firstSceneIndex++, prop);
                }
            }

            interpProps.AddOrReplaceProp(groupsProp);
            interpData.WriteProperties(interpProps);
        }

        if (trash)
        {
            foreach (ExportEntry attached in attachedToTrash)
            {
                if (groupsProp == null || groupsProp.All(p => p.Value != attached.UIndex))
                {
                    EntryPruner.TrashEntryAndDescendants(attached);
                }
            }

            EntryPruner.TrashEntryAndDescendants(sceneGroup);
        }

        return true;
    }

    private static void EnsureParentedProperty(ExportEntry interpGroup, bool isParented)
    {
        var props = interpGroup.GetProperties();
        if (isParented)
        {
            props.AddOrReplaceProp(new BoolProperty(true, IsParentedPropertyName));
        }
        else
        {
            props.RemoveNamedProperty(IsParentedPropertyName);
        }
        interpGroup.WriteProperties(props);
    }
}
