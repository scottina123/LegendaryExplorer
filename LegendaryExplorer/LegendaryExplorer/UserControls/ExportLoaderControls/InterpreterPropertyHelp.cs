using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

internal readonly record struct PropertyHelpContent(string Title, string Subtitle, string Summary, string Description, string NoteKey);

internal static class InterpreterPropertyHelp
{
    private readonly record struct CuratedEntry(string Summary, string Description, string TitleOverride = null, string SubtitleOverride = null);

    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;

    private static readonly Dictionary<(string OwnerType, string PropertyName), CuratedEntry> CuratedByOwner =
        BuildCuratedByOwner();

    private static readonly Dictionary<string, CuratedEntry> CuratedCommon =
        BuildCuratedCommon();

    private static readonly Dictionary<string, string> StructSummaries = new(IgnoreCase)
    {
        ["BioGestureData"] = "One animation event on a character's gesture track (Transition → Pose → Gesture), with its timing, fade, and loop settings.",
        ["BioTrackKey"] = "A timeline marker storing when (fTime, in seconds) the matching event on this track happens.",
        ["BioLookAtData"] = "Controls who or what a character's eyes, head, and upper body look at during a cutscene.",
        ["BioDOFData"] = "Controls camera blur (Depth of Field) — what distance is in focus and how blurry the background/foreground looks.",
        ["BioLightingKey"] = "Changes a cutscene light's color, brightness, or on/off state at this point in the timeline.",
        ["BioSwitchCameraData"] = "Switches the cutscene view to a different camera at this point in the timeline.",
        ["BioPropTrackData"] = "Makes a character equip, hold, use, or put away a prop or weapon at this point in the timeline.",
        ["BioDialogEntryNode"] = "One spoken dialogue line (usually an NPC line), including who speaks, the text ID, plot conditions, and what comes next.",
        ["BioDialogReplyNode"] = "One player dialogue choice, including the short wheel text, full spoken line, plot effects, and follow-up lines.",
        ["BioDialogReplyListDetails"] = "Connects a dialogue line to one choice on the dialogue wheel (which reply it uses and which wheel slot it appears in).",
        ["InterpCurveFloat"] = "A timeline of number keyframes that change smoothly over time.",
        ["InterpCurveVector"] = "A timeline of 3D position or rotation keyframes that change smoothly over time.",
        ["InterpCurvePointFloat"] = "One keyframe on a number timeline: when it happens (InVal), its value (OutVal), and how it curves into the next key.",
        ["InterpCurvePointVector"] = "One keyframe on a 3D timeline: when it happens (InVal), its X/Y/Z value (OutVal), and how it curves into the next key.",
        ["DirectorTrackCut"] = "One camera cut: when to cut (Time), which camera to switch to, and how long to blend.",
        ["ScalarParameterValue"] = "Changes one number setting (like shine or glow strength) on a material.",
        ["VectorParameterValue"] = "Changes one color setting (Red, Green, Blue, Alpha) on a material.",
        ["TextureParameterValue"] = "Swaps one image/texture slot (like diffuse or normal map) on a material.",
        ["Vector"] = "A 3D position, offset, or direction (X, Y, Z). About 100 units = 1 meter.",
        ["Vector2D"] = "A 2D pair of numbers (X and Y).",
        ["Rotator"] = "A 3D rotation (Pitch = up/down, Yaw = left/right, Roll = tilt). Shown in degrees here.",
        ["Color"] = "A color made of Red, Green, Blue, and Alpha (transparency), each from 0 to 255.",
        ["LinearColor"] = "A color made of Red, Green, Blue, and Alpha (transparency), usually from 0.0 to 1.0 (higher = extra bright/glowing).",
        ["Guid"] = "A unique ID code used by the game to keep track of a specific asset, shader, or lighting build.",
        ["LightingChannelContainer"] = "Checkboxes choosing which groups of lights (Static, Dynamic, Cinematic, etc.) can shine on this object."
    };

    public static PropertyHelpContent Resolve(UPropertyTreeViewEntry node)
    {
        if (node?.Property is null)
        {
            return new PropertyHelpContent(
                "Property",
                "",
                "Select a property to see what it does.",
                "No property details are available for this header row.",
                null);
        }

        Property prop = node.Property;
        ExportEntry export = node.AttachedExport;
        MEGame game = export?.Game ?? MEGame.LE3;

        // Preserve the special group cards for the 4 gesture animation pair buttons.
        if (node.GestureAnimationPickerTarget is { } gestureTarget)
        {
            var (title, pairNames, summary, description) = InterpreterExportLoader.GetGestureAnimationGroupInfo(gestureTarget);
            string groupOwner = gestureTarget == GestureAnimationTarget.StartingPose
                ? "BioEvtSysTrackGesture"
                : "BioGestureData";
            string groupSetProp = gestureTarget switch
            {
                GestureAnimationTarget.StartingPose => "nmStartingPoseSet",
                GestureAnimationTarget.Transition => "nmTransitionSet",
                GestureAnimationTarget.Pose => "nmPoseSet",
                GestureAnimationTarget.Gesture => "nmGestureSet",
                _ => prop.Name.Name
            };
            return new PropertyHelpContent(
                title,
                $"{pairNames} · {groupOwner}",
                summary,
                description,
                BuildPropertyNoteKey(groupOwner, groupSetProp));
        }

        bool isArrayElement = node.UPParent?.Property is ArrayPropertyBase;
        ArrayPropertyBase parentArray = node.UPParent?.Property as ArrayPropertyBase;
        int arrayIndex = isArrayElement ? node.UPParent.ChildrenProperties.IndexOf(node) : -1;

        string propertyName = !string.IsNullOrEmpty(prop.Name.Name)
            ? prop.Name.Name
            : parentArray?.Name.Name ?? node.DisplayName?.TrimEnd(':') ?? prop.PropType.ToString();

        string ownerType = ResolveOwnerType(node, isArrayElement);
        string typeSummary = FormatPropertyType(prop);

        if (isArrayElement)
        {
            return ResolveArrayElement(prop, parentArray, arrayIndex, ownerType, game, export);
        }

        // 1. Curated lookup walking the owner's inheritance hierarchy (class or struct).
        if (TryFindCuratedByOwner(game, ownerType, propertyName, out CuratedEntry curated, out string matchedOwner))
        {
            string title = curated.TitleOverride ?? propertyName;
            string effectiveOwner = matchedOwner ?? ownerType;
            string subtitle = curated.SubtitleOverride ?? BuildSubtitle(typeSummary, effectiveOwner, prop, game, export, propertyName);
            string fullDesc = AppendLiveMetadata(curated.Description, prop, game, ownerType, propertyName, export);
            return new PropertyHelpContent(
                title,
                subtitle,
                $"{title} — {curated.Summary} Click for details.",
                fullDesc,
                BuildPropertyNoteKey(effectiveOwner, propertyName));
        }

        // 2. Curated common property-name lookup.
        if (CuratedCommon.TryGetValue(propertyName, out CuratedEntry common))
        {
            string title = common.TitleOverride ?? propertyName;
            string declaringOwner = FindDeclaringOwner(game, ownerType, propertyName) ?? ownerType;
            string subtitle = common.SubtitleOverride ?? BuildSubtitle(typeSummary, declaringOwner, prop, game, export, propertyName);
            string fullDesc = AppendLiveMetadata(common.Description, prop, game, ownerType, propertyName, export);
            return new PropertyHelpContent(
                title,
                subtitle,
                $"{title} — {common.Summary} Click for details.",
                fullDesc,
                BuildPropertyNoteKey(declaringOwner, propertyName));
        }

        // 3. Plain-English schema-aware fallback for every other property in the game.
        return SynthesizeHelp(prop, propertyName, ownerType, typeSummary, game, export);
    }

    internal static string BuildPropertyNoteKey(string ownerType, string propertyName, bool isArrayElement = false)
    {
        string suffix = isArrayElement ? "[]" : "";
        if (!string.IsNullOrWhiteSpace(ownerType) && !string.IsNullOrWhiteSpace(propertyName))
        {
            return $"prop:{ownerType}.{propertyName}{suffix}";
        }
        return !string.IsNullOrWhiteSpace(propertyName) ? $"prop:{propertyName}{suffix}" : null;
    }

    public static (string Subtitle, string FullDescription) ResolveSchemaProperty(
        MEGame game,
        string ownerType,
        string propertyName,
        PropertyInfo propInfo,
        int staticArrayIndex = 0)
    {
        if (string.IsNullOrEmpty(propertyName))
        {
            return ("Object setting.", "Object setting.");
        }

        // Check BioEvtSysTrackGesture / BioGestureData animation group sets first.
        GestureAnimationTarget? gestureTarget = (ownerType, propertyName) switch
        {
            ("BioEvtSysTrackGesture", "nmStartingPoseSet") => GestureAnimationTarget.StartingPose,
            ("BioGestureData", "nmTransitionSet") => GestureAnimationTarget.Transition,
            ("BioGestureData", "nmPoseSet") => GestureAnimationTarget.Pose,
            ("BioGestureData", "nmGestureSet") => GestureAnimationTarget.Gesture,
            _ => null
        };
        if (gestureTarget is { } target)
        {
            var (_, _, summary, description) = InterpreterExportLoader.GetGestureAnimationGroupInfo(target);
            string cleanSummary = summary.EndsWith(" Click for details.", StringComparison.Ordinal)
                ? summary[..^" Click for details.".Length]
                : summary;
            return (cleanSummary, AppendSchemaOnlyMetadata(description, game, propInfo, staticArrayIndex));
        }

        // 1. Curated class/struct handbook (walking base classes).
        if (TryFindCuratedByOwner(game, ownerType, propertyName, out CuratedEntry curated, out _))
        {
            return (curated.Summary, AppendSchemaOnlyMetadata(curated.Description, game, propInfo, staticArrayIndex));
        }

        // 2. Optional LEXDocuDB documentation if present.
        if (game != MEGame.Unknown && !string.IsNullOrEmpty(ownerType))
        {
            string docu = Misc.LEXDocuDB.GetDocumentationForClassMember(game, ownerType, propertyName);
            if (!string.IsNullOrWhiteSpace(docu))
            {
                string trimmed = docu.Trim();
                return (trimmed, AppendSchemaOnlyMetadata(trimmed, game, propInfo, staticArrayIndex));
            }
        }

        // 3. Shared common property handbook.
        if (CuratedCommon.TryGetValue(propertyName, out CuratedEntry common))
        {
            return (common.Summary, AppendSchemaOnlyMetadata(common.Description, game, propInfo, staticArrayIndex));
        }

        // 4. Plain-English explanation built from PropertyInfo schema metadata.
        string lead = BuildSchemaSynthesizedLead(propertyName, propInfo);
        return (lead, AppendSchemaOnlyMetadata(lead, game, propInfo, staticArrayIndex));
    }

    public static PropertyHelpContent ResolveClassProperty(
        MEGame game,
        string ownerType,
        string propertyName,
        string fallbackTypeName = null)
    {
        if (string.IsNullOrWhiteSpace(propertyName))
        {
            return new PropertyHelpContent("Property", "", "Select a property to see what it does.", "No property information is available.", null);
        }

        PropertyInfo propInfo = game != MEGame.Unknown && !string.IsNullOrWhiteSpace(ownerType)
            ? LookupSchemaPropertyInfo(game, propertyName, ownerType, null)
            : null;

        string declaringOwner = TryFindCuratedByOwner(game, ownerType, propertyName, out _, out string matchedOwner)
            ? matchedOwner
            : FindDeclaringOwner(game, ownerType, propertyName) ?? ownerType;

        (string summary, string fullDescription) = ResolveSchemaProperty(game, ownerType, propertyName, propInfo);
        string typePart = propInfo?.Type.ToString() ?? fallbackTypeName ?? "Property";
        string subtitle = string.IsNullOrWhiteSpace(declaringOwner)
            ? typePart
            : $"{typePart} · {declaringOwner}";

        return new PropertyHelpContent(
            propertyName,
            subtitle,
            $"{propertyName} — {summary} Click for details.",
            fullDescription,
            BuildPropertyNoteKey(declaringOwner, propertyName));
    }

    private static string BuildSchemaSynthesizedLead(string propertyName, PropertyInfo propInfo)
    {
        string humanized = HumanizePropertyName(propertyName);
        if (propInfo == null)
        {
            return $"Setting for {humanized}.";
        }

        return propInfo.Type switch
        {
            PropertyType.BoolProperty => $"On/off switch for {humanized}.",
            PropertyType.FloatProperty => $"Decimal number for {humanized}.",
            PropertyType.IntProperty => $"Whole number for {humanized}.",
            PropertyType.StringRefProperty => $"In-game text ID (TLK) for {humanized}.",
            PropertyType.StrProperty => $"Text value for {humanized}.",
            PropertyType.NameProperty => $"Name value for {humanized}.",
            PropertyType.ByteProperty when propInfo.IsEnumProp() => $"Preset choice for {humanized} ({propInfo.Reference}).",
            PropertyType.ByteProperty => $"Small number (0–255) for {humanized}.",
            PropertyType.ObjectProperty when !string.IsNullOrEmpty(propInfo.Reference) => $"Links to a {propInfo.Reference} asset for {humanized}.",
            PropertyType.ObjectProperty => $"Links to another object in the file for {humanized}.",
            PropertyType.StructProperty when !string.IsNullOrEmpty(propInfo.Reference) =>
                StructSummaries.TryGetValue(propInfo.Reference, out string structSummary)
                    ? $"{humanized} — {structSummary}"
                    : $"Group of {propInfo.Reference} settings for {humanized}.",
            PropertyType.StructProperty => $"Group of settings for {humanized}.",
            PropertyType.ArrayProperty when !string.IsNullOrEmpty(propInfo.Reference) => $"List of {propInfo.Reference} items for {humanized}.",
            PropertyType.ArrayProperty => $"List of items for {humanized}.",
            PropertyType.DelegateProperty => $"Script event callback for {humanized}.",
            PropertyType.InterfaceProperty when !string.IsNullOrEmpty(propInfo.Reference) => $"Links to an object supporting {propInfo.Reference} for {humanized}.",
            _ => $"Setting for {humanized}."
        };
    }

    private static string AppendSchemaOnlyMetadata(string baseDescription, MEGame game, PropertyInfo propInfo, int staticArrayIndex)
    {
        if (propInfo == null)
        {
            return baseDescription;
        }

        var bullets = new List<string>();
        if (propInfo.Type == PropertyType.ObjectProperty && !string.IsNullOrEmpty(propInfo.Reference))
        {
            bullets.Add($"Accepts: {propInfo.Reference} (use 0 for none).");
        }
        else if (propInfo.IsEnumProp() && game != MEGame.Unknown)
        {
            List<NameReference> values = GlobalUnrealObjectInfo.GetEnumValues(game, propInfo.Reference);
            if (values is { Count: > 0 })
            {
                const int maxShown = 8;
                string preview = string.Join(", ", values.Take(maxShown).Select(v => v.Instanced));
                if (values.Count > maxShown)
                {
                    preview += $", … ({values.Count} choices)";
                }
                bullets.Add($"Choices: {preview}");
            }
        }
        else if (propInfo.Type == PropertyType.ArrayProperty && !string.IsNullOrEmpty(propInfo.Reference))
        {
            bullets.Add($"Each item in this list is a {propInfo.Reference}.");
        }
        else if (propInfo.Type == PropertyType.StructProperty && !string.IsNullOrEmpty(propInfo.Reference) && game != MEGame.Unknown)
        {
            if (GlobalUnrealObjectInfo.GetClassOrStructInfo(game, propInfo.Reference) is { properties.Count: > 0 } structInfo)
            {
                const int maxFields = 8;
                List<string> names = structInfo.properties.Keys().Select(k => k.Instanced).Distinct(IgnoreCase).ToList();
                string preview = string.Join(", ", names.Take(maxFields));
                if (names.Count > maxFields)
                {
                    preview += $", … ({names.Count} settings)";
                }
                bullets.Add($"Contains: {preview}");
            }
        }

        if (propInfo.Transient)
        {
            bullets.Add("Temporary game-only value — usually reset while the game runs and not saved in files.");
        }

        if (propInfo.IsStaticArray())
        {
            bullets.Add($"Slot #{staticArrayIndex} of {propInfo.StaticArrayLength}.");
        }

        if (bullets.Count == 0)
        {
            return baseDescription;
        }

        var sb = new StringBuilder(baseDescription);
        sb.Append("\n");
        foreach (string bullet in bullets)
        {
            sb.Append("\n• ").Append(bullet);
        }
        return sb.ToString();
    }

    private static PropertyHelpContent ResolveArrayElement(
        Property prop,
        ArrayPropertyBase parentArray,
        int arrayIndex,
        string ownerType,
        MEGame game,
        ExportEntry export)
    {
        string arrayName = parentArray?.Name.Name ?? "List";
        string indexLabel = arrayIndex >= 0 ? $"{arrayName}[{arrayIndex}]" : arrayName;
        string typeSummary = FormatPropertyType(prop);

        var sb = new StringBuilder();
        string summary;

        if (prop is StructProperty structProp)
        {
            string structName = structProp.StructType ?? "Group";
            if (StructSummaries.TryGetValue(structName, out string structSummary))
            {
                summary = structSummary;
                sb.Append(structSummary);
            }
            else
            {
                summary = $"Item #{Math.Max(0, arrayIndex)} in {arrayName} ({structName}).";
                sb.Append($"One {structName} entry inside the {arrayName} list.");
            }

            if (TryFindCuratedByOwner(game, ownerType, arrayName, out CuratedEntry parentCurated, out _))
            {
                sb.Append("\n\n• Part of ").Append(arrayName).Append(": ").Append(parentCurated.Summary);
            }

            AppendStructFieldsSummary(sb, structProp, game);
            return new PropertyHelpContent(
                $"{indexLabel} ({structName})",
                $"List item · {ownerType ?? "Object"}.{arrayName}",
                $"{indexLabel} — {summary} Click for details.",
                sb.ToString(),
                BuildPropertyNoteKey(ownerType, arrayName, isArrayElement: true));
        }

        if (TryFindCuratedByOwner(game, ownerType, arrayName, out CuratedEntry curatedArray, out _))
        {
            summary = $"Item #{Math.Max(0, arrayIndex)} in {arrayName}: {curatedArray.Summary}";
            sb.Append($"Item #{Math.Max(0, arrayIndex)} in {arrayName}.\n\n").Append(curatedArray.Description);
        }
        else if (CuratedCommon.TryGetValue(arrayName, out CuratedEntry commonArray))
        {
            summary = $"Item #{Math.Max(0, arrayIndex)} in {arrayName}: {commonArray.Summary}";
            sb.Append($"Item #{Math.Max(0, arrayIndex)} in {arrayName}.\n\n").Append(commonArray.Description);
        }
        else
        {
            string humanized = HumanizePropertyName(arrayName);
            summary = $"Item #{Math.Max(0, arrayIndex)} in the {humanized} list.";
            sb.Append($"Item #{Math.Max(0, arrayIndex)} inside {arrayName} ({humanized}).");
        }

        string details = AppendLiveMetadata(sb.ToString(), prop, game, ownerType, arrayName, export);
        return new PropertyHelpContent(
            indexLabel,
            $"{typeSummary} · {ownerType ?? "Object"}.{arrayName}",
            $"{indexLabel} — {summary} Click for details.",
            details,
            BuildPropertyNoteKey(ownerType, arrayName, isArrayElement: true));
    }

    private static PropertyHelpContent SynthesizeHelp(
        Property prop,
        string propertyName,
        string ownerType,
        string typeSummary,
        MEGame game,
        ExportEntry export)
    {
        PropertyInfo schemaInfo = LookupSchemaPropertyInfo(game, propertyName, ownerType, export);
        string declaringOwner = FindDeclaringOwner(game, ownerType, propertyName) ?? ownerType;
        string humanized = HumanizePropertyName(propertyName);
        string subtitle = BuildSubtitle(typeSummary, declaringOwner, prop, game, export, propertyName, schemaInfo);

        string leadSentence = BuildSynthesizedLead(prop, humanized, schemaInfo);
        var sb = new StringBuilder(leadSentence);

        if (prop is StructProperty structProp)
        {
            if (StructSummaries.TryGetValue(structProp.StructType ?? "", out string structDesc))
            {
                sb.Append("\n\n• ").Append(structDesc);
            }
            AppendStructFieldsSummary(sb, structProp, game);
        }

        string fullDescription = AppendLiveMetadata(sb.ToString(), prop, game, ownerType, propertyName, export, schemaInfo);
        string summary = $"{propertyName} — {leadSentence} Click for details.";
        return new PropertyHelpContent(propertyName, subtitle, summary, fullDescription, BuildPropertyNoteKey(declaringOwner, propertyName));
    }

    private static string BuildSynthesizedLead(
        Property prop,
        string humanized,
        PropertyInfo schemaInfo)
    {
        return prop switch
        {
            BoolProperty => $"On/off switch (True or False) for {humanized}.",
            FloatProperty => $"Decimal number setting for {humanized}.",
            IntProperty => $"Whole number setting for {humanized}.",
            StringRefProperty => $"In-game text ID (TLK StringRef) for {humanized}.",
            StrProperty => $"Text setting for {humanized}.",
            NameProperty => $"Name value for {humanized} (chosen from this file's Name list).",
            EnumProperty ep => $"Preset choice for {humanized} (from the {ep.EnumType.Name} list).",
            ByteProperty => schemaInfo?.IsEnumProp() == true
                ? $"Preset choice for {humanized} (from the {schemaInfo.Reference} list)."
                : $"Small number (0–255) for {humanized}.",
            ObjectProperty => !string.IsNullOrEmpty(schemaInfo?.Reference)
                ? $"Points to a {schemaInfo.Reference} asset for {humanized} (use 0 for none)."
                : $"Points to another object in this file for {humanized} (use 0 for none).",
            StructProperty sp => $"Group of {sp.StructType} settings for {humanized}.",
            ArrayPropertyBase ap => BuildArrayLead(ap, humanized, schemaInfo),
            DelegateProperty => $"Script event callback for {humanized}.",
            _ => $"Setting for {humanized}."
        };
    }

    private static string BuildArrayLead(ArrayPropertyBase arrayProp, string humanized, PropertyInfo schemaInfo)
    {
        string elemType = arrayProp switch
        {
            ArrayProperty<StructProperty> => !string.IsNullOrEmpty(schemaInfo?.Reference) ? schemaInfo.Reference : "grouped",
            ArrayProperty<ObjectProperty> => !string.IsNullOrEmpty(schemaInfo?.Reference) ? $"{schemaInfo.Reference} link" : "object link",
            ArrayProperty<NameProperty> => "name",
            ArrayProperty<IntProperty> => "whole number",
            ArrayProperty<FloatProperty> => "decimal number",
            ArrayProperty<StrProperty> => "text",
            ArrayProperty<ByteProperty> => "number",
            ArrayProperty<EnumProperty> => !string.IsNullOrEmpty(schemaInfo?.Reference) ? schemaInfo.Reference : "choice",
            ArrayProperty<BoolProperty> => "on/off",
            ArrayProperty<StringRefProperty> => "text ID",
            _ => ""
        };
        int count = arrayProp.Count;
        string itemWord = count == 1 ? "item" : "items";
        string typePart = string.IsNullOrEmpty(elemType) ? "items" : $"{elemType} items";
        return $"List of {typePart} for {humanized} (currently {count} {itemWord}).";
    }

    private static string AppendLiveMetadata(
        string baseDescription,
        Property prop,
        MEGame game,
        string ownerType,
        string propertyName,
        ExportEntry export,
        PropertyInfo schemaInfo = null)
    {
        schemaInfo ??= LookupSchemaPropertyInfo(game, propertyName, ownerType, export);
        var bullets = new List<string>();

        if (prop is ObjectProperty op)
        {
            if (!string.IsNullOrEmpty(schemaInfo?.Reference))
            {
                bullets.Add($"Expects: {schemaInfo.Reference} (leave at 0 for none).");
            }
            if (export?.FileRef is IMEPackage pcc && op.Value != 0 && pcc.TryGetEntry(op.Value, out IEntry target))
            {
                bullets.Add($"Currently points to: {target.ObjectName.Instanced} ({target.ClassName}, #{op.Value}).");
            }
        }
        else if (prop is EnumProperty ep)
        {
            List<NameReference> values = GlobalUnrealObjectInfo.GetEnumValues(game, ep.EnumType.Name);
            if (values is { Count: > 0 })
            {
                const int maxShown = 8;
                string preview = string.Join(", ", values.Take(maxShown).Select(v => v.Instanced));
                if (values.Count > maxShown)
                {
                    preview += $", … ({values.Count} choices)";
                }
                bullets.Add($"Choices: {preview}");
            }
        }
        else if (prop is ArrayPropertyBase ap && !string.IsNullOrEmpty(schemaInfo?.Reference))
        {
            bullets.Add($"List items are {schemaInfo.Reference} ({ap.Count} {(ap.Count == 1 ? "item" : "items")}).");
        }

        if (schemaInfo?.Transient == true)
        {
            bullets.Add("Temporary game-only value — usually reset while the game runs and not saved in files.");
        }

        if (schemaInfo is { StaticArrayLength: > 1 })
        {
            bullets.Add($"Slot #{prop.StaticArrayIndex} of {schemaInfo.StaticArrayLength}.");
        }

        if (bullets.Count == 0)
        {
            return baseDescription;
        }

        var sb = new StringBuilder(baseDescription);
        sb.Append("\n");
        foreach (string bullet in bullets)
        {
            sb.Append("\n• ").Append(bullet);
        }
        return sb.ToString();
    }

    private static void AppendStructFieldsSummary(StringBuilder sb, StructProperty structProp, MEGame game)
    {
        if (structProp.Properties is { Count: > 0 })
        {
            List<string> fieldNames = structProp.Properties
                .Where(p => p is not NoneProperty && !string.IsNullOrEmpty(p.Name.Name))
                .Select(p => p.Name.Name)
                .Distinct(IgnoreCase)
                .ToList();
            if (fieldNames.Count > 0)
            {
                const int maxFields = 8;
                string preview = string.Join(", ", fieldNames.Take(maxFields));
                if (fieldNames.Count > maxFields)
                {
                    preview += $", … ({fieldNames.Count} settings)";
                }
                sb.Append("\n\n• Contains: ").Append(preview);
                return;
            }
        }

        if (!string.IsNullOrEmpty(structProp.StructType)
            && GlobalUnrealObjectInfo.GetClassOrStructInfo(game, structProp.StructType) is { properties.Count: > 0 } structInfo)
        {
            const int maxFields = 8;
            List<string> names = structInfo.properties.Keys().Select(k => k.Instanced).Distinct(IgnoreCase).ToList();
            string preview = string.Join(", ", names.Take(maxFields));
            if (names.Count > maxFields)
            {
                preview += $", … ({names.Count} settings)";
            }
            sb.Append("\n\n• Contains: ").Append(preview);
        }
    }

    private static string ResolveOwnerType(UPropertyTreeViewEntry node, bool isArrayElement)
    {
        if (isArrayElement)
        {
            if (node.UPParent?.UPParent?.Property is StructProperty grandStruct)
            {
                return grandStruct.StructType;
            }
            return node.AttachedExport?.ClassName;
        }

        if (node.UPParent?.Property is StructProperty parentStruct)
        {
            return parentStruct.StructType;
        }

        return node.AttachedExport?.ClassName;
    }

    private static bool TryFindCuratedByOwner(
        MEGame game,
        string ownerType,
        string propertyName,
        out CuratedEntry entry,
        out string matchedOwner)
    {
        entry = default;
        matchedOwner = null;
        if (string.IsNullOrEmpty(ownerType) || string.IsNullOrEmpty(propertyName))
        {
            return false;
        }

        var visited = new HashSet<string>(IgnoreCase);
        string current = ownerType;
        while (!string.IsNullOrEmpty(current) && visited.Add(current))
        {
            if (CuratedByOwner.TryGetValue((current, propertyName), out entry))
            {
                matchedOwner = current;
                return true;
            }

            ClassInfo info = GlobalUnrealObjectInfo.GetClassOrStructInfo(game, current);
            current = info?.baseClass;
        }

        return false;
    }

    private static string FindDeclaringOwner(MEGame game, string ownerType, string propertyName)
    {
        if (string.IsNullOrEmpty(ownerType) || string.IsNullOrEmpty(propertyName))
        {
            return ownerType;
        }

        var visited = new HashSet<string>(IgnoreCase);
        string current = ownerType;
        while (!string.IsNullOrEmpty(current) && visited.Add(current))
        {
            ClassInfo info = GlobalUnrealObjectInfo.GetClassOrStructInfo(game, current);
            if (info == null)
            {
                break;
            }

            if (info.properties.ContainsKey(propertyName))
            {
                return current;
            }

            current = info.baseClass;
        }

        return ownerType;
    }

    private static PropertyInfo LookupSchemaPropertyInfo(MEGame game, string propertyName, string ownerType, ExportEntry export)
    {
        if (string.IsNullOrEmpty(propertyName) || string.IsNullOrEmpty(ownerType))
        {
            return null;
        }

        try
        {
            return GlobalUnrealObjectInfo.GetPropertyInfo(game, propertyName, ownerType, containingExport: export);
        }
        catch
        {
            return null;
        }
    }

    private static string BuildSubtitle(
        string typeSummary,
        string ownerType,
        Property prop,
        MEGame game,
        ExportEntry export,
        string propertyName,
        PropertyInfo schemaInfo = null)
    {
        var parts = new List<string> { typeSummary };
        if (!string.IsNullOrEmpty(ownerType))
        {
            parts.Add(ownerType);
        }

        schemaInfo ??= LookupSchemaPropertyInfo(game, propertyName, ownerType, export);
        if (prop is ObjectProperty && !string.IsNullOrEmpty(schemaInfo?.Reference))
        {
            parts.Add($"→ {schemaInfo.Reference}");
        }

        return string.Join(" · ", parts);
    }

    private static string FormatPropertyType(Property prop) => prop switch
    {
        StructProperty sp => $"Group ({sp.StructType})",
        EnumProperty ep => $"Choice ({ep.EnumType.Name})",
        ArrayProperty<StructProperty> => "List (Groups)",
        ArrayProperty<ObjectProperty> => "List (Object links)",
        ArrayProperty<NameProperty> => "List (Names)",
        ArrayProperty<IntProperty> => "List (Whole numbers)",
        ArrayProperty<FloatProperty> => "List (Decimals)",
        ArrayProperty<StrProperty> => "List (Text)",
        ArrayProperty<ByteProperty> => "List (Numbers)",
        ArrayProperty<EnumProperty> => "List (Choices)",
        ArrayProperty<BoolProperty> => "List (On/Off)",
        ArrayProperty<StringRefProperty> => "List (Text IDs)",
        BoolProperty => "On/Off (Bool)",
        FloatProperty => "Decimal (Float)",
        IntProperty => "Whole number (Int)",
        StrProperty => "Text (Str)",
        NameProperty => "Name",
        StringRefProperty => "Text ID (StringRef)",
        ObjectProperty => "Object link",
        ByteProperty => "Number 0–255 (Byte)",
        _ => prop.PropType.ToString()
    };

    internal static string HumanizePropertyName(string propertyName)
    {
        if (string.IsNullOrWhiteSpace(propertyName))
        {
            return "value";
        }

        string core = propertyName.Trim();

        // Strip common BioWare / Unreal prefixes (e.g., m_b, m_nm, m_f, nm, sr, b, f, n, s, a, e, o, p, v, r).
        if (core.StartsWith("m_", StringComparison.OrdinalIgnoreCase) && core.Length > 2)
        {
            core = core[2..];
        }

        string[] multiCharPrefixes = ["nm", "sr", "str", "fn"];
        foreach (string prefix in multiCharPrefixes)
        {
            if (core.Length > prefix.Length
                && core.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && char.IsUpper(core[prefix.Length]))
            {
                core = core[prefix.Length..];
                break;
            }
        }

        if (core.Length > 1
            && "bfnsaeopvric".Contains(core[0])
            && char.IsUpper(core[1]))
        {
            core = core[1..];
        }

        var sb = new StringBuilder(core.Length + 8);
        for (int i = 0; i < core.Length; i++)
        {
            char c = core[i];
            if (c == '_')
            {
                if (sb.Length > 0 && sb[^1] != ' ')
                {
                    sb.Append(' ');
                }
                continue;
            }

            if (i > 0 && char.IsUpper(c))
            {
                char prev = core[i - 1];
                bool nextIsLower = i + 1 < core.Length && char.IsLower(core[i + 1]);
                if (char.IsLower(prev) || char.IsDigit(prev) || (char.IsUpper(prev) && nextIsLower))
                {
                    if (sb.Length > 0 && sb[^1] != ' ')
                    {
                        sb.Append(' ');
                    }
                }
            }

            sb.Append(c);
        }

        return sb.Length > 0 ? sb.ToString() : propertyName;
    }

    private sealed class OwnerPropertyComparer : IEqualityComparer<(string OwnerType, string PropertyName)>
    {
        public bool Equals((string OwnerType, string PropertyName) x, (string OwnerType, string PropertyName) y) =>
            IgnoreCase.Equals(x.OwnerType, y.OwnerType) && IgnoreCase.Equals(x.PropertyName, y.PropertyName);

        public int GetHashCode((string OwnerType, string PropertyName) obj) =>
            HashCode.Combine(
                IgnoreCase.GetHashCode(obj.OwnerType ?? ""),
                IgnoreCase.GetHashCode(obj.PropertyName ?? ""));
    }

    private static Dictionary<(string OwnerType, string PropertyName), CuratedEntry> BuildCuratedByOwner()
    {
        var d = new Dictionary<(string OwnerType, string PropertyName), CuratedEntry>(new OwnerPropertyComparer());

        void Add(string owner, string prop, string summary, string description = null) =>
            d[(owner, prop)] = new CuratedEntry(summary, description ?? summary);

        // ── BioEvtSysTrackGesture (track level) ──────────────────────────────────────────
        Add("BioEvtSysTrackGesture", "nmStartingPoseAnim",
            "The specific starting stance animation (paired with nmStartingPoseSet).",
            "Picks which animation inside nmStartingPoseSet is used as the character's starting stance when this clip begins.\n\n• Must be paired with nmStartingPoseSet. Set both to None to keep the character's stance from the previous line.");
        Add("BioEvtSysTrackGesture", "m_fStartPoseOffset",
            "Starts the starting stance partway through (in seconds) so characters don't move in sync.",
            "Jumps this many seconds into the starting stance animation when the clip starts, so two characters using the same idle don't sway together.");
        Add("BioEvtSysTrackGesture", "m_bUseDynamicAnimSets",
            "Lets this track use extra animations attached to the cutscene.",
            "Keep this True when using animations imported into the cutscene's shared animation sets (otherwise the character can only use their built-in default animations).");
        Add("BioEvtSysTrackGesture", "eStartingPose",
            "Old editor label for the starting pose (does not change what plays in-game).",
            "Only used as a label in BioWare's original cutscene editor. The game actually plays nmStartingPoseSet and nmStartingPoseAnim.");
        Add("BioEvtSysTrackGesture", "ePoseFilter",
            "Old editor category filter (does not change what plays in-game).",
            "Only used to filter the list in BioWare's original cutscene editor.");
        Add("BioEvtSysTrackGesture", "m_aGestures",
            "List of animation events that play during this cutscene clip.",
            "Each item in this list is one animation moment (Transition → Pose → Gesture). Item #0 plays at timestamp #0 in m_aTrackKeys, item #1 at timestamp #1, and so on.");

        // ── BioGestureData (per-keyframe struct inside m_aGestures) ──────────────────────
        Add("BioGestureData", "nmTransitionAnim",
            "The specific bridge animation that plays 1st before the new Pose (paired with nmTransitionSet).",
            "Picks which animation inside nmTransitionSet moves the character from their old stance into the new Pose.\n\n• Paired with nmTransitionSet.\n• In LE3, this always starts from 0 seconds even if fStartOffset is set.");
        Add("BioGestureData", "nmPoseAnim",
            "The specific stance animation that plays 2nd as the new main pose (paired with nmPoseSet).",
            "Picks which animation inside nmPoseSet becomes the character's new main stance at this keyframe (after any Transition finishes).\n\n• Paired with nmPoseSet.");
        Add("BioGestureData", "nmGestureAnim",
            "The specific talking/action animation that plays 3rd on top of the stance (paired with nmGestureSet).",
            "Picks which animation inside nmGestureSet plays on top of the character's current stance at this keyframe.\n\n• Paired with nmGestureSet.");
        Add("BioGestureData", "aChainedGestures",
            "Optional list of follow-up gesture numbers chained after this one.",
            "Used with bChainToPrevious to link multiple gestures together. Usually left empty (0 items).");
        Add("BioGestureData", "fPlayRate",
            "How fast the animation plays (1.0 = normal speed, 0.5 = half speed, 2.0 = double speed).",
            "Controls playback speed for this keyframe.\n\n• 1.0 = normal speed, 0.5 = half speed, 2.0 = twice as fast.\n• Keep this above 0.");
        Add("BioGestureData", "fStartOffset",
            "Skips this many seconds from the start of the animation.",
            "Starts the animation partway through instead of from the very beginning.\n\n• Tip: in LE3, Transition animations ignore this and always start at 0s.");
        Add("BioGestureData", "fEndOffset",
            "Cuts off this many seconds from the end of the animation.",
            "Stops the animation early by trimming this many seconds off the end.");
        Add("BioGestureData", "fStartBlendDuration",
            "How smoothly the animation fades in (in seconds; 0 = instant snap).",
            "How long it takes to blend from the previous movement into this animation.\n\n• 0 = instant cut; 0.1 to 0.5 seconds gives a smooth transition.");
        Add("BioGestureData", "fEndBlendDuration",
            "How smoothly the animation fades back out when finished (in seconds).",
            "How long it takes to blend back to the character's base stance once this animation ends.\n\n• Also used as the blend into Pose if fTransBlendTime is 0.");
        Add("BioGestureData", "fWeight",
            "How strong the animation is (1.0 = full movement, 0.5 = half strength, 0 = invisible).",
            "Controls how much this animation moves the character. Lowering it below 1.0 makes gestures subtler while keeping more of the underlying stance.");
        Add("BioGestureData", "fTransBlendTime",
            "How smoothly the Transition blends into the new Pose (in seconds).",
            "Controls the handoff from Transition into Pose.\n\n• If set to 0, the game uses fEndBlendDuration instead.");
        Add("BioGestureData", "bInvalidData",
            "If True, the game skips this gesture entry. Leave False to play it.",
            "Error flag set when a gesture couldn't be validated. Keep this False for any animation you want to play.");
        Add("BioGestureData", "bOneShotAnim",
            "Plays the animation once and stops it from looping.",
            "Check this if you don't want the animation to repeat when it reaches the end.");
        Add("BioGestureData", "bChainToPrevious",
            "Starts this gesture right after the previous gesture finishes.",
            "Links this key to play smoothly right after the previous one in the chain.");
        Add("BioGestureData", "bPlayUntilNext",
            "Keeps playing (and looping unless bOneShotAnim is True) until the next gesture key.",
            "Holds this animation active until the next keyframe on the track instead of fading out as soon as the clip finishes.");
        Add("BioGestureData", "bTerminateAllGestures",
            "Stops all currently playing gestures at this point in the timeline.",
            "Useful when you want to cleanly cancel active gestures and return the character to their base stance.");
        Add("BioGestureData", "bUseDynAnimSets",
            "Marks that this key uses a cutscene-imported animation set.",
            "Keep True along with the track's m_bUseDynamicAnimSets when using imported cutscene animations.");
        Add("BioGestureData", "bSnapToPose",
            "Switches straight to the pose with no smooth fade-in.",
            "Ignores fStartBlendDuration so the character pops straight into position on the exact frame (great right on a camera cut).");
        Add("BioGestureData", "ePoseFilter", "Old editor category label (does not affect the game).");
        Add("BioGestureData", "ePose", "Old editor pose label (does not affect the game — nmPoseSet/nmPoseAnim are what play).");
        Add("BioGestureData", "eGestureFilter", "Old editor category label (does not affect the game).");
        Add("BioGestureData", "eGesture", "Old editor gesture label (does not affect the game — nmGestureSet/nmGestureAnim are what play).");

        // ── BioTrackKey & BioEvtSysTrack / InterpTrack ───────────────────────────────────
        Add("BioTrackKey", "KeyName", "Label for what kind of keyframe this is (like Gesture, VOElement, or DOF).");
        Add("BioTrackKey", "fTime", "When this event happens, in seconds from the start of the cutscene clip.");
        Add("BioEvtSysTrack", "m_aTrackKeys",
            "Timestamps (in seconds) for each event on this track.",
            "Paired 1-for-1 with this track's event list (shown side-by-side across ⇔). Item #0 fires at timestamp #0, item #1 at timestamp #1, etc.");
        Add("BioEvtSysTrack", "m_nmFindActor",
            "Tag name that tells the cutscene which character or camera this track controls.",
            "Matches the character's or camera's Tag in the level/stage so the game knows who should perform this track.");
        Add("InterpTrack", "TrackTitle", "Display name of this track in the timeline editor.");
        Add("InterpTrack", "bDisableTrack", "Turns this track off temporarily without deleting its keys.");
        Add("InterpTrack", "bVisible", "Shows or hides this track's helper lines in the editor.");
        Add("InterpTrack", "SubTracks", "Smaller sub-tracks grouped inside this track (like separate X, Y, Z curves).");
        Add("InterpTrack", "TrackInstClass", "Internal helper class the game uses to play this track (usually left alone).");

        // ── Other BioEvtSysTrack* classes ────────────────────────────────────────────────
        Add("BioEvtSysTrackVOElements", "m_aVOElements",
            "Voice lines played on this track (each paired with a timestamp in m_aTrackKeys).",
            "Each item holds a text/voice ID (m_nStrRefID) that plays the matching spoken audio and lip-sync at that keyframe's time.");
        Add("BioEvtSysTrackDOF", "m_aDOFData", "Camera blur (Depth of Field) keyframes on this track.");
        Add("BioDOFData", "fFocusDistance", "How far from the camera things stay sharp (about 100 units = 1 meter).");
        Add("BioDOFData", "fFocusInnerRadius", "How wide the sharp, in-focus zone is around fFocusDistance.");
        Add("BioDOFData", "fBlurKernelSize", "How strong/soft the out-of-focus blur looks (bigger = blurrier).");
        Add("BioDOFData", "fFalloffExponent", "How quickly the image goes from sharp to blurry outside the focus zone.");
        Add("BioDOFData", "fMaxNearBlurAmount", "Maximum blur (0.0 to 1.0) for objects closer than the focus point.");
        Add("BioDOFData", "fMaxFarBlurAmount", "Maximum blur (0.0 to 1.0) for objects farther than the focus point.");
        Add("BioDOFData", "fInterpolateSeconds", "How many seconds it takes to smoothly change from the previous blur setting to this one.");
        Add("BioDOFData", "bEnableDOF", "Turns camera blur (Depth of Field) on or off starting at this keyframe.");
        Add("BioEvtSysTrackProp", "m_aPropKeys", "Prop and weapon actions on this track (equip, hold, holster, etc.).");
        Add("BioPropTrackData", "nmProp", "Which prop or weapon slot this action uses (paired with nmAction).");
        Add("BioPropTrackData", "nmAction", "What the character does with the prop (like Equip, Holster, or Fire).");
        Add("BioPropTrackData", "pWeaponClass", "Optional weapon asset to spawn or equip for this action.");
        Add("BioPropTrackData", "pActionClientEffect", "Optional visual effect (like sparks or muzzle flash) triggered with this action.");
        Add("BioEvtSysTrackSwitchCamera", "m_aCameras", "Camera switches on this track.");
        Add("BioSwitchCameraData", "nmStageSpecificCam", "Which stage camera angle to switch to at this keyframe.");
        Add("BioEvtSysTrackLookAt", "m_aLookAtKeys", "Keyframes controlling where the character looks during the cutscene.");
        Add("BioEvtSysTrackLighting", "m_aLightingKeys", "Keyframes changing cutscene lights over time.");

        // ── Matinee / InterpData / InterpGroup / InterpTrackMove / Director ──────────────
        Add("InterpData", "InterpLength", "Total length of this cutscene clip in seconds.");
        Add("InterpData", "InterpGroups", "Groups of tracks in this cutscene (usually one group per character or camera).");
        Add("InterpData", "CurveEdSetup", "Saved editor curve window layout (does not affect the game).");
        Add("InterpGroup", "InterpTracks", "All tracks (movement, gestures, voice, camera, etc.) belonging to this character or camera.");
        Add("InterpGroup", "GroupName", "Name of this character/camera group in the cutscene.");
        Add("InterpGroup", "GroupColor", "Label color shown for this group in the timeline editor.");
        Add("InterpGroup", "GroupAnimSets", "Animation sets available to tracks inside this group.");
        Add("InterpTrackMove", "PosTrack", "Position keyframes (X, Y, Z) moving the character or camera over time.");
        Add("InterpTrackMove", "EulerTrack", "Rotation keyframes turning the character or camera over time.");
        Add("InterpTrackMove", "LookupTrack", "Optional key labels used for relative movement.");
        Add("InterpTrackMove", "MoveFrame", "Whether movement positions are in world coordinates or relative to where the object started.");
        Add("InterpTrackMove", "bUseQuatInterpolation", "Uses smoother 3D rotation math to prevent awkward spinning between angles.");
        Add("InterpTrackMove", "bDisableMovement", "Temporarily turns off movement on this track without deleting its keyframes.");
        Add("InterpTrackDirector", "CutTrack", "List of camera cuts choosing which camera is shown at each point in the cutscene.");
        Add("DirectorTrackCut", "Time", "When (in seconds) the camera switches to TargetCamGroup.");
        Add("DirectorTrackCut", "TransitionTime", "How long (in seconds) to blend between cameras (0 = instant cut).");
        Add("DirectorTrackCut", "TargetCamGroup", "Name of the camera group to view starting at Time.");
        Add("InterpTrackFloatBase", "FloatTrack", "Number keyframes over time (used for camera zoom/FOV, brightness, fade, etc.).");
        Add("InterpTrackVectorBase", "VectorTrack", "3D position or color keyframes over time.");
        Add("InterpCurvePointFloat", "InVal", "When this keyframe happens (in seconds).");
        Add("InterpCurvePointFloat", "OutVal", "The number value at this keyframe.");
        Add("InterpCurvePointFloat", "ArriveTangent", "Curve slope coming into this keyframe (affects easing).");
        Add("InterpCurvePointFloat", "LeaveTangent", "Curve slope leaving this keyframe (affects easing).");
        Add("InterpCurvePointFloat", "InterpMode", "How the value moves to the next key (straight line, instant jump, or smooth curve).");
        Add("InterpCurvePointVector", "InVal", "When this keyframe happens (in seconds).");
        Add("InterpCurvePointVector", "OutVal", "The 3D position or rotation at this keyframe.");
        Add("InterpCurvePointVector", "ArriveTangent", "Curve slope coming into this keyframe.");
        Add("InterpCurvePointVector", "LeaveTangent", "Curve slope leaving this keyframe.");
        Add("InterpCurvePointVector", "InterpMode", "How the value moves to the next key (straight line, instant jump, or smooth curve).");

        // ── BioConversation & Dialogue Structs ───────────────────────────────────────────
        Add("BioConversation", "m_StartingList", "Which dialogue lines the game tries first when starting this conversation.");
        Add("BioConversation", "m_EntryList", "All NPC / story dialogue lines in this conversation.");
        Add("BioConversation", "m_ReplyList", "All player dialogue choices in this conversation.");
        Add("BioConversation", "m_aSpeakerList", "List of character tags who can speak (-1 = Player, -2 = Owner, 0+ = this list).");
        Add("BioConversation", "MatineeSequence", "Cutscene sequence holding the camera/gesture clips for each line in this conversation.");
        Add("BioConversation", "m_aMaleFaceSets", "Lip-sync and facial animation sets for male voices.");
        Add("BioConversation", "m_aFemaleFaceSets", "Lip-sync and facial animation sets for female voices.");
        Add("BioDialogEntryNode", "ReplyListNew", "Player choices (or automatic next lines) shown after this line finishes.");
        Add("BioDialogEntryNode", "aSpeakerList", "Optional list overriding who speaks on this line.");
        Add("BioDialogEntryNode", "nSpeakerIndex", "Who speaks this line (-1 = Shepard, -2 = conversation owner, 0+ = index in m_aSpeakerList).");
        Add("BioDialogEntryNode", "nListenerIndex", "Who the speaker looks at (-1 = Shepard, -2 = conversation owner, 0+ = index in m_aSpeakerList).");
        Add("BioDialogEntryNode", "srText", "Text ID (TLK) for the spoken line — also links to its voice audio and lip-sync.");
        Add("BioDialogEntryNode", "nExportID", "ID number linking this dialogue line to its cutscene clip in MatineeSequence.");
        Add("BioDialogEntryNode", "nConditionalFunc", "Plot check ID that must pass for this line to play (-1 = always allowed).");
        Add("BioDialogEntryNode", "nConditionalParam", "Extra value or plot bool ID used by the plot check.");
        Add("BioDialogEntryNode", "nStateTransition", "Plot change ID triggered when this line plays (-1 = none).");
        Add("BioDialogEntryNode", "nStateTransitionParam", "Extra value passed to the plot change.");
        Add("BioDialogEntryNode", "bFireConditional", "True = run nConditionalFunc as a conditional check; False = check plot bool nConditionalParam directly.");
        Add("BioDialogEntryNode", "bSkippable", "Lets the player press a button to skip this line.");
        Add("BioDialogEntryNode", "bAmbient", "Plays as background chatter without locking the player into a conversation screen.");
        Add("BioDialogEntryNode", "bNonTextLine", "Silent action/pause line with no spoken dialogue.");
        Add("BioDialogEntryNode", "bAlwaysHideSubtitle", "Hides subtitles for this line even if the player has subtitles turned on.");
        Add("BioDialogReplyNode", "srText", "Text ID (TLK) for the full line Shepard speaks after choosing this option.");
        Add("BioDialogReplyNode", "srParaphrase", "Text ID (TLK) for the short summary shown on the dialogue wheel.");
        Add("BioDialogReplyNode", "EntryList", "Which NPC response lines the game checks next after the player picks this choice.");
        Add("BioDialogReplyNode", "nExportID", "ID number linking this player reply to its cutscene clip in MatineeSequence.");
        Add("BioDialogReplyListDetails", "nIndex", "Which reply in m_ReplyList this wheel option points to.");
        Add("BioDialogReplyListDetails", "Category", "Which slot on the dialogue wheel this option appears in (Paragon, Renegade, Investigate, etc.).");
        Add("BioDialogReplyListDetails", "srParaphrase", "Optional custom wheel text ID overriding the reply's default wheel text.");

        // ── Kismet / Sequence ────────────────────────────────────────────────────────────
        Add("SequenceObject", "ParentSequence", "The Kismet sequence that contains this node.");
        Add("SequenceObject", "ObjPosX", "Left/right position of this node on the Kismet graph (editor only).");
        Add("SequenceObject", "ObjPosY", "Up/down position of this node on the Kismet graph (editor only).");
        Add("SequenceObject", "ObjComment", "Note text displayed above this node in the Sequence Editor.");
        Add("SequenceOp", "InputLinks", "Incoming trigger connections on the left side of this Kismet node.");
        Add("SequenceOp", "OutputLinks", "Outgoing connections on the right side that trigger the next Kismet nodes.");
        Add("SequenceOp", "VariableLinks", "Bottom data pins connecting objects, numbers, or strings to this node.");
        Add("SequenceOp", "EventLinks", "Event pins connected to this node.");
        Add("SeqAct_Interp", "PlayRate", "How fast this cutscene plays (1.0 = normal speed).");
        Add("SeqAct_Interp", "bLooping", "Repeats the cutscene over and over until stopped.");
        Add("SeqAct_Interp", "bRewindOnPlay", "Resets the cutscene back to the start each time it is triggered.");
        Add("SeqAct_Interp", "bClientSideOnly", "Runs this cutscene locally only.");

        // ── Actor / Components / Meshes / Lights / Materials / Textures / Anim ───────────
        Add("Actor", "Location", "Where this object sits in the level (X, Y, Z; about 100 units = 1 meter).");
        Add("Actor", "Rotation", "Which way this object is facing (Pitch, Yaw, Roll).");
        Add("Actor", "DrawScale", "Overall size multiplier (1.0 = normal size, 2.0 = twice as big).");
        Add("Actor", "DrawScale3D", "Stretch size separately along X, Y, and Z.");
        Add("Actor", "Tag", "Name used by cutscenes and scripts to find this specific object in the level.");
        Add("Actor", "bHidden", "Hides this object in-game when True.");
        Add("Actor", "bCollideActors", "Lets characters and objects detect touching this object.");
        Add("Actor", "bBlockActors", "Makes this object solid so characters can't walk through it.");
        Add("Actor", "bStatic", "Marks this object as fixed in place so it can't move during gameplay.");
        Add("Actor", "CollisionComponent", "Which part of this object handles physical collision.");
        Add("Actor", "Components", "All parts attached to this object (3D models, lights, sounds, collision).");
        Add("Actor", "Base", "Another object this one is attached to (moves along with it).");
        Add("Actor", "BaseBoneName", "Which bone on the Base character this object attaches to.");
        Add("CameraActor", "FOVAngle", "Camera zoom / field of view in degrees (bigger = wider view, smaller = zoomed in).");
        Add("CameraActor", "AspectRatio", "Width-to-height shape of the camera frame (like 1.77 for 16:9 widescreen).");
        Add("CameraActor", "bConstrainAspectRatio", "Adds black bars if needed so the view always matches AspectRatio.");
        Add("PrimitiveComponent", "HiddenGame", "Hides this model/part in-game while keeping it visible in editors.");
        Add("PrimitiveComponent", "CastShadow", "Lets this object cast shadows.");
        Add("PrimitiveComponent", "bCastDynamicShadow", "Lets this object cast live moving shadows.");
        Add("PrimitiveComponent", "bAcceptsLights", "Lets lights shine on this object.");
        Add("PrimitiveComponent", "bAcceptsDynamicLights", "Lets moving/cutscene lights shine on this object.");
        Add("PrimitiveComponent", "LightingChannels", "Which light groups (Static, Dynamic, Cinematic, etc.) affect this object.");
        Add("PrimitiveComponent", "Translation", "Position offset (X, Y, Z) relative to the main object.");
        Add("PrimitiveComponent", "Rotation", "Rotation offset relative to the main object.");
        Add("PrimitiveComponent", "Scale", "Overall size multiplier for this part (1.0 = normal).");
        Add("PrimitiveComponent", "Scale3D", "Per-axis size multiplier (X, Y, Z) for this part.");
        Add("PrimitiveComponent", "MaxDrawDistance", "How far away this object disappears to save performance (0 = never hides).");
        Add("MeshComponent", "Materials", "Overrides the materials/textures on this 3D model's slots (empty/None keeps the model's default).");
        Add("StaticMeshComponent", "StaticMesh", "Which non-animated 3D model this object displays.");
        Add("StaticMeshComponent", "bOverrideLightMapRes", "Uses OverriddenLightMapRes for baked shadow quality instead of the model's default.");
        Add("StaticMeshComponent", "OverriddenLightMapRes", "Baked shadow resolution (higher = sharper static shadows).");
        Add("SkeletalMeshComponent", "SkeletalMesh", "Which animated 3D model (character, armor, hair, weapon) this displays.");
        Add("SkeletalMeshComponent", "AnimSets", "Animation packs this character/model can play from.");
        Add("SkeletalMeshComponent", "AnimTreeTemplate", "Animation blueprint controlling how animations blend on this model.");
        Add("SkeletalMeshComponent", "PhysicsAsset", "Ragdoll and physics setup for this character/model.");
        Add("SkeletalMeshComponent", "ParentAnimComponent", "Main body model whose movements this piece copies (used for armor, outfits, and hair).");
        Add("SkeletalMeshComponent", "MorphSets", "Facial expression or body shape morphs usable on this model.");
        Add("SkeletalMeshComponent", "ForcedLodModel", "Forces a specific detail level (0 = automatic, 1 = highest detail, 2 = lower, ...).");
        Add("LightComponent", "Brightness", "How bright this light is (higher = brighter).");
        Add("LightComponent", "LightColor", "Color tint of the light.");
        Add("LightComponent", "bEnabled", "Turns this light on or off.");
        Add("LightComponent", "CastShadows", "Lets this light cast shadows.");
        Add("LightComponent", "CastStaticShadows", "Includes this light in pre-baked level shadows.");
        Add("LightComponent", "CastDynamicShadows", "Lets this light cast live shadows from characters and moving objects.");
        Add("LightComponent", "LightingChannels", "Which light groups this light shines on.");
        Add("PointLightComponent", "Radius", "How far this light reaches (about 100 units = 1 meter).");
        Add("PointLightComponent", "FalloffExponent", "How sharply the light fades out near the edge of its Radius.");
        Add("SpotLightComponent", "InnerConeAngle", "Width of the bright center beam of the spotlight (in degrees).");
        Add("SpotLightComponent", "OuterConeAngle", "Total outer width where the spotlight fades to dark (in degrees).");
        Add("ParticleSystemComponent", "Template", "Which visual effect (sparks, smoke, fire, etc.) this spawns.");
        Add("ParticleSystemComponent", "bAutoActivate", "Starts playing the visual effect automatically when loaded.");

        // ── Materials & Textures ─────────────────────────────────────────────────────────
        Add("MaterialInstance", "Parent", "The base material this copies its look and shader setup from.");
        Add("MaterialInstance", "ScalarParameterValues", "Number tweaks for this material (like shine, gloss, or glow strength).");
        Add("MaterialInstance", "VectorParameterValues", "Color tweaks for this material (like outfit tints or glow color).");
        Add("MaterialInstance", "TextureParameterValues", "Image/texture swaps for this material (like diffuse, normal, or mask textures).");
        Add("ScalarParameterValue", "ParameterName", "Name of the number setting on the parent material to override.");
        Add("ScalarParameterValue", "ParameterValue", "New number value for this setting.");
        Add("VectorParameterValue", "ParameterName", "Name of the color setting on the parent material to override.");
        Add("VectorParameterValue", "ParameterValue", "New color value (Red, Green, Blue, Alpha) for this setting.");
        Add("TextureParameterValue", "ParameterName", "Name of the texture slot on the parent material to override.");
        Add("TextureParameterValue", "ParameterValue", "New texture image to put in this slot.");
        Add("Material", "BlendMode", "How the material mixes with what's behind it (solid, cutout/masked, see-through, glowing additive).");
        Add("Material", "LightingModel", "How light reacts to the surface (normal lit surface, glowing unlit, etc.).");
        Add("Material", "TwoSided", "Draws both the front and back of thin surfaces (like cloth, hair, or leaves).");
        Add("Texture", "LODGroup", "Quality/category group for this texture (Character, World, UI, etc.).");
        Add("Texture", "SRGB", "True for normal color images (diffuse/albedo); False for technical maps (normal, roughness, masks).");
        Add("Texture", "CompressionSettings", "How the texture is compressed (Normal color, Normal map, Grayscale, etc.).");
        Add("Texture", "NeverStream", "Always keeps the full sharp texture loaded instead of streaming from a TFC file.");
        Add("Texture2D", "SizeX", "Width of the texture in pixels.");
        Add("Texture2D", "SizeY", "Height of the texture in pixels.");
        Add("Texture2D", "Format", "Image format stored for the graphics card (DXT1, DXT5, BC7, etc.).");
        Add("Texture2D", "TextureFileCacheName", "Which external .tfc file stores this texture's high-res image (None if stored inside this PCC).");
        Add("Texture2D", "TFCFileGuid", "ID code matching this texture to its exact .tfc file.");
        Add("Texture2D", "AddressX", "What happens past the left/right edge of the texture (repeat/wrap, stretch edge, or mirror).");
        Add("Texture2D", "AddressY", "What happens past the top/bottom edge of the texture (repeat/wrap, stretch edge, or mirror).");

        // ── Animations, AnimTree & Morphs ────────────────────────────────────────────────
        Add("AnimSequence", "SequenceName", "Name used by gesture tracks and scripts to play this animation.");
        Add("AnimSequence", "SequenceLength", "How long this animation lasts in seconds.");
        Add("AnimSequence", "NumFrames", "How many frames of animation are stored in this clip.");
        Add("AnimSequence", "RateScale", "Default speed multiplier baked into this clip (1.0 = normal speed).");
        Add("AnimSequence", "Notifies", "Timed events during the animation (like footstep sounds or effects).");
        Add("AnimSequence", "bNoLoopingInterpolation", "Stops the game from blending the last frame back into the first frame when looping.");
        Add("AnimSet", "TrackBoneNames", "List of skeleton bones moved by the animations in this pack.");
        Add("AnimSet", "Sequences", "All animation clips inside this animation pack.");
        Add("AnimSet", "bAnimRotationOnly", "Only rotates bones (doesn't stretch/move them) so animations fit different body sizes cleanly.");
        Add("AnimObject", "CategoryName", "Editor label grouping this animation node.");
        Add("AnimObject", "NodePosX", "Left/right position in the AnimTree editor graph.");
        Add("AnimObject", "NodePosY", "Up/down position in the AnimTree editor graph.");
        Add("AnimNode", "NodeName", "Name used by game scripts to find and control this animation node.");
        Add("AnimNode", "bSkipTickWhenZeroWeight", "Saves performance by pausing this branch when its blend weight is 0.");
        Add("AnimNode", "bRelevant", "True while this animation branch is currently visible on the character.");
        Add("AnimNode", "bJustBecameRelevant", "True on the exact frame this animation branch starts blending in.");
        Add("AnimNode", "NodeTotalWeight", "How strongly (0.0 to 1.0) this node currently affects the character.");
        Add("AnimNode", "SkelComponent", "The character model currently using this animation node.");
        Add("AnimNode", "ParentNodes", "Parent nodes in the AnimTree that this node feeds into.");
        Add("AnimNodeBlendBase", "Children", "Child animation branches that this node blends between.");
        Add("AnimNodeBlendBase", "bFixNumChildren", "Locks the number of child inputs on this blend node.");
        Add("AnimNodeBlendBase", "BlendType", "Controls whether blending between animations is straight or eased smoothly.");
        Add("AnimTree", "AnimGroups", "Groups animations together so they stay in sync (like walk and run cycles matching footsteps).");
        Add("AnimTree", "bUseSavedPose", "Reuses a saved pose snapshot instead of recalculating the character's animations every frame.");
        Add("AnimTree", "ComposePostPassBoneNames", "Extra bones updated in a second pass after the main animation runs.");
        Add("AnimTree", "RootMorphNodes", "Starting facial/body morph branches attached to this AnimTree.");
        Add("AnimTree", "SavedPose", "Saved snapshot of bone positions used when bUseSavedPose is turned on.");
        Add("AnimTree", "SkelControlLists", "Extra bone controllers (like head look-at, foot placement, or weapon aim).");
        Add("AnimTree", "PrioritizedSkelBranches", "Important body parts kept updating smoothly even when performance throttling kicks in.");
        Add("AnimTree", "PreviewMeshList", "Preview models used only inside Unreal's editor.");
        Add("AnimTree", "PreviewAnimSets", "Preview animation packs used only inside Unreal's editor.");
        Add("BioMorphFace", "m_oBaseHead", "Base head 3D model that this character's face morph reshapes.");
        Add("BioMorphFace", "m_oHairMesh", "Hair 3D model worn by this character.");
        Add("BioMorphFace", "m_aAccessoryMeshes", "Extra head accessories (glasses, visors, etc.) worn by this character.");
        Add("BioMorphFace", "m_aMorphFeatures", "Face shape sliders (nose, jaw, eyes, cheeks, etc.) for this character.");
        Add("BioMorphFace", "m_aOffsetBones", "Fine bone position tweaks for this character's face.");
        Add("BioMorphFace", "m_oMaterialOverrides", "Skin, eye, hair, and makeup colors and textures for this face.");

        // ── Core Struct Fields ───────────────────────────────────────────────────────────
        Add("Vector", "X", "Forward/back position (X axis; about 100 units = 1 meter).");
        Add("Vector", "Y", "Left/right position (Y axis; about 100 units = 1 meter).");
        Add("Vector", "Z", "Up/down height (Z axis; about 100 units = 1 meter).");
        Add("Vector2D", "X", "Horizontal (left/right) value.");
        Add("Vector2D", "Y", "Vertical (up/down) value.");
        Add("Rotator", "Pitch", "Tilts up or down (in degrees).");
        Add("Rotator", "Yaw", "Turns left or right (in degrees).");
        Add("Rotator", "Roll", "Leans/rolls sideways (in degrees).");
        Add("Color", "R", "Red amount (0 to 255).");
        Add("Color", "G", "Green amount (0 to 255).");
        Add("Color", "B", "Blue amount (0 to 255).");
        Add("Color", "A", "Opacity (0 = completely invisible, 255 = completely solid).");
        Add("LinearColor", "R", "Red amount (usually 0.0 to 1.0; above 1.0 glows brightly).");
        Add("LinearColor", "G", "Green amount (usually 0.0 to 1.0; above 1.0 glows brightly).");
        Add("LinearColor", "B", "Blue amount (usually 0.0 to 1.0; above 1.0 glows brightly).");
        Add("LinearColor", "A", "Opacity (0.0 = completely invisible, 1.0 = completely solid).");
        Add("Guid", "A", "Part 1 of this unique ID code.");
        Add("Guid", "B", "Part 2 of this unique ID code.");
        Add("Guid", "C", "Part 3 of this unique ID code.");
        Add("Guid", "D", "Part 4 of this unique ID code.");

        return d;
    }

    private static Dictionary<string, CuratedEntry> BuildCuratedCommon()
    {
        var d = new Dictionary<string, CuratedEntry>(IgnoreCase);

        void Add(string prop, string summary, string description = null) =>
            d[prop] = new CuratedEntry(summary, description ?? summary);

        Add("m_nStrRefID", "In-game text ID (TLK) for the line of text or voice line.");
        Add("srName", "In-game text ID (TLK) for this item's display name.");
        Add("srDescription", "In-game text ID (TLK) for this item's description.");
        Add("m_sMovieName", "Video filename (without .bik) played from the game's Movies folder.");
        Add("ExpressionGUID", "Unique ID connecting this material tweak back to the parent material.");
        Add("m_aSFXSharedAnimSets", "Extra animation packs loaded with this cutscene so characters can use them.");
        Add("m_aBioDynAnimSets", "Extra animation packs loaded with this cutscene in ME1/LE1.");
        Add("bEnabled", "Turns this feature, light, or event on or off.");
        Add("bHidden", "Hides this object in-game when True.");
        Add("bActive", "Whether this object or effect is currently turned on.");
        Add("fTime", "Time in seconds.");
        Add("fWeight", "Strength / blend amount (0.0 = none, 1.0 = full).");
        Add("fBlendTime", "How long (in seconds) it takes to smoothly blend.");
        Add("fDuration", "How long this lasts (in seconds).");
        Add("m_nmFindActor", "Tag name used to find which character or camera in the scene this controls.");
        Add("TrackTitle", "Display name for this track in the timeline editor.");
        Add("LODGroup", "Quality/category group controlling how sharp this stays at a distance.");
        Add("LightingChannels", "Checkboxes choosing which light groups shine on this object.");

        return d;
    }
}

public partial class InterpreterExportLoader
{
    private FrameworkElement _propertyInfoActiveButton;
    private FrameworkElement _propertyInfoLastClosedButton;
    private DateTime _propertyInfoClosedAtUtc;

    private void PropertyInfoButton_ToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: UPropertyTreeViewEntry node } button
            || node.Property is null or NoneProperty)
        {
            return;
        }

        PropertyHelpContent info = InterpreterPropertyHelp.Resolve(node);
        string userNote = UserHelpNotesStore.GetNote(info.NoteKey);
        button.ToolTip = string.IsNullOrWhiteSpace(userNote)
            ? info.Summary
            : $"{info.Summary}\nYour notes: {userNote}";
    }

    private void PropertyInfoButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: UPropertyTreeViewEntry node } button
            || node.Property is null or NoneProperty
            || PropertyInfo_Popup is null
            || PropertyInfo_Content is null)
        {
            return;
        }

        e.Handled = true;

        if (PropertyInfo_Popup.IsOpen && ReferenceEquals(_propertyInfoActiveButton, button))
        {
            ClosePropertyInfoPopup();
            return;
        }

        if (ReferenceEquals(_propertyInfoLastClosedButton, button)
            && (DateTime.UtcNow - _propertyInfoClosedAtUtc).TotalMilliseconds < 250)
        {
            _propertyInfoLastClosedButton = null;
            return;
        }

        PropertyHelpContent info = InterpreterPropertyHelp.Resolve(node);
        PropertyInfo_Content.LoadContent(info.NoteKey, info.Title, info.Subtitle, info.Description);
        PropertyInfo_Popup.PlacementTarget = button;
        _propertyInfoActiveButton = button;
        _propertyInfoLastClosedButton = null;
        PropertyInfo_Popup.IsOpen = true;
    }

    private void PropertyInfoContent_CloseRequested(object sender, EventArgs e)
    {
        ClosePropertyInfoPopup();
    }

    private void PropertyInfo_Popup_Closed(object sender, EventArgs e)
    {
        PropertyInfo_Content?.CommitUserNotes();
        _propertyInfoLastClosedButton = _propertyInfoActiveButton;
        _propertyInfoClosedAtUtc = DateTime.UtcNow;
        _propertyInfoActiveButton = null;
    }

    private void ClosePropertyInfoPopup()
    {
        PropertyInfo_Content?.CommitUserNotes();
        if (PropertyInfo_Popup is not null)
        {
            PropertyInfo_Popup.IsOpen = false;
            PropertyInfo_Popup.PlacementTarget = null;
        }
        _propertyInfoActiveButton = null;
        _propertyInfoLastClosedButton = null;
    }
}
