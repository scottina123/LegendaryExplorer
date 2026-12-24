using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LegendaryExplorer.Tools.AssetDatabase.Filters;
using LegendaryExplorerCore.Unreal;

namespace LegendaryExplorer.Tools.AssetDatabase
{
    /// <summary>
    /// Concurrent dictionaries used during database generation
    /// </summary>
    public class ConcurrentAssetDB
    {
        /// <summary>
        /// Dictionary that stores generated classes
        /// </summary>
        public ConcurrentDictionary<string, ScanTimeClassRecord> GeneratedClasses = new();
        /// <summary>
        /// Dictionary that stores generated Animations
        /// </summary>
        public ConcurrentDictionary<string, AnimationRecord> GeneratedAnims = new(System.StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// Dictionary that stores generated Materials
        /// </summary>
        public ConcurrentDictionary<string, MaterialRecord> GeneratedMats = new(System.StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// Dictionary that stores generated Meshes
        /// </summary>
        public ConcurrentDictionary<string, MeshRecord> GeneratedMeshes = new(System.StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// Dictionary that stores generated FaceFXAssets
        /// </summary>
        public ConcurrentDictionary<string, FaceFXAssetRecord> GeneratedFaceFXAssets = new(System.StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// Dictionary that stores generated Particle Systems
        /// </summary>
        public ConcurrentDictionary<string, ParticleSysRecord> GeneratedPS = new(System.StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// Dictionary that stores generated Textures
        /// </summary>
        public ConcurrentDictionary<string, TextureRecord> GeneratedText = new(System.StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// Dictionary that stores generated GFXMovies
        /// </summary>
        public ConcurrentDictionary<string, GUIElement> GeneratedGUI = new(System.StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// Dictionary that stores generated convos
        /// </summary>
        public ConcurrentDictionary<string, Conversation> GeneratedConvo = new();
        /// <summary>
        /// Dictionary that stores generated lines
        /// </summary>
        public ConcurrentDictionary<string, ConvoLine> GeneratedLines = new();
        /// <summary>
        /// Dictionary that stores generated sequence events and console commands
        /// </summary>
        public ConcurrentDictionary<string, SequenceEventRecord> GeneratedSequenceEvents = new();
        /// <summary>
        /// Dictionary that stores generated TLK string usage records
        /// </summary>
        public ConcurrentDictionary<int, TlkStringRecord> GeneratedTlkStrings = new();
        /// <summary>
        /// O(1) deduplication sets for TLK string usages during scanning (cleared after scan).
        /// </summary>
        internal ConcurrentDictionary<int, HashSet<TlkUsage>> GeneratedTlkUsageSets = new();
        /// <summary>
        /// Dictionary that stores generated plot bool records
        /// </summary>
        public ConcurrentDictionary<int, PlotRecord> GeneratedBoolRecords = new();
        /// <summary>
        /// Dictionary that stores generated plot int records
        /// </summary>
        public ConcurrentDictionary<int, PlotRecord> GeneratedIntRecords = new();
        /// <summary>
        /// Dictionary that stores generated plot float records
        /// </summary>
        public ConcurrentDictionary<int, PlotRecord> GeneratedFloatRecords = new();
        /// <summary>
        /// Dictionary that store generated plot conditional records
        /// </summary>
        public ConcurrentDictionary<int, PlotRecord> GeneratedConditionalRecords = new();
        /// <summary>
        /// Dictionary that stores generated plot transition records
        /// </summary>
        public ConcurrentDictionary<int, PlotRecord> GeneratedTransitionRecords = new();
        /// <summary>
        /// Dictionary that stores generated material filter records
        /// </summary>
        public ConcurrentDictionary<string, MaterialBoolSpec> GeneratedMaterialSpecifications = new();
        /// <summary>
        /// Dictionary that stores generated actor records
        /// </summary>
        public ConcurrentDictionary<string, ActorRecord> GeneratedActors = new(System.StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// Dictionary that stores tagged objects and objects that reference those tags.
        /// </summary>
        public ConcurrentDictionary<string, TagRecord> GeneratedTags = new(System.StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// Dictionary that stores generated gesture track records
        /// </summary>
        public ConcurrentDictionary<string, GestureTrackRecord> GeneratedGestureTracks = new();
        /// <summary>
        /// Dictionary that stores generated prop/action catalog records
        /// </summary>
        public ConcurrentDictionary<string, PropActionRecord> GeneratedPropActions = new();
        /// <summary>
        /// Dictionary that stores BioMorphFace feature profiles.
        /// </summary>
        public ConcurrentDictionary<string, BioMorphFaceRecord> GeneratedMorphFaces = new();
        /// <summary>
        /// Dictionary that stores BioPlanet surface and cloud MIC parameter profiles.
        /// </summary>
        public ConcurrentDictionary<string, BioPlanetMaterialProfileRecord> GeneratedBioPlanetMaterials = new();
        /// <summary>
        /// Used to do per-class locking during generation
        /// </summary>
        public ConcurrentDictionary<string, Lock> ClassLocks = new();

        /// <summary>
        /// Caches parsed ME3 SFAR headers for the duration of one scan so Default.sfar is not reparsed per file.
        /// </summary>
        public ConcurrentDictionary<string, DLCPackage> SfarCache = new(System.StringComparer.OrdinalIgnoreCase);

        public void Clear()
        {
            GeneratedClasses.Clear();
            GeneratedAnims.Clear();
            GeneratedMats.Clear();
            GeneratedMeshes.Clear();
            GeneratedFaceFXAssets.Clear();
            GeneratedPS.Clear();
            GeneratedText.Clear();
            GeneratedGUI.Clear();
            GeneratedConvo.Clear();
            GeneratedLines.Clear();
            GeneratedSequenceEvents.Clear();
            GeneratedTlkStrings.Clear();
            GeneratedTlkUsageSets.Clear();
            GeneratedBoolRecords.Clear();
            GeneratedIntRecords.Clear();
            GeneratedFloatRecords.Clear();
            GeneratedConditionalRecords.Clear();
            GeneratedTransitionRecords.Clear();
            GeneratedMaterialSpecifications.Clear();
            GeneratedActors.Clear();
            GeneratedTags.Clear();
            GeneratedGestureTracks.Clear();
            GeneratedPropActions.Clear();
            GeneratedMorphFaces.Clear();
            GeneratedBioPlanetMaterials.Clear();
            ClassLocks.Clear();
            SfarCache.Clear();
        }

        public string GetProgressString()
        {
            return $"Classes: {GeneratedClasses.Count}\n" +
                   $"Animations: {GeneratedAnims.Count}\n" +
                   $"Materials: {GeneratedMats.Count}\n" +
                   $"Meshes: {GeneratedMeshes.Count}\n" +
                   $"FaceFX Assets: {GeneratedFaceFXAssets.Count}\n" +
                   $"Particles: {GeneratedPS.Count}\n" +
                   $"Textures: {GeneratedText.Count}\n" +
                   $"GUI Elements: {GeneratedGUI.Count}\n" +
                   $"Lines: {GeneratedLines.Count}\n" +
                   $"Sequence Events: {GeneratedSequenceEvents.Count}\n" +
                   $"Actors: {GeneratedActors.Count}\n" +
                   $"Tags: {GeneratedTags.Count}\n" +
                   $"Gesture Tracks: {GeneratedGestureTracks.Count}\n" +
                   $"Prop Actions: {GeneratedPropActions.Count}\n" +
                   $"Morph Faces: {GeneratedMorphFaces.Count}\n" +
                   $"BioPlanet Materials: {GeneratedBioPlanetMaterials.Count}\n" +
                   $"TLK Strings: {GeneratedTlkStrings.Count}\n" +
                   $"Plot Elements: {GeneratedBoolRecords.Count + GeneratedIntRecords.Count + GeneratedFloatRecords.Count + GeneratedConditionalRecords.Count + GeneratedTransitionRecords.Count}";
        }

        public AssetDB CollateDataBase()
        {
            var pdb = new AssetDB();

            Parallel.Invoke(
                () =>
                {
                    var classRecords = new List<ClassRecord>(GeneratedClasses.Count);
                    foreach (ScanTimeClassRecord cr in GeneratedClasses.Values.OrderBy(x => x.Class))
                    {
                        var usages = cr.Usages.ToArray();
                        classRecords.Add(new ClassRecord(cr.Class, cr.DefinitionFile, cr.DefinitionUIndex, cr.SuperClass, cr.PropertyRecords.Values.ToArray(), usages)
                        {
                            IsModOnly = usages.Length > 0 && usages.All(u => u.IsMod)
                        });
                    }
                    pdb.ClassRecords = classRecords;
                },
                () =>
                {
                    ResolveMaterialUsageTargets();

                    var matsSorted = GeneratedMats.Values.OrderBy(x => x.MaterialName).ToList();
                    foreach (MaterialRecord mat in matsSorted)
                    {
                        mat.IsDLCOnly = mat.Usages.Count > 0 && mat.Usages.All(m => m.IsInDLC);
                    }
                    pdb.Materials = matsSorted;

                    pdb.MaterialBoolSpecs = GeneratedMaterialSpecifications.Values.OrderBy(x => x.FilterName).ToList();
                },
                () =>
                {
                    var texSorted = GeneratedText.Values.OrderBy(x => x.TextureName).ToList();
                    foreach (TextureRecord tex in texSorted)
                    {
                        tex.IsModOnly = tex.Usages.Count > 0 && tex.Usages.All(t => t.IsInMod);
                        tex.IsDLCOnly = tex.Usages.Count > 0 && tex.Usages.All(t => t.IsInDLC);
                    }
                    pdb.Textures = texSorted;

                    var animsSorted = GeneratedAnims.Values.OrderBy(x => x.AnimSequence).ToList();
                    foreach (AnimationRecord anim in animsSorted)
                    {
                        anim.IsModOnly = anim.Usages.Count > 0 && anim.Usages.All(u => u.IsInMod);
                    }
                    pdb.Animations = animsSorted;

                    var meshesSorted = GeneratedMeshes.Values.OrderBy(x => x.MeshName).ToList();
                    foreach (MeshRecord meshRecord in meshesSorted)
                    {
                        meshRecord.IsModOnly = meshRecord.Usages.Count > 0 && meshRecord.Usages.All(m => m.IsInMod);
                    }
                    pdb.Meshes = meshesSorted;

                    var faceFXAssetsSorted = GeneratedFaceFXAssets.Values.OrderBy(x => x.InstancedFullPath).ToList();
                    foreach (FaceFXAssetRecord faceFXAsset in faceFXAssetsSorted)
                    {
                        faceFXAsset.IsModOnly = faceFXAsset.Usages.Count > 0 && faceFXAsset.Usages.All(u => u.IsInMod);
                    }
                    pdb.FaceFXAssets = faceFXAssetsSorted;

                    var particleSysSorted = GeneratedPS.Values.OrderBy(x => x.PSName).ToList();
                    foreach (ParticleSysRecord particleSysRecord in particleSysSorted)
                    {
                        particleSysRecord.IsModOnly = particleSysRecord.Usages.Count > 0 && particleSysRecord.Usages.All(p => p.IsInMod);
                        particleSysRecord.IsDLCOnly = particleSysRecord.Usages.Count > 0 && particleSysRecord.Usages.All(p => p.IsInDLC);
                    }
                    pdb.Particles = particleSysSorted;

                    var guisSorted = GeneratedGUI.Values.OrderBy(x => x.GUIName).ToList();
                    foreach (GUIElement gui in guisSorted)
                    {
                        gui.IsModOnly = gui.Usages.Count > 0 && gui.Usages.All(g => g.IsInMod);
                    }
                    pdb.GUIElements = guisSorted;
                },
                () =>
                {
                    pdb.GestureTracks = GeneratedGestureTracks.Values
                        .OrderBy(x => x.TrackName, System.StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    pdb.Lines = GeneratedLines.Values.OrderBy(x => x.StrRef).ToList();
                    pdb.Conversations = GeneratedConvo.Values.ToList();
                },
                () =>
                {
                    var tagsSorted = GeneratedTags.Values
                        .OrderBy(x => x.Tag, System.StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    foreach (var tag in tagsSorted)
                    {
                        tag.Usages = tag.Usages
                            .OrderBy(usage => usage.FileKey)
                            .ThenBy(usage => usage.UIndex)
                            .ThenBy(usage => usage.Context)
                            .ToList();
                        tag.IsModOnly = tag.Usages.Count > 0 && tag.Usages.All(usage => usage.IsInMod);
                    }
                    pdb.Tags = tagsSorted;

                    pdb.TlkStrings = GeneratedTlkStrings.Values.OrderBy(x => x.StringID).ToList();
                },
                () =>
                {
                    var sequenceEventsSorted = GeneratedSequenceEvents.Values
                        .OrderBy(x => x.EventType)
                        .ThenBy(x => x.SequenceEventValue, System.StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    foreach (var sequenceEvent in sequenceEventsSorted)
                    {
                        sequenceEvent.IsModOnly = sequenceEvent.Usages.Count > 0 && sequenceEvent.Usages.All(u => u.IsInMod);
                        sequenceEvent.IsDLCOnly = sequenceEvent.Usages.Count > 0 && sequenceEvent.Usages.All(u => u.IsInDLC);
                    }
                    pdb.SequenceEvents = sequenceEventsSorted;

                    var actorsSorted = GeneratedActors.Values.OrderBy(x => x.ActorName, System.StringComparer.OrdinalIgnoreCase).ToList();
                    foreach (var actor in actorsSorted)
                    {
                        actor.IsModOnly = actor.Usages.Count > 0 && actor.Usages.All(u => u.IsInMod);
                    }
                    pdb.Actors = actorsSorted;

                    pdb.PropActions = GeneratedPropActions.Values
                        .OrderBy(x => x.PropName, System.StringComparer.OrdinalIgnoreCase)
                        .ThenBy(x => x.ActionName, System.StringComparer.OrdinalIgnoreCase)
                        .ThenBy(x => x.SourceFileKey)
                        .ThenBy(x => x.SourceTrackUIndex)
                        .ThenBy(x => x.SourceKeyIndex)
                        .ToList();

                    pdb.MorphFaces = GeneratedMorphFaces.Values
                        .OrderBy(face => face.Species)
                        .ThenBy(face => face.BaseHeadName, System.StringComparer.OrdinalIgnoreCase)
                        .ThenBy(face => face.MorphName, System.StringComparer.OrdinalIgnoreCase)
                        .ThenBy(face => face.FileKey)
                        .ThenBy(face => face.UIndex)
                        .ToList();

                    pdb.BioPlanetMaterials = GeneratedBioPlanetMaterials.Values
                        .OrderBy(profile => profile.Layer)
                        .ThenBy(profile => profile.PlanetName, System.StringComparer.OrdinalIgnoreCase)
                        .ThenBy(profile => profile.FileKey)
                        .ThenBy(profile => profile.PlanetUIndex)
                        .ToList();

                    pdb.PlotUsages.Bools = GeneratedBoolRecords.Values.OrderBy(x => x.ElementID).ToList();
                    pdb.PlotUsages.Ints = GeneratedIntRecords.Values.OrderBy(x => x.ElementID).ToList();
                    pdb.PlotUsages.Floats = GeneratedFloatRecords.Values.OrderBy(x => x.ElementID).ToList();
                    pdb.PlotUsages.Conditionals = GeneratedConditionalRecords.Values.OrderBy(x => x.ElementID).ToList();
                    pdb.PlotUsages.Transitions = GeneratedTransitionRecords.Values.OrderBy(x => x.ElementID).ToList();
                });

            return pdb;
        }

        private void ResolveMaterialUsageTargets()
        {
            var resolvedTargets = new Dictionary<string, string[]>(GeneratedMats.Count, System.StringComparer.OrdinalIgnoreCase);
            var visitedKeys = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);

            foreach (var (materialKey, materialRecord) in GeneratedMats)
            {
                if (resolvedTargets.TryGetValue(materialKey, out var cachedTargets))
                {
                    materialRecord.UsedOn = cachedTargets;
                    continue;
                }

                visitedKeys.Clear();
                materialRecord.UsedOn = ResolveMaterialUsageTargets(materialKey, materialRecord, resolvedTargets, visitedKeys);
            }
        }

        private string[] ResolveMaterialUsageTargets(string materialKey, MaterialRecord materialRecord, Dictionary<string, string[]> resolvedTargets, HashSet<string> visitedKeys)
        {
            if (resolvedTargets.TryGetValue(materialKey, out var cachedTargets))
            {
                return cachedTargets;
            }

            if (!visitedKeys.Add(materialKey))
            {
                return materialRecord.UsedOn ?? [];
            }

            try
            {
                var localTargets = materialRecord.UsedOn ?? [];
                if (string.IsNullOrWhiteSpace(materialRecord.ParentMaterialKey)
                    || !GeneratedMats.TryGetValue(materialRecord.ParentMaterialKey, out var parentMaterial))
                {
                    return resolvedTargets[materialKey] = NormalizeMaterialUsageTargets(localTargets);
                }

                var parentTargets = ResolveMaterialUsageTargets(materialRecord.ParentMaterialKey, parentMaterial, resolvedTargets, visitedKeys);
                if (localTargets.Length == 0)
                {
                    return resolvedTargets[materialKey] = parentTargets;
                }
                if (parentTargets.Length == 0)
                {
                    return resolvedTargets[materialKey] = NormalizeMaterialUsageTargets(localTargets);
                }
                return resolvedTargets[materialKey] = NormalizeMaterialUsageTargets(localTargets.Concat(parentTargets));
            }
            finally
            {
                visitedKeys.Remove(materialKey);
            }
        }

        private static string[] NormalizeMaterialUsageTargets(IEnumerable<string> usageTargets)
        {
            if (usageTargets is null)
            {
                return [];
            }
            if (usageTargets is string[] arr && arr.Length == 0)
            {
                return [];
            }
            return usageTargets
                .Where(target => !string.IsNullOrWhiteSpace(target))
                .Distinct(System.StringComparer.OrdinalIgnoreCase)
                .OrderBy(target => target, System.StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        public class ScanTimeClassRecord
        {
            public string Class;

            public readonly int DefinitionFile;

            public readonly int DefinitionUIndex;

            public readonly string SuperClass;

            public bool IsModOnly;

            public readonly Dictionary<string, PropertyRecord> PropertyRecords = new();
            public readonly List<ClassUsage> Usages = new();

            public ScanTimeClassRecord(string @class, int definitionFile, int definitionUIndex, string superClass)
            {
                this.Class = @class;
                this.DefinitionFile = definitionFile;
                this.DefinitionUIndex = definitionUIndex;
                this.SuperClass = superClass;
            }

            public ScanTimeClassRecord()
            {
                //mark this as a stub, to be replaced once the class definition is found
                DefinitionFile = -1;
            }
        }
    }
}
