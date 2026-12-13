using NAudio.Vorbis;
using NAudio.Wave;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorer.Misc;
using System.Threading.Tasks;
using LegendaryExplorerCore.Audio;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Sound.ISACT;
using LegendaryExplorerCore.Unreal.BinaryConverters;

namespace LegendaryExplorer.UnrealExtensions
{
    /// <summary>
    /// Helper class for audio stuff
    /// </summary>
    public class AudioStreamHelper
    {
        /// <summary>Reads replacement media in the container layout expected by the game.</summary>
        internal static byte[] ReadAudioForImport(string filePath, MEGame game)
        {
            if (game != MEGame.ME3)
            {
                return File.ReadAllBytes(filePath);
            }
            using var input = File.OpenRead(filePath);
            using var converted = ConvertWwiseOggToME3Ogg(input);
            return converted.ToArray();
        }

        /// <summary>
        /// Converts encoded audio to the format usable by ME3. Game-ready media is preserved.
        /// This effectively replaces the need for afc_creator.exe
        /// </summary>
        /// <param name="stream">Stream containing wwiseogg</param>
        /// <returns>ME3 AFC ready stream, at position 0</returns>
        public static MemoryStream ConvertWwiseOggToME3Ogg(Stream stream)
        {
            stream.Position = 0;
            MemoryStream convertedStream = new MemoryStream();
            // Extracted ME3 audio already has the combined fmt/vorb layout. Applying the
            // authoring-media transformation twice would remove eight bytes of audio data.
            if (stream.Length >= 20)
            {
                stream.Position = 16;
                Span<byte> formatSize = stackalloc byte[4];
                stream.ReadExactly(formatSize);
                stream.Position = 0;
                if (BitConverter.ToUInt32(formatSize) == 66)
                {
                    stream.CopyTo(convertedStream);
                    convertedStream.Position = 0;
                    return convertedStream;
                }
            }
            stream.CopyToEx(convertedStream, 4);
            convertedStream.Write(BitConverter.GetBytes((int)stream.Length - 16), 0, 4);
            stream.Position += 4; //skip over size
            stream.CopyToEx(convertedStream, 0x24); //up to VORB
            stream.Position += 8; //skip vorb
            stream.CopyTo(convertedStream); //copy remaining data

            //update format bytes
            convertedStream.Seek(0x10, SeekOrigin.Begin);
            byte[] firstFmtBytes = { 0x42, 0x00, 0x00, 0x00, 0xFF, 0xFF };
            convertedStream.Write(firstFmtBytes, 0x0, firstFmtBytes.Length);

            //Update second format bytes
            convertedStream.Seek(0x20, SeekOrigin.Begin);
            byte[] secondFmtBytes = { 0x00, 0x00, 0x00, 0x00, 0x30, 0x00, 0x18, 0x00 };
            convertedStream.Write(secondFmtBytes, 0x0, secondFmtBytes.Length);

            convertedStream.Position = 0;
            return convertedStream;
        }

        /// <summary>
        /// Converts a RAW RIFF/RIFX to WAVE using VGMStream and returns the data
        /// </summary>
        /// <param name="inputfilepath">Path to RIFF file</param>
        /// <returns></returns>
        public static MemoryStream ConvertRIFFToWaveVGMStream(string inputfile)
        {
            // This helper consumes and deletes its temporary input. The bundled
            // vgmstream needs a readable lookahead byte after the final Wwise
            // packet for some very short clips. Keep that byte outside the RIFF
            // and data sizes: game-ready media must never include this padding.
            using (var input = File.Open(inputfile, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            {
                Span<byte> header = stackalloc byte[22];
                if (input.Length >= header.Length)
                {
                    input.ReadExactly(header);
                    if (header[..4].SequenceEqual("RIFF"u8) && header.Slice(8, 8).SequenceEqual("WAVEfmt "u8) &&
                        BitConverter.ToUInt16(header[20..]) == ushort.MaxValue)
                    {
                        Span<byte> chunk = stackalloc byte[8];
                        long offset = 12;
                        while (offset <= input.Length - chunk.Length)
                        {
                            input.Position = offset;
                            input.ReadExactly(chunk);
                            uint size = BitConverter.ToUInt32(chunk[4..]);
                            long end = offset + chunk.Length + size;
                            if (chunk[..4].SequenceEqual("data"u8))
                            {
                                if (end == input.Length)
                                {
                                    input.Position = input.Length;
                                    input.WriteByte(0);
                                }
                                break;
                            }
                            offset = end + (size & 1);
                        }
                    }
                }
            }

            //convert ISB Codec 1/4 to WAV
            MemoryStream outputData = new MemoryStream();

            // Todo: Link against VGMStream with a wrapper so we don't have to perform disk writes
            ProcessStartInfo procStartInfo = new ProcessStartInfo(Path.Combine(AppDirectories.ExecFolder, "vgmstream", "vgmstream.exe"), $"-P \"{inputfile}\"")
            {
                WorkingDirectory = Path.Combine(AppDirectories.ExecFolder, "vgmstream"),
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            //procStartInfo.StandardOutputEncoding = Encoding.GetEncoding(850); //standard cmd-page
            Process proc = new Process
            {
                StartInfo = procStartInfo
            };

            Debug.WriteLine($"\"{procStartInfo.FileName}\" {procStartInfo.Arguments}");

            // Set our event handler to asynchronously read the sort output.
            proc.Start();
            //proc.BeginOutputReadLine();
            var outputTask = Task.Run(() =>
            {
                proc.StandardOutput.BaseStream.CopyTo(outputData);
            });
            Task.WaitAll(outputTask);

            proc.WaitForExit();
            File.Delete(inputfile); //intermediate
            return outputData;
        }

        /// <summary>
        /// Gets a playable stream of data from the ISB Entry. The result may be a <see cref="OggWaveStream"/>, which is the Ogg file - this may need converted for use!
        /// </summary>
        /// <param name="bankEntry">ISBankEntry to get stream from</param>
        /// <param name="game">What game this entry is for - is used for external ISB lookup</param>
        /// <returns></returns>
        /// <param name="externalIsbPath">Already-resolved path to the external ISB, skipping the game-directory search (for batch callers)</param>
        public static MemoryStream GetWaveStreamFromISBEntry(ISACTListBankChunk bankEntry, bool forceReturnWaveData = false, string isbName = null, MEGame game = MEGame.Unknown, string externalIsbPath = null)
        {
            //string outPath = Path.Combine(path, currentFileName);
            MemoryStream waveStream;
            byte[] sampleData = bankEntry.SampleData;
            if (sampleData == null && bankEntry.SampleOffset is uint offset && (externalIsbPath != null || (isbName != null && game != MEGame.Unknown)))
            {
                isbName ??= Path.GetFileNameWithoutExtension(externalIsbPath);
                string path = externalIsbPath ?? ISACTAudio.FindSampleBank(isbName, game);
                int expectedSize = bankEntry.CompressionInfo?.TotalSize ?? 0;
                if (expectedSize <= 0 && bankEntry.CompressionInfo?.CurrentFormat == CompressionInfoBankChunk.ISACTCompressionFormat.PCM)
                    expectedSize = bankEntry.SampleInfo?.ByteLength ?? 0;

                // Fast O(1) seek+read when offset and size are valid, avoiding a full ISB parse on every batch line.
                if (offset >= 8 && expectedSize > 0 && File.Exists(path))
                {
                    using var extIsb = File.OpenRead(path);
                    if (offset + (long)expectedSize <= extIsb.Length)
                    {
                        extIsb.Position = offset - 8;
                        Span<byte> dataHeader = stackalloc byte[8];
                        extIsb.ReadExactly(dataHeader);
                        int chunkLength = BitConverter.ToInt32(dataHeader[4..]);
                        if (dataHeader[..4].SequenceEqual("data"u8) && chunkLength == expectedSize)
                        {
                            byte[] bytes = new byte[expectedSize];
                            extIsb.ReadExactly(bytes);
                            bool isVorbis = bankEntry.CompressionInfo.CurrentFormat == CompressionInfoBankChunk.ISACTCompressionFormat.OGGVORBIS;
                            if (!isVorbis || bytes.AsSpan().StartsWith("OggS"u8))
                                sampleData = bytes;
                        }
                    }
                }

                if (sampleData == null)
                {
                    bankEntry = ISACTAudio.ReadExternalSamples([bankEntry], isbName, path).Single();
                    sampleData = bankEntry.SampleData;
                }
            }

            if (sampleData == null)
            {
                Debug.WriteLine("Sample data could not be loaded");
                return null;
            }

            if (CanWritePcm16(bankEntry) &&
                (forceReturnWaveData || bankEntry.CompressionInfo.CurrentFormat != CompressionInfoBankChunk.ISACTCompressionFormat.OGGVORBIS))
            {
                if (bankEntry.SampleData == null)
                    bankEntry = CloneSampleWithData(bankEntry, sampleData);
                waveStream = new MemoryStream();
                ISACTWave.Write(bankEntry, waveStream);
                waveStream.Position = 0;
                return waveStream;
            }
            switch (bankEntry.CompressionInfo.CurrentFormat)
            {
                case CompressionInfoBankChunk.ISACTCompressionFormat.PCM:
                    {
                        var ms = new MemoryStream(sampleData);
                        var raw = new RawSourceWaveStream(ms,
                            new WaveFormat((int)bankEntry.SampleInfo.SamplesPerSecond, bankEntry.SampleInfo.BitsPerSample,
                                bankEntry.ChannelCount));
                        waveStream = new MemoryStream();
                        WaveFileWriter.WriteWavFileToStream(waveStream, raw);
                        return waveStream;
                    }

                // These require external conversion
                case CompressionInfoBankChunk.ISACTCompressionFormat.IMA4ADPCM:
                case CompressionInfoBankChunk.ISACTCompressionFormat.MSMP3:
                case CompressionInfoBankChunk.ISACTCompressionFormat.MSADPCM:
                case CompressionInfoBankChunk.ISACTCompressionFormat.MSPCMBIG:
                    //Xbox IMA, Sony MSF (PS3)
                    //Use VGM Stream
                    byte[] fakeData = bankEntry.GenerateFakeSampleISB(sampleData);
                    return ISACTWave.DecodeBankSample(fakeData);

                // This code is played directly

                case CompressionInfoBankChunk.ISACTCompressionFormat.OGGVORBIS:
                    {
                        if (!forceReturnWaveData)
                            return new OggWaveStream(sampleData);

                        using var vorbis = new VorbisWaveReader(new MemoryStream(sampleData));
                        waveStream = new MemoryStream();
                        WaveFileWriter.WriteWavFileToStream(waveStream, vorbis.ToSampleProvider().ToWaveProvider16());
                        waveStream.Position = 0;
                        return waveStream;
                    }
                default:
                    //Debug.WriteLine("Unsupported codec for getting wave: " + bankEntry.CodecID);
                    return null; //other codecs currently unsupported
            }
        }

        private static ISACTListBankChunk CloneSampleWithData(ISACTListBankChunk source, byte[] data)
        {
            using var ms = new MemoryStream();
            source.Write(ms);
            int listLen = BitConverter.ToInt32(ms.GetBuffer(), 4);
            ms.Position = 8;
            var temp = new ISACTListBankChunk(listLen, ms, null);
            var chunks = temp.SubChunks.Where(c => c.ChunkName is not ("data" or "soff"))
                .Append(new DataBankChunk
                {
                    ChunkName = "data",
                    RawData = data,
                    ChunkDataStartOffset = source.SampleOffset ?? 0
                });
            return new ISACTListBankChunk(source.ObjectType, chunks);
        }

        private static bool CanWritePcm16(ISACTListBankChunk sample) =>
            sample.SampleInfo is { BitsPerSample: 16 } && sample.ChannelCount is 1 or 2 &&
            sample.CompressionInfo.CurrentFormat is CompressionInfoBankChunk.ISACTCompressionFormat.PCM
                or CompressionInfoBankChunk.ISACTCompressionFormat.OGGVORBIS
                or CompressionInfoBankChunk.ISACTCompressionFormat.XMA;

        public static void ExportISACTWave(ISACTListBankChunk entry, string path)
        {
            if (CanWritePcm16(entry))
            {
                ISACTWave.Export(entry, path);
                return;
            }
            // Other Game 1 platforms use codecs handled by the desktop vgmstream fallback.
            using var wave = GetWaveStreamFromISBEntry(entry, forceReturnWaveData: true)
                ?? throw new InvalidDataException($"Could not decode {entry.TitleInfo.Value}.");
            using var file = File.Create(path);
            wave.WriteTo(file);
        }

        public static string GetHircObjTypeString(byte b) => GetHircObjTypeString((HIRCType)b);

        public static string GetHircObjTypeString(HIRCType ht) =>
            ht switch
            {
                HIRCType.SoundSXFSoundVoice => "Sound SFX/Sound Voice",
                HIRCType.EventAction => "Event Action",
                HIRCType.Event => "Event",
                HIRCType.RandomOrSequenceContainer => "Random Container or Sequence Container",
                HIRCType.ActorMixer => "Actor-Mixer",
                HIRCType.MusicSegment => "Music Segment",
                HIRCType.MusicTrack => "Music Track",
                HIRCType.MusicSwitchContainer => "Music Switch Container",
                HIRCType.MusicPlaylistContainer => "Music Playlist Container",
                HIRCType.Attenuation => "Attenuation",
                HIRCType.Effect => "Effect",
                HIRCType.AuxiliaryBus => "Auxiliary Bus",
                HIRCType.Settings => "Settings",
                HIRCType.SwitchContainer => "Switch Container",
                HIRCType.AudioBus => "Audio Bus",
                HIRCType.BlendContainer => "Blend Container",
                HIRCType.DialogueEvent => "Dialogue Event",
                HIRCType.MotionBus => "Motion Bus",
                HIRCType.MotionFX => "Motion FX",
                _ => "UNKNOWN HIRCOBJECT TYPE!"
            };

        public static string GetEventActionTypeString(WwiseBankParsed.EventActionType actionType) => actionType.ToString();
    }
}
