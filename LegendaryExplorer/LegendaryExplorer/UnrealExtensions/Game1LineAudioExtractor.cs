using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using LegendaryExplorerCore.Audio;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Sound.ISACT;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using NAudio.Vorbis;
using NAudio.Wave;

namespace LegendaryExplorer.UnrealExtensions
{
    /// <summary>
    /// Headless ME1/LE1 dialogue audio extraction: finds a line's SoundNodeWave and decodes it to a PCM .wav,
    /// following the same embedded / BioSoundNodeWaveStreamingData resolution as the Soundpanel.
    /// One instance caches parsed streaming banks and ISB paths, so reuse it across a batch.
    /// </summary>
    public sealed class Game1LineAudioExtractor
    {
        private readonly bool _skipMods;
        // Package-scoped caches are reset when the package changes so a batch doesn't keep every package alive.
        private IMEPackage _cachedPackage;
        private List<ExportEntry> _soundNodeWaves;
        private readonly Dictionary<ExportEntry, ISACTBankPair> _streamingBanks = new();
        private readonly Dictionary<string, string> _isbPaths = new(StringComparer.OrdinalIgnoreCase);
        private string[] _allIsbFiles;

        public Game1LineAudioExtractor(bool skipMods = false)
        {
            _skipMods = skipMods;
        }

        private void UsePackage(IMEPackage package)
        {
            if (!ReferenceEquals(package, _cachedPackage))
            {
                _cachedPackage = package;
                _soundNodeWaves = null;
                _streamingBanks.Clear();
            }
        }

        /// <summary>
        /// Finds the SoundNodeWave for a line strref and gender in a package (named ..._{strref}_m / _f).
        /// </summary>
        public ExportEntry FindSoundNodeWave(IMEPackage package, int strRef, bool isMale)
        {
            if (package == null || !package.Game.IsGame1())
            {
                return null;
            }

            UsePackage(package);
            _soundNodeWaves ??= package.Exports.Where(x => x.ClassName == "SoundNodeWave").ToList();

            string suffix = $"{strRef}_{(isMale ? 'm' : 'f')}";
            return _soundNodeWaves.FirstOrDefault(x => EndsWithStrRef(x.ObjectName.Instanced, suffix));
        }

        // Require a non-digit before the strref so 123_m doesn't match 4123_m.
        private static bool EndsWithStrRef(string name, string suffix)
        {
            if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            int before = name.Length - suffix.Length - 1;
            return before < 0 || !char.IsDigit(name[before]);
        }

        /// <summary>
        /// Decodes a SoundNodeWave to a PCM wave file. Returns false if the audio could not be found or decoded.
        /// </summary>
        public bool ExtractToWav(ExportEntry soundNodeWave, string outputPath, bool applyEffects = false)
        {
            try
            {
                using var pcmWave = DecodeToWavStream(soundNodeWave, applyEffects);
                if (pcmWave == null)
                {
                    return false;
                }

                pcmWave.Position = 0;
                using var fs = File.Create(outputPath);
                pcmWave.CopyTo(fs);
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to extract Game 1 audio from {soundNodeWave?.InstancedFullPath}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Decodes a SoundNodeWave into an in-memory PCM WAV stream. Returns null if the audio could not be found or decoded.
        /// </summary>
        public MemoryStream DecodeToWavStream(ExportEntry soundNodeWave, bool applyEffects = false)
        {
            try
            {
                using var wave = GetWaveStream(soundNodeWave, out var resolvedSample);
                if (wave == null)
                {
                    return null;
                }

                wave.Position = 0;
                if (applyEffects && resolvedSample != null)
                {
                    var fx = Audio.BankAudioEffects.Resolve(soundNodeWave, resolvedSample);
                    if (fx.HasEffects)
                    {
                        using var pcmWave = ToPcmWaveStream(wave);
                        byte[] rendered = Audio.BankAudioEffects.RenderWaveWithEffects(pcmWave, fx);
                        return new MemoryStream(rendered, writable: false);
                    }
                }

                return ToPcmWaveStream(wave);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to extract Game 1 audio from {soundNodeWave?.InstancedFullPath}: {ex.Message}");
                return null;
            }
        }

        private static MemoryStream ToPcmWaveStream(MemoryStream wave)
        {
            if (wave is OggWaveStream)
            {
                using var reader = new VorbisWaveReader(wave);
                var ms = new MemoryStream();
                WaveFileWriter.WriteWavFileToStream(ms, reader.ToSampleProvider().ToWaveProvider16());
                ms.Position = 0;
                return ms;
            }
            var copy = new MemoryStream();
            wave.Position = 0;
            wave.CopyTo(copy);
            copy.Position = 0;
            return copy;
        }

        private MemoryStream GetWaveStream(ExportEntry soundNodeWave, out ISACTListBankChunk resolvedSample)
        {
            resolvedSample = null;
            UsePackage(soundNodeWave.FileRef);
            var binary = soundNodeWave.GetBinaryData<SoundNodeWave>();
            if (binary.RawData.Length > 0)
            {
                // Embedded ISB
                var embedded = ISACTHelper.GetPairedBanks(binary.RawData);
                var sample = embedded.ISBBank.GetAllBankChunks()
                    .Where(x => x.ChunkName == "data")
                    .Select(x => x.GetParent())
                    .OfType<ISACTListBankChunk>()
                    .FirstOrDefault();
                resolvedSample = sample;
                return sample == null ? null : AudioStreamHelper.GetWaveStreamFromISBEntry(sample);
            }

            // Streamed from an external ISB through BioSoundNodeWaveStreamingData
            if (soundNodeWave.GetProperty<ObjectProperty>("BioStreamingData")?.ResolveToEntry(soundNodeWave.FileRef) is not ExportEntry streamingData)
            {
                return null;
            }

            string instancedName = soundNodeWave.ObjectName.Instanced;
            int colon = instancedName.IndexOf(':');
            if (colon < 0)
            {
                return null;
            }
            string isbName = instancedName.Substring(0, colon);
            string indexEntryName = instancedName.Substring(colon + 1);

            if (!_streamingBanks.TryGetValue(streamingData, out var bankPair))
            {
                bankPair = ISACTHelper.GetPairedBanks(streamingData.GetBinaryData().Skip(4).ToArray());
                _streamingBanks[streamingData] = bankPair;
            }

            IndexEntry icbInfo = (bankPair.ICBBank.GetAllBankChunks().FirstOrDefault(x => x.ChunkName == ContentIndexBankChunk.FixedChunkTitle) as ContentIndexBankChunk)?
                .IndexPages.SelectMany(p => p.IndexEntries)
                .FirstOrDefault(e => e.Title == indexEntryName);
            if (icbInfo == null)
            {
                return null;
            }

            var sndeChunk = bankPair.ICBBank.GetAllBankChunks().OfType<ISACTListBankChunk>()
                .FirstOrDefault(x => x.GetAllSubChunks().Any(a => a is IntBankChunk { ChunkName: "indx" } ac && ac.Value == icbInfo.ObjectIndex));
            var soundTracks = sndeChunk?.GetAllSubChunks().OfType<SoundEventSoundTracksFour>().FirstOrDefault()?.SoundTracks
                              ?? sndeChunk?.GetAllSubChunks().OfType<SoundEventSoundTracks>().FirstOrDefault()?.SoundTracks;
            if (soundTracks == null)
            {
                return null;
            }

            string isbPath = ResolveIsbPath(isbName, soundNodeWave.Game);
            if (isbPath == null)
            {
                return null;
            }

            foreach (var soundTrack in soundTracks)
            {
                var isbIndex = soundTrack.BufferIndex & 0xFFFF;
                var sampChunk = bankPair.ISBBank.GetAllBankChunks().OfType<ISACTListBankChunk>()
                    .FirstOrDefault(x => x.ObjectType == "samp" && x.GetAllSubChunks().Any(a => a is IntBankChunk { ChunkName: "indx" } ac && ac.Value == isbIndex));
                if (sampChunk?.SampleOffset == null)
                {
                    continue;
                }

                var wave = AudioStreamHelper.GetWaveStreamFromISBEntry(sampChunk, externalIsbPath: isbPath);
                if (wave != null)
                {
                    resolvedSample = sampChunk;
                    return wave;
                }
            }
            return null;
        }

        private string ResolveIsbPath(string isbName, MEGame game)
        {
            if (_isbPaths.TryGetValue(isbName, out var cached))
            {
                return cached;
            }

            if (_allIsbFiles == null)
            {
                string gamePath = MEDirectories.GetDefaultGamePath(game);
                _allIsbFiles = gamePath == null
                    ? []
                    : Directory.EnumerateFiles(gamePath, "*.isb", SearchOption.AllDirectories)
                        .Where(path => !_skipMods || !IsModDlcPath(path))
                        .ToArray();
            }

            string fileName = isbName + ".isb";
            string path = _allIsbFiles.FirstOrDefault(x => string.Equals(Path.GetFileName(x), fileName, StringComparison.OrdinalIgnoreCase));
            _isbPaths[isbName] = path;
            return path;
        }

        private static bool IsModDlcPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            foreach (string segment in path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            {
                if (segment.StartsWith("DLC_MOD", StringComparison.OrdinalIgnoreCase)
                    || segment.StartsWith("OFFDLC_MOD", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
