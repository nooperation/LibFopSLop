using System.Buffers.Binary;

namespace LibFopSLop.Client.Sounds
{
    /// <summary>A sound file that cannot be used, with the reason for the user.</summary>
    public sealed class SoundFileException(string message) : Exception(message);

    /// <summary>
    /// A <c>.wav</c> file as one channel at 44.1 kHz, ready for <see cref="VorbisEncoder"/>. The official viewer takes only 8 and
    /// 16 bits at 44.1 kHz (<c>check_for_invalid_wav_formats</c>, llvorbisencode.cpp:37); here the other usual forms are converted.
    /// </summary>
    public sealed class WaveSound
    {
        /// <summary>LLVORBIS_CLIP_MAX_TIME.</summary>
        public const double LongestSeconds = 30;

        private const int Pcm = 1;
        private const int Float = 3;
        private const int Extensible = 0xFFFE;
        private const int MostChannels = 8;

        private WaveSound(float[] samples, int sourceRate, int sourceBits, int sourceChannels)
        {
            Samples = samples;
            SourceRate = sourceRate;
            SourceBits = sourceBits;
            SourceChannels = sourceChannels;
        }

        public float[] Samples { get; }

        public int SourceRate { get; }

        public int SourceBits { get; }

        public int SourceChannels { get; }

        public double Seconds => Samples.Length / (double)VorbisEncoder.SampleRate;

        public static bool IsWave(ReadOnlySpan<byte> file) =>
            file.Length >= 12 && file[..4].SequenceEqual("RIFF"u8) && file.Slice(8, 4).SequenceEqual("WAVE"u8);

        /// <exception cref="SoundFileException">The file is not a usable sound.</exception>
        public static WaveSound Read(ReadOnlySpan<byte> file)
        {
            var form = ReadForm(file, out var data);
            var mixed = Mix(data, form);
            return new WaveSound(SoundResampler.Convert(mixed, form.Rate, VorbisEncoder.SampleRate), form.Rate, form.Bits, form.Channels);
        }

        /// <summary>Only looks whether the file can be used, which is much quicker than <see cref="Read"/>.</summary>
        /// <exception cref="SoundFileException">The file is not a usable sound.</exception>
        public static void Check(ReadOnlySpan<byte> file) => ReadForm(file, out _);

        private static Form ReadForm(ReadOnlySpan<byte> file, out ReadOnlySpan<byte> data)
        {
            if (IsWave(file) == false)
            {
                throw new SoundFileException("The file is not a .wav sound.");
            }

            ReadOnlySpan<byte> format = default;
            data = default;
            var hasData = false;
            for (var place = 12; place + 8 <= file.Length && hasData == false;)
            {
                var name = file.Slice(place, 4);
                // Recorders that were cut off leave a wrong length behind
                var length = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(file[(place + 4)..]), file.Length - place - 8);
                var content = file.Slice(place + 8, length);
                if (name.SequenceEqual("fmt "u8))
                {
                    format = content;
                }
                else if (name.SequenceEqual("data"u8))
                {
                    data = content;
                    hasData = true;
                }

                place += 8 + length + (length & 1);
            }

            if (format.Length < 16 || hasData == false)
            {
                throw new SoundFileException("The .wav file is damaged: it does not say what is in it.");
            }

            var kind = (int)BinaryPrimitives.ReadUInt16LittleEndian(format);
            var channels = (int)BinaryPrimitives.ReadUInt16LittleEndian(format[2..]);
            var rate = BinaryPrimitives.ReadUInt32LittleEndian(format[4..]);
            var bits = (int)BinaryPrimitives.ReadUInt16LittleEndian(format[14..]);
            if (kind == Extensible && format.Length >= 26)
            {
                kind = BinaryPrimitives.ReadUInt16LittleEndian(format[24..]);
            }

            if ((kind == Pcm && bits is 8 or 16 or 24 or 32 || kind == Float && bits is 32 or 64) == false)
            {
                throw new SoundFileException("The .wav file is compressed or of an unusual kind. Save it as 16-bit PCM.");
            }

            if (channels is < 1 or > MostChannels || rate is < 4000 or > 384_000)
            {
                throw new SoundFileException($"The .wav file has {channels} channels at {rate} Hz, which cannot be used.");
            }

            var frames = data.Length / (channels * bits / 8);
            if (frames == 0)
            {
                throw new SoundFileException("The .wav file is empty.");
            }

            var seconds = frames / (double)rate;
            if (seconds > LongestSeconds)
            {
                throw new SoundFileException($"The sound is {seconds:0.0} seconds long. The grid takes at most {LongestSeconds:0}.");
            }

            return new Form(frames, channels, (int)rate, bits, kind == Float);
        }

        /// <summary>The mean of all channels, as encode_vorbis_file takes it.</summary>
        private static float[] Mix(ReadOnlySpan<byte> data, Form form)
        {
            var (frames, channels, _, bits, isFloat) = form;
            var width = bits / 8;
            var mixed = new float[frames];
            for (var frame = 0; frame < frames; frame++)
            {
                var sum = 0.0;
                for (var channel = 0; channel < channels; channel++)
                {
                    var sample = data.Slice(((frame * channels) + channel) * width, width);
                    sum += (width, isFloat) switch
                    {
                        (1, _) => (sample[0] - 128) / 128.0,
                        (2, _) => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768.0,
                        (3, _) => ((sample[0] << 8) | (sample[1] << 16) | (sample[2] << 24)) / 2147483648.0,
                        (4, false) => BinaryPrimitives.ReadInt32LittleEndian(sample) / 2147483648.0,
                        (4, true) => BinaryPrimitives.ReadSingleLittleEndian(sample),
                        _ => BinaryPrimitives.ReadDoubleLittleEndian(sample),
                    };
                }

                var value = (float)(sum / channels);
                mixed[frame] = float.IsFinite(value) ? Math.Clamp(value, -1f, 1f) : 0;
            }

            return mixed;
        }

        private readonly record struct Form(int Frames, int Channels, int Rate, int Bits, bool IsFloat);
    }

    /// <summary>Changes the sample rate with a windowed sinc filter.</summary>
    internal static class SoundResampler
    {
        private const int Lobes = 24;
        private const double Sharpness = 9;

        /// <summary>The filter ends a little below half the lower rate, so that nothing folds back.</summary>
        private const double PassBand = 0.95;

        private const int StepsPerLobe = 512;
        private static readonly float[] s_filter = MakeFilter();

        public static float[] Convert(float[] samples, int from, int to)
        {
            if (from == to)
            {
                return samples;
            }

            var step = from / (double)to;
            var result = new float[Math.Max(1, (int)((long)samples.Length * to / from))];
            var cut = PassBand * Math.Min(1, to / (double)from);
            var reach = Lobes / cut;
            var scale = cut * StepsPerLobe;
            for (var index = 0; index < result.Length; index++)
            {
                var center = index * step;
                var first = Math.Max(0, (int)Math.Ceiling(center - reach));
                var last = Math.Min(samples.Length - 1, (int)Math.Floor(center + reach));
                var sum = 0.0;
                for (var source = first; source <= last; source++)
                {
                    var place = Math.Abs(source - center) * scale;
                    var near = (int)place;
                    sum += samples[source] * (s_filter[near] + ((place - near) * (s_filter[near + 1] - s_filter[near])));
                }

                result[index] = (float)Math.Clamp(sum * cut, -1, 1);
            }

            return result;
        }

        /// <summary>One side of the sinc with a Kaiser window, and room to read one step past its end.</summary>
        private static float[] MakeFilter()
        {
            var filter = new float[(Lobes * StepsPerLobe) + 2];
            filter[0] = 1;
            for (var index = 1; index <= Lobes * StepsPerLobe; index++)
            {
                var angle = Math.PI * index / StepsPerLobe;
                var place = index / (double)(Lobes * StepsPerLobe);
                filter[index] = (float)(Math.Sin(angle) / angle * Bessel(Sharpness * Math.Sqrt(1 - (place * place))) / Bessel(Sharpness));
            }

            return filter;
        }

        private static double Bessel(double value)
        {
            var sum = 1.0;
            var term = 1.0;
            for (var index = 1; term > 1e-10 * sum; index++)
            {
                term *= value / (2 * index);
                term *= value / (2 * index);
                sum += term;
            }

            return sum;
        }
    }
}
