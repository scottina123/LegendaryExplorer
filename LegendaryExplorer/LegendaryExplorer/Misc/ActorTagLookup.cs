using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.TlkManagerNS;
using LegendaryExplorerCore.Packages;
using Newtonsoft.Json;

namespace LegendaryExplorer.Misc
{
    /// <summary>
    /// Resolves actor and object tags (such as <c>global_hackett</c> or <c>hench_liara</c>) to their linked TLK display strings
    /// using <c>ActorTagdb.json</c> with a non-blocking fallback to any already-cached <see cref="AssetDB"/>.
    /// </summary>
    public static class ActorTagLookup
    {
        private static readonly Lock LoadLock = new();
        private static string _actorDatabasePath = Path.Combine(AppDirectories.ExecFolder, "ActorTagdb.json");
        private static Dictionary<string, int> _tagStrRefs;

        /// <summary>
        /// Path to the bundled <c>ActorTagdb.json</c> mapping actor tags to TLK StrRef IDs.
        /// Setting this resets the cached dictionary so subsequent lookups reload from the new path.
        /// </summary>
        internal static string ActorDatabasePath
        {
            get => Volatile.Read(ref _actorDatabasePath);
            set
            {
                lock (LoadLock)
                {
                    _actorDatabasePath = value;
                    _tagStrRefs = null;
                }
            }
        }

        private static Dictionary<string, int> GetTagStrRefs()
        {
            Dictionary<string, int> existing = Volatile.Read(ref _tagStrRefs);
            if (existing is not null)
            {
                return existing;
            }

            lock (LoadLock)
            {
                if (_tagStrRefs is not null)
                {
                    return _tagStrRefs;
                }

                var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                string path = _actorDatabasePath;
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                {
                    try
                    {
                        var loaded = JsonConvert.DeserializeObject<Dictionary<string, int>>(File.ReadAllText(path));
                        if (loaded is not null)
                        {
                            foreach (var (key, strRef) in loaded)
                            {
                                string normalized = NormalizeTag(key);
                                if (normalized is not null && strRef > 0)
                                {
                                    map[normalized] = strRef;
                                }
                            }
                        }
                    }
                    catch
                    {
                        // Leave map empty if the file is missing or malformed.
                    }
                }

                Volatile.Write(ref _tagStrRefs, map);
                return map;
            }
        }

        /// <summary>
        /// Looks up the TLK StrRef ID linked to <paramref name="tag"/>, returning 0 if none is known.
        /// </summary>
        public static int LookupStrRef(string tag, MEGame game = MEGame.Unknown)
        {
            string normalized = NormalizeTag(tag);
            if (normalized is null)
            {
                return 0;
            }

            if (GetTagStrRefs().TryGetValue(normalized, out int strRef) && strRef > 0)
            {
                return strRef;
            }

            if (game is not MEGame.Unknown and not MEGame.UDK
                && AssetDBCache.TryGetCachedActorTagStrRef(game, normalized, out int cachedStrRef)
                && cachedStrRef > 0)
            {
                return cachedStrRef;
            }

            return 0;
        }

        /// <summary>
        /// Attempts to resolve <paramref name="tag"/> to its cleaned TLK display string for <paramref name="package"/>.
        /// </summary>
        public static bool TryGetTlkString(string tag, IMEPackage package, out string tlkString)
        {
            if (package is null)
            {
                tlkString = null;
                return false;
            }

            return TryGetTlkString(tag, package.Game, package, out tlkString);
        }

        /// <summary>
        /// Attempts to resolve <paramref name="tag"/> to its cleaned TLK display string for <paramref name="game"/>.
        /// </summary>
        public static bool TryGetTlkString(string tag, MEGame game, out string tlkString) =>
            TryGetTlkString(tag, game, null, out tlkString);

        /// <summary>
        /// Attempts to resolve <paramref name="tag"/> to its cleaned TLK display string for <paramref name="game"/>
        /// and optional ME1/LE1 <paramref name="package"/>.
        /// </summary>
        public static bool TryGetTlkString(string tag, MEGame game, IMEPackage package, out string tlkString)
        {
            tlkString = null;
            if (game is MEGame.Unknown or MEGame.UDK)
            {
                return false;
            }

            string normalized = NormalizeTag(tag);
            if (normalized is null)
            {
                return false;
            }

            int primaryStrRef = 0;
            if (GetTagStrRefs().TryGetValue(normalized, out primaryStrRef) && primaryStrRef > 0)
            {
                string resolved = CleanTlkString(TLKManagerWPF.GlobalFindStrRefbyID(primaryStrRef, game, package));
                if (resolved is not null)
                {
                    tlkString = resolved;
                    return true;
                }
            }

            if (AssetDBCache.TryGetCachedActorTagStrRef(game, normalized, out int cachedStrRef)
                && cachedStrRef > 0
                && cachedStrRef != primaryStrRef)
            {
                string resolved = CleanTlkString(TLKManagerWPF.GlobalFindStrRefbyID(cachedStrRef, game, package));
                if (resolved is not null)
                {
                    tlkString = resolved;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Formats <paramref name="tag"/> with its linked TLK string next to it, e.g. <c>global_hackett (Admiral Hackett)</c>.
        /// Returns <paramref name="tag"/> unchanged when no distinct TLK string is found.
        /// </summary>
        public static string FormatTag(string tag, IMEPackage package) =>
            package is null ? tag : FormatTag(tag, package.Game, package);

        /// <summary>
        /// Formats <paramref name="tag"/> with its linked TLK string next to it, e.g. <c>global_hackett (Admiral Hackett)</c>.
        /// Returns <paramref name="tag"/> unchanged when no distinct TLK string is found.
        /// </summary>
        public static string FormatTag(string tag, MEGame game, IMEPackage package = null)
        {
            if (string.IsNullOrWhiteSpace(tag))
            {
                return tag;
            }

            if (TryGetTlkString(tag, game, package, out string tlkString)
                && !string.Equals(tlkString, tag.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return $"{tag} ({tlkString})";
            }

            return tag;
        }

        /// <summary>
        /// Formats <paramref name="tag"/> with its linked TLK string using an inline separator suitable for text already
        /// inside parentheses, e.g. <c>global_hackett - Admiral Hackett</c>.
        /// </summary>
        public static string FormatTagInline(string tag, IMEPackage package) =>
            package is null ? tag : FormatTagInline(tag, package.Game, package);

        /// <summary>
        /// Formats <paramref name="tag"/> with its linked TLK string using an inline separator suitable for text already
        /// inside parentheses, e.g. <c>global_hackett - Admiral Hackett</c>.
        /// </summary>
        public static string FormatTagInline(string tag, MEGame game, IMEPackage package = null)
        {
            if (string.IsNullOrWhiteSpace(tag))
            {
                return tag;
            }

            if (TryGetTlkString(tag, game, package, out string tlkString)
                && !string.Equals(tlkString, tag.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return $"{tag} - {tlkString}";
            }

            return tag;
        }

        /// <summary>
        /// Formats a resolved conversation/track owner tag, e.g. <c>owner (hench_liara - Liara)</c>.
        /// </summary>
        public static string FormatOwnerTag(string ownerTag, IMEPackage package, string ownerLabel = "owner") =>
            package is null
                ? (string.IsNullOrWhiteSpace(ownerTag) ? ownerLabel : $"{ownerLabel} ({ownerTag})")
                : FormatOwnerTag(ownerTag, package.Game, package, ownerLabel);

        /// <summary>
        /// Formats a resolved conversation/track owner tag, e.g. <c>owner (hench_liara - Liara)</c>.
        /// </summary>
        public static string FormatOwnerTag(string ownerTag, MEGame game, IMEPackage package = null, string ownerLabel = "owner")
        {
            if (string.IsNullOrWhiteSpace(ownerTag))
            {
                return ownerLabel;
            }

            return $"{ownerLabel} ({FormatTagInline(ownerTag, game, package)})";
        }

        /// <summary>
        /// Returns <c>true</c> if <paramref name="propertyName"/> is an Unreal property that holds actor, object, or speaker tags.
        /// </summary>
        public static bool IsTagPropertyName(string propertyName)
        {
            if (string.IsNullOrWhiteSpace(propertyName))
            {
                return false;
            }

            if (propertyName.Equals("Tag", StringComparison.OrdinalIgnoreCase)
                || propertyName.Equals("m_nmSFXFindActor", StringComparison.OrdinalIgnoreCase)
                || propertyName.Equals("m_nmFindActor", StringComparison.OrdinalIgnoreCase)
                || propertyName.Equals("m_aSpeakerList", StringComparison.OrdinalIgnoreCase)
                || propertyName.Equals("aSpeakerList", StringComparison.OrdinalIgnoreCase)
                || propertyName.Equals("GroupName", StringComparison.OrdinalIgnoreCase)
                || propertyName.Equals("LookAtGroupName", StringComparison.OrdinalIgnoreCase)
                || propertyName.Equals("m_nmLookAtActor", StringComparison.OrdinalIgnoreCase)
                || propertyName.Equals("m_nmTargetActor", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            int idx = 0;
            while ((idx = propertyName.IndexOf("Tag", idx, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                int after = idx + 3;
                if (after == propertyName.Length)
                {
                    return true;
                }

                char next = propertyName[after];
                if (next == '_' || char.IsUpper(next))
                {
                    return true;
                }

                if ((next == 's' || next == 'S')
                    && (after + 1 == propertyName.Length || propertyName[after + 1] == '_' || char.IsUpper(propertyName[after + 1])))
                {
                    return true;
                }

                idx = after;
            }

            return false;
        }

        /// <summary>
        /// Strips wrapping quotes and rejects sentinel "No Data" responses from TLK lookups.
        /// </summary>
        public static string CleanTlkString(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            string trimmed = raw.Trim();
            if (IsUnavailableTlkValue(trimmed))
            {
                return null;
            }

            if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
            {
                trimmed = trimmed[1..^1].Trim();
            }

            trimmed = trimmed.ReplaceLineEndings(" ").Trim();
            if (string.IsNullOrWhiteSpace(trimmed) || IsUnavailableTlkValue(trimmed))
            {
                return null;
            }

            return trimmed;
        }

        private static bool IsUnavailableTlkValue(string value) =>
            string.Equals(value, "No Data", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "UDK String Refs Not Supported", StringComparison.OrdinalIgnoreCase);

        private static string NormalizeTag(string tag)
        {
            string trimmed = tag?.Trim();
            if (string.IsNullOrWhiteSpace(trimmed)
                || string.Equals(trimmed, "None", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return trimmed;
        }

        internal static void SetTagDatabaseForTesting(IReadOnlyDictionary<string, int> entries)
        {
            lock (LoadLock)
            {
                var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                if (entries is not null)
                {
                    foreach (var (key, strRef) in entries)
                    {
                        string normalized = NormalizeTag(key);
                        if (normalized is not null && strRef > 0)
                        {
                            map[normalized] = strRef;
                        }
                    }
                }
                Volatile.Write(ref _tagStrRefs, map);
            }
        }

        internal static void ResetTagDatabaseForTesting()
        {
            lock (LoadLock)
            {
                _actorDatabasePath = Path.Combine(AppDirectories.ExecFolder, "ActorTagdb.json");
                Volatile.Write(ref _tagStrRefs, null);
            }
        }
    }
}
