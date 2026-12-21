namespace LibFopSLop.Client.Voice
{
    /// <summary>
    /// Microphone processing before the Opus encoder, in 10 ms blocks of 48 kHz mono floats (±1). The official viewer runs
    /// the WebRTC audio processing module with a high-pass filter, noise suppression (VoiceNoiseSuppressionLevel, default
    /// very high), adaptive digital gain control (AGC2) and echo cancellation, then its own LLCustomProcessor for the mic
    /// gain, mute ramp and level meter (llwebrtc.cpp:353-374, 579-619, 190-260). This is an in-tree equivalent:
    /// <list type="bullet">
    /// <item>80 Hz second-order Butterworth high-pass.</item>
    /// <item><see cref="VoiceNoiseSuppressor"/>: STFT Wiener filter whose over-subtraction and gain floors are WebRTC's
    /// four suppression levels (6/12/18/21 dB).</item>
    /// <item><see cref="VoiceGainControl"/>: speech-level driven digital gain with AGC2's limits (max 50 dB, 6 dB/s,
    /// noise kept under -50 dBFS) and a -1 dBFS limiter.</item>
    /// <item>A port of LLCustomProcessor: gain changes wait 30 ms then ramp over 20 ms; energy is the RMS (int16 scale)
    /// over the last 30 blocks.</item>
    /// <item><see cref="VoiceEchoCanceller"/> after the high-pass (the APM order): a frequency-domain adaptive filter on
    /// what the voice output plays, whose residual echo estimate the noise suppressor removes.</item>
    /// <item>Transient suppression: key clicks (a broadband jump within 150 ms of <see cref="NoteKeyPress"/>, the
    /// ADM's key_pressed flag, llwebrtc.cpp:72-98) are pulled down to the background level.</item>
    /// </list>
    /// Algorithms are in-tree equivalents, not ports of WebRTC's AEC3 or transient suppressor. Allocation free after construction;
    /// not thread safe (call from the capture thread; <see cref="Gain"/> and the switches may be set from any thread).
    /// </summary>
    public sealed class VoiceCaptureProcessor
    {
        public const int SampleRate = 48000;
        public const int BlockSize = SampleRate / 100;

        // llvoicewebrtc.cpp:91-100.
        private const float LevelScale = 0.005f;
        private const float LevelStartPoint = 0.18f;
        private const int EnergyBlocks = 30; // NUM_PACKETS_TO_FILTER

        private readonly VoiceNoiseSuppressor _suppressor = new();
        private long _lastKeyPress = long.MinValue / 2;
        private readonly VoiceGainControl _gainControl = new();
        private readonly float[] _energy = new float[EnergyBlocks];
        private double _b0, _b1, _b2, _a1, _a2;
        private double _x1, _x2, _y1, _y2;
        private volatile float _desiredGain = 1f;
        private float _appliedTarget = 1f;
        private float _currentGain = 1f;
        private float _gainStep;
        private int _rampBlocks;
        private int _energyIndex;
        private double _energySum;

        public VoiceCaptureProcessor()
        {
            // RBJ cookbook high-pass, f0 = 80 Hz, Q = 1/sqrt(2).
            var w0 = 2 * Math.PI * 80 / SampleRate;
            var alpha = Math.Sin(w0) / (2 * Math.Sqrt(0.5));
            var cos = Math.Cos(w0);
            var a0 = 1 + alpha;
            _b0 = (1 + cos) / 2 / a0;
            _b1 = -(1 + cos) / a0;
            _b2 = _b0;
            _a1 = -2 * cos / a0;
            _a2 = (1 - alpha) / a0;
        }

        /// <summary>WebRTC high-pass filter (always on in the official configuration).</summary>
        public bool HighPass { get; set; } = true;

        /// <summary>VoiceNoiseSuppressionLevel: 0 off, 1 low (6 dB), 2 moderate (12 dB), 3 high (18 dB), 4 very high (21 dB, default).</summary>
        public int NoiseSuppressionLevel
        {
            get => _suppressor.Level;
            set => _suppressor.Level = value;
        }

        /// <summary>VoiceAutomaticGainControl (default on).</summary>
        public bool AutomaticGainControl { get; set; } = true;

        /// <summary>Post-processing gain (AudioLevelMic, 1 = unity). Muting sets 0 through the same ramp.</summary>
        public float Gain
        {
            get => _desiredGain;
            set => _desiredGain = Math.Max(0, value);
        }

        /// <summary>RMS of the last 300 ms of output on the int16 scale (LLCustomProcessor::getMicrophoneEnergy).</summary>
        public float MicrophoneEnergy { get; private set; }

        /// <summary>The self participant level the official viewer shows: 0.18 + 0.005 x 20log10(energy), clamped to 0..1.</summary>
        public float Level => MicrophoneEnergy <= 0 ? 0 : Math.Clamp(LevelStartPoint + (LevelScale * 20 * MathF.Log10(MicrophoneEnergy)), 0, 1);

        /// <summary>Current adaptive gain in dB (diagnostics).</summary>
        public float AdaptiveGainDb => _gainControl.GainDb;

        /// <summary>The noise suppressor's noise estimate, dBFS (-120 until learnt).</summary>
        public float NoiseLevelDbfs => _suppressor.NoiseLevelDbfs;

        /// <summary>Estimated speech level before gain control, dBFS (diagnostics).</summary>
        public float SpeechLevelDbfs => _gainControl.SpeechLevelDbfs;

        /// <summary>The echo canceller (fed by the voice output through <see cref="VoiceMix.EchoReference"/>).</summary>
        public VoiceEchoCanceller EchoCanceller { get; } = new();

        /// <summary>VoiceTransientSuppression (WebRTC's transient_suppression, on in the official configuration).</summary>
        public bool TransientSuppression { get; set; } = true;

        /// <summary>Blocks whose key-click transient was suppressed (diagnostics).</summary>
        public long TransientsSuppressed => _suppressor.TransientsSuppressed;

        /// <summary>A keyboard key went down (any thread); the next 150 ms of broadband transients are treated as clicks.</summary>
        public void NoteKeyPress() => Volatile.Write(ref _lastKeyPress, Environment.TickCount64);

        /// <summary>Clears filter, suppressor and gain-control state (a new capture stream); keeps the settings.</summary>
        public void Reset()
        {
            _x1 = _x2 = _y1 = _y2 = 0;
            EchoCanceller.Reset();
            _suppressor.Reset();
            _gainControl.Reset();
            Array.Clear(_energy);
            _energySum = 0;
            _energyIndex = 0;
            MicrophoneEnergy = 0;
            _currentGain = _appliedTarget = _desiredGain;
            _rampBlocks = 0;
            _gainStep = 0;
        }

        /// <summary>Processes one 10 ms block in place.</summary>
        public void Process(Span<float> block)
        {
            if (block.Length != BlockSize)
            {
                throw new ArgumentException($"Blocks are {BlockSize} samples.", nameof(block));
            }

            if (HighPass)
            {
                ApplyHighPass(block);
            }

            var echo = EchoCanceller.Enabled;
            if (echo)
            {
                EchoCanceller.Process(block);
            }

            var keyRecent = TransientSuppression && Environment.TickCount64 - Volatile.Read(ref _lastKeyPress) < 150;
            var speech = _suppressor.Process(block, echo ? EchoCanceller.ResidualEchoPower : default, keyRecent,
                processWhenOff: echo || TransientSuppression);
            if (AutomaticGainControl)
            {
                _gainControl.Process(block, speech, _suppressor.Level > 0 ? _suppressor.NoiseLevelDbfs : float.NaN);
            }

            ApplyGainAndMeasure(block);
        }

        private void ApplyHighPass(Span<float> block)
        {
            double x1 = _x1, x2 = _x2, y1 = _y1, y2 = _y2;
            for (var i = 0; i < block.Length; i++)
            {
                double x = block[i];
                var y = (_b0 * x) + (_b1 * x1) + (_b2 * x2) - (_a1 * y1) - (_a2 * y2);
                x2 = x1;
                x1 = x;
                y2 = y1;
                y1 = y;
                block[i] = (float)y;
            }

            // Flush denormals after silence.
            _x1 = x1;
            _x2 = x2;
            _y1 = Math.Abs(y1) < 1e-20 ? 0 : y1;
            _y2 = Math.Abs(y2) < 1e-20 ? 0 : y2;
        }

        /// <summary>LLCustomProcessor::Process: delayed, ramped gain changes and the smoothed output energy.</summary>
        private void ApplyGainAndMeasure(Span<float> block)
        {
            var desired = _desiredGain;
            if (desired != _appliedTarget)
            {
                // Hold for 30 ms to flush what was buffered before the change, then ramp over the last 20 ms.
                _appliedTarget = desired;
                _rampBlocks = 5;
                _gainStep = (desired - _currentGain) / (SampleRate / 50);
            }

            var step = _gainStep;
            if (_rampBlocks > 0)
            {
                if (_rampBlocks-- > 2)
                {
                    step = 0;
                }
            }
            else
            {
                step = 0;
                _currentGain = desired;
            }

            var gain = _currentGain;
            var energy = 0.0;
            for (var i = 0; i < block.Length; i++)
            {
                var sample = block[i] * gain;
                block[i] = sample;
                var scaled = sample * 32768.0;
                energy += scaled * scaled;
                gain += step;
            }

            _currentGain += block.Length * step;
            _energySum += energy - _energy[_energyIndex];
            _energy[_energyIndex] = (float)energy;
            _energyIndex = (_energyIndex + 1) % EnergyBlocks;
            MicrophoneEnergy = (float)Math.Sqrt(Math.Max(0, _energySum) / (block.Length * EnergyBlocks));
        }
    }

    /// <summary>
    /// Single-channel STFT noise suppressor: 20 ms sqrt-Hann frames with a 10 ms hop (1024-point FFT), a minimum-tracking
    /// noise estimate per bin, a decision-directed Wiener gain and WebRTC's per-level over-subtraction and gain floors
    /// (modules/audio_processing/ns/suppression_params.cc). Adds 10 ms of latency.
    /// </summary>
    public sealed class VoiceNoiseSuppressor
    {
        private const int Hop = VoiceCaptureProcessor.BlockSize;
        private const int Window = Hop * 2;
        private const int FftSize = 1024;
        private const int Bins = (FftSize / 2) + 1;
        private const int LearningBlocks = 50;
        // Noise floor rises 2 dB/s while above the smoothed power, and falls with a 100 ms time constant.
        private static readonly float NoiseRise = MathF.Pow(10, 2f / 10 / 100);

        private readonly float[] _window = new float[Window];
        private readonly float[] _input = new float[Window];
        private readonly float[] _overlap = new float[Hop];
        private readonly float[] _re = new float[FftSize];
        private readonly float[] _im = new float[FftSize];
        private readonly float[] _smoothed = new float[Bins];
        private readonly float[] _noise = new float[Bins];
        private readonly float[] _previousGain = new float[Bins];
        private readonly float[] _previousPosterior = new float[Bins];
        private readonly float[] _gain = new float[Bins];
        private readonly float[] _background = new float[Bins];
        private readonly ComplexFft _fft = new(FftSize);

        // Residual echo is weighted like WebRTC's echo-dominated suppression: twice its estimate, down to -26 dB.
        private const float EchoOverSubtraction = 2f;
        private const float EchoMinimumGain = 0.05f;

        // Transient (key click) detection band, ~2-16 kHz, and the jump over the background that counts (10 dB).
        private const int TransientLowBin = 43;
        private const int TransientHighBin = 341;
        private const float TransientJump = 10f;
        private const int TransientClampLowBin = 2;
        private int _transientHold;
        private int _blocks;
        private int _level = 4;
        private float _overSubtraction = 1.25f;
        private float _minimumGain = 0.09f;

        public VoiceNoiseSuppressor()
        {
            for (var i = 0; i < Window; i++)
            {
                _window[i] = MathF.Sqrt(0.5f - (0.5f * MathF.Cos(2 * MathF.PI * i / Window)));
            }

            Reset();
        }

        /// <summary>0 off, 1-4 = WebRTC kLow/kModerate/kHigh/kVeryHigh.</summary>
        public int Level
        {
            get => _level;
            set
            {
                _level = Math.Clamp(value, 0, 4);
                (_overSubtraction, _minimumGain) = _level switch
                {
                    1 => (1f, 0.5f),
                    2 => (1f, 0.25f),
                    3 => (1.1f, 0.125f),
                    _ => (1.25f, 0.09f),
                };
            }
        }

        /// <summary>Overall noise estimate of the last block, dBFS (RMS); -120 until learnt.</summary>
        public float NoiseLevelDbfs { get; private set; } = -120;

        /// <summary>Speech probability-like ratio of the last block (0..1), from the a-posteriori SNR.</summary>
        public float SpeechProbability { get; private set; }

        public void Reset()
        {
            Array.Clear(_input);
            Array.Clear(_overlap);
            Array.Clear(_smoothed);
            Array.Clear(_noise);
            Array.Clear(_previousPosterior);
            Array.Fill(_previousGain, 1f);
            Array.Clear(_background);
            _transientHold = 0;
            _blocks = 0;
            NoiseLevelDbfs = -120;
            SpeechProbability = 0;
        }

        /// <summary>Blocks whose key-click transient was pulled down to the background level.</summary>
        public long TransientsSuppressed { get; private set; }

        /// <summary>
        /// Suppresses noise, residual echo (<paramref name="echo"/>: per-bin power, empty for none) and key-click transients
        /// (<paramref name="keyRecent"/>: a key went down within 150 ms) in one block, in place and delayed by one block.
        /// <paramref name="processWhenOff"/> keeps the STFT path (and its delay) while noise suppression is off so echo or
        /// transient suppression can switch in without a timing jump. Returns whether the block looks like speech.
        /// </summary>
        public bool Process(Span<float> block, ReadOnlySpan<float> echo = default, bool keyRecent = false, bool processWhenOff = false)
        {
            // Slide the analysis window: previous hop + new hop.
            Array.Copy(_input, Hop, _input, 0, Hop);
            block.CopyTo(_input.AsSpan(Hop));
            for (var i = 0; i < Window; i++)
            {
                _re[i] = _input[i] * _window[i];
            }

            Array.Clear(_re, Window, FftSize - Window);
            Array.Clear(_im);
            _fft.Forward(_re, _im);

            var learning = _blocks < LearningBlocks;
            _blocks++;
            double signalPower = 0, noisePower = 0;
            for (var k = 0; k < Bins; k++)
            {
                var power = (_re[k] * _re[k]) + (_im[k] * _im[k]);
                var smoothed = _smoothed[k] = (0.7f * _smoothed[k]) + (0.3f * power);
                ref var noise = ref _noise[k];
                if (learning)
                {
                    // Running mean during the first 500 ms.
                    noise += (smoothed - noise) / _blocks;
                }
                else if (smoothed < noise)
                {
                    noise += 0.1f * (smoothed - noise);
                }
                else
                {
                    noise *= NoiseRise;
                }

                noise = Math.Max(noise, 1e-12f);
                signalPower += power;
                noisePower += noise;
            }

            var hasEcho = echo.Length >= Bins;
            double echoPower = 0;
            if (hasEcho)
            {
                for (var k = 0; k < Bins; k++)
                {
                    echoPower += echo[k];
                }
            }

            // Window energy sum(w^2) = Window/2 per frame; Parseval: sum|X|^2 = FftSize * sum x^2 (one-sided bins ~ half).
            var normalise = 2.0 / (FftSize * (Window / 2.0));
            NoiseLevelDbfs = (float)(10 * Math.Log10(Math.Max(noisePower * normalise, 1e-12)));
            var posteriorSnr = signalPower / Math.Max(noisePower + echoPower, 1e-12);
            SpeechProbability = (float)Math.Clamp((10 * Math.Log10(Math.Max(posteriorSnr, 1e-6)) - 3) / 9, 0, 1);
            var transient = DetectTransient(keyRecent || _transientHold > 0, learning);

            if (_level == 0 && !processWhenOff)
            {
                // Pass through unchanged (no added latency).
                return posteriorSnr > 4;
            }

            var noiseWeight = _level == 0 ? 0f : _overSubtraction;
            for (var k = 0; k < Bins; k++)
            {
                var power = (_re[k] * _re[k]) + (_im[k] * _im[k]);
                var interference = (noiseWeight * _noise[k]) + (hasEcho ? EchoOverSubtraction * echo[k] : 0f);
                var posterior = Math.Min(power / Math.Max(interference, 1e-12f), 1e6f);
                // Decision-directed a-priori SNR (Ephraim-Malah), alpha 0.98.
                var prior = (0.98f * _previousGain[k] * _previousGain[k] * _previousPosterior[k]) + (0.02f * Math.Max(posterior - 1, 0));
                var gain = prior / (1 + prior);
                _previousPosterior[k] = posterior;
                _gain[k] = gain;
            }

            // Three-tap smoothing across frequency against musical noise, then the floor.
            var last = _gain[0];
            for (var k = 0; k < Bins; k++)
            {
                var next = k + 1 < Bins ? _gain[k + 1] : _gain[k];
                var current = _gain[k];
                var smoothedGain = (0.25f * last) + (0.5f * current) + (0.25f * next);
                last = current;
                var floor = _level == 0 ? 1f : _minimumGain;
                if (hasEcho && EchoOverSubtraction * echo[k] > noiseWeight * _noise[k])
                {
                    floor = Math.Min(floor, EchoMinimumGain);
                }

                var gain = Math.Max(smoothedGain, floor);
                if (transient && k >= TransientClampLowBin)
                {
                    var power = (_re[k] * _re[k]) + (_im[k] * _im[k]);
                    if (power > 2 * _background[k])
                    {
                        gain = Math.Min(gain, MathF.Sqrt(2 * _background[k] / power));
                    }
                }

                _previousGain[k] = gain;
                _re[k] *= gain;
                _im[k] *= gain;
                if (k > 0 && k < FftSize / 2)
                {
                    _re[FftSize - k] = _re[k];
                    _im[FftSize - k] = -_im[k];
                }
            }

            _fft.Inverse(_re, _im);
            // Synthesis window and overlap-add: output = first half (+ previous tail), keep the second half.
            for (var i = 0; i < Hop; i++)
            {
                block[i] = _overlap[i] + (_re[i] * _window[i]);
                _overlap[i] = _re[Hop + i] * _window[Hop + i];
            }

            return posteriorSnr > 4 && !transient;
        }

        /// <summary>
        /// A key click: most of the 2-16 kHz bins jump 10 dB over their background while a key was just pressed. The click
        /// and the following block are suppressed; the background (a slow per-bin average) skips them.
        /// </summary>
        private bool DetectTransient(bool armed, bool learning)
        {
            var transient = false;
            if (armed && !learning)
            {
                var jumps = 0;
                for (var k = TransientLowBin; k <= TransientHighBin; k++)
                {
                    var power = (_re[k] * _re[k]) + (_im[k] * _im[k]);
                    if (power > TransientJump * _background[k])
                    {
                        jumps++;
                    }
                }

                if (jumps * 10 >= (TransientHighBin - TransientLowBin + 1) * 6)
                {
                    _transientHold = 2;
                }

                if (_transientHold > 0)
                {
                    _transientHold--;
                    transient = true;
                    TransientsSuppressed++;
                }
            }
            else
            {
                _transientHold = 0;
            }

            if (!transient)
            {
                var rate = learning ? 0.3f : 0.05f;
                for (var k = 0; k < Bins; k++)
                {
                    var power = (_re[k] * _re[k]) + (_im[k] * _im[k]);
                    _background[k] += rate * (power - _background[k]);
                }
            }

            return transient;
        }
    }

    /// <summary>
    /// Adaptive digital gain modelled on WebRTC AGC2 (gain_controller2 adaptive_digital defaults): the gain moves towards
    /// target minus speech level, only on speech blocks, by at most 6 dB/s, from 15 dB initial, capped at 50 dB and so
    /// that the noise floor stays below -50 dBFS. A limiter keeps peaks under -1 dBFS.
    /// </summary>
    public sealed class VoiceGainControl
    {
        private const float TargetSpeechDbfs = -20;
        private const float InitialGainDb = 15;
        private const float MaxGainDb = 50;
        private const float MaxChangeDbPerBlock = 6f / 100;
        private const float MaxOutputNoiseDbfs = -50;
        private const float LimiterCeiling = 0.891f; // -1 dBFS
        private static readonly float LimiterRelease = MathF.Pow(10, 0.6f / 20); // recovers 60 dB/s (0.6 dB per block)
        private float _appliedGain;
        private float _limiterGain = 1;
        private int _speechBlocks;

        public VoiceGainControl() => Reset();

        public float GainDb { get; private set; }

        public float SpeechLevelDbfs { get; private set; }

        public void Reset()
        {
            GainDb = InitialGainDb;
            _appliedGain = MathF.Pow(10, InitialGainDb / 20);
            _limiterGain = 1;
            SpeechLevelDbfs = TargetSpeechDbfs - InitialGainDb;
            _speechBlocks = 0;
        }

        /// <summary>Applies the gain in place; <paramref name="noiseDbfs"/> is NaN when no noise estimate is available.</summary>
        public void Process(Span<float> block, bool speech, float noiseDbfs)
        {
            var sum = 0.0;
            foreach (var sample in block)
            {
                sum += sample * sample;
            }

            var levelDbfs = (float)(10 * Math.Log10(Math.Max(sum / block.Length, 1e-12)));
            if (speech && levelDbfs > -70)
            {
                // Level estimator: fast at first, then a ~1 s speech average.
                _speechBlocks++;
                var rate = Math.Max(1f / _speechBlocks, 0.01f);
                SpeechLevelDbfs += (levelDbfs - SpeechLevelDbfs) * rate;
                var wanted = Math.Clamp(TargetSpeechDbfs - SpeechLevelDbfs, 0, MaxGainDb);
                if (!float.IsNaN(noiseDbfs))
                {
                    wanted = Math.Min(wanted, Math.Max(0, MaxOutputNoiseDbfs - noiseDbfs));
                }

                GainDb += Math.Clamp(wanted - GainDb, -MaxChangeDbPerBlock, MaxChangeDbPerBlock);
            }

            var target = MathF.Pow(10, GainDb / 20);
            var peak = 0f;
            foreach (var sample in block)
            {
                peak = Math.Max(peak, Math.Abs(sample));
            }

            var limiterTarget = peak * target > LimiterCeiling ? LimiterCeiling / (peak * target) : 1f;
            var limiter = Math.Min(limiterTarget, Math.Min(1f, _limiterGain * LimiterRelease));
            // Ramp both gains across the block so changes are click free.
            var start = _appliedGain * _limiterGain;
            var end = target * limiter;
            var step = (end - start) / block.Length;
            var gain = start;
            for (var i = 0; i < block.Length; i++)
            {
                gain += step;
                block[i] = Math.Clamp(block[i] * gain, -LimiterCeiling, LimiterCeiling);
            }

            _appliedGain = target;
            _limiterGain = limiter;
        }
    }

    /// <summary>Iterative radix-2 complex FFT with precomputed twiddles and bit reversal (allocation free).</summary>
    internal sealed class ComplexFft
    {
        private readonly int _size;
        private readonly float[] _cos;
        private readonly float[] _sin;
        private readonly int[] _reverse;

        public ComplexFft(int size)
        {
            if (size < 2 || (size & (size - 1)) != 0)
            {
                throw new ArgumentException("Size must be a power of two.", nameof(size));
            }

            _size = size;
            _cos = new float[size / 2];
            _sin = new float[size / 2];
            for (var i = 0; i < size / 2; i++)
            {
                _cos[i] = (float)Math.Cos(2 * Math.PI * i / size);
                _sin[i] = (float)-Math.Sin(2 * Math.PI * i / size);
            }

            _reverse = new int[size];
            var bits = System.Numerics.BitOperations.Log2((uint)size);
            for (var i = 0; i < size; i++)
            {
                var reversed = 0;
                for (var b = 0; b < bits; b++)
                {
                    reversed |= ((i >> b) & 1) << (bits - 1 - b);
                }

                _reverse[i] = reversed;
            }
        }

        public void Forward(float[] re, float[] im) => Transform(re, im);

        /// <summary>Inverse transform including the 1/N scale.</summary>
        public void Inverse(float[] re, float[] im)
        {
            for (var i = 0; i < _size; i++)
            {
                im[i] = -im[i];
            }

            Transform(re, im);
            var scale = 1f / _size;
            for (var i = 0; i < _size; i++)
            {
                re[i] *= scale;
                im[i] = -im[i] * scale;
            }
        }

        private void Transform(float[] re, float[] im)
        {
            for (var i = 0; i < _size; i++)
            {
                var j = _reverse[i];
                if (j > i)
                {
                    (re[i], re[j]) = (re[j], re[i]);
                    (im[i], im[j]) = (im[j], im[i]);
                }
            }

            for (var length = 2; length <= _size; length <<= 1)
            {
                var half = length >> 1;
                var stride = _size / length;
                for (var start = 0; start < _size; start += length)
                {
                    for (var k = 0; k < half; k++)
                    {
                        var wr = _cos[k * stride];
                        var wi = _sin[k * stride];
                        var a = start + k;
                        var b = a + half;
                        var tr = (re[b] * wr) - (im[b] * wi);
                        var ti = (re[b] * wi) + (im[b] * wr);
                        re[b] = re[a] - tr;
                        im[b] = im[a] - ti;
                        re[a] += tr;
                        im[a] += ti;
                    }
                }
            }
        }
    }
}
