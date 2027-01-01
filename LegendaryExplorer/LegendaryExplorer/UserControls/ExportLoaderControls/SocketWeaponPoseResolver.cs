using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.Animation;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

/// <summary>
/// Pre-initialized weapon pose players (Normal / Holstered) resolved for an attached weapon SkeletalMesh.
/// Both players are self-contained after construction and do not keep external animation packages open.
/// </summary>
public sealed class ResolvedWeaponPoses
{
    public bool IsWeaponMesh { get; init; }
    public AnimSequencePlayer NormalPosePlayer { get; init; }
    public AnimSequencePlayer HolsteredPosePlayer { get; init; }
    public float HolsteredPoseTime { get; init; }
    public string HolsteredSequenceName { get; init; }

    public bool HasHolsteredPose => HolsteredPosePlayer is not null;
}

/// <summary>
/// Finds Normal (<c>BasePose</c>) and Holstered (<c>WPN_Collapsed</c> / <c>WPN_Collapse</c>) animation
/// poses for Mass Effect weapon skeletal meshes so socket attachment previews can toggle between deployed
/// and holstered weapon shapes.
/// </summary>
public static class SocketWeaponPoseResolver
{
    public static bool IsLikelyWeaponMesh(ExportEntry meshExport)
    {
        if (meshExport is null || !meshExport.IsA("SkeletalMesh"))
        {
            return false;
        }

        string name = meshExport.ObjectName.Instanced;
        string fullPath = meshExport.InstancedFullPath;
        if (name.Contains("WPN_", StringComparison.OrdinalIgnoreCase)
            || fullPath.Contains("WPN_", StringComparison.OrdinalIgnoreCase)
            || fullPath.Contains("Weapon", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (meshExport.FileRef is IMEPackage package)
        {
            string fileName = Path.GetFileName(package.FilePath ?? string.Empty);
            if (fileName.Contains("Weapon", StringComparison.OrdinalIgnoreCase)
                || fileName.Contains("WPN", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (package.Exports.Any(e => e.ClassName.Contains("SFXWeapon", StringComparison.OrdinalIgnoreCase)
                                         || e.ClassName.Contains("BioWeapon", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    public static ResolvedWeaponPoses ResolveWeaponPoses(
        ExportEntry meshExport,
        SkeletalMesh skm,
        IEnumerable<string> fallbackPackagePaths = null)
    {
        if (meshExport is null || skm?.RefSkeleton is not { Length: > 0 })
        {
            return new ResolvedWeaponPoses { IsWeaponMesh = false };
        }

        bool isWeapon = IsLikelyWeaponMesh(meshExport);

        // Pass 1 & 2: look inside the mesh's own package first.
        if (TryResolveFromPackage(meshExport.FileRef, meshExport, skm, out ResolvedWeaponPoses resolved))
        {
            return new ResolvedWeaponPoses
            {
                IsWeaponMesh = true,
                NormalPosePlayer = resolved.NormalPosePlayer,
                HolsteredPosePlayer = resolved.HolsteredPosePlayer,
                HolsteredPoseTime = resolved.HolsteredPoseTime,
                HolsteredSequenceName = resolved.HolsteredSequenceName
            };
        }

        // Pass 3: if this is a weapon mesh loaded from a package without weapon animations
        // (for example, a level or character PCC), check fallback weapon packages (e.g. SFXWeapon_*.pcc).
        if (isWeapon && fallbackPackagePaths is not null)
        {
            foreach (string candidatePath in fallbackPackagePaths
                         .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (string.Equals(candidatePath, meshExport.FileRef?.FilePath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    using IMEPackage altPackage = MEPackageHandler.OpenMEPackage(candidatePath);
                    if (TryResolveFromPackage(altPackage, meshExport, skm, out ResolvedWeaponPoses altResolved))
                    {
                        return new ResolvedWeaponPoses
                        {
                            IsWeaponMesh = true,
                            NormalPosePlayer = altResolved.NormalPosePlayer,
                            HolsteredPosePlayer = altResolved.HolsteredPosePlayer,
                            HolsteredPoseTime = altResolved.HolsteredPoseTime,
                            HolsteredSequenceName = altResolved.HolsteredSequenceName
                        };
                    }
                }
                catch
                {
                    // Ignore unreadable fallback packages and continue searching.
                }
            }
        }

        return new ResolvedWeaponPoses { IsWeaponMesh = isWeapon };
    }

    private static bool TryResolveFromPackage(
        IMEPackage package,
        ExportEntry targetMeshExport,
        SkeletalMesh skm,
        out ResolvedWeaponPoses resolved)
    {
        resolved = null;
        if (package is null)
        {
            return false;
        }

        var boneNames = new HashSet<string>(
            skm.RefSkeleton.Select(b => b.Name.Instanced).Where(n => !string.IsNullOrWhiteSpace(n)),
            StringComparer.OrdinalIgnoreCase);

        // 1. Prefer AnimSets explicitly linked by a SkeletalMeshComponent referencing this mesh.
        List<ExportEntry> linkedSequences = FindSequencesViaSkeletalMeshComponents(package, targetMeshExport);
        if (TryBuildPosesFromSequences(package, skm, linkedSequences, boneNames, requireBoneOverlap: false, out resolved))
        {
            return true;
        }

        // 2. Fall back to scanning all AnimSequences in the package that share bones with this skeleton.
        List<ExportEntry> allSequences = package.Exports
            .Where(e => e.ClassName.Equals("AnimSequence", StringComparison.OrdinalIgnoreCase))
            .ToList();
        return TryBuildPosesFromSequences(package, skm, allSequences, boneNames, requireBoneOverlap: true, out resolved);
    }

    private static List<ExportEntry> FindSequencesViaSkeletalMeshComponents(IMEPackage package, ExportEntry targetMeshExport)
    {
        var sequences = new List<ExportEntry>();
        var seen = new HashSet<int>();
        string targetIfp = targetMeshExport.InstancedFullPath;
        string targetName = targetMeshExport.ObjectName.Instanced;

        foreach (ExportEntry smc in package.Exports)
        {
            if (!smc.IsA("SkeletalMeshComponent"))
            {
                continue;
            }

            IEntry meshRef = smc.GetProperty<ObjectProperty>("SkeletalMesh")?.ResolveToEntry(package);
            if (meshRef is null)
            {
                continue;
            }

            bool matches = (ReferenceEquals(package, targetMeshExport.FileRef) && meshRef.UIndex == targetMeshExport.UIndex)
                           || meshRef.InstancedFullPath.Equals(targetIfp, StringComparison.OrdinalIgnoreCase)
                           || meshRef.ObjectName.Instanced.Equals(targetName, StringComparison.OrdinalIgnoreCase);
            if (!matches)
            {
                continue;
            }

            ArrayProperty<ObjectProperty> animSets = smc.GetProperty<ArrayProperty<ObjectProperty>>("AnimSets");
            if (animSets is null)
            {
                continue;
            }

            foreach (ObjectProperty animSetProp in animSets)
            {
                if (!package.TryGetUExport(animSetProp.Value, out ExportEntry animSetExport))
                {
                    continue;
                }

                ArrayProperty<ObjectProperty> seqProps = animSetExport.GetProperty<ArrayProperty<ObjectProperty>>("Sequences");
                if (seqProps is null)
                {
                    continue;
                }

                foreach (ObjectProperty seqProp in seqProps)
                {
                    if (seen.Add(seqProp.Value)
                        && package.TryGetUExport(seqProp.Value, out ExportEntry seqExport)
                        && seqExport.ClassName.Equals("AnimSequence", StringComparison.OrdinalIgnoreCase))
                    {
                        sequences.Add(seqExport);
                    }
                }
            }
        }

        return sequences;
    }

    private static bool TryBuildPosesFromSequences(
        IMEPackage package,
        SkeletalMesh skm,
        List<ExportEntry> candidates,
        HashSet<string> meshBoneNames,
        bool requireBoneOverlap,
        out ResolvedWeaponPoses resolved)
    {
        resolved = null;
        if (candidates.Count == 0)
        {
            return false;
        }

        ExportEntry bestHolster = null;
        int bestHolsterScore = int.MaxValue;
        bool bestHolsterUseEndFrame = false;
        string bestHolsterName = null;
        ExportEntry bestNormal = null;

        foreach (ExportEntry seqExport in candidates)
        {
            string seqName = seqExport.GetProperty<NameProperty>("SequenceName")?.Value.Instanced
                             ?? seqExport.ObjectName.Instanced;
            if (string.IsNullOrWhiteSpace(seqName))
            {
                continue;
            }

            if (requireBoneOverlap && !HasCompatibleWeaponBones(package, seqExport, meshBoneNames))
            {
                continue;
            }

            if (TryScoreHolsteredSequenceName(seqName, out int score, out bool useEndFrame))
            {
                if (score < bestHolsterScore)
                {
                    bestHolsterScore = score;
                    bestHolster = seqExport;
                    bestHolsterUseEndFrame = useEndFrame;
                    bestHolsterName = seqName;
                }
            }
            else if (bestNormal is null && seqName.Equals("BasePose", StringComparison.OrdinalIgnoreCase))
            {
                bestNormal = seqExport;
            }
        }

        if (bestHolster is null)
        {
            return false;
        }

        // If BasePose wasn't in the same pass, prefer one from the same BioAnimSetData/parent as bestHolster.
        if (bestNormal is null)
        {
            int holsterDataUIndex = bestHolster.GetProperty<ObjectProperty>("m_pBioAnimSetData")?.Value ?? 0;
            bestNormal = candidates.FirstOrDefault(seq =>
                (seq.GetProperty<NameProperty>("SequenceName")?.Value.Instanced ?? string.Empty)
                    .Equals("BasePose", StringComparison.OrdinalIgnoreCase)
                && (holsterDataUIndex == 0 || (seq.GetProperty<ObjectProperty>("m_pBioAnimSetData")?.Value ?? 0) == holsterDataUIndex));
        }

        using var cache = new PackageCache();
        AnimSequencePlayer holsterPlayer = BuildPreparedPlayer(skm, bestHolster, cache, out float holsterDuration);
        if (holsterPlayer is null)
        {
            return false;
        }

        float holsterTime = bestHolsterUseEndFrame ? holsterDuration : 0f;
        holsterPlayer.CurrentTime = holsterTime;
        holsterPlayer.ComputeSkinningMatrices();

        AnimSequencePlayer normalPlayer = null;
        if (bestNormal is not null)
        {
            normalPlayer = BuildPreparedPlayer(skm, bestNormal, cache, out _);
            if (normalPlayer is not null)
            {
                normalPlayer.CurrentTime = 0f;
                normalPlayer.ComputeSkinningMatrices();
            }
        }

        resolved = new ResolvedWeaponPoses
        {
            IsWeaponMesh = true,
            NormalPosePlayer = normalPlayer,
            HolsteredPosePlayer = holsterPlayer,
            HolsteredPoseTime = holsterTime,
            HolsteredSequenceName = bestHolsterName
        };
        return true;
    }

    private static bool TryScoreHolsteredSequenceName(string seqName, out int score, out bool useEndFrame)
    {
        if (seqName.Equals("WPN_Collapsed", StringComparison.OrdinalIgnoreCase))
        {
            score = 0;
            useEndFrame = false;
            return true;
        }

        if (seqName.Contains("Collapsed", StringComparison.OrdinalIgnoreCase)
            || seqName.Contains("Holstered", StringComparison.OrdinalIgnoreCase)
            || seqName.Contains("Stowed", StringComparison.OrdinalIgnoreCase))
        {
            score = 1;
            useEndFrame = false;
            return true;
        }

        if (seqName.Equals("WPN_Collapse", StringComparison.OrdinalIgnoreCase))
        {
            score = 2;
            useEndFrame = true;
            return true;
        }

        if (seqName.Contains("Collapse", StringComparison.OrdinalIgnoreCase)
            || seqName.Contains("Holster", StringComparison.OrdinalIgnoreCase)
            || seqName.Contains("Fold", StringComparison.OrdinalIgnoreCase))
        {
            score = 3;
            useEndFrame = true;
            return true;
        }

        score = int.MaxValue;
        useEndFrame = false;
        return false;
    }

    private static bool HasCompatibleWeaponBones(IMEPackage package, ExportEntry seqExport, HashSet<string> meshBoneNames)
    {
        ArrayProperty<NameProperty> trackBones = null;
        int animSetDataUIndex = seqExport.GetProperty<ObjectProperty>("m_pBioAnimSetData")?.Value ?? 0;
        if (package.TryGetUExport(animSetDataUIndex, out ExportEntry animSetData))
        {
            trackBones = animSetData.GetProperty<ArrayProperty<NameProperty>>("TrackBoneNames");
        }
        else if (seqExport.Parent is ExportEntry parentExport)
        {
            trackBones = parentExport.GetProperty<ArrayProperty<NameProperty>>("TrackBoneNames");
        }

        if (trackBones is not { Count: > 0 })
        {
            return false;
        }

        int matches = 0;
        int nonRootMatches = 0;
        foreach (NameProperty trackBone in trackBones)
        {
            string name = trackBone.Value.Instanced;
            if (meshBoneNames.Contains(name))
            {
                matches++;
                if (!name.Equals("Root", StringComparison.OrdinalIgnoreCase))
                {
                    nonRootMatches++;
                }
            }
        }

        // Require at least one non-root bone match (or exact single-bone match) so we don't match
        // an unrelated weapon's collapse animation that only shares "Root".
        return nonRootMatches > 0 || (meshBoneNames.Count == 1 && matches == 1);
    }

    private static AnimSequencePlayer BuildPreparedPlayer(
        SkeletalMesh skm,
        ExportEntry seqExport,
        PackageCache cache,
        out float duration)
    {
        duration = 0f;
        try
        {
            AnimSequence seq = ObjectBinary.From<AnimSequence>(seqExport);
            var player = new AnimSequencePlayer(skm);
            player.SetAnimation(seq, cache, animationDataIsPrepared: seq.RawAnimationData is not null);
            player.IsLooping = false;
            duration = player.Duration;
            return player;
        }
        catch
        {
            return null;
        }
    }
}
