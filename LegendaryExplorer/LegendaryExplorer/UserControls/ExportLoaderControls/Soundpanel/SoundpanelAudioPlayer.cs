using System;
using System.IO;
using LegendaryExplorer.UnrealExtensions;
using LegendaryExplorerCore.Audio;
using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace LegendaryExplorer.UserControls.ExportLoaderControls.Soundpanel
{
    public class SoundpanelAudioPlayer
    {
        public enum PlaybackStopTypes
        {
            PlaybackStoppedByUser, PlaybackStoppedReachingEndOfFile, PlaybackSwitchedToNewFile
        }

        public PlaybackStopTypes PlaybackStopType { get; set; }

        public WaveStream _audioFileReader { get; set; }
        private IWavePlayer _output;
        internal Exception PlaybackError { get; private set; }

        public event Action PlaybackResumed;
        public event Action PlaybackStopped;
        public event Action PlaybackPaused;

        private VolumeSampleProvider samples;
        private IDisposable _effectDisposable;

        public SoundpanelAudioPlayer(Stream audioBuffer, float volume, Func<ISampleProvider, ISampleProvider> effect = null) : this(audioBuffer, new WaveOutEvent(), effect)
        {
        }

        internal SoundpanelAudioPlayer(Stream audioBuffer, IWavePlayer output, Func<ISampleProvider, ISampleProvider> effect = null)
        {
            _output = output;
            _output.PlaybackStopped += _output_PlaybackStopped;
            try
            {
                if (audioBuffer.CanSeek)
                {
                    audioBuffer.Position = 0;
                }
                if (audioBuffer is RawSourceWaveStream rwss)
                {
                    if (effect == null) _output.Init(rwss);
                    else
                    {
                        var effected = effect(rwss.ToPlaybackSamples());
                        _effectDisposable = effected as IDisposable;
                        _output.Init(effected);
                    }
                }
                else
                {
                    _audioFileReader = audioBuffer is OggWaveStream
                        ? new VorbisWaveReader(audioBuffer)
                        : new WaveFileReader(audioBuffer);
                    var playback = _audioFileReader.ToPlaybackSamples();
                    var source = effect == null ? playback : effect(playback);
                    _effectDisposable = ReferenceEquals(source, playback) ? null : source as IDisposable;
                    samples = new VolumeSampleProvider(source);
                    _output.Init(samples);
                }
            }
            catch
            {
                Dispose();
                throw;
            }

            PlaybackStopType = PlaybackStopTypes.PlaybackStoppedReachingEndOfFile;
        }

        public void Play(PlaybackState playbackState, double currentVolumeLevel)
        {
            SetVolume((float)currentVolumeLevel);
            if (playbackState == PlaybackState.Stopped || playbackState == PlaybackState.Paused)
            {
                _output.Play();
            }

            if (PlaybackResumed != null)
            {
                PlaybackResumed();
            }
        }

        private void _output_PlaybackStopped(object sender, StoppedEventArgs e)
        {
            PlaybackError = e.Exception;
            Dispose();
            if (PlaybackStopped != null)
            {
                PlaybackStopped();
            }
        }

        public void Stop()
        {
            if (_output != null)
            {
                _output.Stop();
            }
        }

        public void Pause()
        {
            if (_output != null)
            {
                _output.Pause();

                if (PlaybackPaused != null)
                {
                    PlaybackPaused();
                }
            }
        }

        public void TogglePlayPause(double currentVolumeLevel)
        {
            if (_output != null)
            {
                if (_output.PlaybackState == PlaybackState.Playing)
                {
                    Pause();
                }
                else
                {
                    Play(_output.PlaybackState, currentVolumeLevel);
                }
            }
            else
            {
                Play(PlaybackState.Stopped, currentVolumeLevel);
            }
        }

        public void Dispose()
        {
            if (_output != null)
            {
                _output.PlaybackStopped -= _output_PlaybackStopped;
                if (_output.PlaybackState == PlaybackState.Playing)
                {
                    _output.Stop();
                }
                _output.Dispose();
                _output = null;
            }
            if (_audioFileReader != null)
            {
                _audioFileReader.Dispose();
                _audioFileReader = null;
            }
            if (_effectDisposable != null)
            {
                _effectDisposable.Dispose();
                _effectDisposable = null;
            }
        }

        public double GetLengthInSeconds()
        {
            if (_audioFileReader != null)
            {
                return _audioFileReader.TotalTime.TotalSeconds;
            }
            else
            {
                return 0;
            }
        }

        public double GetPositionInSeconds()
        {
            return _audioFileReader != null ? _audioFileReader.CurrentTime.TotalSeconds : 0;
        }

        public float GetVolume()
        {
            if (samples != null)
            {
                return samples.Volume;
            }
            return 1;
        }

        public void SetPosition(double value)
        {
            if (_audioFileReader != null)
            {
                _audioFileReader.CurrentTime = TimeSpan.FromSeconds(value);
            }
        }

        public void SetVolume(float value)
        {
            if (samples != null)
            {
                samples.Volume = value;
            }
        }
    }
}
