using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LegendaryExplorer.Dialogs;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

internal readonly record struct PropertyHelpContent(string Title, string Subtitle, string Summary, string Description);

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
        ["BioGestureData"] = "Defines one timed animation event on a BioEvtSysTrackGesture (Transition → Pose → Gesture), plus blending, timing, and playback flags.",
        ["BioTrackKey"] = "Timeline marker pairing a key name with the exact time (fTime, in seconds) when the corresponding track entry fires.",
        ["BioLookAtData"] = "Defines a LookAt keyframe controlling which target an actor's eyes, head, and upper body track.",
        ["BioDOFData"] = "Defines a Depth of Field keyframe controlling focus distance, blur kernel size, and near/far blur limits.",
        ["BioLightingKey"] = "Defines a cutscene lighting keyframe controlling dynamic light color, intensity, or state.",
        ["BioSwitchCameraData"] = "Defines a camera switch keyframe choosing which stage or matinee camera becomes active and how it blends.",
        ["BioPropTrackData"] = "Defines a prop/weapon action keyframe (nmProp, nmAction, weapon class, and optional client effect).",
        ["BioDialogEntryNode"] = "A spoken dialogue line (NPC or non-wheel entry) in a BioConversation, including speaker, TLK string, conditional/transition plot hooks, and reply links.",
        ["BioDialogReplyNode"] = "A player dialogue choice/reply in a BioConversation, including wheel paraphrase, full spoken line, plot hooks, and follow-up entries.",
        ["BioDialogReplyListDetails"] = "Links a dialogue entry to one selectable player reply (by reply index, wheel category, and optional paraphrase override).",
        ["InterpCurveFloat"] = "Keyframe curve storing a list of float control points (Points) evaluated over time.",
        ["InterpCurveVector"] = "Keyframe curve storing a list of 3D Vector control points (Points) evaluated over time.",
        ["InterpCurvePointFloat"] = "One control point on a float curve: input time (InVal), float output (OutVal), tangents, and interpolation mode.",
        ["InterpCurvePointVector"] = "One control point on a 3D vector curve: input time (InVal), vector output (OutVal), tangents, and interpolation mode.",
        ["DirectorTrackCut"] = "One camera cut on an InterpTrackDirector: cut time, target camera group name, and optional transition blend time.",
        ["ScalarParameterValue"] = "Overrides one named scalar (float) parameter on a MaterialInstance.",
        ["VectorParameterValue"] = "Overrides one named 4-channel RGBA vector/color parameter on a MaterialInstance.",
        ["TextureParameterValue"] = "Overrides one named Texture parameter on a MaterialInstance.",
        ["Vector"] = "3D position, offset, or direction in Unreal world units (X, Y, Z; 100 units ≈ 1 meter).",
        ["Vector2D"] = "2D coordinate or scale pair (X, Y).",
        ["Rotator"] = "3D Euler rotation (Pitch, Yaw, Roll) stored in Unreal rotation units where 65536 = 360° (LEX displays and edits values in degrees).",
        ["Color"] = "8-bit per channel BGRA color (0–255 per channel).",
        ["LinearColor"] = "Floating-point linear-space RGBA color (typically 0.0–1.0, or >1.0 for HDR/emissive).",
        ["Guid"] = "128-bit globally unique identifier used to track shader/material expressions, lighting builds, or asset references.",
        ["LightingChannelContainer"] = "Bitmask selecting which lighting channels (Static, Dynamic, Cinematic_1..10, etc.) affect this actor or light."
    };

    public static PropertyHelpContent Resolve(UPropertyTreeViewEntry node)
    {
        if (node?.Property is null)
        {
            return new PropertyHelpContent(
                "Property",
                "",
                "Select a property to view its details.",
                "No property metadata is attached to this tree node.");
        }

        Property prop = node.Property;
        ExportEntry export = node.AttachedExport;
        MEGame game = export?.Game ?? MEGame.LE3;

        // Preserve rich group cards for the 4 gesture animation pair set buttons.
        if (node.GestureAnimationPickerTarget is { } gestureTarget)
        {
            var (title, pairNames, summary, description) = InterpreterExportLoader.GetGestureAnimationGroupInfo(gestureTarget);
            string groupOwner = gestureTarget == GestureAnimationTarget.StartingPose
                ? "BioEvtSysTrackGesture"
                : "BioGestureData";
            return new PropertyHelpContent(title, $"{pairNames} · {groupOwner}", summary, description);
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
            return ResolveArrayElement(node, prop, parentArray, arrayIndex, ownerType, game, export);
        }

        // 1. Curated lookup walking the owner's inheritance hierarchy (class or struct).
        if (TryFindCuratedByOwner(game, ownerType, propertyName, out CuratedEntry curated, out string matchedOwner))
        {
            string title = curated.TitleOverride ?? propertyName;
            string subtitle = curated.SubtitleOverride ?? BuildSubtitle(typeSummary, matchedOwner ?? ownerType, prop, game, export, propertyName);
            string fullDesc = AppendLiveMetadata(curated.Description, prop, game, ownerType, propertyName, export);
            return new PropertyHelpContent(title, subtitle, $"{title} — {curated.Summary} Click for details.", fullDesc);
        }

        // 2. Curated common property-name lookup.
        if (CuratedCommon.TryGetValue(propertyName, out CuratedEntry common))
        {
            string title = common.TitleOverride ?? propertyName;
            string declaringOwner = FindDeclaringOwner(game, ownerType, propertyName) ?? ownerType;
            string subtitle = common.SubtitleOverride ?? BuildSubtitle(typeSummary, declaringOwner, prop, game, export, propertyName);
            string fullDesc = AppendLiveMetadata(common.Description, prop, game, ownerType, propertyName, export);
            return new PropertyHelpContent(title, subtitle, $"{title} — {common.Summary} Click for details.", fullDesc);
        }

        // 3. Synthesized schema-aware help for every other property in the game.
        return SynthesizeHelp(prop, propertyName, ownerType, typeSummary, game, export);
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
            return ("Unreal property.", "Unreal property.");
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

        // 4. Synthesized explanation from PropertyInfo schema metadata.
        string lead = BuildSchemaSynthesizedLead(propertyName, ownerType, propInfo);
        return (lead, AppendSchemaOnlyMetadata(lead, game, propInfo, staticArrayIndex));
    }

    private static string BuildSchemaSynthesizedLead(string propertyName, string ownerType, PropertyInfo propInfo)
    {
        string humanized = HumanizePropertyName(propertyName);
        string ownerPhrase = string.IsNullOrEmpty(ownerType) ? "" : $" on {ownerType}";
        if (propInfo == null)
        {
            return $"Property \"{humanized}\"{ownerPhrase}.";
        }

        return propInfo.Type switch
        {
            PropertyType.BoolProperty => $"Boolean flag controlling \"{humanized}\"{ownerPhrase}.",
            PropertyType.FloatProperty => $"Floating-point value for \"{humanized}\"{ownerPhrase}.",
            PropertyType.IntProperty => $"Integer value for \"{humanized}\"{ownerPhrase}.",
            PropertyType.StringRefProperty => $"TLK localized string reference (StringRef ID) for \"{humanized}\"{ownerPhrase}.",
            PropertyType.StrProperty => $"Text string for \"{humanized}\"{ownerPhrase}.",
            PropertyType.NameProperty => $"Unreal FName identifier for \"{humanized}\"{ownerPhrase}.",
            PropertyType.ByteProperty when propInfo.IsEnumProp() => $"Enum ({propInfo.Reference}) selecting \"{humanized}\"{ownerPhrase}.",
            PropertyType.ByteProperty => $"Unsigned 8-bit byte value (0–255) for \"{humanized}\"{ownerPhrase}.",
            PropertyType.ObjectProperty when !string.IsNullOrEmpty(propInfo.Reference) => $"Object reference to a {propInfo.Reference} for \"{humanized}\"{ownerPhrase}.",
            PropertyType.ObjectProperty => $"Object reference (0 = None) for \"{humanized}\"{ownerPhrase}.",
            PropertyType.StructProperty when !string.IsNullOrEmpty(propInfo.Reference) =>
                StructSummaries.TryGetValue(propInfo.Reference, out string structSummary)
                    ? $"{propInfo.Reference} struct for \"{humanized}\": {structSummary}"
                    : $"{propInfo.Reference} struct storing \"{humanized}\"{ownerPhrase}.",
            PropertyType.StructProperty => $"Struct storing \"{humanized}\"{ownerPhrase}.",
            PropertyType.ArrayProperty when !string.IsNullOrEmpty(propInfo.Reference) => $"Dynamic array of {propInfo.Reference} entries for \"{humanized}\"{ownerPhrase}.",
            PropertyType.ArrayProperty => $"Dynamic array for \"{humanized}\"{ownerPhrase}.",
            PropertyType.DelegateProperty => $"UnrealScript delegate binding for \"{humanized}\"{ownerPhrase}.",
            PropertyType.InterfaceProperty when !string.IsNullOrEmpty(propInfo.Reference) => $"Interface reference ({propInfo.Reference}) for \"{humanized}\"{ownerPhrase}.",
            _ => $"Property \"{humanized}\" ({propInfo.Type}){ownerPhrase}."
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
            bullets.Add($"Expected object class: {propInfo.Reference} (0 = None).");
        }
        else if (propInfo.IsEnumProp() && game != MEGame.Unknown)
        {
            List<NameReference> values = GlobalUnrealObjectInfo.GetEnumValues(game, propInfo.Reference);
            if (values is { Count: > 0 })
            {
                const int maxShown = 10;
                string preview = string.Join(", ", values.Take(maxShown).Select(v => v.Instanced));
                if (values.Count > maxShown)
                {
                    preview += $", … ({values.Count} total)";
                }
                bullets.Add($"Enum ({propInfo.Reference}) values: {preview}");
            }
        }
        else if (propInfo.Type == PropertyType.ArrayProperty && !string.IsNullOrEmpty(propInfo.Reference))
        {
            bullets.Add($"Element type: {propInfo.Reference}.");
        }
        else if (propInfo.Type == PropertyType.StructProperty && !string.IsNullOrEmpty(propInfo.Reference) && game != MEGame.Unknown)
        {
            if (GlobalUnrealObjectInfo.GetClassOrStructInfo(game, propInfo.Reference) is { properties.Count: > 0 } structInfo)
            {
                const int maxFields = 10;
                List<string> names = structInfo.properties.Keys().Select(k => k.Instanced).Distinct(IgnoreCase).ToList();
                string preview = string.Join(", ", names.Take(maxFields));
                if (names.Count > maxFields)
                {
                    preview += $", … ({names.Count} fields)";
                }
                bullets.Add($"Struct ({propInfo.Reference}) fields: {preview}");
            }
        }

        if (propInfo.Transient)
        {
            bullets.Add("Transient: runtime-only property that Unreal normally does not save to disk.");
        }

        if (propInfo.IsStaticArray())
        {
            bullets.Add($"Static array element [{staticArrayIndex}] of {propInfo.StaticArrayLength}.");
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
        UPropertyTreeViewEntry node,
        Property prop,
        ArrayPropertyBase parentArray,
        int arrayIndex,
        string ownerType,
        MEGame game,
        ExportEntry export)
    {
        string arrayName = parentArray?.Name.Name ?? "Array";
        string indexLabel = arrayIndex >= 0 ? $"{arrayName}[{arrayIndex}]" : arrayName;
        string typeSummary = FormatPropertyType(prop);

        var sb = new StringBuilder();
        string summary;

        if (prop is StructProperty structProp)
        {
            string structName = structProp.StructType ?? "Struct";
            if (StructSummaries.TryGetValue(structName, out string structSummary))
            {
                summary = structSummary;
                sb.Append(structSummary);
            }
            else
            {
                summary = $"Element {arrayIndex} of {arrayName} ({structName} struct).";
                sb.Append($"One {structName} entry inside the {arrayName} array.");
            }

            if (TryFindCuratedByOwner(game, ownerType, arrayName, out CuratedEntry parentCurated, out _))
            {
                sb.Append("\n\n• Parent array: ").Append(parentCurated.Summary);
            }

            AppendStructFieldsSummary(sb, structProp, game);
            return new PropertyHelpContent(
                $"{indexLabel} ({structName})",
                $"Array element · {ownerType ?? "Object"}.{arrayName}",
                $"{indexLabel} — {summary} Click for details.",
                sb.ToString());
        }

        if (TryFindCuratedByOwner(game, ownerType, arrayName, out CuratedEntry curatedArray, out _))
        {
            summary = $"Element of {arrayName}: {curatedArray.Summary}";
            sb.Append($"Element #{Math.Max(0, arrayIndex)} of {arrayName}.\n\n").Append(curatedArray.Description);
        }
        else if (CuratedCommon.TryGetValue(arrayName, out CuratedEntry commonArray))
        {
            summary = $"Element of {arrayName}: {commonArray.Summary}";
            sb.Append($"Element #{Math.Max(0, arrayIndex)} of {arrayName}.\n\n").Append(commonArray.Description);
        }
        else
        {
            string humanized = HumanizePropertyName(arrayName);
            summary = $"{typeSummary} item in {arrayName} ({humanized}).";
            sb.Append($"Element #{Math.Max(0, arrayIndex)} of the {arrayName} array ({humanized}).");
        }

        string details = AppendLiveMetadata(sb.ToString(), prop, game, ownerType, arrayName, export);
        return new PropertyHelpContent(
            indexLabel,
            $"{typeSummary} · {ownerType ?? "Object"}.{arrayName}",
            $"{indexLabel} — {summary} Click for details.",
            details);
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

        string leadSentence = BuildSynthesizedLead(prop, propertyName, humanized, declaringOwner, schemaInfo);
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
        return new PropertyHelpContent(propertyName, subtitle, summary, fullDescription);
    }

    private static string BuildSynthesizedLead(
        Property prop,
        string propertyName,
        string humanized,
        string ownerType,
        PropertyInfo schemaInfo)
    {
        string ownerPhrase = string.IsNullOrEmpty(ownerType) ? "" : $" on {ownerType}";

        return prop switch
        {
            BoolProperty => $"Boolean flag controlling \"{humanized}\"{ownerPhrase}.",
            FloatProperty => $"Floating-point value for \"{humanized}\"{ownerPhrase}.",
            IntProperty => $"Integer value for \"{humanized}\"{ownerPhrase}.",
            StringRefProperty => $"TLK localized string reference (StringRef ID) for \"{humanized}\"{ownerPhrase}.",
            StrProperty => $"Text string for \"{humanized}\"{ownerPhrase}.",
            NameProperty => $"Unreal FName identifier for \"{humanized}\"{ownerPhrase} (stored in the package Name Table with an optional instance number).",
            EnumProperty ep => $"Enum selection ({ep.EnumType.Name}) for \"{humanized}\"{ownerPhrase}.",
            ByteProperty => schemaInfo?.IsEnumProp() == true
                ? $"Enum byte value ({schemaInfo.Reference}) for \"{humanized}\"{ownerPhrase}."
                : $"Unsigned 8-bit byte value (0–255) for \"{humanized}\"{ownerPhrase}.",
            ObjectProperty => !string.IsNullOrEmpty(schemaInfo?.Reference)
                ? $"Object reference to a {schemaInfo.Reference} for \"{humanized}\"{ownerPhrase} (0 = None)."
                : $"Object reference (export or import UIndex; 0 = None) for \"{humanized}\"{ownerPhrase}.",
            StructProperty sp => $"Struct ({sp.StructType}) storing \"{humanized}\"{ownerPhrase}.",
            ArrayPropertyBase ap => BuildArrayLead(ap, humanized, ownerPhrase, schemaInfo),
            DelegateProperty => $"UnrealScript delegate binding for \"{humanized}\"{ownerPhrase}.",
            _ => $"Property \"{humanized}\" ({prop.PropType}){ownerPhrase}."
        };
    }

    private static string BuildArrayLead(ArrayPropertyBase arrayProp, string humanized, string ownerPhrase, PropertyInfo schemaInfo)
    {
        string elemType = arrayProp switch
        {
            ArrayProperty<StructProperty> => !string.IsNullOrEmpty(schemaInfo?.Reference) ? $"{schemaInfo.Reference} struct" : "struct",
            ArrayProperty<ObjectProperty> => !string.IsNullOrEmpty(schemaInfo?.Reference) ? $"{schemaInfo.Reference} reference" : "object reference",
            ArrayProperty<NameProperty> => "FName",
            ArrayProperty<IntProperty> => "integer",
            ArrayProperty<FloatProperty> => "float",
            ArrayProperty<StrProperty> => "string",
            ArrayProperty<ByteProperty> => "byte",
            ArrayProperty<EnumProperty> => !string.IsNullOrEmpty(schemaInfo?.Reference) ? $"{schemaInfo.Reference} enum" : "enum",
            ArrayProperty<BoolProperty> => "boolean",
            ArrayProperty<StringRefProperty> => "TLK StringRef",
            _ => "item"
        };
        int count = arrayProp.Count;
        string itemWord = count == 1 ? "item" : "items";
        return $"Dynamic array of {elemType} values for \"{humanized}\"{ownerPhrase} (currently {count} {itemWord}).";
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
                bullets.Add($"Expected type: {schemaInfo.Reference} (use 0 for None).");
            }
            if (export?.FileRef is IMEPackage pcc && op.Value != 0 && pcc.TryGetEntry(op.Value, out IEntry target))
            {
                bullets.Add($"Currently references: {target.InstancedFullPath} ({target.ClassName}, UIndex {op.Value}).");
            }
        }
        else if (prop is EnumProperty ep)
        {
            List<NameReference> values = GlobalUnrealObjectInfo.GetEnumValues(game, ep.EnumType.Name);
            if (values is { Count: > 0 })
            {
                const int maxShown = 10;
                string preview = string.Join(", ", values.Take(maxShown).Select(v => v.Instanced));
                if (values.Count > maxShown)
                {
                    preview += $", … ({values.Count} total)";
                }
                bullets.Add($"Enum ({ep.EnumType.Name}) values: {preview}");
            }
        }
        else if (prop is ArrayPropertyBase ap && !string.IsNullOrEmpty(schemaInfo?.Reference))
        {
            bullets.Add($"Element type: {schemaInfo.Reference} ({ap.Count} {(ap.Count == 1 ? "item" : "items")}).");
        }
        else if (prop is StructProperty sp && sp.IsImmutable)
        {
            bullets.Add("Immutable struct: stored in a fixed binary layout rather than named sub-properties.");
        }

        if (schemaInfo?.Transient == true)
        {
            bullets.Add("Transient: runtime-only property that Unreal normally does not save to disk.");
        }

        if (schemaInfo is { StaticArrayLength: > 1 })
        {
            bullets.Add($"Static array of length {schemaInfo.StaticArrayLength} (element index {prop.StaticArrayIndex}).");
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
                const int maxFields = 10;
                string preview = string.Join(", ", fieldNames.Take(maxFields));
                if (fieldNames.Count > maxFields)
                {
                    preview += $", … ({fieldNames.Count} fields)";
                }
                sb.Append("\n\n• Fields: ").Append(preview);
                return;
            }
        }

        if (!string.IsNullOrEmpty(structProp.StructType)
            && GlobalUnrealObjectInfo.GetClassOrStructInfo(game, structProp.StructType) is { properties.Count: > 0 } structInfo)
        {
            const int maxFields = 10;
            List<string> names = structInfo.properties.Keys().Select(k => k.Instanced).Distinct(IgnoreCase).ToList();
            string preview = string.Join(", ", names.Take(maxFields));
            if (names.Count > maxFields)
            {
                preview += $", … ({names.Count} fields)";
            }
            sb.Append("\n\n• Schema fields: ").Append(preview);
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
        StructProperty sp => $"StructProperty ({sp.StructType})",
        EnumProperty ep => $"EnumProperty ({ep.EnumType.Name})",
        ArrayProperty<StructProperty> => "ArrayProperty (Struct)",
        ArrayProperty<ObjectProperty> => "ArrayProperty (Object)",
        ArrayProperty<NameProperty> => "ArrayProperty (Name)",
        ArrayProperty<IntProperty> => "ArrayProperty (Int)",
        ArrayProperty<FloatProperty> => "ArrayProperty (Float)",
        ArrayProperty<StrProperty> => "ArrayProperty (Str)",
        ArrayProperty<ByteProperty> => "ArrayProperty (Byte)",
        ArrayProperty<EnumProperty> => "ArrayProperty (Enum)",
        ArrayProperty<BoolProperty> => "ArrayProperty (Bool)",
        ArrayProperty<StringRefProperty> => "ArrayProperty (StringRef)",
        _ => prop.PropType.ToString()
    };

    internal static string HumanizePropertyName(string propertyName)
    {
        if (string.IsNullOrWhiteSpace(propertyName))
        {
            return "value";
        }

        string core = propertyName.Trim();

        // Strip common BioWare / Unreal Hungarian prefixes (e.g., m_b, m_nm, m_f, nm, sr, b, f, n, s, a, e, o, p, v, r).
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

        // Split camelCase / PascalCase / underscores into readable words.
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
            "AnimSequence name inside nmStartingPoseSet used as the track's initial looping base stance.",
            "Names the specific AnimSequence inside nmStartingPoseSet that plays as the actor's base idle when this gesture track starts.\n\n• Paired with nmStartingPoseSet (both must be set for a starting pose to play, or both set to None to inherit the prior node's stance).");
        Add("BioEvtSysTrackGesture", "m_fStartPoseOffset",
            "Time offset (in seconds) into nmStartingPoseAnim when the track begins.",
            "Starts nmStartingPoseAnim this many seconds into its loop so multiple actors sharing the same idle animation don't sway in lockstep.");
        Add("BioEvtSysTrackGesture", "m_bUseDynamicAnimSets",
            "Allows the gesture track to pull animations from the sequence's shared BioDynamicAnimSets.",
            "When true, the track resolves gesture/pose/transition AnimSequences from BioDynamicAnimSets referenced on the parent sequence (m_aSFXSharedAnimSets / m_aBioDynAnimSets) rather than only the actor's default AnimSets.");
        Add("BioEvtSysTrackGesture", "eStartingPose",
            "Legacy/editor enum tag for the track's starting pose.",
            "BioWare editor metadata categorizing the starting pose. At runtime, nmStartingPoseSet / nmStartingPoseAnim drive the actual animation.");
        Add("BioEvtSysTrackGesture", "ePoseFilter",
            "Legacy/editor pose group filter for the starting pose.",
            "BioWare editor category filter used to narrow eStartingPose choices.");
        Add("BioEvtSysTrackGesture", "m_aGestures",
            "List of BioGestureData animation keys on this gesture track (paired 1:1 with m_aTrackKeys).",
            "Each element defines one timed event (Transition → Pose → Gesture) with its own blend times, speed, and flags.\n\n• Entry [i] fires at the timestamp stored in m_aTrackKeys[i].fTime (shown side-by-side across ⇔).");

        // ── BioGestureData (per-keyframe struct inside m_aGestures) ──────────────────────
        Add("BioGestureData", "nmTransitionAnim",
            "AnimSequence name inside nmTransitionSet that plays first as a bridge into this key's Pose.",
            "Names the one-shot transition AnimSequence inside nmTransitionSet that carries the actor from their previous stance into nmPoseSet / nmPoseAnim.\n\n• Paired with nmTransitionSet.\n• In LE3, nmTransitionAnim always plays from t = 0 regardless of fStartOffset.");
        Add("BioGestureData", "nmPoseAnim",
            "AnimSequence name inside nmPoseSet used as the new base stance at this keyframe.",
            "Names the base stance AnimSequence inside nmPoseSet that replaces the previous pose at this keyframe (after nmTransitionAnim finishes, if one is set).\n\n• Paired with nmPoseSet.");
        Add("BioGestureData", "nmGestureAnim",
            "AnimSequence name inside nmGestureSet played on top of the active pose at this keyframe.",
            "Names the gesture/action AnimSequence inside nmGestureSet layered over the actor's active pose at this keyframe's fTime.\n\n• Paired with nmGestureSet.");
        Add("BioGestureData", "aChainedGestures",
            "Indices of follow-up gesture entries chained to this key.",
            "Optional list of m_aGestures indices linked in a chain with this keyframe (used with bChainToPrevious). Usually empty (0 items) for normal standalone keys.");
        Add("BioGestureData", "fPlayRate",
            "Playback speed multiplier for this key's animation (1.0 = normal speed).",
            "Scales how fast this keyframe's animation plays.\n\n• 1.0 = authored speed, 0.5 = half speed, 2.0 = double speed.\n• Avoid 0 or negative values.");
        Add("BioGestureData", "fStartOffset",
            "Seconds skipped from the beginning of the animation clip before playback starts.",
            "Trims the start of the clip by jumping this many seconds into the AnimSequence when the key fires.\n\n• Note: in LE3, nmTransitionAnim ignores fStartOffset and always begins at t = 0.");
        Add("BioGestureData", "fEndOffset",
            "Seconds trimmed from the end of the animation clip before it finishes.",
            "Ends playback this many seconds before the AnimSequence's full duration.");
        Add("BioGestureData", "fStartBlendDuration",
            "Blend-in time (in seconds) when this key's animation fades in.",
            "Controls how smoothly the animation blends in over the previous stance/gesture.\n\n• 0.0 = instant cut (same effect as bSnapToPose). Typical values are 0.1–0.5s.");
        Add("BioGestureData", "fEndBlendDuration",
            "Blend-out time (in seconds) when this key's animation fades back out.",
            "Controls how smoothly the animation relinquishes control back to the underlying pose when finished.\n\n• Also used as the fallback handoff blend for Transition if fTransBlendTime is 0.");
        Add("BioGestureData", "fWeight",
            "Blend weight / strength of this animation (typically 1.0 = full strength).",
            "Controls how strongly this animation influences the skeleton (0.0 = invisible, 1.0 = full authored motion). Lower weights soften overlay gestures without fully replacing the underlying pose.");
        Add("BioGestureData", "fTransBlendTime",
            "Blend-out duration (in seconds) handing off from Transition into this key's Pose.",
            "Controls how long nmTransitionAnim blends into nmPoseAnim as the transition completes.\n\n• When 0, the engine falls back to fEndBlendDuration.");
        Add("BioGestureData", "bInvalidData",
            "Marks this gesture entry as invalid so the game skips it.",
            "Safety flag set by BioWare's tools when a gesture reference failed validation. Keep False for any key you want to play.");
        Add("BioGestureData", "bOneShotAnim",
            "Plays the animation once without looping.",
            "Prevents the animation from looping if the key stays active longer than the clip's duration (especially useful when combined with bPlayUntilNext or on a Pose).");
        Add("BioGestureData", "bChainToPrevious",
            "Chains this key to start seamlessly after the previous gesture finishes.",
            "Links this gesture entry to follow the preceding gesture in sequence rather than acting purely independently.");
        Add("BioGestureData", "bPlayUntilNext",
            "Keeps this animation active (looping unless bOneShotAnim is true) until the next keyframe.",
            "Extends playback until the next gesture key on this track fires instead of blending out as soon as one cycle of the clip finishes.");
        Add("BioGestureData", "bTerminateAllGestures",
            "Stops all currently playing gestures on this track when this keyframe fires.",
            "Acts as a clean-slate reset at this keyframe's fTime, terminating active overlay gestures (and cutting off prior pose holds if used as a control marker).");
        Add("BioGestureData", "bUseDynAnimSets",
            "Per-key flag indicating this key uses dynamic AnimSets.",
            "Marks that this key's animation lives in a BioDynamicAnimSet. Track-level m_bUseDynamicAnimSets should also be True.");
        Add("BioGestureData", "bSnapToPose",
            "Cuts immediately into the pose/animation with zero blend-in.",
            "Bypasses fStartBlendDuration so the actor snaps straight to the key's pose on the exact frame (common on camera cuts where you don't want visible interpolation).");
        Add("BioGestureData", "ePoseFilter",
            "Editor pose category filter (metadata only).",
            "BioWare cutscene editor filter categorizing ePose. Runtime playback uses nmPoseSet / nmPoseAnim.");
        Add("BioGestureData", "ePose",
            "Editor pose enum tag (metadata only).",
            "BioWare cutscene editor enum label for the pose. Runtime playback uses nmPoseSet / nmPoseAnim.");
        Add("BioGestureData", "eGestureFilter",
            "Editor gesture category filter (metadata only).",
            "BioWare cutscene editor filter categorizing eGesture. Runtime playback uses nmGestureSet / nmGestureAnim.");
        Add("BioGestureData", "eGesture",
            "Editor gesture enum tag (metadata only).",
            "BioWare cutscene editor enum label for the gesture. Runtime playback uses nmGestureSet / nmGestureAnim.");

        // ── BioTrackKey & BioEvtSysTrack / InterpTrack ───────────────────────────────────
        Add("BioTrackKey", "KeyName",
            "Label identifying the type of track key (for example, 'Gesture', 'VOElement', 'DOF').");
        Add("BioTrackKey", "fTime",
            "Timestamp (in seconds from the start of this InterpData) when this keyframe fires.");
        Add("BioEvtSysTrack", "m_aTrackKeys",
            "Array of BioTrackKey timestamps controlling when each entry in this track's data array fires.",
            "Paired 1:1 by index with the track's data array (such as m_aGestures, m_aVOElements, or m_aDOFData). Entry [i] fires at m_aTrackKeys[i].fTime.");
        Add("BioEvtSysTrack", "m_nmFindActor",
            "Tag / actor name used at runtime to bind this track to its actor in the scene.",
            "Matches the actor's Tag (or BioStage mark/speaker tag) so the cutscene engine knows which character or camera this track controls.");
        Add("InterpTrack", "TrackTitle",
            "Human-readable display name of this track in Matinee / Interp Editor.");
        Add("InterpTrack", "bDisableTrack",
            "Temporarily disables this track so it has no effect during playback.");
        Add("InterpTrack", "bVisible",
            "Controls whether this track's curves or helpers are visible in the editor.");
        Add("InterpTrack", "SubTracks",
            "Child sub-tracks grouped under this track (for example, split X/Y/Z movement tracks).");
        Add("InterpTrack", "TrackInstClass",
            "Runtime InterpTrackInst class instantiated to hold playback state for this track.");

        // ── Other BioEvtSysTrack* classes ────────────────────────────────────────────────
        Add("BioEvtSysTrackVOElements", "m_aVOElements",
            "Voice-over elements played on this track, linked 1:1 with m_aTrackKeys.",
            "Each entry references a TLK string ID (m_nStrRefID) whose corresponding Wwise voice line and FaceFX lipsync play at the paired m_aTrackKeys timestamp.");
        Add("BioEvtSysTrackDOF", "m_aDOFData",
            "Depth of Field keyframes on this track, linked 1:1 with m_aTrackKeys.");
        Add("BioDOFData", "fFocusDistance", "Distance (in Unreal units; 100 ≈ 1m) from the camera to the focal plane.");
        Add("BioDOFData", "fFocusInnerRadius", "Radius around fFocusDistance that stays completely sharp before blur starts.");
        Add("BioDOFData", "fBlurKernelSize", "Overall blur disc radius controlling how strong the out-of-focus blur appears.");
        Add("BioDOFData", "fFalloffExponent", "Controls how quickly blur ramps up outside fFocusInnerRadius.");
        Add("BioDOFData", "fMaxNearBlurAmount", "Maximum blur intensity (0.0–1.0) allowed for objects closer than the focal plane.");
        Add("BioDOFData", "fMaxFarBlurAmount", "Maximum blur intensity (0.0–1.0) allowed for objects farther than the focal plane.");
        Add("BioDOFData", "fInterpolateSeconds", "Transition time (in seconds) to blend from the previous DOF key into these settings.");
        Add("BioDOFData", "bEnableDOF", "Turns Depth of Field on or off starting at this keyframe.");
        Add("BioEvtSysTrackProp", "m_aPropKeys", "Prop/weapon action keyframes on this track, linked 1:1 with m_aTrackKeys.");
        Add("BioPropTrackData", "nmProp", "Name of the prop or weapon slot controlled by this keyframe (paired with nmAction).");
        Add("BioPropTrackData", "nmAction", "Action performed with nmProp at this keyframe (such as Equip, Holster, Attach, or Fire).");
        Add("BioPropTrackData", "pWeaponClass", "Optional weapon class reference spawned or equipped by this prop key.");
        Add("BioPropTrackData", "pActionClientEffect", "Optional particle/client effect triggered when this prop action runs.");
        Add("BioEvtSysTrackSwitchCamera", "m_aCameras", "Camera switch keyframes on this track, linked 1:1 with m_aTrackKeys.");
        Add("BioSwitchCameraData", "nmStageSpecificCam", "Stage camera bone/name on the active BioStage to switch to at this keyframe.");
        Add("BioEvtSysTrackLookAt", "m_aLookAtKeys", "LookAt targeting keyframes on this track, linked 1:1 with m_aTrackKeys.");
        Add("BioEvtSysTrackLighting", "m_aLightingKeys", "Cutscene lighting keyframes on this track, linked 1:1 with m_aTrackKeys.");

        // ── Matinee / InterpData / InterpGroup / InterpTrackMove / Director ──────────────
        Add("InterpData", "InterpLength", "Total playback length of this Matinee/cutscene node in seconds.");
        Add("InterpData", "InterpGroups", "List of actor/director InterpGroups controlled by this InterpData.");
        Add("InterpData", "CurveEdSetup", "Saved Curve Editor layout/tab state (editor-only).");
        Add("InterpGroup", "InterpTracks", "List of InterpTrack exports (movement, gestures, VO, FOV, DOF, etc.) belonging to this group.");
        Add("InterpGroup", "GroupName", "Name identifying this group and its SeqAct_Interp actor link pin.");
        Add("InterpGroup", "GroupColor", "Color used to label this group in the Matinee timeline.");
        Add("InterpGroup", "GroupAnimSets", "AnimSets made available to animation tracks inside this InterpGroup.");
        Add("InterpTrackMove", "PosTrack", "3D position keyframe curve (X, Y, Z over time) for the actor or camera.");
        Add("InterpTrackMove", "EulerTrack", "3D rotation keyframe curve (Roll, Pitch, Yaw in degrees over time) for the actor or camera.");
        Add("InterpTrackMove", "LookupTrack", "Optional keyframe label lookup table used for relative movement references.");
        Add("InterpTrackMove", "MoveFrame", "Coordinate space for PosTrack/EulerTrack (World, RelativeToInitial, or Actor-relative).");
        Add("InterpTrackMove", "bUseQuatInterpolation", "Uses quaternion slerp instead of per-axis Euler interpolation to avoid gimbal lock.");
        Add("InterpTrackMove", "bDisableMovement", "Disables movement evaluation on this track while keeping its keyframes intact.");
        Add("InterpTrackDirector", "CutTrack", "Array of DirectorTrackCut entries specifying which camera group is active at each timestamp.");
        Add("DirectorTrackCut", "Time", "Timestamp (in seconds) when the camera switches to TargetCamGroup.");
        Add("DirectorTrackCut", "TransitionTime", "Blend duration (in seconds) for this camera cut (0 = hard cut).");
        Add("DirectorTrackCut", "TargetCamGroup", "GroupName of the camera InterpGroup to view starting at Time.");
        Add("InterpTrackFloatBase", "FloatTrack", "Keyframe curve of float values over time (for example, FOV, brightness, or fade alpha).");
        Add("InterpTrackVectorBase", "VectorTrack", "Keyframe curve of 3D vector/color values over time.");
        Add("InterpCurvePointFloat", "InVal", "Input time (in seconds) of this curve keyframe.");
        Add("InterpCurvePointFloat", "OutVal", "Float output value at InVal.");
        Add("InterpCurvePointFloat", "ArriveTangent", "Incoming curve slope entering this keyframe.");
        Add("InterpCurvePointFloat", "LeaveTangent", "Outgoing curve slope leaving this keyframe.");
        Add("InterpCurvePointFloat", "InterpMode", "Interpolation mode between this key and the next (Linear, Constant/Step, CurveAuto, User, Break).");
        Add("InterpCurvePointVector", "InVal", "Input time (in seconds) of this 3D curve keyframe.");
        Add("InterpCurvePointVector", "OutVal", "3D vector value (X, Y, Z or Roll/Pitch/Yaw) at InVal.");
        Add("InterpCurvePointVector", "ArriveTangent", "Incoming 3D curve tangent entering this keyframe.");
        Add("InterpCurvePointVector", "LeaveTangent", "Outgoing 3D curve tangent leaving this keyframe.");
        Add("InterpCurvePointVector", "InterpMode", "Interpolation mode between this key and the next (Linear, Constant/Step, CurveAuto, User, Break).");

        // ── BioConversation & Dialogue Structs ───────────────────────────────────────────
        Add("BioConversation", "m_StartingList", "Entry indices into m_EntryList tested in order to pick the opening node when this conversation starts.");
        Add("BioConversation", "m_EntryList", "All NPC / non-wheel dialogue nodes in this conversation.");
        Add("BioConversation", "m_ReplyList", "All player reply/choice nodes referenced by entries in m_EntryList.");
        Add("BioConversation", "m_aSpeakerList", "Speaker tags used by nSpeakerIndex / nListenerIndex (index -1 = Player, -2 = Owner, 0+ = this list).");
        Add("BioConversation", "MatineeSequence", "Kismet Sequence holding the InterpData cutscene nodes (one per ExportID) for this conversation.");
        Add("BioConversation", "m_aMaleFaceSets", "FaceFXAnimSets used for male-voiced lines in this conversation.");
        Add("BioConversation", "m_aFemaleFaceSets", "FaceFXAnimSets used for female-voiced lines in this conversation.");
        Add("BioDialogEntryNode", "ReplyListNew", "Player replies or auto-continue links available after this entry finishes.");
        Add("BioDialogEntryNode", "aSpeakerList", "Optional per-entry speaker index overrides.");
        Add("BioDialogEntryNode", "nSpeakerIndex", "Index of the speaking actor (-1 = Player, -2 = Owner, 0+ = index into BioConversation.m_aSpeakerList).");
        Add("BioDialogEntryNode", "nListenerIndex", "Index of the listening actor (-1 = Player, -2 = Owner, 0+ = index into BioConversation.m_aSpeakerList).");
        Add("BioDialogEntryNode", "srText", "TLK StringRef ID for the spoken dialogue line and its matching VO/FaceFX audio.");
        Add("BioDialogEntryNode", "nExportID", "Numeric ID matching this dialogue node to its SeqEvent_ConvNode / InterpData cutscene in MatineeSequence.");
        Add("BioDialogEntryNode", "nConditionalFunc", "Plot conditional ID checked before this node can run (-1 = none).");
        Add("BioDialogEntryNode", "nConditionalParam", "Parameter or bool ID passed to nConditionalFunc (or plot bool index when bFireConditional is false).");
        Add("BioDialogEntryNode", "nStateTransition", "Plot transition ID executed when this node plays (-1 = none).");
        Add("BioDialogEntryNode", "nStateTransitionParam", "Parameter passed to nStateTransition.");
        Add("BioDialogEntryNode", "bFireConditional", "When true, evaluates nConditionalFunc as a conditional function; when false, checks plot bool nConditionalParam directly.");
        Add("BioDialogEntryNode", "bSkippable", "Allows the player to skip this dialogue line.");
        Add("BioDialogEntryNode", "bAmbient", "Plays this line as ambient/bark speech without locking the player into a full conversation camera.");
        Add("BioDialogEntryNode", "bNonTextLine", "Marks a silent/action-only node with no spoken text.");
        Add("BioDialogEntryNode", "bAlwaysHideSubtitle", "Suppresses subtitle display for this line even when subtitles are enabled.");
        Add("BioDialogReplyNode", "srText", "TLK StringRef ID for the full spoken reply line.");
        Add("BioDialogReplyNode", "srParaphrase", "TLK StringRef ID for the short text shown on the dialogue wheel.");
        Add("BioDialogReplyNode", "EntryList", "Indices into m_EntryList evaluated after the player picks this reply.");
        Add("BioDialogReplyNode", "nExportID", "Numeric ID matching this reply node to its InterpData cutscene in MatineeSequence.");
        Add("BioDialogReplyListDetails", "nIndex", "Index into BioConversation.m_ReplyList for this reply option.");
        Add("BioDialogReplyListDetails", "Category", "Dialogue wheel slot/alignment (Default, Paragon/Charm, Renegade/Intimidate, Investigate, etc.).");
        Add("BioDialogReplyListDetails", "srParaphrase", "Optional TLK StringRef overriding the reply node's wheel paraphrase text.");

        // ── Kismet / Sequence ────────────────────────────────────────────────────────────
        Add("SequenceObject", "ParentSequence", "Parent Sequence export containing this Kismet node.");
        Add("SequenceObject", "ObjPosX", "Horizontal position of this node in the Kismet Sequence Editor canvas.");
        Add("SequenceObject", "ObjPosY", "Vertical position of this node in the Kismet Sequence Editor canvas.");
        Add("SequenceObject", "ObjComment", "Author comment displayed above this node in the Sequence Editor.");
        Add("SequenceOp", "InputLinks", "Incoming execution impulse pins on this Kismet node.");
        Add("SequenceOp", "OutputLinks", "Outgoing execution links fired to downstream Kismet nodes.");
        Add("SequenceOp", "VariableLinks", "Data/object variable pins connected to this Kismet node.");
        Add("SequenceOp", "EventLinks", "Event pins attached to this Kismet node.");
        Add("SeqAct_Interp", "PlayRate", "Playback speed multiplier for the linked InterpData Matinee.");
        Add("SeqAct_Interp", "bLooping", "Repeats the Matinee continuously until stopped.");
        Add("SeqAct_Interp", "bRewindOnPlay", "Resets the Matinee to time 0 each time Play is triggered.");
        Add("SeqAct_Interp", "bClientSideOnly", "Runs this Matinee purely client-side without replicating state.");

        // ── Actor / Components / Meshes / Lights / Materials / Textures / Anim ───────────
        Add("Actor", "Location", "World-space position (X, Y, Z) of this actor in Unreal units (100 ≈ 1 meter).");
        Add("Actor", "Rotation", "World-space orientation (Pitch, Yaw, Roll) of this actor.");
        Add("Actor", "DrawScale", "Uniform scale multiplier applied to this actor (1.0 = authored size).");
        Add("Actor", "DrawScale3D", "Per-axis scale multiplier (X, Y, Z) applied on top of DrawScale.");
        Add("Actor", "Tag", "Identifier name used by Kismet, Matinee (m_nmFindActor), and scripts to locate this actor.");
        Add("Actor", "bHidden", "Hides this actor from rendering in-game when true.");
        Add("Actor", "bCollideActors", "Enables collision tests between this actor and other actors.");
        Add("Actor", "bBlockActors", "Prevents other colliding actors from passing through this actor.");
        Add("Actor", "bStatic", "Marks this actor as immovable so the engine can optimize lighting and physics.");
        Add("Actor", "CollisionComponent", "Primary PrimitiveComponent providing this actor's collision bounds.");
        Add("Actor", "Components", "All ActorComponents (meshes, lights, collision, audio) attached to this actor.");
        Add("Actor", "Base", "Another actor this actor is attached/parented to.");
        Add("Actor", "BaseBoneName", "Skeletal bone name on Base to attach to when mounted on a skeletal mesh.");
        Add("CameraActor", "FOVAngle", "Horizontal field of view in degrees (higher = wider lens, lower = zoomed-in telephoto).");
        Add("CameraActor", "AspectRatio", "Target width/height ratio used when bConstrainAspectRatio is true.");
        Add("CameraActor", "bConstrainAspectRatio", "Letterboxes/pillarboxes the viewport to match AspectRatio.");
        Add("PrimitiveComponent", "HiddenGame", "Hides this component in-game while leaving it visible in editors.");
        Add("PrimitiveComponent", "CastShadow", "Allows this component to cast shadows.");
        Add("PrimitiveComponent", "bCastDynamicShadow", "Allows this component to cast real-time dynamic shadows.");
        Add("PrimitiveComponent", "bAcceptsLights", "Allows scene lights to illuminate this component.");
        Add("PrimitiveComponent", "bAcceptsDynamicLights", "Allows dynamic (non-baked) lights to illuminate this component.");
        Add("PrimitiveComponent", "LightingChannels", "Bitmask controlling which light channels illuminate this component.");
        Add("PrimitiveComponent", "Translation", "Local position offset (X, Y, Z) relative to the owning actor.");
        Add("PrimitiveComponent", "Rotation", "Local rotation offset (Pitch, Yaw, Roll) relative to the owning actor.");
        Add("PrimitiveComponent", "Scale", "Uniform local scale multiplier for this component.");
        Add("PrimitiveComponent", "Scale3D", "Per-axis local scale multiplier (X, Y, Z) for this component.");
        Add("PrimitiveComponent", "MaxDrawDistance", "Maximum distance (in Unreal units) at which this component renders (0 = unlimited).");
        Add("MeshComponent", "Materials", "Per-slot material overrides applied to this mesh (index matches the mesh's material slot; None uses the mesh default).");
        Add("StaticMeshComponent", "StaticMesh", "StaticMesh asset rendered by this component.");
        Add("StaticMeshComponent", "bOverrideLightMapRes", "Uses OverriddenLightMapRes instead of the StaticMesh's default lightmap resolution.");
        Add("StaticMeshComponent", "OverriddenLightMapRes", "Custom lightmap resolution (in pixels) used when bOverrideLightMapRes is true.");
        Add("SkeletalMeshComponent", "SkeletalMesh", "SkeletalMesh asset rendered and animated by this component.");
        Add("SkeletalMeshComponent", "AnimSets", "AnimSets searched when playing named AnimSequences on this skeletal mesh.");
        Add("SkeletalMeshComponent", "AnimTreeTemplate", "AnimTree asset defining the blend graph and bone controllers for this mesh.");
        Add("SkeletalMeshComponent", "PhysicsAsset", "Ragdoll / collision PhysicsAsset bound to this skeletal mesh.");
        Add("SkeletalMeshComponent", "ParentAnimComponent", "Master SkeletalMeshComponent whose bone transforms this component copies (used for armor/hair/attachments).");
        Add("SkeletalMeshComponent", "MorphSets", "MorphTargetSets providing facial or body morph targets for this skeletal mesh.");
        Add("SkeletalMeshComponent", "ForcedLodModel", "Forces a specific LOD level (0 = automatic, 1 = LOD0, 2 = LOD1, ...).");
        Add("LightComponent", "Brightness", "Intensity multiplier of this light.");
        Add("LightComponent", "LightColor", "RGB color tint emitted by this light.");
        Add("LightComponent", "bEnabled", "Turns this light on or off.");
        Add("LightComponent", "CastShadows", "Enables shadow casting for this light.");
        Add("LightComponent", "CastStaticShadows", "Includes this light in baked static shadows/lightmaps.");
        Add("LightComponent", "CastDynamicShadows", "Allows this light to cast real-time dynamic shadows on movable actors.");
        Add("LightComponent", "LightingChannels", "Bitmask selecting which objects receive illumination from this light.");
        Add("PointLightComponent", "Radius", "Maximum falloff distance (in Unreal units) reached by this light.");
        Add("PointLightComponent", "FalloffExponent", "Controls how sharply light intensity drops off toward Radius.");
        Add("SpotLightComponent", "InnerConeAngle", "Full-brightness inner cone half-angle (in degrees).");
        Add("SpotLightComponent", "OuterConeAngle", "Outer falloff cone half-angle (in degrees) where light fades to zero.");
        Add("ParticleSystemComponent", "Template", "ParticleSystem asset spawned by this component.");
        Add("ParticleSystemComponent", "bAutoActivate", "Automatically starts emitting particles when the component initializes.");

        // ── Materials & Textures ─────────────────────────────────────────────────────────
        Add("MaterialInstance", "Parent", "Base Material or parent MaterialInstance that this instance inherits shader logic and default parameters from.");
        Add("MaterialInstance", "ScalarParameterValues", "Named float parameter overrides (such as roughness, emissive strength, or blend factors).");
        Add("MaterialInstance", "VectorParameterValues", "Named RGBA color/vector parameter overrides (such as tints and emissive colors).");
        Add("MaterialInstance", "TextureParameterValues", "Named Texture2D/TextureCube parameter overrides (diffuse, normal, spec, mask maps).");
        Add("ScalarParameterValue", "ParameterName", "Exact FName of the scalar parameter defined in the parent material.");
        Add("ScalarParameterValue", "ParameterValue", "Float value overriding ParameterName.");
        Add("VectorParameterValue", "ParameterName", "Exact FName of the vector/color parameter defined in the parent material.");
        Add("VectorParameterValue", "ParameterValue", "Linear RGBA color/vector overriding ParameterName.");
        Add("TextureParameterValue", "ParameterName", "Exact FName of the texture parameter defined in the parent material.");
        Add("TextureParameterValue", "ParameterValue", "Texture asset overriding ParameterName.");
        Add("Material", "BlendMode", "How this material composites over the background (Opaque, Masked, Translucent, Additive, Modulate).");
        Add("Material", "LightingModel", "Shading model used for this material (Phong, Unlit, Custom, etc.).");
        Add("Material", "TwoSided", "Renders both front and back faces of triangles instead of backface-culling.");
        Add("Texture", "LODGroup", "Texture group controlling mip bias, streaming budget, and engine quality settings.");
        Add("Texture", "SRGB", "Treats texture data as sRGB gamma-encoded color (True for diffuse/albedo, False for normal/mask/linear maps).");
        Add("Texture", "CompressionSettings", "Compression profile (Default/DXT, Normalmap, Grayscale, UI/Uncompressed, etc.).");
        Add("Texture", "NeverStream", "Forces all mip levels to stay loaded in memory rather than streaming from a TFC.");
        Add("Texture2D", "SizeX", "Full-resolution width of the texture in pixels.");
        Add("Texture2D", "SizeY", "Full-resolution height of the texture in pixels.");
        Add("Texture2D", "Format", "GPU pixel/block compression format (PF_DXT1, PF_DXT5, PF_BC7, PF_A8R8G8B8, PF_NormalMap_HQ, etc.).");
        Add("Texture2D", "TextureFileCacheName", "Name of the external .tfc file storing streamed high-resolution mips (None if stored inside the PCC).");
        Add("Texture2D", "TFCFileGuid", "GUID identifying the specific TFC file build that owns this texture's streamed mips.");
        Add("Texture2D", "AddressX", "Horizontal UV wrapping mode (Wrap, Clamp, or Mirror).");
        Add("Texture2D", "AddressY", "Vertical UV wrapping mode (Wrap, Clamp, or Mirror).");

        // ── Animations & Morphs ──────────────────────────────────────────────────────────
        Add("AnimSequence", "SequenceName", "FName used by gesture tracks, AnimTrees, and scripts to look up this animation inside its AnimSet.");
        Add("AnimSequence", "SequenceLength", "Total playback duration of this animation clip in seconds.");
        Add("AnimSequence", "NumFrames", "Number of sampled animation frames stored in this sequence.");
        Add("AnimSequence", "RateScale", "Default playback speed multiplier baked into this AnimSequence (1.0 = normal).");
        Add("AnimSequence", "Notifies", "Timed AnimNotify events (footsteps, VFX, sounds, script callbacks) fired during playback.");
        Add("AnimSequence", "bNoLoopingInterpolation", "Disables blending between the last frame and first frame when looping.");
        Add("AnimSet", "TrackBoneNames", "Ordered list of skeleton bone names driven by the AnimSequences in this AnimSet.");
        Add("AnimSet", "Sequences", "All AnimSequence exports belonging to this AnimSet.");
        Add("AnimSet", "bAnimRotationOnly", "Applies only bone rotations (ignoring bone translations) so animations retarget cleanly across different proportions.");
        Add("AnimObject", "CategoryName", "Editor category grouping this AnimTree node.");
        Add("AnimObject", "NodePosX", "Horizontal position of this node in the AnimTree Editor graph.");
        Add("AnimObject", "NodePosY", "Vertical position of this node in the AnimTree Editor graph.");
        Add("AnimNode", "NodeName", "FName used by UnrealScript and AnimTree lookups to find and drive this animation node at runtime.");
        Add("AnimNode", "bSkipTickWhenZeroWeight", "Skips ticking this node and its subtree while its blend weight is 0.");
        Add("AnimNode", "bRelevant", "Runtime flag indicating whether this animation node currently contributes non-zero weight.");
        Add("AnimNode", "bJustBecameRelevant", "Runtime flag set on the frame this animation node transitions from 0 weight to active.");
        Add("AnimNode", "NodeTotalWeight", "Current cumulative blend weight (0.0–1.0) of this node in the AnimTree.");
        Add("AnimNode", "SkelComponent", "Owning SkeletalMeshComponent currently evaluating this AnimNode.");
        Add("AnimNode", "ParentNodes", "Parent blend nodes in the AnimTree that consume this node's output.");
        Add("AnimNodeBlendBase", "Children", "Child input branches blended together by this AnimNode.");
        Add("AnimNodeBlendBase", "bFixNumChildren", "Prevents adding or removing child inputs on this blend node in the editor.");
        Add("AnimNodeBlendBase", "BlendType", "Blending formula (linear vs. cubic/ease) used when transitioning weights between Children.");
        Add("AnimTree", "AnimGroups", "Synchronization groups that keep related AnimNodeSequences phase-aligned (such as walk/run cycles).");
        Add("AnimTree", "bUseSavedPose", "Uses the cached SavedPose bone transforms instead of re-evaluating the AnimTree.");
        Add("AnimTree", "ComposePostPassBoneNames", "Bone names composed in a post-pass after the main skeleton evaluation.");
        Add("AnimTree", "RootMorphNodes", "Root MorphNodeBase branches driving facial or body morph target weights on this AnimTree.");
        Add("AnimTree", "SavedPose", "Cached local-space bone transforms used when bUseSavedPose is enabled.");
        Add("AnimTree", "SkelControlLists", "Lists of SkelControl chains attached to specific bones (IK, look-at, recoil, procedural offsets).");
        Add("AnimTree", "PrioritizedSkelBranches", "Bone branches prioritized for animation updates under LOD/performance throttling.");
        Add("AnimTree", "PreviewMeshList", "SkeletalMeshes shown when previewing this AnimTree in UnrealEd (editor-only).");
        Add("AnimTree", "PreviewAnimSets", "AnimSets loaded when previewing this AnimTree in UnrealEd (editor-only).");
        Add("BioMorphFace", "m_oBaseHead", "Base SkeletalMesh head that this morph deforms.");
        Add("BioMorphFace", "m_oHairMesh", "Hair SkeletalMesh attached to this morphed head.");
        Add("BioMorphFace", "m_aAccessoryMeshes", "Additional accessory SkeletalMeshes (glasses, visors, etc.) attached to this morph.");
        Add("BioMorphFace", "m_aMorphFeatures", "Weighted morph target sliders shaping this character's face.");
        Add("BioMorphFace", "m_aOffsetBones", "Per-bone position offsets fine-tuning facial bone placement.");
        Add("BioMorphFace", "m_oMaterialOverrides", "Material parameter overrides (skin tone, eye color, makeup, hair tint, textures) for this morph.");

        // ── Core Struct Fields ───────────────────────────────────────────────────────────
        Add("Vector", "X", "X coordinate (forward/east axis in Unreal units; 100 ≈ 1 meter).");
        Add("Vector", "Y", "Y coordinate (right/south axis in Unreal units; 100 ≈ 1 meter).");
        Add("Vector", "Z", "Z coordinate (up axis in Unreal units; 100 ≈ 1 meter).");
        Add("Vector2D", "X", "Horizontal (X / U) component.");
        Add("Vector2D", "Y", "Vertical (Y / V) component.");
        Add("Rotator", "Pitch", "Up/down tilt around the Y axis (stored in Unreal rotation units: 65536 = 360°; edited in degrees here).");
        Add("Rotator", "Yaw", "Left/right turn around the vertical Z axis (stored in Unreal rotation units: 65536 = 360°; edited in degrees here).");
        Add("Rotator", "Roll", "Side-to-side bank around the forward X axis (stored in Unreal rotation units: 65536 = 360°; edited in degrees here).");
        Add("Color", "R", "Red channel (0–255).");
        Add("Color", "G", "Green channel (0–255).");
        Add("Color", "B", "Blue channel (0–255).");
        Add("Color", "A", "Alpha / opacity channel (0 = transparent, 255 = opaque).");
        Add("LinearColor", "R", "Linear red channel (typically 0.0–1.0; >1.0 for HDR/emissive).");
        Add("LinearColor", "G", "Linear green channel (typically 0.0–1.0; >1.0 for HDR/emissive).");
        Add("LinearColor", "B", "Linear blue channel (typically 0.0–1.0; >1.0 for HDR/emissive).");
        Add("LinearColor", "A", "Alpha / opacity channel (0.0 = transparent, 1.0 = opaque).");
        Add("Guid", "A", "First 32-bit block of this 128-bit GUID.");
        Add("Guid", "B", "Second 32-bit block of this 128-bit GUID.");
        Add("Guid", "C", "Third 32-bit block of this 128-bit GUID.");
        Add("Guid", "D", "Fourth 32-bit block of this 128-bit GUID.");

        return d;
    }

    private static Dictionary<string, CuratedEntry> BuildCuratedCommon()
    {
        var d = new Dictionary<string, CuratedEntry>(IgnoreCase);

        void Add(string prop, string summary, string description = null) =>
            d[prop] = new CuratedEntry(summary, description ?? summary);

        Add("m_nStrRefID", "TLK StringRef ID referencing localized text (and associated voice-over/FaceFX where applicable).");
        Add("srName", "TLK StringRef ID for this item or object's localized display name.");
        Add("srDescription", "TLK StringRef ID for this item or object's localized description.");
        Add("m_sMovieName", "Bink movie filename (without extension) played from the Movies folder.");
        Add("ExpressionGUID", "Unique GUID linking this parameter override back to its expression node in the parent material.");
        Add("m_aSFXSharedAnimSets", "Shared BioDynamicAnimSets loaded with this sequence so gesture/animation tracks can resolve dynamic animations.");
        Add("m_aBioDynAnimSets", "Shared BioDynamicAnimSets loaded with this sequence (ME1/LE1) so gesture/animation tracks can resolve dynamic animations.");
        Add("bEnabled", "Enables or disables this feature, light, event, or component.");
        Add("bHidden", "Hides this object from rendering in-game when true.");
        Add("bActive", "Indicates or controls whether this object or operation is currently active.");
        Add("fTime", "Timestamp in seconds.");
        Add("fWeight", "Blend weight / influence strength (typically 0.0–1.0).");
        Add("fBlendTime", "Transition blend duration in seconds.");
        Add("fDuration", "Duration in seconds.");
        Add("m_nmFindActor", "Actor tag used to bind this cutscene track or action to an actor in the scene.");
        Add("TrackTitle", "Display label for this track in Matinee / Interp Editor.");
        Add("LODGroup", "Texture/mesh LOD group controlling quality and streaming behavior.");
        Add("LightingChannels", "Bitmask selecting which lighting channels interact with this light or mesh.");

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
        button.ToolTip = info.Summary;
    }

    private void PropertyInfoButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: UPropertyTreeViewEntry node } button
            || node.Property is null or NoneProperty
            || PropertyInfo_Popup is null)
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
        PropertyInfo_TitleTextBlock.Text = info.Title;
        PropertyInfo_SubtitleTextBlock.Text = info.Subtitle;
        PropertyInfo_SubtitleTextBlock.Visibility = string.IsNullOrWhiteSpace(info.Subtitle)
            ? Visibility.Collapsed
            : Visibility.Visible;
        PropertyInfo_BodyTextBlock.Text = info.Description;
        PropertyInfo_Popup.PlacementTarget = button;
        _propertyInfoActiveButton = button;
        _propertyInfoLastClosedButton = null;
        PropertyInfo_Popup.IsOpen = true;
    }

    private void PropertyInfoCloseButton_Click(object sender, RoutedEventArgs e)
    {
        ClosePropertyInfoPopup();
        e.Handled = true;
    }

    private void PropertyInfo_Popup_Closed(object sender, EventArgs e)
    {
        _propertyInfoLastClosedButton = _propertyInfoActiveButton;
        _propertyInfoClosedAtUtc = DateTime.UtcNow;
        _propertyInfoActiveButton = null;
    }

    private void PropertyInfo_Popup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ClosePropertyInfoPopup();
            e.Handled = true;
        }
    }

    private void ClosePropertyInfoPopup()
    {
        if (PropertyInfo_Popup is not null)
        {
            PropertyInfo_Popup.IsOpen = false;
            PropertyInfo_Popup.PlacementTarget = null;
        }
        _propertyInfoActiveButton = null;
        _propertyInfoLastClosedButton = null;
    }
}
