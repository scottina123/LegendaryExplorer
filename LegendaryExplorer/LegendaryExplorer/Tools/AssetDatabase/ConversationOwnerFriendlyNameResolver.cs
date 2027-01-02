using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;

namespace LegendaryExplorer.Tools.AssetDatabase
{
    internal static class ConversationOwnerFriendlyNameResolver
    {
        private static readonly Lock InFlightLock = new();
        private static readonly Dictionary<string, Task<string>> InFlightResolutions = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Invalidates cached owner friendly name data for <paramref name="package"/>.
        /// </summary>
        public static void InvalidatePackage(IMEPackage package)
        {
            ConversationOwnerTagResolver.InvalidatePackage(package);
            string filePath = package?.FilePath;
            if (string.IsNullOrEmpty(filePath))
            {
                return;
            }

            string convPrefix = $"CONV|{filePath}|";
            string expPrefix = $"EXP|{filePath}|";
            lock (InFlightLock)
            {
                List<string> toRemove = null;
                foreach (string key in InFlightResolutions.Keys)
                {
                    if (key.StartsWith(convPrefix, StringComparison.OrdinalIgnoreCase)
                        || key.StartsWith(expPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        toRemove ??= [];
                        toRemove.Add(key);
                    }
                }

                if (toRemove != null)
                {
                    foreach (string key in toRemove)
                    {
                        InFlightResolutions.Remove(key);
                    }
                }
            }
        }

        /// <summary>
        /// Fast, non-blocking lookup for a conversation's owner friendly name.
        /// Never reads external files on the caller's thread and does not require an Asset Database scan.
        /// Returns true if the result is definitive (setting disabled, found in package, or already cached),
        /// or false if an async sibling-file resolution can be queued via <see cref="ResolveConversationOwnerFriendlyNameAsync"/>.
        /// </summary>
        public static bool TryGetConversationOwnerFriendlyName(
            IMEPackage package,
            string conversationName,
            out string ownerFriendlyName)
        {
            ownerFriendlyName = null;
            if (!Settings.Global_UseOwnerFriendlyNames || package == null || string.IsNullOrWhiteSpace(conversationName))
            {
                return true;
            }

            bool resolved = ConversationOwnerTagResolver.TryGetOwnerTagForConversation(
                package,
                conversationName,
                allowSiblingFileScan: false,
                out ownerFriendlyName);
            if (!string.IsNullOrWhiteSpace(ownerFriendlyName))
            {
                return true;
            }

            if (AssetDBCache.TryGetCachedConversationOwner(package.Game, conversationName, out string dbOwner))
            {
                ownerFriendlyName = dbOwner;
                return true;
            }

            if (resolved && !AssetDBCache.HasCachedDatabase(package.Game) && AssetDBCache.HasDatabaseFileOnDisk(package.Game))
            {
                return false;
            }

            return resolved;
        }

        /// <summary>
        /// Fast, non-blocking lookup for a BioConversation export's owner friendly name.
        /// </summary>
        public static bool TryGetConversationOwnerFriendlyName(
            ExportEntry conversationExport,
            out string ownerFriendlyName)
        {
            ownerFriendlyName = null;
            if (conversationExport?.ClassName != "BioConversation")
            {
                return true;
            }

            return TryGetConversationOwnerFriendlyName(
                conversationExport.FileRef,
                conversationExport.ObjectName.Instanced,
                out ownerFriendlyName);
        }

        /// <summary>
        /// Fast, non-blocking lookup for an export's resolved Owner actor tag (e.g. an InterpTrack/InterpGroup
        /// with m_nmSFXFindActor = Owner, or a BioConversation). Never performs disk I/O.
        /// </summary>
        public static bool TryGetOwnerFriendlyNameForExport(ExportEntry export, out string ownerFriendlyName)
        {
            ownerFriendlyName = null;
            if (!Settings.Global_UseOwnerFriendlyNames || export?.FileRef == null)
            {
                return true;
            }

            bool resolved = ConversationOwnerTagResolver.TryGetOwnerTagForExport(
                export,
                allowSiblingFileScan: false,
                out ownerFriendlyName);
            if (!string.IsNullOrWhiteSpace(ownerFriendlyName))
            {
                return true;
            }

            if (TryFindEnclosingConversationName(export, out string convName))
            {
                if (AssetDBCache.TryGetCachedConversationOwner(export.FileRef.Game, convName, out string dbOwner))
                {
                    ownerFriendlyName = dbOwner;
                    return true;
                }

                if (resolved && !AssetDBCache.HasCachedDatabase(export.FileRef.Game) && AssetDBCache.HasDatabaseFileOnDisk(export.FileRef.Game))
                {
                    return false;
                }
            }

            return resolved;
        }

        /// <summary>
        /// Deduplicated background resolution for a conversation's owner friendly name (including sibling files
        /// such as base packages for _LOC_INT files). Does not require an Asset Database scan.
        /// </summary>
        public static Task<string> ResolveConversationOwnerFriendlyNameAsync(
            IMEPackage package,
            string conversationName,
            CancellationToken cancellationToken = default)
        {
            if (!Settings.Global_UseOwnerFriendlyNames || package == null || string.IsNullOrWhiteSpace(conversationName))
            {
                return Task.FromResult<string>(null);
            }

            if (TryGetConversationOwnerFriendlyName(package, conversationName, out var cached))
            {
                return Task.FromResult(cached);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult<string>(null);
            }

            string key = $"CONV|{package.FilePath}|{conversationName}";
            return RunDeduplicatedAsync(key, async () =>
            {
                if (!Settings.Global_UseOwnerFriendlyNames)
                {
                    return null;
                }

                ConversationOwnerTagResolver.TryGetOwnerTagForConversation(
                    package,
                    conversationName,
                    allowSiblingFileScan: true,
                    out var resolved);
                if (!string.IsNullOrWhiteSpace(resolved))
                {
                    return resolved;
                }

                return await AssetDBCache.GetConversationOwnerAsync(package.Game, conversationName).ConfigureAwait(false);
            }, cancellationToken);
        }

        /// <summary>
        /// Deduplicated background resolution for a BioConversation export's owner friendly name.
        /// </summary>
        public static Task<string> ResolveConversationOwnerFriendlyNameAsync(
            ExportEntry conversationExport,
            CancellationToken cancellationToken = default)
        {
            if (conversationExport?.ClassName != "BioConversation")
            {
                return Task.FromResult<string>(null);
            }

            return ResolveConversationOwnerFriendlyNameAsync(
                conversationExport.FileRef,
                conversationExport.ObjectName.Instanced,
                cancellationToken);
        }

        /// <summary>
        /// Deduplicated background resolution for any export's Owner actor tag (BioConversation or InterpTrack/Group/Data).
        /// </summary>
        public static Task<string> ResolveOwnerFriendlyNameForExportAsync(
            ExportEntry export,
            CancellationToken cancellationToken = default)
        {
            if (!Settings.Global_UseOwnerFriendlyNames || export?.FileRef == null)
            {
                return Task.FromResult<string>(null);
            }

            if (export.ClassName == "BioConversation")
            {
                return ResolveConversationOwnerFriendlyNameAsync(export, cancellationToken);
            }

            if (TryGetOwnerFriendlyNameForExport(export, out var cached))
            {
                return Task.FromResult(cached);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult<string>(null);
            }

            string key = $"EXP|{export.FileRef.FilePath}|{export.UIndex}";
            return RunDeduplicatedAsync(key, async () =>
            {
                if (!Settings.Global_UseOwnerFriendlyNames)
                {
                    return null;
                }

                ConversationOwnerTagResolver.TryGetOwnerTagForExport(
                    export,
                    allowSiblingFileScan: true,
                    out var resolved);
                if (!string.IsNullOrWhiteSpace(resolved))
                {
                    return resolved;
                }

                if (TryFindEnclosingConversationName(export, out string convName))
                {
                    return await AssetDBCache.GetConversationOwnerAsync(export.FileRef.Game, convName).ConfigureAwait(false);
                }

                return null;
            }, cancellationToken);
        }

        public static string FormatOwnerDisplayName(string ownerFriendlyName, string ownerName = "owner", IMEPackage package = null)
        {
            if (string.IsNullOrWhiteSpace(ownerFriendlyName))
            {
                return ownerName;
            }

            return package is not null
                ? ActorTagLookup.FormatOwnerTag(ownerFriendlyName, package, ownerName)
                : $"{ownerName} ({ownerFriendlyName})";
        }

        public static string GetConversationOwnerDisplayName(ExportEntry conversationExport, string ownerName = "owner")
        {
            if (conversationExport?.ClassName != "BioConversation")
            {
                return ownerName;
            }

            TryGetConversationOwnerFriendlyName(conversationExport, out var ownerFriendlyName);
            return FormatOwnerDisplayName(ownerFriendlyName, ownerName, conversationExport.FileRef);
        }

        public static string GetConversationSpeakerDisplay(
            ExportEntry conversationExport,
            int speakerIndex,
            IReadOnlyList<string> cachedSpeakers = null,
            string cachedOwnerDisplayName = null)
        {
            if (conversationExport?.ClassName != "BioConversation")
            {
                return null;
            }

            return speakerIndex switch
            {
                -3 => "None",
                -2 => ActorTagLookup.FormatTag("player", conversationExport.FileRef),
                -1 => cachedOwnerDisplayName ?? GetConversationOwnerDisplayName(conversationExport),
                >= 0 => FormatSpeakerTag(
                    cachedSpeakers != null
                        ? (speakerIndex < cachedSpeakers.Count ? cachedSpeakers[speakerIndex] : null)
                        : GetSpeakerName(conversationExport, speakerIndex),
                    conversationExport.FileRef),
                _ => null
            };
        }

        private static string FormatSpeakerTag(string speakerTag, IMEPackage package) =>
            string.IsNullOrWhiteSpace(speakerTag) ? speakerTag : ActorTagLookup.FormatTag(speakerTag, package);

        /// <summary>
        /// Extracts speaker names once from already-parsed BioConversation properties to avoid
        /// re-deserializing the export binary on every nSpeakerIndex / nListenerIndex property.
        /// </summary>
        public static IReadOnlyList<string> ExtractSpeakerNames(PropertyCollection properties, MEGame game)
        {
            if (properties == null)
            {
                return [];
            }

            if (!game.IsGame3())
            {
                var speakers = properties.GetProp<ArrayProperty<StructProperty>>("m_SpeakerList");
                if (speakers == null || speakers.Count == 0)
                {
                    return [];
                }

                var result = new string[speakers.Count];
                for (int i = 0; i < speakers.Count; i++)
                {
                    result[i] = speakers[i].GetProp<NameProperty>("sSpeakerTag")?.Value.Instanced;
                }

                return result;
            }
            else
            {
                var speakers = properties.GetProp<ArrayProperty<NameProperty>>("m_aSpeakerList");
                if (speakers == null || speakers.Count == 0)
                {
                    return [];
                }

                var result = new string[speakers.Count];
                for (int i = 0; i < speakers.Count; i++)
                {
                    result[i] = speakers[i].Value.Instanced;
                }

                return result;
            }
        }

        public static string GetEntryDisplayText(IEntry entry)
        {
            return GetEntryDisplayText(entry, out _);
        }

        public static string GetEntryDisplayText(IEntry entry, out bool needsAsyncResolution)
        {
            needsAsyncResolution = false;
            if (entry is ExportEntry { ClassName: "BioConversation" } conversationExport
                && Settings.Global_UseOwnerFriendlyNames)
            {
                bool resolvedNow = TryGetConversationOwnerFriendlyName(conversationExport, out var ownerFriendlyName);
                needsAsyncResolution = !resolvedNow;
                if (!string.IsNullOrWhiteSpace(ownerFriendlyName))
                {
                    return $"{conversationExport.InstancedFullPath} [{FormatOwnerDisplayName(ownerFriendlyName, package: conversationExport.FileRef)}]";
                }
            }

            return entry?.InstancedFullPath;
        }

        public static string FormatBioConversationEntryDisplayText(ExportEntry conversationExport, string ownerFriendlyName)
        {
            if (conversationExport == null)
            {
                return null;
            }

            return !string.IsNullOrWhiteSpace(ownerFriendlyName)
                ? $"{conversationExport.InstancedFullPath} [{FormatOwnerDisplayName(ownerFriendlyName, package: conversationExport.FileRef)}]"
                : conversationExport.InstancedFullPath;
        }

        private static Task<string> RunDeduplicatedAsync(string key, Func<Task<string>> work, CancellationToken cancellationToken)
        {
            Task<string> sharedTask;
            lock (InFlightLock)
            {
                if (!InFlightResolutions.TryGetValue(key, out sharedTask))
                {
                    Task<string> createdTask = null;
                    createdTask = Task.Run(async () =>
                    {
                        try
                        {
                            return await work().ConfigureAwait(false);
                        }
                        finally
                        {
                            lock (InFlightLock)
                            {
                                if (InFlightResolutions.TryGetValue(key, out var active) && ReferenceEquals(active, createdTask))
                                {
                                    InFlightResolutions.Remove(key);
                                }
                            }
                        }
                    });
                    InFlightResolutions[key] = createdTask;
                    sharedTask = createdTask;
                }
            }

            if (!cancellationToken.CanBeCanceled)
            {
                return sharedTask;
            }

            return WaitWithCancellationAsync(sharedTask, cancellationToken);
        }

        private static bool TryFindEnclosingConversationName(ExportEntry export, out string conversationName)
        {
            conversationName = null;
            if (export?.FileRef is not { } pcc)
            {
                return false;
            }

            if (export.ClassName == "BioConversation")
            {
                conversationName = export.ObjectName.Instanced;
                return !string.IsNullOrWhiteSpace(conversationName);
            }

            // Walk up to find a sibling BioConversation under an enclosing Package (e.g. cermir_miranda_m_D -> cermir_miranda_m_dlg).
            int guard = 0;
            for (IEntry current = export.Parent; current != null && guard++ < 64; current = current.Parent)
            {
                if (current.ClassName == "Package")
                {
                    string matched = null;
                    int count = 0;
                    foreach (ExportEntry exp in pcc.Exports)
                    {
                        if (exp.idxLink == current.UIndex && exp.ClassName == "BioConversation")
                        {
                            matched = exp.ObjectName.Instanced;
                            if (++count > 1)
                            {
                                break;
                            }
                        }
                    }

                    if (count == 1 && !string.IsNullOrWhiteSpace(matched))
                    {
                        conversationName = matched;
                        return true;
                    }
                }
            }

            return false;
        }

        private static async Task<string> WaitWithCancellationAsync(Task<string> task, CancellationToken cancellationToken)
        {
            try
            {
                return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        private static string GetSpeakerName(ExportEntry conversationExport, int speakerIndex)
        {
            if (speakerIndex < 0)
            {
                return null;
            }

            if (!conversationExport.FileRef.Game.IsGame3())
            {
                var speakers = conversationExport.GetProperty<ArrayProperty<StructProperty>>("m_SpeakerList");
                if (speakers != null && speakerIndex < speakers.Count)
                {
                    return speakers[speakerIndex].GetProp<NameProperty>("sSpeakerTag")?.Value.Instanced;
                }
            }
            else
            {
                var speakers = conversationExport.GetProperty<ArrayProperty<NameProperty>>("m_aSpeakerList");
                if (speakers != null && speakerIndex < speakers.Count)
                {
                    return speakers[speakerIndex].Value.Instanced;
                }
            }

            return null;
        }
    }
}
