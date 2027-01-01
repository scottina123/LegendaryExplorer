using System;
using System.Collections.Generic;
using System.IO;
using LegendaryExplorer.UnrealExtensions;
using LegendaryExplorerCore.Audio;
using NAudio.Vorbis;
using NAudio.Wave;

namespace LegendaryExplorer.UserControls.ExportLoaderControls.Soundpanel.AudioEditor;

/// <summary>Peak and RMS statistics for a single visual column of a waveform.</summary>
public readonly record struct WaveformPeakBucket(float Min, float Max, float Rms);

/// <summary>
/// Immutable interleaved IEEE-float PCM audio buffer supporting lightweight non-destructive DSP edits.
/// </summary>
public sealed class AudioEditorBuffer
{
    public float[] Samples { get; }
    public int SampleRate { get; }
    public int Channels { get; }
    public int FrameCount => Channels > 0 ? Samples.Length / Channels : 0;
    public double DurationSeconds => SampleRate > 0 ? (double)FrameCount / SampleRate : 0.0;
    public TimeSpan Duration => TimeSpan.FromSeconds(DurationSeconds);
    public long ApproximateByteSize => (long)Samples.Length * sizeof(float);

    public AudioEditorBuffer(float[] samples, int sampleRate, int channels)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (channels <= 0) throw new ArgumentOutOfRangeException(nameof(channels));
        if (samples.Length % channels != 0)
            throw new ArgumentException("Sample count must be a multiple of the channel count.", nameof(samples));

        Samples = samples;
        SampleRate = sampleRate;
        Channels = channels;
    }

    public int SecondsToFrame(double seconds)
    {
        if (double.IsNaN(seconds) || seconds <= 0) return 0;
        long frame = (long)Math.Round(seconds * SampleRate);
        return (int)Math.Clamp(frame, 0, FrameCount);
    }

    public double FrameToSeconds(int frame)
    {
        if (SampleRate <= 0) return 0.0;
        return (double)Math.Clamp(frame, 0, FrameCount) / SampleRate;
    }

    /// <summary>
    /// Decodes a WAV, OggWaveStream, or RawSourceWaveStream into an interleaved float buffer.
    /// Does not dispose the caller's stream.
    /// </summary>
    public static AudioEditorBuffer FromStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (stream.CanSeek) stream.Position = 0;

        if (stream is RawSourceWaveStream raw)
        {
            return ReadAllSamples(raw.ToSampleProvider());
        }

        if (stream is OggWaveStream)
        {
            using var vorbis = new VorbisWaveReader(stream, closeOnDispose: false);
            return ReadAllSamples(vorbis.ToSampleProvider());
        }

        // WaveFileReader(Stream) leaves the underlying stream open when disposed.
        using var reader = new WaveFileReader(stream);
        if (reader.WaveFormat.Encoding == WaveFormatEncoding.Extensible)
        {
            // MediaFoundationReader requires a file path for WAVE_FORMAT_EXTENSIBLE streams.
            string tempFile = Path.Combine(Path.GetTempPath(), $"LEX_AudioEdit_{Guid.NewGuid():N}.wav");
            try
            {
                if (stream.CanSeek) stream.Position = 0;
                using (var fs = File.Create(tempFile))
                {
                    stream.CopyTo(fs);
                }
                using var mf = new MediaFoundationReader(tempFile);
                return ReadAllSamples(mf.ToSampleProvider());
            }
            finally
            {
                try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
            }
        }

        return ReadAllSamples(reader.ToSampleProvider());
    }

    /// <summary>Loads any supported audio file (WAV, MP3, FLAC, M4A, AAC, WMA, OGG, AIFF, WEM).</summary>
    public static AudioEditorBuffer FromFile(string path)
    {
        using var import = new AudioImport();
        var wave = import.OpenPreview(path, default);
        return ReadAllSamples(wave.ToSampleProvider());
    }

    private static AudioEditorBuffer ReadAllSamples(ISampleProvider provider)
    {
        int sampleRate = provider.WaveFormat.SampleRate;
        int channels = provider.WaveFormat.Channels;
        var chunks = new List<float[]>();
        int totalSamples = 0;
        int blockSize = Math.Max(4096, sampleRate * channels / 4);
        blockSize -= blockSize % channels;

        while (true)
        {
            var chunk = new float[blockSize];
            int read = provider.Read(chunk, 0, chunk.Length);
            if (read <= 0) break;
            if (read < chunk.Length)
            {
                Array.Resize(ref chunk, read - (read % channels));
            }
            if (chunk.Length == 0) break;
            chunks.Add(chunk);
            totalSamples += chunk.Length;
        }

        var result = new float[totalSamples];
        int offset = 0;
        foreach (var chunk in chunks)
        {
            Buffer.BlockCopy(chunk, 0, result, offset * sizeof(float), chunk.Length * sizeof(float));
            offset += chunk.Length;
        }

        return new AudioEditorBuffer(result, sampleRate, channels);
    }

    /// <summary>Writes the full buffer or a frame range to a 16-bit PCM WAV file.</summary>
    public void SaveWav(string path, int startFrame = 0, int? endFrame = null)
    {
        using var fs = File.Create(path);
        WriteWav(fs, startFrame, endFrame);
    }

    /// <summary>Writes the full buffer or a frame range as 16-bit PCM WAV into a stream (leaves stream open).</summary>
    public void WriteWav(Stream destination, int startFrame = 0, int? endFrame = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        (int start, int end) = ClampRange(startFrame, endFrame ?? FrameCount);
        int frames = end - start;
        var format = new WaveFormat(SampleRate, 16, Channels);
        using var writer = new WaveFileWriter(new NAudio.Utils.IgnoreDisposeStream(destination), format);

        const int chunkFrames = 4096;
        var pcmBytes = new byte[chunkFrames * Channels * 2];
        int current = start;
        while (current < end)
        {
            int count = Math.Min(chunkFrames, end - current);
            int sampleOffset = current * Channels;
            int sampleCount = count * Channels;
            int byteIndex = 0;
            for (int i = 0; i < sampleCount; i++)
            {
                float clamped = Math.Clamp(Samples[sampleOffset + i], -1f, 1f);
                short s = (short)Math.Round(clamped * 32767f);
                pcmBytes[byteIndex++] = (byte)(s & 0xFF);
                pcmBytes[byteIndex++] = (byte)((s >> 8) & 0xFF);
            }
            writer.Write(pcmBytes, 0, byteIndex);
            current += count;
        }
        writer.Flush();
    }

    public AudioEditorBuffer DeleteRange(int startFrame, int endFrame)
    {
        (int start, int end) = ClampRange(startFrame, endFrame);
        int removedFrames = end - start;
        if (removedFrames <= 0) return this;

        int newFrames = FrameCount - removedFrames;
        var output = new float[newFrames * Channels];
        int beforeSamples = start * Channels;
        int afterStartSample = end * Channels;
        int afterSamples = (FrameCount - end) * Channels;

        if (beforeSamples > 0)
            Buffer.BlockCopy(Samples, 0, output, 0, beforeSamples * sizeof(float));
        if (afterSamples > 0)
            Buffer.BlockCopy(Samples, afterStartSample * sizeof(float), output, beforeSamples * sizeof(float), afterSamples * sizeof(float));

        return new AudioEditorBuffer(output, SampleRate, Channels);
    }

    public AudioEditorBuffer KeepRange(int startFrame, int endFrame)
    {
        (int start, int end) = ClampRange(startFrame, endFrame);
        if (start == 0 && end == FrameCount) return this;
        return ExtractRange(start, end);
    }

    public AudioEditorBuffer ExtractRange(int startFrame, int endFrame)
    {
        (int start, int end) = ClampRange(startFrame, endFrame);
        int frames = end - start;
        var output = new float[frames * Channels];
        if (frames > 0)
        {
            Buffer.BlockCopy(Samples, start * Channels * sizeof(float), output, 0, output.Length * sizeof(float));
        }
        return new AudioEditorBuffer(output, SampleRate, Channels);
    }

    public AudioEditorBuffer SilenceRange(int startFrame, int endFrame)
    {
        (int start, int end) = ClampRange(startFrame, endFrame);
        if (end <= start) return this;

        var output = (float[])Samples.Clone();
        Array.Clear(output, start * Channels, (end - start) * Channels);
        return new AudioEditorBuffer(output, SampleRate, Channels);
    }

    public AudioEditorBuffer InsertSilence(int frame, double durationSeconds)
    {
        if (durationSeconds <= 0) return this;
        int silenceFrames = (int)Math.Round(durationSeconds * SampleRate);
        if (silenceFrames <= 0) return this;
        return InsertSilenceFrames(frame, silenceFrames);
    }

    public AudioEditorBuffer InsertSilenceFrames(int frame, int silenceFrames)
    {
        if (silenceFrames <= 0) return this;
        int insertAt = Math.Clamp(frame, 0, FrameCount);
        var output = new float[(FrameCount + silenceFrames) * Channels];
        int beforeSamples = insertAt * Channels;
        int silenceSamples = silenceFrames * Channels;
        int afterSamples = (FrameCount - insertAt) * Channels;

        if (beforeSamples > 0)
            Buffer.BlockCopy(Samples, 0, output, 0, beforeSamples * sizeof(float));
        if (afterSamples > 0)
            Buffer.BlockCopy(Samples, beforeSamples * sizeof(float), output, (beforeSamples + silenceSamples) * sizeof(float), afterSamples * sizeof(float));

        return new AudioEditorBuffer(output, SampleRate, Channels);
    }

    public AudioEditorBuffer InsertBuffer(int frame, AudioEditorBuffer clip)
    {
        ArgumentNullException.ThrowIfNull(clip);
        if (clip.FrameCount == 0) return this;
        var adapted = AdaptFormat(clip);
        int insertAt = Math.Clamp(frame, 0, FrameCount);
        var output = new float[(FrameCount + adapted.FrameCount) * Channels];
        int beforeSamples = insertAt * Channels;
        int clipSamples = adapted.Samples.Length;
        int afterSamples = (FrameCount - insertAt) * Channels;

        if (beforeSamples > 0)
            Buffer.BlockCopy(Samples, 0, output, 0, beforeSamples * sizeof(float));
        Buffer.BlockCopy(adapted.Samples, 0, output, beforeSamples * sizeof(float), clipSamples * sizeof(float));
        if (afterSamples > 0)
            Buffer.BlockCopy(Samples, beforeSamples * sizeof(float), output, (beforeSamples + clipSamples) * sizeof(float), afterSamples * sizeof(float));

        return new AudioEditorBuffer(output, SampleRate, Channels);
    }

    public AudioEditorBuffer ReplaceRange(int startFrame, int endFrame, AudioEditorBuffer clip)
    {
        ArgumentNullException.ThrowIfNull(clip);
        (int start, int end) = ClampRange(startFrame, endFrame);
        return DeleteRange(start, end).InsertBuffer(start, clip);
    }

    public AudioEditorBuffer AdjustVolume(int startFrame, int endFrame, double gainDb)
    {
        (int start, int end) = ClampRange(startFrame, endFrame);
        if (end <= start || Math.Abs(gainDb) < 1e-6) return this;

        float multiplier = (float)Math.Pow(10.0, gainDb / 20.0);
        return ScaleRange(start, end, multiplier);
    }

    public AudioEditorBuffer Normalize(int startFrame, int endFrame, double targetPeakDb = -1.0)
    {
        (int start, int end) = ClampRange(startFrame, endFrame);
        if (end <= start) return this;

        float peak = ComputePeakAmplitude(start, end);
        if (peak < 1e-7f) return this;

        float targetPeak = (float)Math.Pow(10.0, Math.Min(targetPeakDb, 0.0) / 20.0);
        float multiplier = targetPeak / peak;
        if (Math.Abs(multiplier - 1.0f) < 1e-5f) return this;

        return ScaleRange(start, end, multiplier);
    }

    public AudioEditorBuffer FadeIn(int startFrame, int endFrame)
    {
        (int start, int end) = ClampRange(startFrame, endFrame);
        int frames = end - start;
        if (frames <= 1) return this;

        var output = (float[])Samples.Clone();
        double denom = frames - 1;
        for (int f = 0; f < frames; f++)
        {
            float gain = (float)(f / denom);
            int baseIdx = (start + f) * Channels;
            for (int c = 0; c < Channels; c++)
            {
                output[baseIdx + c] *= gain;
            }
        }
        return new AudioEditorBuffer(output, SampleRate, Channels);
    }

    public AudioEditorBuffer FadeOut(int startFrame, int endFrame)
    {
        (int start, int end) = ClampRange(startFrame, endFrame);
        int frames = end - start;
        if (frames <= 1) return this;

        var output = (float[])Samples.Clone();
        double denom = frames - 1;
        for (int f = 0; f < frames; f++)
        {
            float gain = (float)(1.0 - (f / denom));
            int baseIdx = (start + f) * Channels;
            for (int c = 0; c < Channels; c++)
            {
                output[baseIdx + c] *= gain;
            }
        }
        return new AudioEditorBuffer(output, SampleRate, Channels);
    }

    /// <summary>
    /// Speeds up (&gt; 1.0) or slows down (&lt; 1.0) the specified frame range.
    /// When <paramref name="preservePitch"/> is true, uses WSOLA overlap-add time-stretching to preserve voice pitch;
    /// when false, uses cubic resampling which shifts speed and pitch together.
    /// </summary>
    public AudioEditorBuffer ChangeSpeed(int startFrame, int endFrame, double speedFactor, bool preservePitch = true)
    {
        if (double.IsNaN(speedFactor) || double.IsInfinity(speedFactor))
            throw new ArgumentOutOfRangeException(nameof(speedFactor));

        double factor = Math.Clamp(speedFactor, 0.25, 4.0);
        (int start, int end) = ClampRange(startFrame, endFrame);
        int regionFrames = end - start;
        if (regionFrames <= 1 || Math.Abs(factor - 1.0) < 1e-4) return this;

        int targetRegionFrames = Math.Max(1, (int)Math.Round(regionFrames / factor));
        var region = ExtractRange(start, end);
        float[] processed = preservePitch
            ? TimeStretchWsola(region.Samples, regionFrames, targetRegionFrames, SampleRate, Channels)
            : ResampleCubic(region.Samples, regionFrames, targetRegionFrames, Channels);

        int newTotalFrames = FrameCount - regionFrames + targetRegionFrames;
        var output = new float[newTotalFrames * Channels];
        int beforeSamples = start * Channels;
        int afterStartSample = end * Channels;
        int afterSamples = (FrameCount - end) * Channels;

        if (beforeSamples > 0)
            Buffer.BlockCopy(Samples, 0, output, 0, beforeSamples * sizeof(float));
        Buffer.BlockCopy(processed, 0, output, beforeSamples * sizeof(float), processed.Length * sizeof(float));
        if (afterSamples > 0)
            Buffer.BlockCopy(Samples, afterStartSample * sizeof(float), output, (beforeSamples + processed.Length) * sizeof(float), afterSamples * sizeof(float));

        return new AudioEditorBuffer(output, SampleRate, Channels);
    }

    /// <summary>
    /// Shifts pitch of the specified frame range by <paramref name="semitones"/> (-12 to +12).
    /// When <paramref name="preserveDuration"/> is true, time-stretches via WSOLA before cubic resampling
    /// so the region keeps its exact duration and dialogue timing.
    /// </summary>
    public AudioEditorBuffer ShiftPitch(int startFrame, int endFrame, double semitones, bool preserveDuration = true)
    {
        if (double.IsNaN(semitones) || double.IsInfinity(semitones))
            throw new ArgumentOutOfRangeException(nameof(semitones));

        double clampedSemitones = Math.Clamp(semitones, -12.0, 12.0);
        (int start, int end) = ClampRange(startFrame, endFrame);
        int regionFrames = end - start;
        if (regionFrames <= 1 || Math.Abs(clampedSemitones) < 1e-3) return this;

        double pitchFactor = Math.Pow(2.0, clampedSemitones / 12.0);
        if (!preserveDuration)
        {
            return ChangeSpeed(start, end, pitchFactor, preservePitch: false);
        }

        var region = ExtractRange(start, end);
        int stretchedFrames = Math.Max(2, (int)Math.Round(regionFrames * pitchFactor));
        float[] stretched = TimeStretchWsola(region.Samples, regionFrames, stretchedFrames, SampleRate, Channels);
        float[] shifted = ResampleCubic(stretched, stretchedFrames, regionFrames, Channels);

        var output = (float[])Samples.Clone();
        Buffer.BlockCopy(shifted, 0, output, start * Channels * sizeof(float), shifted.Length * sizeof(float));
        return new AudioEditorBuffer(output, SampleRate, Channels);
    }

    private static float[] ResampleCubic(float[] input, int inputFrames, int outputFrames, int channels)
    {
        var output = new float[outputFrames * channels];
        if (outputFrames == 1)
        {
            for (int c = 0; c < channels; c++) output[c] = input[c];
            return output;
        }

        double ratio = (double)(inputFrames - 1) / (outputFrames - 1);
        for (int f = 0; f < outputFrames; f++)
        {
            double pos = f * ratio;
            int i1 = (int)pos;
            float t = (float)(pos - i1);
            int i0 = Math.Max(0, i1 - 1);
            int i2 = Math.Min(inputFrames - 1, i1 + 1);
            int i3 = Math.Min(inputFrames - 1, i1 + 2);

            int dstBase = f * channels;
            for (int c = 0; c < channels; c++)
            {
                float y0 = input[i0 * channels + c];
                float y1 = input[i1 * channels + c];
                float y2 = input[i2 * channels + c];
                float y3 = input[i3 * channels + c];

                // Catmull-Rom cubic interpolation
                float a0 = -0.5f * y0 + 1.5f * y1 - 1.5f * y2 + 0.5f * y3;
                float a1 = y0 - 2.5f * y1 + 2.0f * y2 - 0.5f * y3;
                float a2 = -0.5f * y0 + 0.5f * y2;
                float a3 = y1;
                float val = ((a0 * t + a1) * t + a2) * t + a3;
                output[dstBase + c] = Math.Clamp(val, -1f, 1f);
            }
        }
        return output;
    }

    /// <summary>
    /// Waveform Similarity Overlap-Add (WSOLA) time-stretching using 50% overlapping Hann windows
    /// so voice pitch is preserved while changing duration cleanly across mono, stereo, and surround audio.
    /// </summary>
    private static float[] TimeStretchWsola(float[] input, int inputFrames, int outputFrames, int sampleRate, int channels)
    {
        // Choose ~30ms window (even frame count), shrinking gracefully for very short clips.
        int windowFrames = (int)Math.Round(sampleRate * 0.030);
        windowFrames = Math.Clamp(windowFrames, 64, 4096);
        if (windowFrames > inputFrames / 2)
            windowFrames = Math.Max(16, (inputFrames / 2) & ~1);
        else
            windowFrames &= ~1;

        if (windowFrames < 16 || inputFrames < windowFrames * 2 || outputFrames < windowFrames)
            return ResampleCubic(input, inputFrames, outputFrames, channels);

        int hopOut = windowFrames / 2;
        int searchRadius = Math.Clamp(hopOut / 2, 8, Math.Min(hopOut, (int)Math.Round(sampleRate * 0.012)));

        // Precompute mono mix for fast, phase-coherent cross-correlation across all channels.
        var mono = new float[inputFrames];
        if (channels == 1)
        {
            Buffer.BlockCopy(input, 0, mono, 0, inputFrames * sizeof(float));
        }
        else
        {
            float invCh = 1f / channels;
            for (int f = 0; f < inputFrames; f++)
            {
                float sum = 0f;
                int idx = f * channels;
                for (int c = 0; c < channels; c++) sum += input[idx + c];
                mono[f] = sum * invCh;
            }
        }

        // Hann window (50% overlap sums to exact 1.0)
        var hann = new float[windowFrames];
        double twoPiOverN = 2.0 * Math.PI / windowFrames;
        for (int i = 0; i < windowFrames; i++)
        {
            hann[i] = (float)(0.5 * (1.0 - Math.Cos(twoPiOverN * i)));
        }

        var output = new float[outputFrames * channels];
        var weight = new float[outputFrames];

        // First grain starts at frame 0
        int prevAnalysisStart = 0;
        double speedFactor = (double)inputFrames / outputFrames;

        for (int outPos = 0; outPos < outputFrames; outPos += hopOut)
        {
            int analysisStart;
            if (outPos == 0)
            {
                analysisStart = 0;
            }
            else
            {
                int naturalContinuation = prevAnalysisStart + hopOut;
                int targetAnalysis = (int)Math.Round(outPos * speedFactor);
                int maxStart = Math.Max(0, inputFrames - windowFrames);
                targetAnalysis = Math.Clamp(targetAnalysis, 0, maxStart);

                if (naturalContinuation + hopOut <= inputFrames)
                {
                    int searchMin = Math.Max(0, targetAnalysis - searchRadius);
                    int searchMax = Math.Min(maxStart, targetAnalysis + searchRadius);
                    analysisStart = FindBestWsolaMatch(mono, naturalContinuation, searchMin, searchMax, hopOut);
                }
                else
                {
                    analysisStart = targetAnalysis;
                }
            }

            int copyFrames = Math.Min(windowFrames, Math.Min(inputFrames - analysisStart, outputFrames - outPos));
            for (int i = 0; i < copyFrames; i++)
            {
                float w = hann[i];
                int inIdx = (analysisStart + i) * channels;
                int outIdx = (outPos + i) * channels;
                for (int c = 0; c < channels; c++)
                {
                    output[outIdx + c] += input[inIdx + c] * w;
                }
                weight[outPos + i] += w;
            }

            prevAnalysisStart = analysisStart;
        }

        // Normalize by accumulated window weights (handles first/last half-window edges cleanly)
        for (int f = 0; f < outputFrames; f++)
        {
            float w = weight[f];
            if (w > 1e-4f)
            {
                float inv = 1f / w;
                int idx = f * channels;
                for (int c = 0; c < channels; c++)
                {
                    output[idx + c] = Math.Clamp(output[idx + c] * inv, -1f, 1f);
                }
            }
        }

        return output;
    }

    private static int FindBestWsolaMatch(float[] mono, int referenceStart, int searchMin, int searchMax, int compareLen)
    {
        if (searchMin >= searchMax) return searchMin;

        // Stride correlation slightly for high sample rates while staying sample-accurate near the peak.
        int step = compareLen > 256 ? 2 : 1;
        int bestPos = (searchMin + searchMax) / 2;
        double bestScore = double.NegativeInfinity;

        for (int candidate = searchMin; candidate <= searchMax; candidate++)
        {
            double dot = 0.0;
            double energyRef = 0.0;
            double energyCand = 0.0;
            for (int i = 0; i < compareLen; i += step)
            {
                float r = mono[referenceStart + i];
                float s = mono[candidate + i];
                dot += r * s;
                energyRef += r * r;
                energyCand += s * s;
            }

            double denom = Math.Sqrt(energyRef * energyCand) + 1e-9;
            double score = dot / denom;
            if (score > bestScore)
            {
                bestScore = score;
                bestPos = candidate;
            }
        }

        return bestPos;
    }

    /// <summary>
    /// Detects the non-silent frame range above <paramref name="thresholdDb"/> with optional padding on each end.
    /// </summary>
    public (int StartFrame, int EndFrame, bool HasAudio) DetectNonSilentBounds(double thresholdDb = -40.0, double padSeconds = 0.02)
    {
        if (FrameCount == 0) return (0, 0, false);

        float threshold = (float)Math.Pow(10.0, thresholdDb / 20.0);
        int first = -1;
        int last = -1;

        for (int f = 0; f < FrameCount; f++)
        {
            int baseIdx = f * Channels;
            float frameMax = 0f;
            for (int c = 0; c < Channels; c++)
            {
                float a = MathF.Abs(Samples[baseIdx + c]);
                if (a > frameMax) frameMax = a;
            }
            if (frameMax >= threshold)
            {
                if (first < 0) first = f;
                last = f;
            }
        }

        if (first < 0) return (0, 0, false);

        int padFrames = (int)Math.Round(Math.Max(0, padSeconds) * SampleRate);
        int start = Math.Max(0, first - padFrames);
        int end = Math.Min(FrameCount, last + 1 + padFrames);
        return (start, end, true);
    }

    public AudioEditorBuffer TrimSilence(double thresholdDb = -40.0, double padSeconds = 0.02)
    {
        var (start, end, hasAudio) = DetectNonSilentBounds(thresholdDb, padSeconds);
        if (!hasAudio || (start == 0 && end == FrameCount)) return this;
        return ExtractRange(start, end);
    }

    public float ComputePeakAmplitude(int startFrame = 0, int? endFrame = null)
    {
        (int start, int end) = ClampRange(startFrame, endFrame ?? FrameCount);
        float peak = 0f;
        int sampleStart = start * Channels;
        int sampleEnd = end * Channels;
        for (int i = sampleStart; i < sampleEnd; i++)
        {
            float a = MathF.Abs(Samples[i]);
            if (a > peak) peak = a;
        }
        return peak;
    }

    public double ComputePeakDb(int startFrame = 0, int? endFrame = null)
    {
        float peak = ComputePeakAmplitude(startFrame, endFrame);
        return peak <= 1e-7f ? double.NegativeInfinity : 20.0 * Math.Log10(peak);
    }

    /// <summary>
    /// Computes min/max/RMS peak buckets across a visible frame window for fast, crisp waveform rendering.
    /// </summary>
    public WaveformPeakBucket[] ComputePeaks(int bucketCount, int viewStartFrame, int viewEndFrame)
    {
        if (bucketCount <= 0 || FrameCount == 0) return [];
        (int start, int end) = ClampRange(viewStartFrame, viewEndFrame);
        int visibleFrames = end - start;
        if (visibleFrames <= 0) return [];

        var buckets = new WaveformPeakBucket[bucketCount];
        double framesPerBucket = (double)visibleFrames / bucketCount;

        for (int b = 0; b < bucketCount; b++)
        {
            int fStart = start + (int)Math.Floor(b * framesPerBucket);
            int fEnd = start + (int)Math.Ceiling((b + 1) * framesPerBucket);
            fStart = Math.Clamp(fStart, start, Math.Max(start, end - 1));
            fEnd = Math.Clamp(fEnd, fStart + 1, end);

            float min = float.MaxValue;
            float max = float.MinValue;
            double sumSquares = 0.0;
            int count = 0;

            // Stride when deeply zoomed out on huge tracks so rendering stays instant (<2ms).
            int frameSpan = fEnd - fStart;
            int step = frameSpan > 4096 ? frameSpan / 2048 : 1;

            for (int f = fStart; f < fEnd; f += step)
            {
                int baseIdx = f * Channels;
                float frameVal = 0f;
                for (int c = 0; c < Channels; c++)
                {
                    float s = Samples[baseIdx + c];
                    if (s < min) min = s;
                    if (s > max) max = s;
                    frameVal += s;
                }
                float mono = frameVal / Channels;
                sumSquares += mono * mono;
                count++;
            }

            if (count == 0)
            {
                buckets[b] = new WaveformPeakBucket(0f, 0f, 0f);
            }
            else
            {
                float rms = (float)Math.Sqrt(sumSquares / count);
                buckets[b] = new WaveformPeakBucket(min, max, rms);
            }
        }

        return buckets;
    }

    private AudioEditorBuffer ScaleRange(int start, int end, float multiplier)
    {
        var output = (float[])Samples.Clone();
        int sampleStart = start * Channels;
        int sampleEnd = end * Channels;
        for (int i = sampleStart; i < sampleEnd; i++)
        {
            output[i] = Math.Clamp(output[i] * multiplier, -1f, 1f);
        }
        return new AudioEditorBuffer(output, SampleRate, Channels);
    }

    private AudioEditorBuffer AdaptFormat(AudioEditorBuffer source)
    {
        if (source.SampleRate == SampleRate && source.Channels == Channels)
            return source;

        // First adapt channels to match target.
        float[] channelAdapted;
        if (source.Channels == Channels)
        {
            channelAdapted = source.Samples;
        }
        else
        {
            channelAdapted = new float[source.FrameCount * Channels];
            for (int f = 0; f < source.FrameCount; f++)
            {
                int srcBase = f * source.Channels;
                int dstBase = f * Channels;
                if (source.Channels == 1)
                {
                    float v = source.Samples[srcBase];
                    for (int c = 0; c < Channels; c++) channelAdapted[dstBase + c] = v;
                }
                else if (Channels == 1)
                {
                    float sum = 0f;
                    for (int c = 0; c < source.Channels; c++) sum += source.Samples[srcBase + c];
                    channelAdapted[dstBase] = sum / source.Channels;
                }
                else
                {
                    for (int c = 0; c < Channels; c++)
                        channelAdapted[dstBase + c] = source.Samples[srcBase + Math.Min(c, source.Channels - 1)];
                }
            }
        }

        if (source.SampleRate == SampleRate)
            return new AudioEditorBuffer(channelAdapted, SampleRate, Channels);

        // Linear resample to target SampleRate.
        double ratio = (double)source.SampleRate / SampleRate;
        int outFrames = Math.Max(1, (int)Math.Round(source.FrameCount / ratio));
        var resampled = new float[outFrames * Channels];
        int srcFrames = source.FrameCount;
        for (int f = 0; f < outFrames; f++)
        {
            double srcPos = f * ratio;
            int idx0 = Math.Min((int)srcPos, srcFrames - 1);
            int idx1 = Math.Min(idx0 + 1, srcFrames - 1);
            float frac = (float)(srcPos - idx0);
            int dstBase = f * Channels;
            int s0Base = idx0 * Channels;
            int s1Base = idx1 * Channels;
            for (int c = 0; c < Channels; c++)
            {
                resampled[dstBase + c] = channelAdapted[s0Base + c] * (1f - frac) + channelAdapted[s1Base + c] * frac;
            }
        }

        return new AudioEditorBuffer(resampled, SampleRate, Channels);
    }

    private (int Start, int End) ClampRange(int startFrame, int endFrame)
    {
        int s = Math.Clamp(startFrame, 0, FrameCount);
        int e = Math.Clamp(endFrame, 0, FrameCount);
        if (e < s) (s, e) = (e, s);
        return (s, e);
    }
}
