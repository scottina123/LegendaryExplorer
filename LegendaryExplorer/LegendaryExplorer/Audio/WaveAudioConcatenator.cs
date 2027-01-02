using System;
using System.Collections.Generic;
using System.IO;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace LegendaryExplorer.Audio
{
    /// <summary>
    /// Controls how batch speaker/line audio extraction writes WAV files.
    /// </summary>
    public enum AudioExtractionOutputMode
    {
        /// <summary>Write one WAV file per extracted line.</summary>
        IndividualFiles = 0,

        /// <summary>Concatenate all extracted clips sequentially into a single WAV file.</summary>
        UnifiedFile = 1,

        /// <summary>Concatenate extracted clips sequentially into WAV files each strictly under 10 MB.</summary>
        SplitUnder10MB = 2
    }

    /// <summary>
    /// Streams decoded WAV clips sequentially into either a single unified 16-bit PCM WAV file
    /// or multiple 16-bit PCM WAV files each strictly under a size limit (default 10 MB).
    /// Clips with differing sample rates, bit depths, or channel counts are normalized to the
    /// format of the first non-empty clip.
    /// </summary>
    public sealed class WaveAudioConcatenator : IDisposable
    {
        /// <summary>
        /// 10 MB in decimal bytes (9.53 MiB), guaranteeing output files are strictly under 10 MB
        /// under both decimal (10^7) and binary (10 MiB) file size limits.
        /// </summary>
        public const long DefaultMaxSplitFileSizeBytes = 10_000_000;

        private static readonly Guid MediaSubtypePcm = new("00000001-0000-0010-8000-00aa00389b71");
        private static readonly Guid MediaSubtypeIeeeFloat = new("00000003-0000-0010-8000-00aa00389b71");

        private readonly string _outputFolder;
        private readonly string _baseFileName;
        private readonly AudioExtractionOutputMode _outputMode;
        private readonly long _maxFileSizeBytes;
        private readonly List<string> _outputFiles = [];

        private WaveFormat _targetFormat;
        private FileStream _currentStream;
        private WaveFileWriter _currentWriter;
        private long _currentHeaderBytes;
        private long _currentDataBytes;
        private int _partIndex;
        private bool _disposed;

        public WaveAudioConcatenator(
            string outputFolder,
            string baseFileName,
            AudioExtractionOutputMode outputMode,
            long maxFileSizeBytes = DefaultMaxSplitFileSizeBytes)
        {
            if (string.IsNullOrWhiteSpace(outputFolder))
            {
                throw new ArgumentException("Output folder must be specified.", nameof(outputFolder));
            }

            if (outputMode == AudioExtractionOutputMode.IndividualFiles)
            {
                throw new ArgumentException("Concatenator requires UnifiedFile or SplitUnder10MB mode.", nameof(outputMode));
            }

            if (maxFileSizeBytes <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxFileSizeBytes), "Maximum file size must be positive.");
            }

            _outputFolder = outputFolder;
            _baseFileName = SanitizeFileNameSegment(baseFileName);
            _outputMode = outputMode;
            _maxFileSizeBytes = maxFileSizeBytes;
        }

        public IReadOnlyList<string> OutputFiles => _outputFiles;

        public int ClipsAppended { get; private set; }

        public WaveFormat TargetFormat => _targetFormat;

        /// <summary>
        /// Builds a sanitized base filename for unified/split audio output, adding a gender suffix
        /// when only Male or only Female audio was requested.
        /// </summary>
        public static string BuildCombinedBaseFileName(string label, bool extractMale, bool extractFemale)
        {
            string baseName = SanitizeFileNameSegment(label);
            if (extractMale && !extractFemale)
            {
                return $"{baseName}_M";
            }

            if (!extractMale && extractFemale)
            {
                return $"{baseName}_F";
            }

            return baseName;
        }

        /// <summary>
        /// Reads a WAV stream and appends its audio sequentially to the output file(s).
        /// Returns true if at least one audio frame was written; false if the stream was empty.
        /// </summary>
        public bool AppendWaveStream(Stream waveStream)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (waveStream == null)
            {
                return false;
            }

            if (waveStream.CanSeek)
            {
                waveStream.Position = 0;
            }

            using var reader = new WaveFileReader(waveStream);
            if (reader.Length == 0)
            {
                return false;
            }

            _targetFormat ??= new WaveFormat(reader.WaveFormat.SampleRate, 16, Math.Max(1, reader.WaveFormat.Channels));

            byte[] pcmBytes = ReadNormalizedPcm16(reader, _targetFormat);
            if (pcmBytes.Length == 0)
            {
                return false;
            }

            WritePcmBytes(pcmBytes);
            ClipsAppended++;
            return true;
        }

        /// <summary>
        /// Appends a WAV file from disk sequentially to the output file(s).
        /// </summary>
        public bool AppendWaveFile(string waveFilePath)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (string.IsNullOrWhiteSpace(waveFilePath) || !File.Exists(waveFilePath))
            {
                return false;
            }

            using var fs = File.OpenRead(waveFilePath);
            return AppendWaveStream(fs);
        }

        /// <summary>
        /// Flushes and closes the active WAV file, finalizing its RIFF/data headers.
        /// </summary>
        public void Complete()
        {
            CloseCurrentWriter();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            CloseCurrentWriter();
            _disposed = true;
        }

        private void WritePcmBytes(byte[] pcmBytes)
        {
            if (_outputMode == AudioExtractionOutputMode.UnifiedFile)
            {
                EnsureWriterOpen();
                _currentWriter.Write(pcmBytes, 0, pcmBytes.Length);
                _currentDataBytes += pcmBytes.Length;
                return;
            }

            // Roll over before writing if appending this clip would reach or exceed the size limit
            // and the current part already contains audio (so normal clips are never split mid-line).
            if (_currentWriter != null && _currentDataBytes > 0 && _currentHeaderBytes + _currentDataBytes + pcmBytes.Length >= _maxFileSizeBytes)
            {
                CloseCurrentWriter();
            }

            int offset = 0;
            int blockAlign = _targetFormat.BlockAlign;
            while (offset < pcmBytes.Length)
            {
                EnsureWriterOpen();

                long maxDataForCurrentFile = _maxFileSizeBytes - 1 - _currentHeaderBytes;
                maxDataForCurrentFile -= maxDataForCurrentFile % blockAlign;
                if (maxDataForCurrentFile < blockAlign)
                {
                    throw new InvalidOperationException(
                        $"Maximum split file size ({_maxFileSizeBytes} bytes) is too small to hold a WAV header and an audio frame.");
                }

                long remainingInCurrentFile = maxDataForCurrentFile - _currentDataBytes;
                if (remainingInCurrentFile < blockAlign)
                {
                    CloseCurrentWriter();
                    continue;
                }

                int bytesToWrite = (int)Math.Min(pcmBytes.Length - offset, remainingInCurrentFile);
                bytesToWrite -= bytesToWrite % blockAlign;
                if (bytesToWrite <= 0)
                {
                    CloseCurrentWriter();
                    continue;
                }

                _currentWriter.Write(pcmBytes, offset, bytesToWrite);
                _currentDataBytes += bytesToWrite;
                offset += bytesToWrite;

                if (offset < pcmBytes.Length)
                {
                    CloseCurrentWriter();
                }
            }
        }

        private void EnsureWriterOpen()
        {
            if (_currentWriter != null)
            {
                return;
            }

            Directory.CreateDirectory(_outputFolder);
            _partIndex++;

            string fileName = _outputMode == AudioExtractionOutputMode.UnifiedFile
                ? $"{_baseFileName}.wav"
                : $"{_baseFileName}_part{_partIndex:D3}.wav";
            string outputPath = Path.Combine(_outputFolder, fileName);

            _currentStream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.Read);
            _currentWriter = new WaveFileWriter(_currentStream, _targetFormat);
            _currentHeaderBytes = _currentStream.Position;
            _currentDataBytes = 0;
            _outputFiles.Add(outputPath);
        }

        private void CloseCurrentWriter()
        {
            if (_currentWriter != null)
            {
                _currentWriter.Dispose();
                _currentWriter = null;
            }

            if (_currentStream != null)
            {
                _currentStream.Dispose();
                _currentStream = null;
            }

            _currentHeaderBytes = 0;
            _currentDataBytes = 0;
        }

        private static bool TryGetExtensibleSubFormat(WaveFormat format, out Guid subFormat)
        {
            if (format is WaveFormatExtensible ext)
            {
                subFormat = ext.SubFormat;
                return true;
            }

            if (format is WaveFormatExtraData extra && extra.ExtraData is { Length: >= 22 })
            {
                subFormat = new Guid(extra.ExtraData.AsSpan(6, 16));
                return true;
            }

            subFormat = Guid.Empty;
            return false;
        }

        private static bool IsMatchingPcm16(WaveFormat source, WaveFormat target)
        {
            bool isPcm16 = source.BitsPerSample == 16 &&
                           (source.Encoding == WaveFormatEncoding.Pcm ||
                            (source.Encoding == WaveFormatEncoding.Extensible &&
                             TryGetExtensibleSubFormat(source, out Guid subFormat) &&
                             subFormat == MediaSubtypePcm));

            return isPcm16 &&
                   source.SampleRate == target.SampleRate &&
                   source.Channels == target.Channels;
        }

        private static byte[] ReadNormalizedPcm16(WaveFileReader reader, WaveFormat targetFormat)
        {
            int blockAlign = targetFormat.BlockAlign;

            if (IsMatchingPcm16(reader.WaveFormat, targetFormat))
            {
                using var rawBuffer = new MemoryStream();
                byte[] chunk = new byte[16384 - (16384 % blockAlign)];
                int read;
                while ((read = reader.Read(chunk, 0, chunk.Length)) > 0)
                {
                    rawBuffer.Write(chunk, 0, read);
                }

                int alignedLength = (int)(rawBuffer.Length - (rawBuffer.Length % blockAlign));
                if (alignedLength <= 0)
                {
                    return Array.Empty<byte>();
                }

                byte[] result = rawBuffer.ToArray();
                if (alignedLength != result.Length)
                {
                    Array.Resize(ref result, alignedLength);
                }

                return result;
            }

            ISampleProvider sampleProvider = CreateSampleProvider(reader);
            if (sampleProvider.WaveFormat.Channels != targetFormat.Channels)
            {
                sampleProvider = new ChannelRemapSampleProvider(sampleProvider, targetFormat.Channels);
            }

            if (sampleProvider.WaveFormat.SampleRate != targetFormat.SampleRate)
            {
                sampleProvider = new WdlResamplingSampleProvider(sampleProvider, targetFormat.SampleRate);
            }

            IWaveProvider pcm16Provider = sampleProvider.ToWaveProvider16();
            using var converted = new MemoryStream();
            byte[] buffer = new byte[16384 - (16384 % blockAlign)];
            int bytesRead;
            while ((bytesRead = pcm16Provider.Read(buffer, 0, buffer.Length)) > 0)
            {
                converted.Write(buffer, 0, bytesRead);
            }

            int finalAligned = (int)(converted.Length - (converted.Length % blockAlign));
            if (finalAligned <= 0)
            {
                return Array.Empty<byte>();
            }

            byte[] output = converted.ToArray();
            if (finalAligned != output.Length)
            {
                Array.Resize(ref output, finalAligned);
            }

            return output;
        }

        private static ISampleProvider CreateSampleProvider(WaveFileReader reader)
        {
            if (reader.WaveFormat.Encoding == WaveFormatEncoding.Extensible &&
                TryGetExtensibleSubFormat(reader.WaveFormat, out Guid subFormat))
            {
                WaveFormat unwrapped;
                if (subFormat == MediaSubtypePcm)
                {
                    unwrapped = new WaveFormat(reader.WaveFormat.SampleRate, reader.WaveFormat.BitsPerSample, reader.WaveFormat.Channels);
                }
                else if (subFormat == MediaSubtypeIeeeFloat)
                {
                    unwrapped = WaveFormat.CreateIeeeFloatWaveFormat(reader.WaveFormat.SampleRate, reader.WaveFormat.Channels);
                }
                else
                {
                    throw new NotSupportedException($"Unsupported extensible WAV subformat: {subFormat}");
                }

                return new FormatOverrideWaveProvider(reader, unwrapped).ToSampleProvider();
            }

            return reader.ToSampleProvider();
        }

        private static string SanitizeFileNameSegment(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "extracted_audio";
            }

            string sanitized = value.Trim();
            foreach (char invalidChar in Path.GetInvalidFileNameChars())
            {
                sanitized = sanitized.Replace(invalidChar, '_');
            }

            sanitized = sanitized.TrimEnd('.', ' ');
            return string.IsNullOrWhiteSpace(sanitized) ? "extracted_audio" : sanitized;
        }

        private sealed class FormatOverrideWaveProvider(IWaveProvider source, WaveFormat format) : IWaveProvider
        {
            public WaveFormat WaveFormat => format;

            public int Read(byte[] buffer, int offset, int count) => source.Read(buffer, offset, count);
        }

        private sealed class ChannelRemapSampleProvider : ISampleProvider
        {
            private readonly ISampleProvider _source;
            private readonly int _sourceChannels;
            private readonly int _targetChannels;
            private float[] _sourceBuffer;

            public ChannelRemapSampleProvider(ISampleProvider source, int targetChannels)
            {
                _source = source;
                _sourceChannels = source.WaveFormat.Channels;
                _targetChannels = targetChannels;
                WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, targetChannels);
            }

            public WaveFormat WaveFormat { get; }

            public int Read(float[] buffer, int offset, int count)
            {
                int framesRequested = count / _targetChannels;
                if (framesRequested <= 0)
                {
                    return 0;
                }

                int sourceSamplesNeeded = framesRequested * _sourceChannels;
                if (_sourceBuffer == null || _sourceBuffer.Length < sourceSamplesNeeded)
                {
                    _sourceBuffer = new float[sourceSamplesNeeded];
                }

                int sourceSamplesRead = _source.Read(_sourceBuffer, 0, sourceSamplesNeeded);
                int framesRead = sourceSamplesRead / _sourceChannels;

                for (int frame = 0; frame < framesRead; frame++)
                {
                    int srcBase = frame * _sourceChannels;
                    int dstBase = offset + frame * _targetChannels;

                    if (_targetChannels == 1)
                    {
                        float sum = 0f;
                        for (int ch = 0; ch < _sourceChannels; ch++)
                        {
                            sum += _sourceBuffer[srcBase + ch];
                        }

                        buffer[dstBase] = sum / _sourceChannels;
                    }
                    else if (_sourceChannels == 1)
                    {
                        float sample = _sourceBuffer[srcBase];
                        for (int ch = 0; ch < _targetChannels; ch++)
                        {
                            buffer[dstBase + ch] = sample;
                        }
                    }
                    else
                    {
                        int copyCount = Math.Min(_sourceChannels, _targetChannels);
                        for (int ch = 0; ch < copyCount; ch++)
                        {
                            buffer[dstBase + ch] = _sourceBuffer[srcBase + ch];
                        }

                        for (int ch = copyCount; ch < _targetChannels; ch++)
                        {
                            buffer[dstBase + ch] = 0f;
                        }
                    }
                }

                return framesRead * _targetChannels;
            }
        }
    }
}
