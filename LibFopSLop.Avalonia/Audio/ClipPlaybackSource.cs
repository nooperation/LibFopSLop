using LibFopSLop.Client.Voice;

namespace LibFopSLop.Avalonia.Audio
{
    /// <summary>
    /// Plays one decoded clip once on an <see cref="IVoiceAudioDevice"/> (sound previews): linear resampling to the
    /// device's 48 kHz stereo, a volume, and silence plus <see cref="Finished"/> at the end. Allocation-free on the
    /// device thread.
    /// </summary>
    public sealed class ClipPlaybackSource : IVoiceAudioSource
    {
        private readonly AudioClip _clip;
        private readonly double _step;
        private double _cursor;
        private int _finished;

        public ClipPlaybackSource(AudioClip clip)
        {
            ArgumentNullException.ThrowIfNull(clip);
            _clip = clip;
            _step = clip.SampleRate / (double)AudioMixer.OutputSampleRate;
        }

        /// <summary>Linear gain, read on the device thread.</summary>
        public float Volume { get; set; } = 1f;

        public bool IsFinished => Volatile.Read(ref _finished) != 0;

        /// <summary>Raised once, on the device thread, when the last frame has been rendered.</summary>
        public event Action? Finished;

        public void Read(Span<float> stereo)
        {
            stereo.Clear();
            if (IsFinished)
            {
                return;
            }

            var samples = _clip.Samples;
            var length = _clip.Frames;
            var gain = Volume * (1f / 32768f);
            var two = _clip.Channels == 2;
            var cursor = _cursor;
            var frames = stereo.Length / 2;
            for (var frame = 0; frame < frames; frame++)
            {
                if (cursor >= length)
                {
                    _cursor = cursor;
                    if (Interlocked.Exchange(ref _finished, 1) == 0)
                    {
                        Finished?.Invoke();
                    }

                    return;
                }

                var whole = (int)cursor;
                var fraction = (float)(cursor - whole);
                var next = whole + 1 < length ? whole + 1 : whole;
                if (two)
                {
                    stereo[frame * 2] = (samples[whole * 2] + (samples[next * 2] - samples[whole * 2]) * fraction) * gain;
                    stereo[frame * 2 + 1] = (samples[whole * 2 + 1] + (samples[next * 2 + 1] - samples[whole * 2 + 1]) * fraction) * gain;
                }
                else
                {
                    var value = (samples[whole] + (samples[next] - samples[whole]) * fraction) * gain;
                    stereo[frame * 2] = value;
                    stereo[frame * 2 + 1] = value;
                }

                cursor += _step;
            }

            _cursor = cursor;
        }
    }
}
