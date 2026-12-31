using System;
using System.Collections.Generic;
using System.Linq;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

/// <summary>
/// A single animation step in an <c>SFXAmbPerfGameData</c> pose-graph playback sequence.
/// </summary>
public readonly record struct AmbPerfStep(ExportEntry AnimExport, float BlendInTime);

/// <summary>
/// Resolves <c>AnimSequence</c> exports and walks the pose graph of a live <c>SFXAmbPerfGameData</c> export
/// without relying on a scanned Asset Database.
/// </summary>
public static class AmbPerfSequenceHelper
{
    private sealed class CaseInsensitivePairComparer : IEqualityComparer<(string SetName, string SeqName)>
    {
        public static readonly CaseInsensitivePairComparer Instance = new();

        public bool Equals((string SetName, string SeqName) x, (string SetName, string SeqName) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.SetName, y.SetName)
            && StringComparer.OrdinalIgnoreCase.Equals(x.SeqName, y.SeqName);

        public int GetHashCode((string SetName, string SeqName) obj) =>
            HashCode.Combine(
                obj.SetName is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(obj.SetName),
                obj.SeqName is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(obj.SeqName));
    }

    /// <summary>
    /// Builds a sequence of animation steps by walking the <c>SFXAmbPerfGameData</c> pose graph.
    /// Each step includes the live <c>AnimSequence</c> export to play and the blend time for transitioning into it.
    /// The sequence follows: pose idle -> transition anim -> dest pose idle -> transition -> ...
    /// </summary>
    public static List<AmbPerfStep> BuildStepSequence(ExportEntry ambPerfExport, PackageCache cache)
    {
        if (ambPerfExport == null)
        {
            return [];
        }

        (Dictionary<(string SetName, string SeqName), ExportEntry> primaryLookup,
         HashSet<ExportEntry> primaryAnimSetExports) =
            CollectPrimaryAnimSequences(ambPerfExport, cache);

        // Lazy package-level fallback: only scan and resolve AnimSets matching a missed setName,
        // avoiding opening dozens of external PCCs for unrelated AnimSets in large level packages.
        Dictionary<string, List<ExportEntry>> fallbackAnimSetsByName = null;
        HashSet<string> indexedFallbackSetNames = null;
        Dictionary<(string SetName, string SeqName), ExportEntry> packageFallbackLookup = null;

        bool TryLookup(string setName, string seqName, out ExportEntry export)
        {
            if (setName != null && seqName != null)
            {
                if (primaryLookup.TryGetValue((setName, seqName), out export))
                {
                    return true;
                }

                fallbackAnimSetsByName ??= IndexFallbackAnimSetExportsByName(ambPerfExport.FileRef, primaryAnimSetExports);
                indexedFallbackSetNames ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                packageFallbackLookup ??= new Dictionary<(string SetName, string SeqName), ExportEntry>(CaseInsensitivePairComparer.Instance);

                if (indexedFallbackSetNames.Add(setName)
                    && fallbackAnimSetsByName.TryGetValue(setName, out List<ExportEntry> matchingSets))
                {
                    foreach (ExportEntry animSet in matchingSets)
                    {
                        IndexAnimSetSequences(animSet, cache, packageFallbackLookup, overwriteExisting: false);
                    }
                }

                if (packageFallbackLookup.TryGetValue((setName, seqName), out export))
                {
                    return true;
                }
            }
            export = null;
            return false;
        }

        // Walk the pose graph starting from m_nStartPoseIndex
        var poses = ambPerfExport.GetProperty<ArrayProperty<StructProperty>>("m_aPoses");
        int startIdx = ambPerfExport.GetProperty<IntProperty>("m_nStartPoseIndex")?.Value ?? 0;
        var result = new List<AmbPerfStep>();

        if (poses == null || poses.Count == 0)
        {
            foreach (ExportEntry exp in primaryLookup.Values.Distinct())
            {
                result.Add(new AmbPerfStep(exp, 0f));
            }
            return result;
        }

        var visited = new HashSet<int>();
        int currentIdx = Math.Clamp(startIdx, 0, poses.Count - 1);
        bool isFirst = true;
        const float defaultIdleBlend = 0.25f;

        while (currentIdx >= 0 && currentIdx < poses.Count && visited.Add(currentIdx))
        {
            StructProperty pose = poses[currentIdx];

            // Add the pose's idle animation
            string idleSet = pose.GetProp<NameProperty>("mAnimSet")?.Value.Instanced;
            string idleSeq = pose.GetProp<NameProperty>("mAnimSeq")?.Value.Instanced;
            TryLookup(idleSet, idleSeq, out ExportEntry idleExport);
            if (idleExport != null)
            {
                result.Add(new AmbPerfStep(idleExport, isFirst ? 0f : defaultIdleBlend));
                isFirst = false;
            }

            // Pick the best transition (highest nPlayChance)
            var transitions = pose.GetProp<ArrayProperty<StructProperty>>("aTrans");
            if (transitions == null || transitions.Count == 0)
            {
                break;
            }

            StructProperty bestTrans = null;
            int bestChance = -1;
            foreach (StructProperty trans in transitions)
            {
                int chance = trans.GetProp<IntProperty>("nPlayChance")?.Value ?? 0;
                if (chance > bestChance)
                {
                    bestChance = chance;
                    bestTrans = trans;
                }
            }

            if (bestTrans == null)
            {
                break;
            }

            string transSet = bestTrans.GetProp<NameProperty>("mAnimSet")?.Value.Instanced;
            string transSeq = bestTrans.GetProp<NameProperty>("mAnimSeq")?.Value.Instanced;
            float rawBlendTime = bestTrans.GetProp<FloatProperty>("fBlendTime")?.Value ?? 0f;
            float blendTime = float.IsFinite(rawBlendTime) && rawBlendTime > 0f ? rawBlendTime : 0f;
            int destIdx = bestTrans.GetProp<IntProperty>("nDestPoseIndex")?.Value ?? -1;

            if (TryLookup(transSet, transSeq, out ExportEntry transExport))
            {
                // Skip if the transition animation is identical to the idle we just added
                if (transExport != idleExport)
                {
                    result.Add(new AmbPerfStep(transExport, blendTime));
                    isFirst = false;
                }
            }

            currentIdx = destIdx;
        }

        // Remove consecutive duplicate animations (can happen when transition anim == dest idle)
        for (int i = result.Count - 1; i > 0; i--)
        {
            if (result[i].AnimExport == result[i - 1].AnimExport)
            {
                result.RemoveAt(i);
            }
        }

        if (result.Count == 0)
        {
            // Fallback: return all sequences from this AmbPerf's own animsets with no blend
            foreach (ExportEntry exp in primaryLookup.Values.Distinct())
            {
                result.Add(new AmbPerfStep(exp, 0f));
            }
        }

        return result;
    }

    private static (Dictionary<(string SetName, string SeqName), ExportEntry> Primary,
                    HashSet<ExportEntry> PrimaryAnimSetExports)
        CollectPrimaryAnimSequences(ExportEntry ambPerfExport, PackageCache cache)
    {
        IMEPackage pkg = ambPerfExport.FileRef;
        var primaryLookup = new Dictionary<(string SetName, string SeqName), ExportEntry>(CaseInsensitivePairComparer.Instance);
        var primaryAnimSetExports = new HashSet<ExportEntry>();

        // 1) m_aAnimsets property (may contain local exports and/or imports)
        var animSetRefs = ambPerfExport.GetProperty<ArrayProperty<ObjectProperty>>("m_aAnimsets");
        if (animSetRefs != null)
        {
            foreach (ObjectProperty animSetRef in animSetRefs)
            {
                if (ResolveToExport(pkg, animSetRef.Value, cache) is { } animSetExport
                    && IsAnimSetExport(animSetExport))
                {
                    primaryAnimSetExports.Add(animSetExport);
                }
            }
        }

        // 2) Direct children of the SFXAmbPerfGameData export in the package tree
        foreach (IEntry child in ambPerfExport.GetChildren())
        {
            if (child is ExportEntry childExp && IsAnimSetExport(childExp))
            {
                primaryAnimSetExports.Add(childExp);
            }
        }

        foreach (ExportEntry animSetExport in primaryAnimSetExports)
        {
            IndexAnimSetSequences(animSetExport, cache, primaryLookup, overwriteExisting: true);
        }

        return (primaryLookup, primaryAnimSetExports);
    }

    private static Dictionary<string, List<ExportEntry>> IndexFallbackAnimSetExportsByName(
        IMEPackage pkg, HashSet<ExportEntry> primaryAnimSetExports)
    {
        var byName = new Dictionary<string, List<ExportEntry>>(StringComparer.OrdinalIgnoreCase);
        if (pkg == null)
        {
            return byName;
        }

        void AddMapping(string name, ExportEntry export)
        {
            if (string.IsNullOrEmpty(name))
            {
                return;
            }
            if (!byName.TryGetValue(name, out List<ExportEntry> list))
            {
                list = [];
                byName[name] = list;
            }
            if (!list.Contains(export))
            {
                list.Add(export);
            }
        }

        foreach (ExportEntry localExport in pkg.Exports)
        {
            if (localExport.IsDefaultObject || !IsAnimSetExport(localExport) || primaryAnimSetExports.Contains(localExport))
            {
                continue;
            }

            string origSetName = localExport.GetProperty<NameProperty>("m_nmOrigSetName")?.Value.Instanced;
            string objectName = localExport.ObjectName.Instanced;
            AddMapping(origSetName, localExport);
            AddMapping(objectName, localExport);
        }

        return byName;
    }

    private static bool IsAnimSetExport(ExportEntry export) =>
        export.ClassName is "BioDynamicAnimSet" or "AnimSet";

    private static void IndexAnimSetSequences(
        ExportEntry animSetExport,
        PackageCache cache,
        Dictionary<(string SetName, string SeqName), ExportEntry> seqNameToExport,
        bool overwriteExisting)
    {
        string origSetName = animSetExport.GetProperty<NameProperty>("m_nmOrigSetName")?.Value.Instanced;
        string objectName = animSetExport.ObjectName.Instanced;
        string primarySetName = origSetName ?? objectName;

        var sequences = animSetExport.GetProperty<ArrayProperty<ObjectProperty>>("Sequences");
        if (sequences == null)
        {
            return;
        }

        foreach (ObjectProperty seqRef in sequences)
        {
            ExportEntry seqExport = ResolveToExport(animSetExport.FileRef, seqRef.Value, cache);
            if (seqExport is null || (seqExport.ClassName != "AnimSequence" && !seqExport.IsA("AnimSequence")))
            {
                continue;
            }

            string seqName = seqExport.GetProperty<NameProperty>("SequenceName")?.Value.Instanced
                             ?? seqExport.ObjectName.Instanced;
            if (string.IsNullOrEmpty(seqName))
            {
                continue;
            }

            if (overwriteExisting)
            {
                seqNameToExport[(primarySetName, seqName)] = seqExport;
            }
            else
            {
                seqNameToExport.TryAdd((primarySetName, seqName), seqExport);
            }

            // Also index by ObjectName if m_nmOrigSetName differs, without overriding explicit mappings
            if (!string.IsNullOrEmpty(origSetName)
                && !string.Equals(origSetName, objectName, StringComparison.OrdinalIgnoreCase))
            {
                seqNameToExport.TryAdd((objectName, seqName), seqExport);
            }
        }
    }

    /// <summary>
    /// Resolves an object reference (positive = export, negative = import) to an <see cref="ExportEntry"/>.
    /// Uses a direct game-file lookup as fallback when standard import resolution fails
    /// (for example when the package has <c>RequireImportsAlreadyLoaded</c> set).
    /// </summary>
    public static ExportEntry ResolveToExport(IMEPackage pkg, int uIndex, PackageCache cache)
    {
        if (pkg == null)
        {
            return null;
        }

        if (uIndex > 0 && pkg.TryGetUExport(uIndex, out ExportEntry exp))
        {
            return exp;
        }

        if (uIndex < 0 && pkg.TryGetImport(uIndex, out ImportEntry imp))
        {
            try
            {
                ExportEntry resolved = EntryImporter.ResolveImport(imp, cache);
                if (resolved != null)
                {
                    return resolved;
                }
            }
            catch
            {
                // Fall through to direct root-package lookup.
            }

            try
            {
                string rootName = imp.GetRootName();
                CaseInsensitiveDictionary<string> gameFiles = MELoadedFiles.GetFilesLoadedInGame(pkg.Game, forceUseCached: true);
                string ext = pkg.Game == MEGame.ME1 ? ".sfm" : ".pcc";
                foreach (string tryName in new[] { $"{rootName}{ext}", $"{rootName}.upk", $"{rootName}.u" })
                {
                    if (!gameFiles.TryGetValue(tryName, out string filePath))
                    {
                        continue;
                    }

                    IMEPackage sourcePkg = cache != null
                        ? cache.GetCachedPackage(filePath, true)
                        : null;
                    if (sourcePkg == null)
                    {
                        continue;
                    }

                    string ifp = imp.InstancedFullPath;
                    ExportEntry sourceExport = sourcePkg.FindExport(ifp);
                    if (sourceExport != null)
                    {
                        return sourceExport;
                    }

                    if (ifp.StartsWith($"{rootName}.", StringComparison.OrdinalIgnoreCase))
                    {
                        sourceExport = sourcePkg.FindExport(ifp[(rootName.Length + 1)..]);
                        if (sourceExport != null)
                        {
                            return sourceExport;
                        }
                    }

                    break;
                }
            }
            catch
            {
                // Unresolvable import.
            }
        }

        return null;
    }
}
