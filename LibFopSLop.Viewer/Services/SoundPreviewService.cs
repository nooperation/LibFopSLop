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
    public sealed class SoundPreviewService : IMusicOutput
    {
        private IVoiceAudioDevice? _device;
        private ClipPlaybackSource? _clip;
        private WaveOutEvent? _output;
        private MediaFoundationReader? _streamReader;
        private GuardedMusicStream? _musicStream;
        private CancellationTokenSource? _musicOpening;
        private float _volume = 0.7f;

        public event EventHandler? PlaybackStopped;

        /// <summary>The playing stream names another song, or stopped. Raised on the UI thread.</summary>
        public event Action? MusicTitleChanged;

        /// <summary>The parcel music connection that is playing, or null.</summary>
        public GuardedMusicStream? MusicStream => _musicStream;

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
            var device = VoiceAudioDevices.CreateDefault(isForVoice: false);
            try
            {
                device.StartPlayback(source, SoundOutput.ChosenId);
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
        /// Plays a parcel music stream on this computer. The caller has cleared <paramref name="address"/> with the
        /// resident's address rules; <paramref name="approve"/> clears every further address the server names. Media
        /// Foundation decodes the MP3 and AAC streams used by Second Life parcels, fed by <see cref="GuardedMusicStream"/>.
        /// Returns false when <see cref="Stop"/> or another stream came first.
        /// </summary>
        public async Task<bool> PlayStreamAsync(Uri address, StreamHopApproval approve)
        {
            ArgumentNullException.ThrowIfNull(address);
            Stop();
            using var opening = new CancellationTokenSource();
            _musicOpening = opening;
            GuardedMusicStream? stream = null;
            MediaFoundationReader? reader = null;
            WaveOutEvent? output = null;
            try
            {
                stream = await GuardedMusicStream.OpenAsync(address, approve, opening.Token);
                var localUrl = stream.LocalUrl;
                // Stopping while the reader waits for audio ends the connection it waits on.
                using var abandoned = opening.Token.Register(stream.Dispose);
                // Opening waits for the first audio. One reader object is enough: it is made and read on MTA threads.
                reader = await Task.Run(() => new MediaFoundationReader(localUrl, new MediaFoundationReader.MediaFoundationReaderSettings { SingleReaderObject = true }));
                if (opening.IsCancellationRequested == true)
                {
                    reader.Dispose();
                    stream.Dispose();
                    return false;
                }

                _musicOpening = null;
                var player = new WaveOutEvent { DeviceNumber = SoundOutput.WaveNumber(), Volume = _volume };
                output = player;
                player.Init(reader);
                player.PlaybackStopped += (_, _) =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (ReferenceEquals(_output, player))
                        {
                            Stop();
                            PlaybackStopped?.Invoke(this, EventArgs.Empty);
                        }
                    });
                };
                _streamReader = reader;
                _musicStream = stream;
                stream.TitleChanged += () => Dispatcher.UIThread.Post(() => MusicTitleChanged?.Invoke());
                MusicTitleChanged?.Invoke();
                _output = player;
                player.Play();
                return true;
            }
            catch
            {
                output?.Dispose();
                reader?.Dispose();
                stream?.Dispose();
                if (opening.IsCancellationRequested == true)
                {
                    return false;
                }

                Stop();
                throw;
            }
        }

        public void Stop()
        {
            var opening = _musicOpening;
            _musicOpening = null;
            opening?.Cancel();
            // Ends the connection first, so a reader waiting for audio returns.
            if (_musicStream is not null)
            {
                _musicStream.Dispose();
                _musicStream = null;
                MusicTitleChanged?.Invoke();
            }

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
