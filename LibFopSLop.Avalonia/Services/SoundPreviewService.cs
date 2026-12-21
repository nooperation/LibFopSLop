using Avalonia.Threading;
using LibFopSLop.Avalonia.Audio;
using LibFopSLop.Avalonia.Audio.Voice;
using LibFopSLop.Client.Voice;
using NAudio.Vorbis;
using NAudio.Wave;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Reads Ogg Vorbis metadata and previews sounds through the shared voice device layer. Parcel music streams
    /// still use Media Foundation (MP3/AAC decoding has no in-tree port yet).
    /// </summary>
    public sealed class SoundPreviewService : IDisposable
    {
        private IVoiceAudioDevice? _device;
        private ClipPlaybackSource? _clip;
        private WaveOutEvent? _output;
        private MediaFoundationReader? _streamReader;
        private float _volume = 0.7f;

        public event EventHandler? PlaybackStopped;

        public bool IsPlaying => _clip is { IsFinished: false } || _output?.PlaybackState == PlaybackState.Playing;

        public float Volume
        {
            get => _volume;
            set
            {
                _volume = Math.Clamp(value, 0f, 1f);
                if (_output is not null)
                {
                    _output.Volume = _volume;
                }

                if (_clip is not null)
                {
                    _clip.Volume = _volume;
                }
            }
        }

        public static SoundInfo ReadInfo(byte[] bytes)
        {
            ArgumentNullException.ThrowIfNull(bytes);
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = new VorbisWaveReader(stream);
            return new SoundInfo(reader.TotalTime, reader.WaveFormat.SampleRate, reader.WaveFormat.Channels, bytes.Length);
        }

        public void Play(byte[] bytes)
        {
            ArgumentNullException.ThrowIfNull(bytes);
            Stop();
            var source = new ClipPlaybackSource(AudioClip.Decode(Guid.Empty, bytes)) { Volume = _volume };
            source.Finished += () => Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_clip, source))
                {
                    Stop();
                    PlaybackStopped?.Invoke(this, EventArgs.Empty);
                }
            });
            var device = VoiceAudioDevices.CreateDefault();
            try
            {
                device.StartPlayback(source);
                if (device.IsPlaying == false && device.LastError is { } failure)
                {
                    throw new InvalidOperationException(failure);
                }
            }
            catch
            {
                device.Dispose();
                throw;
            }

            _device = device;
            _clip = source;
        }

        /// <summary>
        /// Plays a parcel music stream on this computer. Media Foundation handles the MP3 and AAC
        /// streams used by Second Life parcels; nothing is streamed into the region.
        /// </summary>
        public void PlayStream(string url)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(url);
            Stop();
            MediaFoundationReader? reader = null;
            try
            {
                reader = new MediaFoundationReader(url);
                var output = new WaveOutEvent { Volume = _volume };
                output.Init(reader);
                output.PlaybackStopped += (_, _) =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (ReferenceEquals(_output, output))
                        {
                            Stop();
                            PlaybackStopped?.Invoke(this, EventArgs.Empty);
                        }
                    });
                };
                _streamReader = reader;
                _output = output;
                output.Play();
            }
            catch
            {
                reader?.Dispose();
                Stop();
                throw;
            }
        }

        public void Stop()
        {
            var device = _device;
            _device = null;
            _clip = null;
            if (device is not null)
            {
                try { device.StopPlayback(); } catch (Exception) { }
                device.Dispose();
            }

            var output = _output;
            var streamReader = _streamReader;
            _output = null;
            _streamReader = null;
            if (output is not null)
            {
                try { output.Stop(); } catch (Exception) { }
                output.Dispose();
            }

            streamReader?.Dispose();
        }

        public void Dispose()
        {
            Stop();
        }

        public sealed record SoundInfo(TimeSpan Duration, int SampleRate, int Channels, int ByteCount);
    }
}
