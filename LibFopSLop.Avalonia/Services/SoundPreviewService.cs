using Avalonia.Threading;
using NAudio.Vorbis;
using NAudio.Wave;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Reads Ogg Vorbis metadata and previews sounds through the local audio device.</summary>
    public sealed class SoundPreviewService : IDisposable
    {
        private WaveOutEvent? _output;
        private VorbisWaveReader? _reader;
        private MediaFoundationReader? _streamReader;
        private float _volume = 0.7f;

        public event EventHandler? PlaybackStopped;

        public bool IsPlaying => _output?.PlaybackState == PlaybackState.Playing;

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
            var stream = new MemoryStream(bytes, writable: false);
            try
            {
                var reader = new VorbisWaveReader(stream);
                var output = new WaveOutEvent();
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
                _reader = reader;
                _output = output;
                output.Play();
            }
            catch
            {
                stream.Dispose();
                Stop();
                throw;
            }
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
            var output = _output;
            var reader = _reader;
            var streamReader = _streamReader;
            _output = null;
            _reader = null;
            _streamReader = null;
            if (output is not null)
            {
                try { output.Stop(); } catch (Exception) { }
                output.Dispose();
            }

            reader?.Dispose();
            streamReader?.Dispose();
        }

        public void Dispose()
        {
            Stop();
        }

        public sealed record SoundInfo(TimeSpan Duration, int SampleRate, int Channels, int ByteCount);
    }
}
