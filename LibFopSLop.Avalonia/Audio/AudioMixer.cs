using LibFopSLop.Client.Voice;

namespace LibFopSLop.Avalonia.Audio
{
    /// <summary>
    /// One playing sound inside the mixer. The engine writes the targets on the UI thread under the mixer lock;
    /// the mixer ramps from the previous gains to the targets across one output buffer so 10 Hz position
    /// updates do not click.
    /// </summary>
    public sealed class AudioVoice
    {
        public AudioClip? Clip;
        public double Cursor;
        public bool Loop;
        public bool Done;
        public bool Audible;

        /// <summary>A sync slave waiting for its master to loop: silent and not advancing.</summary>
        public bool Waiting;
        public float TargetLeft;
        public float TargetRight;
        public float Pitch = 1f;
        internal float CurrentLeft;
        internal float CurrentRight;
        internal bool Started;

        /// <summary>Times the clip wrapped (loop restarts), for sync masters and diagnostics.</summary>
        public int Wraps;

        public void Reset(AudioClip? clip, bool loop)
        {
            Clip = clip;
            Cursor = 0;
            Loop = loop;
            Done = false;
            Audible = false;
            Waiting = false;
            TargetLeft = TargetRight = 0f;
            CurrentLeft = CurrentRight = 0f;
            Pitch = 1f;
            Started = false;
            Wraps = 0;
        }
    }

    /// <summary>Gets a copyable view of interleaved stereo; it may not be kept.</summary>
    public delegate void MixListener(ReadOnlySpan<float> stereo);

    /// <summary>
    /// Mixes the audible voices into 48 kHz stereo float on the output device's thread (the shared voice device layer,
    /// <see cref="IVoiceAudioDevice"/>, so world sounds and voice use one cross-platform backend). Allocation-free: a fixed
    /// voice array, linear resampling for pitch and rate, and a per-buffer gain ramp. Voices that are not audible
    /// (beyond the channel limit, muted or cut off) still advance so loops stay in phase, as a virtual voice.
    /// </summary>
    public sealed class AudioMixer : IVoiceAudioSource
    {
        public const int OutputSampleRate = 48000;
        private readonly object _gate = new();
        private readonly List<AudioVoice> _voices = [];
        private float _peak;
        private long _framesMixed;

        public object Gate => _gate;

        /// <summary>Listener gain (master × mute).</summary>
        public float MasterGain { get; set; } = 1f;

        /// <summary>The wind noise source (a relative, unattenuated stream mixed after the voices).</summary>
        public WindNoise Wind { get; } = new();

        /// <summary>Largest absolute output sample since the last <see cref="TakePeak"/> (diagnostics).</summary>
        public float TakePeak()
        {
            lock (_gate)
            {
                var peak = _peak;
                _peak = 0f;
                return peak;
            }
        }

        public long FramesMixed => Interlocked.Read(ref _framesMixed);

        /// <summary>
        /// Hears everything the device gets, on the device's thread, for a film. The sounds of the world and the interface:
        /// voices and parcel music do not come through this mixer.
        /// </summary>
        public MixListener? Listener { get; set; }

        /// <summary>Adds a voice; caller holds <see cref="Gate"/>.</summary>
        public void AddVoice(AudioVoice voice)
        {
            _voices.Add(voice);
        }

        /// <summary>Removes a voice; caller holds <see cref="Gate"/>.</summary>
        public void RemoveVoice(AudioVoice voice)
        {
            _voices.Remove(voice);
        }

        public int VoiceCount => _voices.Count;

        public int Read(float[] buffer, int offset, int count)
        {
            Read(buffer.AsSpan(offset, count & ~1));
            return count & ~1;
        }

        /// <summary>Fills interleaved stereo frames; called on the device thread.</summary>
        public void Read(Span<float> buffer)
        {
            var frames = buffer.Length / 2;
            buffer.Clear();
            if (frames == 0)
            {
                return;
            }

            lock (_gate)
            {
                var master = MasterGain;
                for (var index = 0; index < _voices.Count; index++)
                {
                    MixVoice(_voices[index], buffer, frames, master);
                }

                Wind.MixInto(buffer, frames, master);

                var peak = _peak;
                for (var sample = 0; sample < frames * 2; sample++)
                {
                    var value = Math.Clamp(buffer[sample], -1f, 1f);
                    buffer[sample] = value;
                    peak = MathF.Max(peak, MathF.Abs(value));
                }

                _peak = peak;
            }

            Interlocked.Add(ref _framesMixed, frames);
            Listener?.Invoke(buffer);
        }

        private static void MixVoice(AudioVoice voice, Span<float> buffer, int frames, float master)
        {
            if (voice.Done || voice.Waiting || voice.Clip is not { Frames: > 0 } clip)
            {
                return;
            }

            var step = voice.Pitch * clip.SampleRate / (double)OutputSampleRate;
            var targetLeft = voice.Audible ? voice.TargetLeft * master : 0f;
            var targetRight = voice.Audible ? voice.TargetRight * master : 0f;
            if (voice.Started == false)
            {
                // Start at the target gain: a ramp from silence would soften the attack of short sounds.
                voice.CurrentLeft = targetLeft;
                voice.CurrentRight = targetRight;
                voice.Started = true;
            }

            var left = voice.CurrentLeft;
            var right = voice.CurrentRight;
            var silent = left == 0f && right == 0f && targetLeft == 0f && targetRight == 0f;
            var cursor = voice.Cursor;
            var length = clip.Frames;
            if (silent)
            {
                // Virtual voice: advance only.
                cursor += step * frames;
                if (cursor >= length)
                {
                    if (voice.Loop)
                    {
                        voice.Wraps += (int)(cursor / length);
                        cursor %= length;
                    }
                    else
                    {
                        voice.Done = true;
                    }
                }

                voice.Cursor = cursor;
                return;
            }

            var deltaLeft = (targetLeft - left) / frames;
            var deltaRight = (targetRight - right) / frames;
            var samples = clip.Samples;
            const float scale = 1f / 32768f;
            var stereo = clip.Channels == 2;
            for (var frame = 0; frame < frames; frame++)
            {
                if (cursor >= length)
                {
                    if (voice.Loop == false)
                    {
                        voice.Done = true;
                        break;
                    }

                    cursor -= length;
                    voice.Wraps++;
                }

                var whole = (int)cursor;
                var fraction = (float)(cursor - whole);
                var next = whole + 1 < length ? whole + 1 : voice.Loop ? 0 : whole;
                var target = frame * 2;
                if (stereo)
                {
                    var l = (samples[whole * 2] + (samples[next * 2] - samples[whole * 2]) * fraction) * scale;
                    var r = (samples[whole * 2 + 1] + (samples[next * 2 + 1] - samples[whole * 2 + 1]) * fraction) * scale;
                    buffer[target] += l * left;
                    buffer[target + 1] += r * right;
                }
                else
                {
                    var s = (samples[whole] + (samples[next] - samples[whole]) * fraction) * scale;
                    buffer[target] += s * left;
                    buffer[target + 1] += s * right;
                }

                left += deltaLeft;
                right += deltaRight;
                cursor += step;
            }

            voice.Cursor = cursor;
            voice.CurrentLeft = targetLeft;
            voice.CurrentRight = targetRight;
        }
    }
}
