using System;
using System.Collections.Generic;
using System.Threading;
using LegendaryExplorer.Audio;
using NAudio.Wave;

namespace LegendaryExplorer.UserControls.ExportLoaderControls.Soundpanel.AudioEditor;

/// <summary>
/// Sample-accurate NAudio playback engine supporting range playback, seamless selection looping,
/// Wwise/ISACT bank effects, live peak metering, and automatic 5.1-to-stereo downmixing.
/// </summary>
public sealed class AudioEditorPlaybackEngine : IDisposable
{
    private readonly object _sync = new();
    private WaveOutEvent _output;
    private IPlayheadProvider _playheadProvider;
    private MeteringVolumeSampleProvider _meteringProvider;
    private IDisposable _effectDisposable;
    private bool _disposed;
    private float _volume = 0.75f;

    public bool IsPlaying { get; private set; }
    public bool IsPaused { get; private set; }

    public int CurrentFrame => _playheadProvider?.CurrentFrame ?? 0;
    public float CurrentPeakLevel => _meteringProvider?.PeakLevel ?? 0f;

    public event Action PlaybackStateChanged;
    public event Action PlaybackEnded;

    public void Play(
        AudioEditorBuffer buffer,
        int startFrame,
        int rangeStartFrame,
        int rangeEndFrame,
        bool loop,
        float volume,
        ResolvedBankAudioEffects bankEffects = null)
    {
        if (buffer == null || buffer.FrameCount == 0) return;
        StopInternal(raiseEvents: false);

        lock (_sync)
        {
            if (_disposed) return;
            _volume = Math.Clamp(volume, 0f, 1.5f);
            int rStart = Math.Clamp(rangeStartFrame, 0, buffer.FrameCount);
            int rEnd = Math.Clamp(rangeEndFrame, rStart, buffer.FrameCount);
            if (rEnd <= rStart)
            {
                rStart = 0;
                rEnd = buffer.FrameCount;
            }
            int pos = Math.Clamp(startFrame, rStart, Math.Max(rStart, rEnd - 1));

            ISampleProvider sourceChain;
            if (bankEffects?.IsactEffects is { HasEffects: true })
            {
                // ISACT effect processing renders the entire finite source in its constructor,
                // so render the finite range first and then play/loop the rendered output safely.
                var finiteSource = new EditorRangeSampleProvider(buffer, rStart, rStart, rEnd, loop: false);
                var renderedProvider = BankAudioEffects.ApplyToPlayback(finiteSource, bankEffects);
                var renderedSamples = ReadAllSamples(renderedProvider);
                (renderedProvider as IDisposable)?.Dispose();

                int relativeStart = Math.Max(0, pos - rStart);
                var isactPlayback = new PreRenderedRangeSampleProvider(
                    renderedSamples,
                    renderedProvider.WaveFormat,
                    rStart,
                    rEnd,
                    relativeStart,
                    loop);
                _playheadProvider = isactPlayback;
                sourceChain = isactPlayback;
            }
            else
            {
                var rangeProvider = new EditorRangeSampleProvider(buffer, pos, rStart, rEnd, loop);
                _playheadProvider = rangeProvider;
                if (bankEffects?.WwiseChain is { HasEffects: true })
                {
                    var effected = BankAudioEffects.ApplyToPlayback(rangeProvider, bankEffects);
                    _effectDisposable = ReferenceEquals(effected, rangeProvider) ? null : effected as IDisposable;
                    sourceChain = effected;
                }
                else
                {
                    sourceChain = rangeProvider;
                }
            }

            _meteringProvider = new MeteringVolumeSampleProvider(sourceChain, _volume);
            _output = new WaveOutEvent { DesiredLatency = 70 };
            _output.PlaybackStopped += OnOutputPlaybackStopped;
            try
            {
                _output.Init(_meteringProvider);
                _output.Play();
                IsPlaying = true;
                IsPaused = false;
            }
            catch
            {
                _output.PlaybackStopped -= OnOutputPlaybackStopped;
                _output.Dispose();
                _output = null;
                _effectDisposable?.Dispose();
                _effectDisposable = null;
                _playheadProvider = null;
                _meteringProvider = null;
                throw;
            }
        }

        PlaybackStateChanged?.Invoke();
    }

    public void Pause()
    {
        bool changed = false;
        lock (_sync)
        {
            if (_output != null && IsPlaying)
            {
                _output.Pause();
                IsPlaying = false;
                IsPaused = true;
                changed = true;
            }
        }
        if (changed) PlaybackStateChanged?.Invoke();
    }

    public void Resume()
    {
        bool changed = false;
        lock (_sync)
        {
            if (_output != null && IsPaused)
            {
                _output.Play();
                IsPlaying = true;
                IsPaused = false;
                changed = true;
            }
        }
        if (changed) PlaybackStateChanged?.Invoke();
    }

    public void Stop()
    {
        StopInternal(raiseEvents: true);
    }

    public void SetVolume(float volume)
    {
        _volume = Math.Clamp(volume, 0f, 1.5f);
        _meteringProvider?.SetVolume(_volume);
    }

    public void UpdateLoopRange(bool loop, int rangeStartFrame, int rangeEndFrame)
    {
        _playheadProvider?.UpdateRange(loop, rangeStartFrame, rangeEndFrame);
    }

    public void Seek(int frame)
    {
        _playheadProvider?.Seek(frame);
    }

    private void StopInternal(bool raiseEvents)
    {
        WaveOutEvent oldOutput;
        IDisposable oldEffect;
        bool wasActive;
        lock (_sync)
        {
            wasActive = IsPlaying || IsPaused || _output != null;
            oldOutput = _output;
            oldEffect = _effectDisposable;
            _output = null;
            _effectDisposable = null;
            _playheadProvider = null;
            _meteringProvider = null;
            IsPlaying = false;
            IsPaused = false;
        }

        if (oldOutput != null)
        {
            oldOutput.PlaybackStopped -= OnOutputPlaybackStopped;
            try
            {
                if (oldOutput.PlaybackState != PlaybackState.Stopped)
                    oldOutput.Stop();
            }
            catch { }
            oldOutput.Dispose();
        }

        oldEffect?.Dispose();

        if (raiseEvents && wasActive)
        {
            PlaybackStateChanged?.Invoke();
        }
    }

    private void OnOutputPlaybackStopped(object sender, StoppedEventArgs e)
    {
        WaveOutEvent oldOutput = null;
        IDisposable oldEffect = null;
        bool shouldNotify = false;
        lock (_sync)
        {
            if (ReferenceEquals(sender, _output))
            {
                oldOutput = _output;
                oldEffect = _effectDisposable;
                _output = null;
                _effectDisposable = null;
                _playheadProvider = null;
                _meteringProvider = null;
                IsPlaying = false;
                IsPaused = false;
                shouldNotify = true;
            }
        }

        if (oldOutput != null)
        {
            oldOutput.PlaybackStopped -= OnOutputPlaybackStopped;
            oldOutput.Dispose();
        }

        oldEffect?.Dispose();

        if (shouldNotify)
        {
            PlaybackStateChanged?.Invoke();
            PlaybackEnded?.Invoke();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        StopInternal(raiseEvents: false);
    }

    private static float[] ReadAllSamples(ISampleProvider provider)
    {
        int channels = provider.WaveFormat.Channels;
        var chunks = new List<float[]>();
        int total = 0;
        int blockSize = 4096 * channels;
        while (true)
        {
            var chunk = new float[blockSize];
            int read = provider.Read(chunk, 0, chunk.Length);
            if (read <= 0) break;
            if (read < chunk.Length) Array.Resize(ref chunk, read - (read % channels));
            if (chunk.Length == 0) break;
            chunks.Add(chunk);
            total += chunk.Length;
        }
        var all = new float[total];
        int offset = 0;
        foreach (var chunk in chunks)
        {
            Buffer.BlockCopy(chunk, 0, all, offset * sizeof(float), chunk.Length * sizeof(float));
            offset += chunk.Length;
        }
        return all;
    }

    private interface IPlayheadProvider
    {
        int CurrentFrame { get; }
        void UpdateRange(bool loop, int rangeStart, int rangeEnd);
        void Seek(int frame);
    }

    private sealed class MeteringVolumeSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private volatile float _volume;
        private volatile float _peakLevel;

        public WaveFormat WaveFormat => _source.WaveFormat;
        public float PeakLevel => _peakLevel;

        public MeteringVolumeSampleProvider(ISampleProvider source, float volume)
        {
            _source = source;
            _volume = volume;
        }

        public void SetVolume(float volume) => _volume = volume;

        public int Read(float[] buffer, int offset, int count)
        {
            int read = _source.Read(buffer, offset, count);
            float vol = _volume;
            float blockPeak = 0f;
            for (int i = 0; i < read; i++)
            {
                float s = buffer[offset + i] * vol;
                buffer[offset + i] = s;
                float a = MathF.Abs(s);
                if (a > blockPeak) blockPeak = a;
            }
            _peakLevel = MathF.Max(blockPeak, _peakLevel * 0.7f);
            return read;
        }
    }

    private sealed class PreRenderedRangeSampleProvider : ISampleProvider, IPlayheadProvider
    {
        private readonly float[] _samples;
        private readonly int _channels;
        private readonly int _totalFrames;
        private readonly int _sourceRangeStart;
        private readonly int _sourceRangeEnd;
        private volatile int _frameOffset;
        private volatile bool _loop;

        public WaveFormat WaveFormat { get; }

        public int CurrentFrame
        {
            get
            {
                int srcSpan = Math.Max(1, _sourceRangeEnd - _sourceRangeStart);
                if (_totalFrames <= 0) return _sourceRangeStart;
                double frac = Math.Clamp((double)_frameOffset / _totalFrames, 0.0, 1.0);
                return _sourceRangeStart + (int)Math.Round(frac * srcSpan);
            }
        }

        public PreRenderedRangeSampleProvider(
            float[] samples,
            WaveFormat format,
            int sourceRangeStart,
            int sourceRangeEnd,
            int startFrameOffset,
            bool loop)
        {
            _samples = samples;
            WaveFormat = format;
            _channels = format.Channels;
            _totalFrames = _channels > 0 ? samples.Length / _channels : 0;
            _sourceRangeStart = sourceRangeStart;
            _sourceRangeEnd = sourceRangeEnd;
            _frameOffset = Math.Clamp(startFrameOffset, 0, Math.Max(0, _totalFrames - 1));
            _loop = loop;
        }

        public void UpdateRange(bool loop, int rangeStart, int rangeEnd)
        {
            _loop = loop;
        }

        public void Seek(int frame)
        {
            int srcSpan = Math.Max(1, _sourceRangeEnd - _sourceRangeStart);
            double frac = Math.Clamp((double)(frame - _sourceRangeStart) / srcSpan, 0.0, 1.0);
            int target = Math.Clamp((int)Math.Round(frac * _totalFrames), 0, Math.Max(0, _totalFrames - 1));
            Interlocked.Exchange(ref _frameOffset, target);
        }

        public int Read(float[] buffer, int offset, int count)
        {
            if (_totalFrames <= 0) return 0;
            int framesRequested = count / _channels;
            int framesWritten = 0;

            while (framesWritten < framesRequested)
            {
                int pos = _frameOffset;
                if (pos >= _totalFrames)
                {
                    if (_loop)
                    {
                        pos = 0;
                        _frameOffset = 0;
                    }
                    else
                    {
                        break;
                    }
                }

                int toCopy = Math.Min(framesRequested - framesWritten, _totalFrames - pos);
                Array.Copy(_samples, pos * _channels, buffer, offset + framesWritten * _channels, toCopy * _channels);
                pos += toCopy;
                _frameOffset = pos;
                framesWritten += toCopy;
            }

            return framesWritten * _channels;
        }
    }

    /// <summary>
    /// Reads directly from an <see cref="AudioEditorBuffer"/> at unity gain with sample-accurate looping and stereo downmix.
    /// </summary>
    private sealed class EditorRangeSampleProvider : ISampleProvider, IPlayheadProvider
    {
        private const float Minus3dB = 0.70710678f;
        private const float SurroundFront = 1f / (1f + 2f * Minus3dB);
        private const float SurroundOther = Minus3dB * SurroundFront;

        private readonly AudioEditorBuffer _buffer;
        private readonly int _outputChannels;
        private volatile int _currentFrame;
        private volatile int _rangeStart;
        private volatile int _rangeEnd;
        private volatile bool _loop;

        public WaveFormat WaveFormat { get; }
        public int CurrentFrame => _currentFrame;

        public EditorRangeSampleProvider(
            AudioEditorBuffer buffer,
            int startFrame,
            int rangeStart,
            int rangeEnd,
            bool loop)
        {
            _buffer = buffer;
            _outputChannels = buffer.Channels == 1 ? 1 : 2;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(buffer.SampleRate, _outputChannels);
            _currentFrame = startFrame;
            _rangeStart = rangeStart;
            _rangeEnd = rangeEnd;
            _loop = loop;
        }

        public void UpdateRange(bool loop, int rangeStart, int rangeEnd)
        {
            int s = Math.Clamp(rangeStart, 0, _buffer.FrameCount);
            int e = Math.Clamp(rangeEnd, s, _buffer.FrameCount);
            if (e <= s)
            {
                s = 0;
                e = _buffer.FrameCount;
            }
            _rangeStart = s;
            _rangeEnd = e;
            _loop = loop;
        }

        public void Seek(int frame)
        {
            int clamped = Math.Clamp(frame, _rangeStart, Math.Max(_rangeStart, _rangeEnd - 1));
            Interlocked.Exchange(ref _currentFrame, clamped);
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int framesRequested = count / _outputChannels;
            int framesWritten = 0;
            int srcChannels = _buffer.Channels;
            float[] src = _buffer.Samples;

            while (framesWritten < framesRequested)
            {
                int rStart = _rangeStart;
                int rEnd = _rangeEnd;
                int frame = _currentFrame;

                if (frame >= rEnd)
                {
                    if (_loop && rEnd > rStart)
                    {
                        frame = rStart;
                        _currentFrame = frame;
                    }
                    else
                    {
                        break;
                    }
                }
                else if (frame < rStart)
                {
                    frame = rStart;
                    _currentFrame = frame;
                }

                int available = rEnd - frame;
                int toCopy = Math.Min(framesRequested - framesWritten, available);
                int dstIndex = offset + framesWritten * _outputChannels;

                for (int i = 0; i < toCopy; i++)
                {
                    int srcBase = (frame + i) * srcChannels;
                    if (_outputChannels == 1)
                    {
                        buffer[dstIndex++] = src[srcBase];
                    }
                    else if (srcChannels == 2)
                    {
                        buffer[dstIndex++] = src[srcBase];
                        buffer[dstIndex++] = src[srcBase + 1];
                    }
                    else if (srcChannels == 6)
                    {
                        buffer[dstIndex++] = SurroundFront * src[srcBase] + SurroundOther * (src[srcBase + 2] + src[srcBase + 4]);
                        buffer[dstIndex++] = SurroundFront * src[srcBase + 1] + SurroundOther * (src[srcBase + 2] + src[srcBase + 5]);
                    }
                    else
                    {
                        buffer[dstIndex++] = src[srcBase];
                        buffer[dstIndex++] = src[srcBase + Math.Min(1, srcChannels - 1)];
                    }
                }

                frame += toCopy;
                _currentFrame = frame;
                framesWritten += toCopy;
            }

            return framesWritten * _outputChannels;
        }
    }
}
