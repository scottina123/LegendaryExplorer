using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;

namespace LegendaryExplorerCore.Sound.Wwise;

public class WwiseHelper
{
    /// <summary>
    /// Extracts the TLK ID embedded in a dialogue WwiseEvent name.
    /// </summary>
    public static int? GetTlkIdFromWwiseEventName(string eventName)
    {
        if (string.IsNullOrWhiteSpace(eventName))
        {
            return null;
        }

        Match match = Regex.Match(eventName, @"^VO_(\d+)(?:_|$)", RegexOptions.IgnoreCase);
        return match.Success
               && int.TryParse(match.Groups[1].Value, out int tlkId)
               && tlkId > 0
            ? tlkId
            : null;
    }

    /// <summary>
    /// Extracts the TLK ID embedded in a dialogue WwiseStream name.
    /// </summary>
    public static int? GetTlkIdFromWwiseStreamName(string streamName)
    {
        if (string.IsNullOrWhiteSpace(streamName))
        {
            return null;
        }

        Match match = Regex.Match(streamName, @"(?<!\d)(\d{6,})(?!\d)");
        return match.Success && int.TryParse(match.Groups[1].Value, out int tlkId) ? tlkId : null;
    }

    /// <summary>
    /// Tests a resolved WwiseStream TLK ID and subtitle against the Binary Interpreter filter.
    /// </summary>
    public static bool MatchesWwiseStreamTlkFilter(int? tlkId, string subtitle, string filterText)
    {
        if (string.IsNullOrWhiteSpace(filterText))
        {
            return true;
        }

        string filter = filterText.Trim();
        return (int.TryParse(filter, out int numericFilter) && numericFilter == tlkId)
               || (tlkId?.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false)
               || (subtitle?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    /// <summary>
    /// Gets the local WwiseStream exports referenced by a WwiseEvent.
    /// </summary>
    public static IReadOnlyList<ExportEntry> GetReferencedWwiseStreams(ExportEntry wwiseEventExport) =>
        GetReferencedWwiseStreamEntries(wwiseEventExport).OfType<ExportEntry>().ToList();

    /// <summary>
    /// Gets the WwiseStream imports and exports referenced by a WwiseEvent, without resolving imports.
    /// </summary>
    /// <remarks>
    /// ME2/ME3/LE3 store stream references in the event binary, while LE2 stores them in the
    /// References property. Both locations are checked so this also handles converted events.
    /// </remarks>
    public static IReadOnlyList<IEntry> GetReferencedWwiseStreamEntries(ExportEntry wwiseEventExport)
    {
        if (wwiseEventExport?.ClassName != "WwiseEvent")
        {
            return [];
        }

        var streams = new List<IEntry>();
        var seenStreams = new HashSet<int>();

        void AddStream(int uIndex)
        {
            if (!wwiseEventExport.FileRef.IsEntry(uIndex) || !seenStreams.Add(uIndex))
            {
                return;
            }

            IEntry stream = wwiseEventExport.FileRef.GetEntry(uIndex);
            if (stream.ClassName == "WwiseStream")
            {
                streams.Add(stream);
            }
        }

        WwiseEvent wwiseEvent = wwiseEventExport.GetBinaryData<WwiseEvent>();
        if (wwiseEvent.Links is not null)
        {
            foreach (WwiseEvent.WwiseEventLink link in wwiseEvent.Links)
            {
                if (link.WwiseStreams is not null)
                {
                    foreach (int streamUIndex in link.WwiseStreams)
                    {
                        AddStream(streamUIndex);
                    }
                }
            }
        }

        var references = wwiseEventExport.GetProperty<ArrayProperty<StructProperty>>("References");
        if (references is not null)
        {
            foreach (StructProperty reference in references)
            {
                var relationships = reference.GetProp<StructProperty>("Relationships");
                var referencedStreams = relationships?.GetProp<ArrayProperty<ObjectProperty>>("Streams");
                if (referencedStreams is null)
                {
                    continue;
                }

                foreach (ObjectProperty streamReference in referencedStreams)
                {
                    AddStream(streamReference.Value);
                }
            }
        }

        return streams;
    }

    /// <summary>
    /// Finds the unique referenced WwiseStream whose name matches a dialogue WwiseEvent's TLK ID and gender.
    /// Returns the sole referenced stream for non-dialogue events, or null when several references are ambiguous.
    /// </summary>
    public static ExportEntry GetMatchingReferencedWwiseStream(ExportEntry wwiseEventExport,
        IReadOnlyList<ExportEntry> referencedStreams = null)
    {
        if (wwiseEventExport?.ClassName != "WwiseEvent")
        {
            return null;
        }

        referencedStreams ??= GetReferencedWwiseStreams(wwiseEventExport);
        if (referencedStreams.Count == 1)
        {
            return referencedStreams[0];
        }

        string[] eventNameParts = wwiseEventExport.ObjectName.Name.Split('_');
        for (int i = 0; i < eventNameParts.Length - 1; i++)
        {
            if (!int.TryParse(eventNameParts[i], out int tlkId)
                || eventNameParts[i + 1] is not ("m" or "M" or "f" or "F"))
            {
                continue;
            }

            string gender = eventNameParts[i + 1].ToLowerInvariant();
            string paddedGenderedId = $"{tlkId:D8}_{gender}";
            string genderedId = $"_{tlkId}_{gender}";
            List<ExportEntry> genderMatches = referencedStreams
                .Where(stream => stream.ObjectName.Name.Contains(paddedGenderedId, StringComparison.OrdinalIgnoreCase)
                              || stream.ObjectName.Name.Contains(genderedId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (genderMatches.Count == 1)
            {
                return genderMatches[0];
            }

            string paddedId = $"{tlkId:D8}";
            string delimitedId = $"_{tlkId}_";
            List<ExportEntry> idMatches = referencedStreams
                .Where(stream => stream.ObjectName.Name.Contains(paddedId, StringComparison.OrdinalIgnoreCase)
                              || stream.ObjectName.Name.Contains(delimitedId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            return idMatches.Count == 1 ? idMatches[0] : null;
        }

        return null;
    }

    /// <summary>
    /// Gets the WwiseEvents whose uniquely matched audio is the supplied WwiseStream.
    /// This excludes events that merely include the stream in a larger, ambiguous reference list.
    /// </summary>
    public static IReadOnlyList<ExportEntry> GetMatchingWwiseEvents(ExportEntry wwiseStreamExport)
    {
        if (wwiseStreamExport?.ClassName != "WwiseStream")
        {
            return [];
        }

        var matchingEvents = new List<ExportEntry>();
        foreach (ExportEntry wwiseEvent in wwiseStreamExport.FileRef.Exports.Where(exp => exp.ClassName == "WwiseEvent"))
        {
            IReadOnlyList<ExportEntry> referencedStreams = GetReferencedWwiseStreams(wwiseEvent);
            if (referencedStreams.Any(stream => stream.UIndex == wwiseStreamExport.UIndex)
                && GetMatchingReferencedWwiseStream(wwiseEvent, referencedStreams)?.UIndex == wwiseStreamExport.UIndex)
            {
                matchingEvents.Add(wwiseEvent);
            }
        }

        return matchingEvents;
    }

    /// <summary>Computes the Wwise short ID: FNV-1 over the name's UTF-8 bytes, with ASCII capitals folded.</summary>
    public static uint GetId(string name)
    {
        uint hash = 2166136261;
        foreach (byte character in Encoding.UTF8.GetBytes(name))
        {
            // The SDK folds ASCII capitals on the UTF-8 byte sequence; Unicode bytes
            // remain unchanged, unlike applying ToLowerInvariant to UTF-16 characters.
            byte folded = character is >= (byte)'A' and <= (byte)'Z'
                ? (byte)(character + ('a' - 'A'))
                : character;
            hash = unchecked(hash * 16777619) ^ folded;
        }
        return hash;
    }

    internal static uint Hash(ReadOnlySpan<byte> data)
    {
        uint hash = 2166136261;
        foreach (byte b in data)
            hash = unchecked(hash * 16777619) ^ b;
        return hash;
    }

    /// <summary>Updates ME3 event durations in milliseconds and matching LE3 voice events in seconds.</summary>
    public static void UpdateReferencedWwiseEventLengths(ExportEntry wwiseStreamExport, float streamLengthInMs)
    {
        if (!wwiseStreamExport.Game.IsGame3()) return;
        var events = wwiseStreamExport.GetEntriesThatReferenceThisOne().Keys.OfType<ExportEntry>()
            .Where(e => e.ClassName == "WwiseEvent" && (e.Game == MEGame.ME3 || MatchesVoice(e, wwiseStreamExport)));
        var originals = new Dictionary<ExportEntry, byte[]>();
        try
        {
            foreach (var entry in events)
            {
                originals.Add(entry, entry.Data);
                entry.WriteProperty(entry.Game == MEGame.ME3
                    ? new FloatProperty(streamLengthInMs, "DurationMilliseconds")
                    : new FloatProperty(streamLengthInMs / 1000, "DurationSeconds"));
            }
        }
        catch
        {
            foreach (var (entry, data) in originals) entry.Data = data;
            throw;
        }
    }

    /// <summary>Refreshes existing duration properties from the linked streams in a Game 3 package.</summary>
    public static void RefreshEventDurations(IMEPackage package)
    {
        if (!package.Game.IsGame3()) return;
        bool milliseconds = package.Game == MEGame.ME3;
        foreach (var entry in package.Exports.Where(e => e.ClassName == "WwiseEvent" && !e.IsDefaultObject))
        {
            var property = entry.GetProperty<FloatProperty>(milliseconds ? "DurationMilliseconds" : "DurationSeconds");
            if (property == null) continue;
            var streams = entry.GetBinaryData<WwiseEvent>().Links[0].WwiseStreams
                .Select(index => package.GetEntry(index)).OfType<ExportEntry>()
                .Where(e => e.ClassName == "WwiseStream").ToList();
            if (streams.Count == 0) continue;
            var selected = streams.Count == 1 ? streams[0] : streams.FirstOrDefault(s => MatchesVoice(entry, s)) ?? streams[0];
            if (selected.GetBinaryData<WwiseStream>().GetAudioInfo()?.GetLength() is not TimeSpan duration || duration <= TimeSpan.Zero)
                continue;
            property.Value = (float)(milliseconds ? duration.TotalMilliseconds : duration.TotalSeconds);
            entry.WriteProperty(property);
        }
    }

    // A bank can link several voice lines to each event. Match the TLK ID and the player's gender.
    private static bool MatchesVoice(ExportEntry entry, ExportEntry stream)
    {
        var voice = entry.ObjectNameString.Split('_');
        if (voice.Length < 2 || !voice[0].Equals("VO", StringComparison.OrdinalIgnoreCase)
            || !int.TryParse(voice[1], out int id) || id == 0) return false;
        var parts = stream.ObjectNameString.Split('_', ',');
        for (int i = parts.Length - 1; i > 0; i--)
        {
            if (!int.TryParse(parts[i], out int streamId)) continue;
            if (id != streamId) return false;
            if (!stream.ObjectNameString.Contains("player_", StringComparison.OrdinalIgnoreCase)) return true;
            return voice.Length > 2 && i + 1 < parts.Length &&
                   voice[2].Equals(parts[i + 1], StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }
}
