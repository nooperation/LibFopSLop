using NAudio.Vorbis;

namespace LibFopSLop.Avalonia.Audio
{
    /// <summary>
    /// A decoded sound held as interleaved 16-bit PCM (the official engine also keeps decoded WAV data, 16-bit;
    /// <c>llaudiodecodemgr.cpp</c>). Half the memory of float samples; the mixer converts while mixing.
    /// </summary>
    public sealed class AudioClip
    {
        public AudioClip(Guid id, short[] samples, int channels, int sampleRate)
        {
            Id = id;
            Samples = samples;
            Channels = channels;
            SampleRate = sampleRate;
            Frames = samples.Length / channels;
        }

        public Guid Id { get; }

        public short[] Samples { get; }

        public int Channels { get; }

        public int SampleRate { get; }

        public int Frames { get; }

        public long Bytes => Samples.LongLength * sizeof(short);

        public double DurationSeconds => Frames / (double)SampleRate;

        /// <summary>Longest decoded sound accepted (the upload limit is 30 s; anything longer is clipped).</summary>
        public const double MaxSeconds = 30.5;

        /// <summary>Decodes an Ogg Vorbis sound asset. Runs on the thread pool.</summary>
        public static AudioClip Decode(Guid id, byte[] bytes)
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = new VorbisWaveReader(stream);
            var channels = Math.Clamp(reader.WaveFormat.Channels, 1, 2);
            var sourceChannels = reader.WaveFormat.Channels;
            var sampleRate = reader.WaveFormat.SampleRate;
            var maxFrames = (int)(MaxSeconds * sampleRate);
            var estimated = Math.Min(maxFrames, (int)Math.Max(1, reader.TotalTime.TotalSeconds * sampleRate + 1));
            var samples = new short[estimated * channels];
            var buffer = new float[4096 * sourceChannels];
            var frames = 0;
            int read;
            while (frames < maxFrames && (read = reader.Read(buffer, 0, buffer.Length)) > 0)
            {
                var readFrames = read / sourceChannels;
                if ((frames + readFrames) * channels > samples.Length)
                {
                    Array.Resize(ref samples, Math.Min(maxFrames, Math.Max(frames + readFrames, frames * 2)) * channels);
                }

                readFrames = Math.Min(readFrames, maxFrames - frames);
                for (var frame = 0; frame < readFrames; frame++)
                {
                    for (var channel = 0; channel < channels; channel++)
                    {
                        var value = buffer[frame * sourceChannels + channel];
                        samples[(frames + frame) * channels + channel] = (short)Math.Clamp(value * 32767f, -32768f, 32767f);
                    }
                }

                frames += readFrames;
            }

            if (frames * channels != samples.Length)
            {
                Array.Resize(ref samples, frames * channels);
            }

            return new AudioClip(id, samples, channels, sampleRate);
        }
    }
}
