namespace LibFopSLop.Avalonia.Audio
{
    /// <summary>
    /// <c>LLWindGen&lt;F32&gt;</c> (llaudio/llwindgen.h), the client-side wind noise: white noise through a pinking filter
    /// and a resonant low-pass whose centre, gain and pan glide toward their targets, synthesized every other output
    /// frame and interpolated. The mixer adds it after the voices. Targets are written by the UI thread
    /// (<see cref="SetTargets"/>) and read on the audio thread; a silent generator does no per-sample work.
    /// </summary>
    public sealed class WindNoise
    {
        private const int SubSamples = 2;
        private const float FilterBandWidth = 50f;
        private const float Silence = 1e-5f;

        private readonly float _samplePeriod;
        private readonly float _b2;
        private float _targetGain;
        private float _targetFreq = 100f;
        private float _targetPanRight = 0.5f;
        private float _buf0;
        private float _buf1;
        private float _buf2;
        private float _y0;
        private float _y1;
        private float _currentGain;
        private float _currentFreq = 100f;
        private float _currentPanRight = 0.5f;
        private float _lastSample;
        private uint _random = 0x9E3779B9u;

        public WindNoise(int sampleRate = AudioMixer.OutputSampleRate)
        {
            _samplePeriod = (float)SubSamples / sampleRate;
            _b2 = MathF.Exp(-2f * MathF.PI * FilterBandWidth * _samplePeriod);
        }

        public float TargetGain => Volatile.Read(ref _targetGain);

        public float TargetFrequency => Volatile.Read(ref _targetFreq);

        public float TargetPanRight => Volatile.Read(ref _targetPanRight);

        /// <summary>The current (glided) gain, for diagnostics.</summary>
        public float CurrentGain => _currentGain;

        public void SetTargets(float gain, float frequency, float panRight)
        {
            Volatile.Write(ref _targetFreq, frequency);
            Volatile.Write(ref _targetPanRight, panRight);
            Volatile.Write(ref _targetGain, gain);
        }

        /// <summary>
        /// <c>windGenerate</c>: adds <paramref name="frames"/> interleaved stereo frames, scaled by the listener gain,
        /// into <paramref name="buffer"/>.
        /// </summary>
        public void MixInto(float[] buffer, int offset, int frames, float listenerGain)
        {
            MixInto(buffer.AsSpan(offset, frames * 2), frames, listenerGain);
        }

        public void MixInto(Span<float> buffer, int frames, float listenerGain)
        {
            var targetGain = Volatile.Read(ref _targetGain);
            if (targetGain <= 0f && _currentGain < Silence)
            {
                // Fully faded out: the official generator keeps running at zero gain; skipping is inaudible.
                _currentGain = 0f;
                _lastSample = 0f;
                return;
            }

            var targetFreq = Volatile.Read(ref _targetFreq);
            var targetPan = Volatile.Read(ref _targetPanRight);
            var a0 = 0f;
            var b1 = 0f;
            var interpolateFrequency = false;
            if (MathF.Abs(targetFreq - _currentFreq) < _currentFreq * 0.112f)
            {
                _currentFreq = targetFreq;
                (a0, b1) = Coefficients(_currentFreq);
            }
            else
            {
                interpolateFrequency = true;
            }

            var index = 0;
            var remaining = frames;
            while (remaining > 0)
            {
                var next = NextWhiteSample();

                // Pinking filter (PKE method).
                _buf0 = _buf0 * 0.99765f + next * 0.0990460f;
                _buf1 = _buf1 * 0.96300f + next * 0.2965164f;
                _buf2 = _buf2 * 0.57000f + next * 1.0526913f;
                next = _buf0 + _buf1 + _buf2 + next * 0.1848f;
                if (interpolateFrequency)
                {
                    _currentFreq = 0.999f * _currentFreq + 0.001f * targetFreq;
                    (a0, b1) = Coefficients(_currentFreq);
                }

                // Resonant low-pass.
                next = a0 * next - b1 * _y0 - _b2 * _y1;
                _y1 = _y0;
                _y0 = next;
                _currentGain = 0.999f * _currentGain + 0.001f * targetGain;
                _currentPanRight = 0.999f * _currentPanRight + 0.001f * targetPan;
                next *= _currentGain;

                var delta = (next - _lastSample) / SubSamples;
                for (var sub = SubSamples; sub > 0 && remaining > 0; sub--, remaining--)
                {
                    _lastSample += delta;
                    var right = _lastSample * _currentPanRight;
                    var left = _lastSample - right;
                    buffer[index++] += left * listenerGain;
                    buffer[index++] += right * listenerGain;
                }
            }
        }

        private (float A0, float B1) Coefficients(float frequency)
        {
            var b1 = -4f * _b2 / (1f + _b2) * MathF.Cos(2f * MathF.PI * frequency * _samplePeriod);
            var a0 = (1f - _b2) * MathF.Sqrt(1f - b1 * b1 / (4f * _b2));
            return (a0, b1);
        }

        /// <summary><c>ll_frand() - 0.5</c> from a xorshift32 state (no allocation, no locking).</summary>
        private float NextWhiteSample()
        {
            var x = _random;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            _random = x;
            return (x >> 8) * (1f / 16777216f) - 0.5f;
        }

        /// <summary><c>LLAudioEngine::mapWindVecToGain</c>: speed over 20 m/s, clamped to 1.</summary>
        public static float GainFor(System.Numerics.Vector3 wind) => MathF.Min(wind.Length(), 20f) / 20f;

        /// <summary><c>mapWindVecToPan</c>: the angle between the wind and the listener's right axis, over pi.</summary>
        public static float PanFor(System.Numerics.Vector3 wind)
        {
            var length = wind.Length();
            if (length <= 0f)
            {
                // normVec of a zero vector stays zero; acos(0) / pi.
                return 0.5f;
            }

            return MathF.Acos(Math.Clamp(wind.X / length, -1f, 1f)) / MathF.PI;
        }

        /// <summary><c>mapWindVecToPitch</c>: <see cref="PanFor"/> folded onto [0, 0.5].</summary>
        public static float PitchFor(System.Numerics.Vector3 wind)
        {
            var theta = PanFor(wind);
            return theta > 0.5f ? 1f - theta : MathF.Max(theta, 0f);
        }

        /// <summary>
        /// <c>LLAudioEngine_OpenAL::updateWind</c>'s targets for a listener-relative wind in Linden axes (+X forward,
        /// +Y left, +Z up), converted to OpenAL axes (+X right, +Y up, +Z back) first.
        /// </summary>
        public static (float Gain, float Frequency, float PanRight) TargetsFor(System.Numerics.Vector3 agentRelativeWind, float maxWindGain)
        {
            var wind = new System.Numerics.Vector3(-agentRelativeWind.Y, agentRelativeWind.Z, -agentRelativeWind.X);
            var gain = GainFor(wind);
            var pitch = 1f + PitchFor(wind);
            var frequency = 80f * MathF.Pow(pitch, 2.5f * (gain + 1f));
            return (gain * maxWindGain, frequency, PanFor(wind));
        }
    }
}
