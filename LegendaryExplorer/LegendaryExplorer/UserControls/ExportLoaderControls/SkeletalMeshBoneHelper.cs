using System;
using System.Collections.Generic;
using System.Linq;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

/// <summary>
/// Resolves the owning SkeletalMesh (or BioSocketSupermodel) and its RefSkeleton bone names for
/// mesh-bound bone name properties in Interpreter and Meshplorer.
/// </summary>
public static class SkeletalMeshBoneHelper
{
    private static readonly HashSet<string> SkeletalMeshBoneArrayPropertyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "PerPolyCollisionBones",
        "AddToParentPerPolyCollisionBone",
        "ClothBones",
        "SoftBodyBones"
    };

    private static readonly HashSet<string> SkeletalMeshBoneStructTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "ClothSpecialBoneInfo",
        "SoftBodySpecialBoneInfo"
    };

    private static readonly HashSet<string> SkeletalMeshComponentBoneStructTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "BoneDrivenMaterialParameter",
        "BioActorAttach"
    };

    /// <summary>
    /// Returns true if <paramref name="node"/> represents a NameProperty that must reference a bone
    /// on an owning SkeletalMesh's RefSkeleton (as opposed to arbitrary names or socket names).
    /// </summary>
    public static bool IsMeshBoneNameProperty(UPropertyTreeViewEntry node)
    {
        if (node?.Property is not NameProperty nameProp || node.AttachedExport is not ExportEntry export)
        {
            return false;
        }

        string propName = nameProp.Name.Name;

        if (export.IsA("SkeletalMeshSocket"))
        {
            return propName.Equals("BoneName", StringComparison.OrdinalIgnoreCase);
        }

        if (export.IsA("SkeletalMesh"))
        {
            if (node.UPParent?.Property is ArrayProperty<NameProperty> arrayProp
                && SkeletalMeshBoneArrayPropertyNames.Contains(arrayProp.Name.Name))
            {
                return true;
            }

            if (propName.Equals("BoneName", StringComparison.OrdinalIgnoreCase)
                && node.UPParent?.Property is StructProperty structProp
                && SkeletalMeshBoneStructTypes.Contains(structProp.StructType))
            {
                return true;
            }

            return false;
        }

        if (export.IsA("RB_BodySetup"))
        {
            return propName.Equals("BoneName", StringComparison.OrdinalIgnoreCase);
        }

        if (export.IsA("RB_ConstraintSetup"))
        {
            return propName.Equals("ConstraintBone1", StringComparison.OrdinalIgnoreCase)
                   || propName.Equals("ConstraintBone2", StringComparison.OrdinalIgnoreCase);
        }

        if (export.IsA("SkeletalMeshComponent"))
        {
            if (propName.Equals("nmOverrideStartBoneName", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (propName.Equals("BoneName", StringComparison.OrdinalIgnoreCase)
                && node.UPParent?.Property is StructProperty structProp
                && SkeletalMeshComponentBoneStructTypes.Contains(structProp.StructType))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Finds the SkeletalMesh (or BioSocketSupermodel) export that owns the skeleton referenced by
    /// <paramref name="export"/>, or null if none can be resolved in the same package.
    /// </summary>
    public static ExportEntry TryFindOwningSkeletalMesh(ExportEntry export)
    {
        if (export?.FileRef is not IMEPackage package)
        {
            return null;
        }

        if (export.IsA("SkeletalMesh"))
        {
            return export;
        }

        if (export.IsA("SkeletalMeshSocket"))
        {
            if (export.Parent is ExportEntry parentExport && parentExport.IsA("SkeletalMesh"))
            {
                return parentExport;
            }

            foreach (ExportEntry candidate in package.Exports)
            {
                if (!candidate.IsA("SkeletalMesh"))
                {
                    continue;
                }

                ArrayProperty<ObjectProperty> sockets = candidate.GetProperty<ArrayProperty<ObjectProperty>>("Sockets");
                if (sockets is not null && sockets.Any(prop => prop.Value == export.UIndex))
                {
                    return candidate;
                }
            }

            return null;
        }

        if (export.IsA("RB_BodySetup") || export.IsA("RB_ConstraintSetup"))
        {
            if (export.Parent is ExportEntry physicsAsset && physicsAsset.IsA("PhysicsAsset"))
            {
                int meshUIndex = physicsAsset.GetProperty<ObjectProperty>("DefaultSkelMesh")?.Value ?? 0;
                if (package.TryGetUExport(meshUIndex, out ExportEntry skelMesh) && skelMesh.IsA("SkeletalMesh"))
                {
                    return skelMesh;
                }
            }

            return null;
        }

        if (export.IsA("SkeletalMeshComponent"))
        {
            int meshUIndex = export.GetProperty<ObjectProperty>("SkeletalMesh")?.Value ?? 0;
            if (package.TryGetUExport(meshUIndex, out ExportEntry skelMesh) && skelMesh.IsA("SkeletalMesh"))
            {
                return skelMesh;
            }
        }

        return null;
    }

    /// <summary>
    /// Extracts the distinct RefSkeleton bone names of <paramref name="skeletalMeshExport"/> in
    /// skeleton order.
    /// </summary>
    public static IReadOnlyList<NameReference> GetBoneNames(ExportEntry skeletalMeshExport)
    {
        if (skeletalMeshExport is null || !skeletalMeshExport.IsA("SkeletalMesh"))
        {
            return [];
        }

        try
        {
            SkeletalMesh mesh = ObjectBinary.From<SkeletalMesh>(skeletalMeshExport);
            return GetBoneNames(mesh);
        }
        catch
        {
            return [];
        }
    }

    /// <summary>
    /// Extracts the distinct RefSkeleton bone names from a parsed <see cref="SkeletalMesh"/> in
    /// skeleton order.
    /// </summary>
    public static IReadOnlyList<NameReference> GetBoneNames(SkeletalMesh mesh)
    {
        if (mesh?.RefSkeleton is not { Length: > 0 } bones)
        {
            return [];
        }

        var seen = new HashSet<NameReference>();
        var result = new List<NameReference>(bones.Length);
        foreach (MeshBone bone in bones)
        {
            if (string.IsNullOrWhiteSpace(bone.Name.Name))
            {
                continue;
            }

            if (seen.Add(bone.Name))
            {
                result.Add(bone.Name);
            }
        }

        return result;
    }
}
