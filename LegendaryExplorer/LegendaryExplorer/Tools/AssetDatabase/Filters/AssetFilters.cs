using System;
using System.Linq;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Tools.AssetDatabase.Filters
{
    /// <summary>
    /// Class to manage and expose filters for all record types
    /// </summary>
    public class AssetFilters
    {
        private static readonly string[] SequenceClassPrefixes = ["seq", "bioseq", "sfxseq", "rvrseq"];
        private static readonly string[] MatineeClassPrefixes = ["interp", "bioevtsys"];
        private static readonly string[] MatineeClassContains = ["interptrack", "sfxscene"];
        public GenericAssetFilter<ClassRecord> ClassFilter { get; set; }

        public GenericAssetFilter<AnimationRecord> AnimationFilter { get; }
        public GenericAssetFilter<MeshRecord> MeshFilter { get; }
        public GenericAssetFilter<ParticleSysRecord> ParticleFilter { get; }
        public GenericAssetFilter<GUIElement> GUIFilter { get; }
        public GenericAssetFilter<PlotRecord> PlotElementFilter { get; }
        public GenericAssetFilter<SequenceEventRecord> SequenceEventFilter { get; }
        public MaterialFilter MaterialFilter { get; }
        public TextureFilter TextureFilter { get;  }

        private readonly PredicateSpecification<ParticleSysRecord> _vfxEffectSpecification;
        private MEGame _currentGame = MEGame.Unknown;
        public string VfxEffectFilterName { get; private set; } = "Client Effects";
        public ParticleSysRecord.VFXClass VfxEffectClass { get; private set; } = ParticleSysRecord.VFXClass.RvrClientEffect;

        public AssetFilters(FileListSpecification fileList)
        {
            ////////////////////////
            // Add new filters and specifications here
            ////////////////////////
            MaterialFilter = new MaterialFilter(fileList);
            TextureFilter = new TextureFilter(fileList);

            ClassFilter = new GenericAssetFilter<ClassRecord>(new IAssetSpecification<ClassRecord>[]
            {
                fileList,
                new PredicateSpecification<ClassRecord>("Only Sequence Classes", cr =>
                {
                    if (string.IsNullOrEmpty(cr.Class)) return false;
                    for (int i = 0; i < SequenceClassPrefixes.Length; i++)
                    {
                        if (cr.Class.StartsWith(SequenceClassPrefixes[i], StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    return false;
                }),
                new PredicateSpecification<ClassRecord>("Only Matinee Classes", cr =>
                {
                    if (string.IsNullOrEmpty(cr.Class)) return false;
                    for (int i = 0; i < MatineeClassPrefixes.Length; i++)
                    {
                        if (cr.Class.StartsWith(MatineeClassPrefixes[i], StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    for (int i = 0; i < MatineeClassContains.Length; i++)
                    {
                        if (cr.Class.Contains(MatineeClassContains[i], StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    return false;
                }),
            }, searchPredicate: ClassSearch);

            AnimationFilter = new SingleOptionFilter<AnimationRecord>(new IAssetSpecification<AnimationRecord>[]
            {
                fileList,
                new PredicateSpecification<AnimationRecord>("Only Animations", ar => !ar.IsAmbPerf, "Show animsequences only"),
                new PredicateSpecification<AnimationRecord>("Only Performances (ME3)", ar => ar.IsAmbPerf),
            }, searchPredicate: t => t.Record.AnimSequence?.Contains(t.SearchText, StringComparison.OrdinalIgnoreCase) == true);

            MeshFilter = new SingleOptionFilter<MeshRecord>(new IAssetSpecification<MeshRecord>[]
            {
                fileList,
                new PredicateSpecification<MeshRecord>("Only Skeletal Meshes", mr => mr.IsSkeleton),
                new PredicateSpecification<MeshRecord>("Only Static Meshes", mr => !mr.IsSkeleton),
            }, searchPredicate: MeshSearch);

            _vfxEffectSpecification = new PredicateSpecification<ParticleSysRecord>("Only Client Effects",
                pr => pr.VFXType == VfxEffectClass);
            ParticleFilter = new SingleOptionFilter<ParticleSysRecord>(new IAssetSpecification<ParticleSysRecord>[]
            {
                fileList,
                new PredicateSpecification<ParticleSysRecord>("Only Particle Systems",
                    pr => pr.VFXType == ParticleSysRecord.VFXClass.ParticleSystem),
                _vfxEffectSpecification
            }, searchPredicate: t => t.Record.PSName?.Contains(t.SearchText, StringComparison.OrdinalIgnoreCase) == true);

            GUIFilter = new GenericAssetFilter<GUIElement>(new IAssetSpecification<GUIElement>[] {fileList},
                searchPredicate: t => t.Record.GUIName?.Contains(t.SearchText, StringComparison.OrdinalIgnoreCase) == true);

            SequenceEventFilter = new GenericAssetFilter<SequenceEventRecord>(new IAssetSpecification<SequenceEventRecord>[] { fileList },
                searchPredicate: t => (t.Record.SequenceEventValue?.Contains(t.SearchText, StringComparison.OrdinalIgnoreCase) ?? false)
                    || (t.Record.TypeDisplay?.Contains(t.SearchText, StringComparison.OrdinalIgnoreCase) ?? false));

            PlotElementFilter = new GenericAssetFilter<PlotRecord>(new IAssetSpecification<PlotRecord>[] {fileList},
                searchPredicate: t => t.Record.MatchesSearch(t.SearchText, _currentGame));
        }

        public void SetGame(MEGame game)
        {
            _currentGame = game;
            VfxEffectFilterName = game == MEGame.LE1 ? "BioVFXTemplate" : "Client Effects";
            VfxEffectClass = game == MEGame.LE1
                ? ParticleSysRecord.VFXClass.BioVFXTemplate
                : ParticleSysRecord.VFXClass.RvrClientEffect;
            _vfxEffectSpecification.FilterName = $"Only {VfxEffectFilterName}";
        }

        /// <summary>
        /// Applies the search box text to all record filters
        /// </summary>
        /// <param name="filterBoxText"></param>
        public void SetSearch(string filterBoxText)
        {
            // TODO: Is there a way to make this nicer?
            ClassFilter.Search.SearchText = filterBoxText;
            AnimationFilter.Search.SearchText = filterBoxText;
            MeshFilter.Search.SearchText = filterBoxText;
            ParticleFilter.Search.SearchText = filterBoxText;
            MaterialFilter.Search.SearchText = filterBoxText;
            GUIFilter.Search.SearchText = filterBoxText;
            SequenceEventFilter.Search.SearchText = filterBoxText;
            PlotElementFilter.Search.SearchText = filterBoxText;
            TextureFilter.Search.SearchText = filterBoxText;
        }

        /// <summary>
        /// Attempts to toggle on/off a filter of any type
        /// </summary>
        /// <param name="obj"></param>
        /// <returns>Whether a filter was toggled</returns>
        public bool ToggleFilter(object obj)
        {
            switch(obj)
            {
                case IAssetSpecification<MaterialRecord> mr:
                    MaterialFilter.SetSelected(mr);
                    break;
                case IAssetSpecification<TextureRecord> tr:
                    TextureFilter.SetSelected(tr);
                    break;
                case IAssetSpecification<ClassRecord> cr:
                    ClassFilter.SetSelected(cr);
                    break;
                case IAssetSpecification<AnimationRecord> ar:
                    AnimationFilter.SetSelected(ar);
                    break;
                case IAssetSpecification<MeshRecord> mr:
                    MeshFilter.SetSelected(mr);
                    break;
                case IAssetSpecification<ParticleSysRecord> pr:
                    ParticleFilter.SetSelected(pr);
                    break;
                default: return false;
            }
            return true;
        }

        public static bool MeshSearch((string, MeshRecord) tuple)
        {
            var (text, mr) = tuple;
            if (string.IsNullOrEmpty(text))
            {
                return true;
            }

            if (mr.IsSkeleton && text.StartsWith("bones:", StringComparison.OrdinalIgnoreCase) && text.Length > 6
                && int.TryParse(text.AsSpan(6).Trim(), out int bonecount))
            {
                return mr.BoneCount == bonecount;
            }

            return mr.MeshName?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;
        }

        public static bool ClassSearch((string, ClassRecord) tuple)
        {
            var (text, cr) = tuple;
            if (string.IsNullOrWhiteSpace(text))
            {
                return true;
            }

            if (!text.Contains("prop:", StringComparison.OrdinalIgnoreCase))
            {
                return cr.Class?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;
            }

            ReadOnlySpan<char> remaining = text.AsSpan();
            bool hasTerm = false;
            while (!remaining.IsEmpty)
            {
                int spaceIdx = remaining.IndexOf(' ');
                ReadOnlySpan<char> token;
                if (spaceIdx < 0)
                {
                    token = remaining;
                    remaining = ReadOnlySpan<char>.Empty;
                }
                else
                {
                    token = remaining[..spaceIdx];
                    remaining = remaining[(spaceIdx + 1)..];
                }

                if (token.IsEmpty)
                {
                    continue;
                }

                hasTerm = true;
                if (token.StartsWith("prop:", StringComparison.OrdinalIgnoreCase))
                {
                    ReadOnlySpan<char> propName = token[5..];
                    if (propName.IsEmpty)
                    {
                        continue;
                    }

                    bool propMatched = false;
                    PropertyRecord[] props = cr.PropertyRecords;
                    if (props is not null)
                    {
                        for (int i = 0; i < props.Length; i++)
                        {
                            if (props[i].Property is not null
                                && props[i].Property.AsSpan().Contains(propName, StringComparison.OrdinalIgnoreCase))
                            {
                                propMatched = true;
                                break;
                            }
                        }
                    }

                    if (!propMatched)
                    {
                        return false;
                    }
                }
                else
                {
                    if (cr.Class is null || !cr.Class.AsSpan().Contains(token, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
            }

            return hasTerm;
        }
    }
}