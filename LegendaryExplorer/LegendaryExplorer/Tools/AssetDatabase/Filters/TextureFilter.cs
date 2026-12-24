using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace LegendaryExplorer.Tools.AssetDatabase.Filters
{
    public class TextureFilter : GenericAssetFilter<TextureRecord>
    {
        public const string AllCategory = "All";
        public const string TexturesCategory = "Textures";
        public const string TextureCubesCategory = "TextureCubes";
        public const string TextureMoviesCategory = "TextureMovies";

        public static IReadOnlyList<string> Categories { get; } =
            [AllCategory, TexturesCategory, TextureCubesCategory, TextureMoviesCategory];

        private static readonly Dictionary<string, string[]> NameBasedTextureTypeAliases = new(System.StringComparer.OrdinalIgnoreCase)
        {
            ["tint"] = ["tint", "tnt"],
            ["tnt"] = ["tint", "tnt"]
        };

        public ObservableCollection<IAssetSpecification<TextureRecord>> LODGroups { get; }
        private readonly List<PredicateSpecification<TextureRecord>> GeneratedLodFilters;
        private readonly OrSpecification<TextureRecord> _lodGroupOr;
        private readonly List<PredicateSpecification<TextureRecord>> SingleSelectionSizes;
        private readonly List<PredicateSpecification<TextureRecord>> TextureTypes;

        private readonly string[] _lodGroups =
        [
            "World", "WorldSpecular", "WorldNormalMap", "AmbientLightMap", "Shadowmap",
            "Environment64", "Environment128", "Environment256", "Environment512", "Environment1024",
            "VFX64", "VFX128", "VFX256", "VFX512", "VFX1024",
            "APL64", "APL128", "APL256", "APL512", "APL1024",
            "UI", "Promotional", "Character1024", "CharacterDiff", "CharacterNorm", "CharacterSpec",
            "n/a"
        ];

        public TextureFilter(FileListSpecification fileList)
        {
            Search = new SearchSpecification<TextureRecord>(TextureSearch);
            TextureTypes = 
            [ 
                new PredicateSpecification<TextureRecord>("Only TextureCubes", tr => tr.CFormat == "TextureCube"), 
                new PredicateSpecification<TextureRecord>("Only TextureMovies", tr => tr.CFormat == "TextureMovie")
            ];
            SingleSelectionSizes =
            [
                new("Only Textures 1024 or larger", tr => tr.SizeX >= 1024 || tr.SizeY >= 1024),
                new("Only Textures 4096 or larger", tr => tr.SizeX >= 4096 || tr.SizeY >= 4096)
            ];

            Filters =
            [
                fileList,
                .. TextureTypes,
                new UISeparator<TextureRecord>(),
                .. SingleSelectionSizes,
            ];

            GeneratedLodFilters = [.. _lodGroups.Select(g => new PredicateSpecification<TextureRecord>(g, tr => tr.TexGrp == g))];
            _lodGroupOr = new OrSpecification<TextureRecord>(GeneratedLodFilters);
            LODGroups =
            [
                .. GeneratedLodFilters,
                new UISeparator<TextureRecord>(),
                new ActionSpecification<TextureRecord>("Show all", () =>
                {
                    foreach (var spec in GeneratedLodFilters) spec.IsSelected = true;
                }),
                new ActionSpecification<TextureRecord>("Clear all", () =>
                {
                    foreach (var spec in GeneratedLodFilters) spec.IsSelected = false;
                }),
            ];
            UpdateFilterCache();
        }

        public override void SetSelected(IAssetSpecification<TextureRecord> spec)
        {
            if (spec is PredicateSpecification<TextureRecord> ps)
            {
                if (SingleSelectionSizes.Contains(ps) && !ps.IsSelected)
                {
                    foreach (var size in SingleSelectionSizes) size.IsSelected = false;
                }
                else if (TextureTypes.Contains(ps) && !ps.IsSelected)
                {
                    foreach (var size in TextureTypes) size.IsSelected = false;
                }
            }

            base.SetSelected(spec);
        }

        protected override IEnumerable<IAssetSpecification<TextureRecord>> GetAdditionalSpecifications()
        {
            return [_lodGroupOr];
        }

        public static bool MatchesCategory(TextureRecord record, string category)
        {
            bool isMovie = string.Equals(record.CFormat, "TextureMovie", System.StringComparison.OrdinalIgnoreCase);
            bool isCube = string.Equals(record.CFormat, "TextureCube", System.StringComparison.OrdinalIgnoreCase);
            return category switch
            {
                TexturesCategory => !isMovie && !isCube,
                TextureCubesCategory => isCube,
                TextureMoviesCategory => isMovie,
                _ => true
            };
        }

        public static bool TextureSearch((string search, TextureRecord record) t)
        {
            var (text, tr) = t;
            if (string.IsNullOrEmpty(text))
            {
                return true;
            }

            bool showThis = (tr.TextureName?.Contains(text, System.StringComparison.OrdinalIgnoreCase) ?? false)
                            || (tr.CRC?.Contains(text, System.StringComparison.OrdinalIgnoreCase) ?? false)
                            || (tr.ParentPackage?.Contains(text, System.StringComparison.OrdinalIgnoreCase) ?? false)
                            || (tr.CFormat?.Contains(text, System.StringComparison.OrdinalIgnoreCase) ?? false)
                            || (tr.TexGrp?.Contains(text, System.StringComparison.OrdinalIgnoreCase) ?? false);

            if (!showThis && ContainsDigitOrX(text))
            {
                System.Span<char> sizeBuf = stackalloc char[32];
                if (tr.SizeX.TryFormat(sizeBuf, out int xLen)
                    && xLen + 1 < sizeBuf.Length)
                {
                    sizeBuf[xLen] = 'x';
                    if (tr.SizeY.TryFormat(sizeBuf[(xLen + 1)..], out int yLen))
                    {
                        showThis = sizeBuf[..(xLen + 1 + yLen)].Contains(text.AsSpan(), System.StringComparison.OrdinalIgnoreCase);
                    }
                }
            }

            if (!showThis && text.StartsWith("size:", System.StringComparison.OrdinalIgnoreCase) && text.Length > 5)
            {
                System.ReadOnlySpan<char> dims = text.AsSpan(5).Trim();
                int xIdx = dims.IndexOf('x');
                if (xIdx < 0) xIdx = dims.IndexOf('X');
                if (xIdx > 0 && xIdx < dims.Length - 1
                    && int.TryParse(dims[..xIdx].Trim(), out int xVal)
                    && int.TryParse(dims[(xIdx + 1)..].Trim(), out int yVal))
                {
                    showThis = tr.SizeX == xVal && tr.SizeY == yVal;
                }
            }

            if (!showThis && text.StartsWith("type:", System.StringComparison.OrdinalIgnoreCase) && text.Length > 5)
            {
                var typeText = text[5..].Trim();
                showThis = (tr.CFormat?.Contains(typeText, System.StringComparison.OrdinalIgnoreCase) ?? false)
                           || (tr.TexGrp?.Contains(typeText, System.StringComparison.OrdinalIgnoreCase) ?? false)
                           || MatchesTextureNameType(typeText, tr.TextureName);
            }

            return showThis;
        }

        private static bool ContainsDigitOrX(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if ((c >= '0' && c <= '9') || c == 'x' || c == 'X')
                {
                    return true;
                }
            }
            return false;
        }

        private static bool MatchesTextureNameType(string typeText, string textureName)
        {
            if (string.IsNullOrWhiteSpace(typeText) || string.IsNullOrWhiteSpace(textureName))
            {
                return false;
            }

            if (!NameBasedTextureTypeAliases.TryGetValue(typeText, out var aliases))
            {
                return false;
            }

            return aliases.Any(alias => textureName.Contains(alias, System.StringComparison.OrdinalIgnoreCase));
        }
    }
}
