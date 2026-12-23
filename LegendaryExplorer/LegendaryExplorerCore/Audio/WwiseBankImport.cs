using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;

namespace LegendaryExplorerCore.Audio
{
    /// <summary>
    /// Used only for WwiseBank import
    /// </summary>
    internal class WwiseStreamedFileReference
    {
        public uint Id { get; set; }
        public string Language { get; set; }
        public string Shortname { get; set; }
        public string WemPath { get; set; }
    }

    /// <summary>
    /// Handles importing a .bnk file into a package file and setting up relevant data
    /// </summary>
    public static class WwiseBankImport
    {
        /// <summary>
        /// Handles importing a soundbank file from disk to the specified package. SoundbanksInfo.xml must exist next to the bank.
        /// </summary>
        /// <param name="bankPath">Path to the bnk file</param>
        /// <param name="useWwiseObjectNames">If we should use the wwise object names (in editor/left) (BankName.txt) or the on-disk filenames (SoundBankInfo.xml)</param>
        /// <param name="package">The target package to install to</param>
        /// <returns>String error message, or null if successful.</returns>
        public static string ImportBank(string bankPath,
            bool useWwiseObjectNames,
            IMEPackage package,
            bool importNewStreamsOnly = false,
            string wwiseLanguage = null,
            XDocument preloadedInfoDoc = null,
            string bankPackageName = null,
            string bankStreamingAudioPackageName = null,
            string afcName = null,
            ExportEntry targetBankExport = null)
        {
            var bankName = Path.GetFileNameWithoutExtension(bankPath);
            var bankNameWithExtension = Path.GetFileName(bankPath);
            bool hasExplicitAfcName = !string.IsNullOrWhiteSpace(afcName);
            string requestedAfcName = hasExplicitAfcName ? afcName.Trim() : bankName;
            string afcBaseName = requestedAfcName.EndsWith(".afc", StringComparison.OrdinalIgnoreCase)
                ? requestedAfcName[..^4]
                : requestedAfcName;
            if (string.IsNullOrWhiteSpace(afcBaseName) || afcBaseName is "." or ".." ||
                !string.Equals(requestedAfcName, Path.GetFileName(requestedAfcName), StringComparison.Ordinal) ||
                afcBaseName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return "AFC name must be a valid file name without a directory path.";
            }

            if (targetBankExport != null &&
                (targetBankExport.ClassName != "WwiseBank" ||
                 !ReferenceEquals(targetBankExport.FileRef, package) ||
                 !targetBankExport.ObjectNameString.Equals(bankName, StringComparison.OrdinalIgnoreCase)))
            {
                return "The selected target bank does not match the generated bank.";
            }

            // Preprocessing
            var generatedDir = Directory.GetParent(bankPath).FullName;
            string soundBankInfoXmlPath = null;
            if (preloadedInfoDoc == null)
            {
                soundBankInfoXmlPath = Path.Combine(generatedDir, "SoundbanksInfo.xml");
                if (!File.Exists(soundBankInfoXmlPath))
                {
                    // Try parent. This may be localized
                    soundBankInfoXmlPath = Path.Combine(Directory.GetParent(soundBankInfoXmlPath).Parent.FullName, "SoundbanksInfo.xml");
                    if (!File.Exists(soundBankInfoXmlPath))
                        return "SoundbanksInfo.xml file was not found next to the .bnk file or in the directory above it (localized)!";
                }
            }

            // Get info about what we need to do
            var infoDoc = preloadedInfoDoc ?? XDocument.Load(soundBankInfoXmlPath);

            var allStreamedFiles = infoDoc.Root.Descendants("StreamedFiles").Descendants("File").Select(x => new WwiseStreamedFileReference()
            {
                Id = uint.Parse(x.Attribute("Id")?.Value),
                Language = x.Attribute("Language")?.Value,
                Shortname = x.Element("ShortName").Value,
                WemPath = x.Element("Path").Value
            }).ToList();

            if (useWwiseObjectNames)
            {
                var resultFile = Path.GetFileNameWithoutExtension(bankPath) + @".txt";
                var outputResults = Path.Combine(generatedDir, resultFile);
                if (!File.Exists(outputResults))
                    return $"{resultFile} file was not found next to the .bnk file!";

                var lines = File.ReadAllLines(outputResults);
                bool isParsing = false;
                foreach (var line in lines)
                {
                    if (!isParsing && line.StartsWith("Streamed Audio\tID\tName"))
                    {
                        // Start of results table
                        isParsing = true;
                        continue;
                    }

                    if (!isParsing || string.IsNullOrWhiteSpace(line))
                        continue; // Do not parse anything until we have hit the first line.

                    var info = line.Split('\t');
                    var id = uint.Parse(info[1]);
                    var streamedInfo = allStreamedFiles.FirstOrDefault(x => x.Id == id);
                    streamedInfo.Shortname = info[2];
                }
            }

            var soundBankChunk = infoDoc.Root.Descendants("SoundBank").FirstOrDefault(b => b.Element("ShortName").Value == bankName);

            var localization = GetMELocalizationFromWwiseLocalization(soundBankChunk.Attribute("Language").Value);
            bool localised = localization != MELocalization.None;
            var eventInfos = soundBankChunk.Element("IncludedEvents").Descendants("Event").Select(x => new
            {
                Id = uint.Parse(x.Attribute("Id")?.Value),
                Name = x.Attribute("Name")?.Value,
                MinDur = x.Attribute("DurationMin")?.Value,
                MaxDur = x.Attribute("DurationMax")?.Value
            }).ToList();

            var referencedStreamingAudioIds = soundBankChunk.Element("ReferencedStreamedFiles")?.Descendants("File")
                .Select(x => uint.Parse(x.Attribute("Id").Value));
            var referencedStreamingAudio = referencedStreamingAudioIds != null
                ? allStreamedFiles.Where(x => referencedStreamingAudioIds.Contains(x.Id))
                    .OrderBy(x => ExtractLargestNumber(x.Shortname))
                : null;

            string requestedBankPath = string.IsNullOrWhiteSpace(bankPackageName)
                ? null
                : $"{bankPackageName}.{bankName}";

            // Check if the bank exists as an import in the requested scope. When no explicit
            // package is supplied, retain the legacy name-only check.
            ImportEntry bankImport = targetBankExport == null
                ? requestedBankPath != null
                    ? package.FindImport(requestedBankPath)
                    : package.Imports.FirstOrDefault(i => i.ObjectNameString == bankName)
                : null;
            if(bankImport != null)
            {
                return "Bank Import found with that name, process can only work with local banks. Terminated.";
            }

            // An explicit package path is authoritative. This prevents a same-named bank under
            // another package (for example an old _D.audio import) from stealing an _S import.
            ExportEntry bankExport = targetBankExport ?? (requestedBankPath != null
                ? package.FindExport(requestedBankPath, "WwiseBank")
                : package.Exports.FirstOrDefault(x => x.ObjectNameString == bankName));
            var parentPackage = targetBankExport?.Parent ?? (requestedBankPath != null
                ? package.FindEntry(bankPackageName)
                : bankExport?.Parent);
            if (parentPackage == null)
            {
                parentPackage = package.FindEntry(bankPackageName ?? bankName);
                if (parentPackage == null)
                {
                    // Create container
                    parentPackage = ExportCreator.CreatePackageExport(package, bankPackageName ?? bankName);
                }
            }

            bankExport ??= package.FindExport($"{parentPackage.InstancedFullPath}.{bankName}", "WwiseBank");
            if (bankExport == null)
            {
                bankExport = WwisePackageSync.CreateAudioExport(package, bankName, "WwiseBank", parentPackage, localised);
            }

            if (targetBankExport == null)
            {
                bankExport.WriteProperty(new ObjectProperty(GetInitBankReference(package), "Parent"));
                // Id is stored as uint - we read as uint and then write as int as it's the same.
                bankExport.WriteProperty(new IntProperty((int)uint.Parse(soundBankChunk.Attribute("Id").Value), "Id"));
            }
            WwiseBank.WriteBankRaw(File.ReadAllBytes(bankPath), bankExport);

            // Prepare the AFC
            if (localization != MELocalization.None)
            {
                bankExport.WriteProperty(new BoolProperty(true, "IsLocalised")); // ME3/LE3. Unsure of LE2
                if (!hasExplicitAfcName)
                {
                    afcBaseName += $"_{localization.ToString().ToLower()}";
                }
            }

            var afcPath = Path.Combine(Directory.GetParent(package.FilePath).FullName, afcBaseName + ".afc");
            using var afcStream = File.Open(afcPath, FileMode.OpenOrCreate);
            afcStream.Seek(0, SeekOrigin.End);

            // Import the streams
            List<ExportEntry> streamExports = new List<ExportEntry>();
            
            if (referencedStreamingAudio != null)
            {
                if (bankStreamingAudioPackageName != null)
                {
                    parentPackage = package.FindExport($"{bankExport.Parent.InstancedFullPath}.{bankStreamingAudioPackageName}");
                    if (parentPackage == null)
                    {
                        parentPackage = ExportCreator.CreatePackageExport(package, bankStreamingAudioPackageName, bankExport.Parent);
                    }
                }
                else
                {
                    if (localization != MELocalization.None)
                    {
                        var localpath = package.FindExport($"{bankExport.Parent.InstancedFullPath}.{localization.ToString()}", "Package");
                        if(localpath == null)
                        {
                            parentPackage = ExportCreator.CreatePackageExport(package, localization.ToString(), bankExport.Parent);
                        }
                        else
                        {
                            parentPackage = localpath;
                        }
                    }
                }
                foreach (var streamInfo in referencedStreamingAudio)
                {
                    // A localized bank may share language-independent SFX with other languages.
                    bool streamLocalised = string.IsNullOrWhiteSpace(streamInfo.Language)
                        ? localised
                        : !streamInfo.Language.Trim().Equals("SFX", StringComparison.OrdinalIgnoreCase);
                    var exportName = GetExportNameFromShortname(streamInfo.Shortname);
                    var streamExport = package.FindExport($"{parentPackage.InstancedFullPath}.{exportName}",
                        "WwiseStream");
                    bool newStreamExport = false;
                    if (streamExport == null)
                    {
                        streamExport = WwisePackageSync.CreateAudioExport(package, exportName, "WwiseStream", parentPackage, streamLocalised);
                        newStreamExport = true;
                    }
                    else if (!importNewStreamsOnly && WwisePackageSync.IsSupportedGame(package.Game))
                    {
                        if (streamLocalised) streamExport.ObjectFlags |= UnrealFlags.EObjectFlags.LocalizedResource;
                        else streamExport.ObjectFlags &= ~UnrealFlags.EObjectFlags.LocalizedResource;
                    }

                    PropertyCollection p = new PropertyCollection();
                    if (!importNewStreamsOnly || newStreamExport)
                    {
                        if (package.Game.IsLEGame3())
                        {
                            // LE3
                            p.Add(new NameProperty(afcBaseName, "Filename"));
                            p.Add(new IntProperty((int)streamInfo.Id, "Id"));
                        }
                        else
                        {
                            // LE2
                            p.Add(new NameProperty(afcBaseName, "Filename"));
                            p.Add(new NameProperty(afcBaseName, "BankName"));
                            p.Add(new IntProperty((int)streamInfo.Id, "Id"));
                        }
                    }
                    else
                    {
                        p = streamExport.GetProperties();
                        if (package.Game.IsLEGame3())
                        {
                            // LE3
                            p.AddOrReplaceProp(new IntProperty((int)streamInfo.Id, "Id"));
                        }
                        else
                        {
                            // LE2
                            p.AddOrReplaceProp(new IntProperty((int)streamInfo.Id, "Id"));
                        }
                    }

                    WwiseStream ws = new WwiseStream();
                    if (!importNewStreamsOnly || newStreamExport)
                    {
                        var wemPath =
                            Path.Combine(generatedDir,
                                $"{streamInfo.Id}.wem"); // Seems to dump here for non-localized audio.
                        ws.Id = (int)streamInfo.Id;
                        ws.DataOffset = (int)afcStream.Position;
                        var wemData = File.ReadAllBytes(wemPath);
                        afcStream.Write(wemData);
                        ws.DataSize = wemData.Length;
                        ws.Filename = afcBaseName; // This is needed internally for serialization
                        ws.BulkDataFlags = 0x1; // Stored externally, uncompressed

                        if (package.Game == MEGame.LE2)
                        {
                            // Not sure what these are but they are typically 0x1
                            ws.Unk1 = 0x1;
                            ws.Unk2 = 0x1;
                        }

                    }
                    else
                    {
                        ws = streamExport.GetBinaryData<WwiseStream>();
                    }

                    streamExport.WritePropertiesAndBinary(p, ws);
                    streamExports.Add(streamExport);
                }
            }

            // Import the events
            parentPackage = bankExport.Parent; //Events go next to bank. Reset.
            foreach (var eventInfo in eventInfos)
            {
                var eventExport = FindOrCreateEventExport(package, parentPackage, eventInfo.Name, localised);

                PropertyCollection p = new PropertyCollection();
                if (package.Game.IsLEGame3())
                {
                    // LE3
                    p.Add(new StructProperty("WwiseRelationships", false,
                        new ObjectProperty(bankExport, "Bank"))
                    { Name = "Relationships" });
                    p.Add(new IntProperty((int)eventInfo.Id, "Id"));
                    if(float.TryParse(eventInfo.MaxDur,out float maxDur) && float.TryParse(eventInfo.MinDur, out float minDur))
                    {
                        var duration = (maxDur + minDur) / 2;
                        p.Add(new FloatProperty(duration, "DurationSeconds")); //for duration wwise project must be set to export them - project settings -> soundbanks -> estimated duration
                    }
                    if (localization != MELocalization.None)
                    {
                        p.Add(new BoolProperty(true, "IsLocalised"));
                    }

                }
                else
                {
                    // LE2

                    var references = new ArrayProperty<StructProperty>("References");
                    var platProps = new PropertyCollection();

                    var platSpecificProps = new PropertyCollection();
                    platSpecificProps.Add(new ArrayProperty<ObjectProperty>(streamExports.Select(x => new ObjectProperty(x.UIndex)), "Streams"));
                    platSpecificProps.Add(new ObjectProperty(bankExport, "Bank"));
                    platProps.Add(new StructProperty("WwiseRelationships", platSpecificProps, "Relationships"));
                    platProps.Add(new IntProperty(1, "Platform"));
                    var platRef = new StructProperty("WwisePlatformRelationships", platProps);
                    references.Add(platRef);
                    p.Add(references);
                }

                WwiseEvent we = new WwiseEvent();
                we.WwiseEventID = eventInfo.Id;
                we.Links = new List<WwiseEvent.WwiseEventLink>();

                // LE3 puts this in binary instead of properties
                if (package.Game.IsLEGame3())
                {

                    //Only want the binary associated to the Event. For dialogue event must conform to VO_123456_m_Play format.
                    var evtLink = new WwiseEvent.WwiseEventLink();
                    evtLink.WwiseStreams = new List<int>();
                    string tlkref = eventInfo.Name.Replace("VO_","").Replace("_Play", "").Replace("_m", "").Replace("_f", "");
                    bool isFem = eventInfo.Name.Replace("VO_", "").Replace("_Play", "").Replace(tlkref, "") == "_f";
                    if (isFem) //Female might be femshep so points to _f_ audio.
                    {
                        foreach (var wStream in streamExports)
                        {
                            if (wStream.ObjectNameString.Contains(tlkref) && (wStream.ObjectNameString.Contains("_f_", StringComparison.InvariantCultureIgnoreCase) || wStream.ObjectNameString.EndsWith("_f", StringComparison.InvariantCultureIgnoreCase)))
                            {
                                evtLink.WwiseStreams.Add(wStream.UIndex);
                                break;
                            }
                        }
                    }
                    if(evtLink.WwiseStreams.IsEmpty()) //No audio then is not femshep so point to _m_
                    {
                        foreach (var wStream in streamExports)
                        {
                            if (wStream.ObjectNameString.Contains(tlkref) && (wStream.ObjectNameString.Contains("_m_", StringComparison.InvariantCultureIgnoreCase) || wStream.ObjectNameString.EndsWith("_m", StringComparison.InvariantCultureIgnoreCase)))
                            {
                                evtLink.WwiseStreams.Add(wStream.UIndex);
                                break;
                            }
                        }
                    }
                    if (evtLink.WwiseStreams.IsEmpty()) //Otherwise this isn't dialogue.
                    {
                        we.Links.Add(new WwiseEvent.WwiseEventLink()
                        { WwiseStreams = streamExports.Select(x => x.UIndex).ToList() });
                    }
                    we.Links.Add(evtLink);

                }
                else
                {
                    // LE2
                    we.WwiseEventID = eventInfo.Id; // ID is stored here
                }

                eventExport.WritePropertiesAndBinary(p, we);
            }

            return null;
        }

        private static ExportEntry FindOrCreateEventExport(IMEPackage package, IEntry parentPackage,
            string eventName, bool localised)
        {
            // A WwiseStream may legitimately have the same name and parent. The class-specific
            // lookup prevents that stream from being reused as the event export.
            string eventPath = $"{parentPackage.InstancedFullPath}.{eventName}";
            return package.FindExport(eventPath, "WwiseEvent")
                   ?? WwisePackageSync.CreateAudioExport(package, eventName, "WwiseEvent", parentPackage, localised);
        }

        /// <summary>
        /// Gets the MELocalization from the Wwise Localization used by standard templates. If you don't use a standard template, oh well!
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public static MELocalization GetMELocalizationFromWwiseLocalization(string value)
        {
            switch (value)
            {
                case "English(US)":
                    return MELocalization.INT;
                case "French(FR)":
                    return MELocalization.FRA;
                case "German(DE)":
                    return MELocalization.DEU;
                case "Italian(IT)":
                    return MELocalization.ITA;
                default:
                    return MELocalization.None;
            }
        }

        private static string GetExportNameFromShortname(string shortname)
        {
            // Space, . -> _
            return shortname.Replace(".", "_").Replace(" ", "_"); // Add more rules here
        }

        /// <summary>
        /// Extracts the largest numeric sequence from a name string (e.g. "VO_14242616_m" → 14242616).
        /// Used to sort streamed files by TLK ID.
        /// </summary>
        private static long ExtractLargestNumber(string name)
        {
            long maxNum = 0;
            long current = 0;
            bool inNumber = false;
            foreach (char c in name)
            {
                if (char.IsDigit(c))
                {
                    current = current * 10 + (c - '0');
                    inNumber = true;
                }
                else
                {
                    if (inNumber && current > maxNum)
                        maxNum = current;
                    current = 0;
                    inNumber = false;
                }
            }
            if (inNumber && current > maxNum)
                maxNum = current;
            return maxNum;
        }

        /// <summary>
        /// Gets reference to Init bank
        /// </summary>
        /// <param name="package"></param>
        /// <returns></returns>
        private static IEntry GetInitBankReference(IMEPackage package)
        {
            var entry = package.FindEntry("SFXWwise_Init.Init");
            if (entry != null) return entry; // Already exists

            var container = package.FindEntry("SFXWwise_Init");
            if (container == null)
            {
                container = new ImportEntry(package, null, "SFXWwise_Init")
                {
                    ClassName = "Package",
                    PackageFile = "Core"
                };
                package.AddImport((ImportEntry)container);
            }

            var init = new ImportEntry(package, container, "Init")
            {
                ClassName = "Wwisebank",
                PackageFile = "WwiseAudio",
            };
            package.AddImport((ImportEntry)init);
            return init;
        }
    }
}
