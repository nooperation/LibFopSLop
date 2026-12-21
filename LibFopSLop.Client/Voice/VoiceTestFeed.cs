using System.Diagnostics;

namespace LibFopSLop.Client.Voice
{
    /// <summary>
    /// A stand-in capture device for checks on machines without a microphone: pushes 10 ms blocks of 48 kHz mono, paced by a
    /// stopwatch, into a capture callback for a fixed duration. The signal is a tone with a 4 Hz swell (so voice activity
    /// detectors treat it as talk) or a 16-bit PCM WAV file (downmixed, linearly resampled to 48 kHz, looped).
    /// </summary>
    public sealed class VoiceTestFeed
    {
        private readonly double _seconds;
        private readonly double _frequency;
        private readonly double _amplitude;
        private readonly float[]? _wav;
        private Thread? _thread;
        private volatile bool _stop;
        private volatile bool _completed;

        public VoiceTestFeed(double seconds, double frequency = 440, double amplitude = 0.3, string? wavPath = null)
        {
            _seconds = Math.Clamp(seconds, 0.1, 600);
            _frequency = frequency;
            _amplitude = Math.Clamp(amplitude, 0, 1);
            _wav = string.IsNullOrEmpty(wavPath) ? null : ReadWav(wavPath);
        }

        /// <summary>True once the whole duration was pushed (or <see cref="Stop"/> ended it).</summary>
        public bool Completed => _completed;

        public long SamplesPushed { get; private set; }

        /// <summary>Starts pushing on a background thread; a feed runs once.</summary>
        public void Start(Action<ReadOnlySpan<float>> sink)
        {
            if (_thread is not null || _completed)
            {
                return;
            }

            _thread = new Thread(() => Run(sink)) { IsBackground = true, Name = "Voice test feed", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        public void Stop()
        {
            _stop = true;
            _completed = true;
        }

        private void Run(Action<ReadOnlySpan<float>> sink)
        {
            var block = new float[480];
            var total = (long)(_seconds * 48000);
            var clock = Stopwatch.StartNew();
            long position = 0;
            while (!_stop && position < total)
            {
                var due = position / 48.0; // ms at which this block is due
                var wait = due - clock.Elapsed.TotalMilliseconds;
                if (wait > 1)
                {
                    Thread.Sleep((int)Math.Min(wait, 5));
                    continue;
                }

                for (var i = 0; i < block.Length; i++)
                {
                    var n = position + i;
                    if (_wav is { Length: > 0 } wav)
                    {
                        block[i] = wav[n % wav.Length];
                    }
                    else
                    {
                        var t = n / 48000.0;
                        block[i] = (float)(_amplitude * (0.75 + (0.25 * Math.Sin(2 * Math.PI * 4 * t))) * Math.Sin(2 * Math.PI * _frequency * t));
                    }
                }

                sink(block);
                position += block.Length;
                SamplesPushed = position;
            }

            _completed = true;
        }

        private static float[] ReadWav(string path)
        {
            using var reader = new BinaryReader(File.OpenRead(path));
            if (new string(reader.ReadChars(4)) != "RIFF")
            {
                throw new InvalidDataException("Not a RIFF file.");
            }

            reader.ReadInt32();
            if (new string(reader.ReadChars(4)) != "WAVE")
            {
                throw new InvalidDataException("Not a WAVE file.");
            }

            int channels = 0, rate = 0, bits = 0;
            while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
            {
                var id = new string(reader.ReadChars(4));
                var size = reader.ReadInt32();
                var next = reader.BaseStream.Position + size + (size & 1);
                if (id == "fmt ")
                {
                    var format = reader.ReadInt16();
                    channels = reader.ReadInt16();
                    rate = reader.ReadInt32();
                    reader.ReadInt32();
                    reader.ReadInt16();
                    bits = reader.ReadInt16();
                    if (format != 1 || bits != 16)
                    {
                        throw new InvalidDataException("Only 16-bit PCM WAV is supported.");
                    }
                }
                else if (id == "data" && channels > 0)
                {
                    var frames = size / (2 * channels);
                    var mono = new float[frames];
                    for (var i = 0; i < frames; i++)
                    {
                        var sum = 0f;
                        for (var c = 0; c < channels; c++)
                        {
                            sum += reader.ReadInt16() / 32768f;
                        }

                        mono[i] = sum / channels;
                    }

                    if (rate == 48000)
                    {
                        return mono;
                    }

                    var resampled = new float[(int)((long)frames * 48000 / rate)];
                    for (var i = 0; i < resampled.Length; i++)
                    {
                        var source = i * (double)rate / 48000;
                        var index = (int)source;
                        var fraction = (float)(source - index);
                        var a = mono[Math.Min(index, frames - 1)];
                        var b = mono[Math.Min(index + 1, frames - 1)];
                        resampled[i] = a + ((b - a) * fraction);
                    }

                    return resampled;
                }

                reader.BaseStream.Position = next;
            }

            throw new InvalidDataException("No PCM data chunk.");
        }
    }
}
