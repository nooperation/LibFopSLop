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

        public event EventHandler? PlaybackStopped;

        public bool IsPlaying => _output?.PlaybackState == PlaybackState.Playing;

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

        public void Stop()
        {
            var output = _output;
            var reader = _reader;
            _output = null;
            _reader = null;
            if (output is not null)
            {
                try { output.Stop(); } catch (Exception) { }
                output.Dispose();
            }

            reader?.Dispose();
        }

        public void Dispose()
        {
            Stop();
        }

        public sealed record SoundInfo(TimeSpan Duration, int SampleRate, int Channels, int ByteCount);
    }
}
