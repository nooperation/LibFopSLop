using System.Numerics;

namespace LibFopSLop.Client.Voice
{
    /// <summary>
    /// Acoustic echo canceller for the talk path (the official viewer enables WebRTC's AEC3, llwebrtc.cpp:361-374). This is
    /// an in-tree partitioned-block frequency-domain adaptive filter (the MDF / PBFDAF design):
    /// <list type="bullet">
    /// <item>The render thread feeds what the voice mix plays (<see cref="PushRender"/>, lock-free ring, mono downmix).
    /// The capture thread takes one 10 ms block of that reference per captured block on a steady timeline, so the device
    /// latency between them is part of the echo path the filter learns; the filter spans
    /// <see cref="Partitions"/> × 10 ms (default 320 ms: device latency plus room tail).</item>
    /// <item>Overlap-save with 1024-point FFTs, 480-sample partitions, NLMS normalised per bin by the reference power over
    /// all partitions; one partition's gradient constraint per block (round robin).</item>
    /// <item>Step size from the residual-to-error ratio with a leakage estimate (the regression of error power on echo
    /// power), which slows adaptation during double talk; a fixed step until the filter has adapted once.</item>
    /// <item>Divergence guard: an error louder than the microphone outputs the microphone and, if it persists, resets the
    /// filter.</item>
    /// <item><see cref="ResidualEchoPower"/>: leakage × echo-estimate power per bin, which <see cref="VoiceNoiseSuppressor"/>
    /// removes with its Wiener gain (the residual echo suppressor).</item>
    /// </list>
    /// Allocation free after construction. <see cref="PushRender"/> is called from one render thread, everything else
    /// from the capture thread.
    /// </summary>
    public sealed class VoiceEchoCanceller
    {
        public const int BlockSize = VoiceCaptureProcessor.BlockSize;
        public const int FftSize = 1024;
        public const int Bins = (FftSize / 2) + 1;
        private const int RingSize = 1 << 15;
        private const int RingMask = RingSize - 1;

        // The reference may run up to this far ahead of the capture timeline before the oldest samples are skipped.
        private const int MaxBacklog = 8 * BlockSize;

        // Far-end block energy (sum of squares over 480 samples) below which the reference counts as silent (-60 dBFS).
        private const float FarActiveEnergy = BlockSize * 1e-6f;

        // The step size assumes at least this much residual echo (-13 dB): the leakage estimate alone drops to its 0.005
        // floor long before the filter has converged on speech and would stall adaptation (tuned on the offline room
        // tests: ERLE after 6 s 21.6 dB with the raw floor, 31 dB with this one, double talk unchanged).
        private const float StepLeakFloor = 0.05f;

        private readonly float[] _ring = new float[RingSize];
        private long _written;
        private long _read;
        private bool _aligned;
        private long _lastBlockTicks;
        private volatile bool _captureRestarted;
        private float _backlogAverage = BlockSize;

        private readonly float[] _farWindow = new float[FftSize];
        private readonly float[] _far = new float[BlockSize];
        private readonly float[] _re = new float[FftSize];
        private readonly float[] _im = new float[FftSize];
        private readonly float[] _xr;
        private readonly float[] _xi;
        private readonly float[] _wr;
        private readonly float[] _wi;
        private readonly float[] _xPower = new float[Bins];
        private readonly float[] _yr = new float[Bins];
        private readonly float[] _yi = new float[Bins];
        private readonly float[] _er = new float[Bins];
        private readonly float[] _ei = new float[Bins];
        private readonly float[] _echoSpectrumPower = new float[Bins];
        private readonly float[] _errorSmoothed = new float[Bins];
        private readonly float[] _echoSmoothed = new float[Bins];
        private readonly float[] _errorAverage = new float[Bins];
        private readonly float[] _echoAverage = new float[Bins];
        private readonly float[] _step = new float[Bins];
        private readonly float[] _residual = new float[Bins];
        private readonly float[] _echoTime = new float[BlockSize];
        private readonly ComplexFft _fft = new(FftSize);
        private readonly float _regularisation;
        private int _head;
        private int _constrainNext;
        private float _pey;
        private float _pyy;

        // Per-band leakage: one global regression is dominated by the loud low bands, where cancellation holds best, and
        // under-reports the residual in the high bands (where a drifting or moving echo path hurts first).
        private static readonly int[] BandEdges = [0, 4, 8, 12, 16, 24, 32, 48, 64, 96, 128, 160, 192, 256, 320, 384, Bins];
        private static readonly byte[] BandOfBin = BuildBandOfBin();
        private readonly float[] _bandPey = new float[BandEdges.Length - 1];
        private readonly float[] _bandPyy = new float[BandEdges.Length - 1];
        private readonly float[] _bandLeak = new float[BandEdges.Length - 1];
        private readonly float[] _bandSumPey = new float[BandEdges.Length - 1];
        private readonly float[] _bandSumPyy = new float[BandEdges.Length - 1];
        private float _sumAdapt;
        private bool _adapted;
        private int _divergentBlocks;
        private int _silentBlocks;
        private bool _idle;
        private float _erleNumerator;
        private float _erleDenominator;
        private volatile bool _enabled = true;

        /// <param name="partitions">Filter length in 10 ms partitions (8..64).</param>
        public VoiceEchoCanceller(int partitions = 32)
        {
            Array.Fill(_bandLeak, 1f);
            Partitions = Math.Clamp(partitions, 8, 64);
            _xr = new float[Partitions * Bins];
            _xi = new float[Partitions * Bins];
            _wr = new float[Partitions * Bins];
            _wi = new float[Partitions * Bins];
            // About -60 dBFS of reference per bin over every partition keeps the normalisation finite in silence.
            _regularisation = Partitions * FftSize * 1e-6f;
        }

        /// <summary>Filter length in 10 ms partitions.</summary>
        public int Partitions { get; }

        /// <summary>VoiceEchoCancellation (default on). Off passes the microphone through and drops the reference.</summary>
        public bool Enabled
        {
            get => _enabled;
            set => _enabled = value;
        }

        /// <summary>Residual echo power per bin of the last block (same scale as a 480-sample frame's 1024-point spectrum).</summary>
        public ReadOnlySpan<float> ResidualEchoPower => _residual;

        /// <summary>True when the last block had far-end audio (the residual echo estimate is meaningful).</summary>
        public bool FarEndActive { get; private set; }

        /// <summary>Echo return loss enhancement while the far end is active, dB (microphone over output power).</summary>
        public float ErleDb => _erleDenominator <= 0 ? 0 : 10 * MathF.Log10(MathF.Max(_erleNumerator / _erleDenominator, 1e-6f));

        /// <summary>Current leakage estimate (residual echo over echo estimate power).</summary>
        public float Leakage { get; private set; } = 1f;

        /// <summary>True once the filter has converged far enough to switch to the double-talk-safe step size.</summary>
        public bool Adapted => _adapted;

        public long BlocksProcessed { get; private set; }

        public long FarActiveBlocks { get; private set; }

        /// <summary>Blocks skipped because the reference had been silent for longer than the filter.</summary>
        public long IdleBlocks { get; private set; }

        /// <summary>Times the reference timeline was re-aligned (the render and capture clocks drifted apart, or a stall).</summary>
        public long Resyncs { get; private set; }

        /// <summary>Single-sample timeline corrections for render/capture clock drift.</summary>
        public long DriftCorrections { get; private set; }

        /// <summary>Times the filter was reset because its output kept exceeding the microphone.</summary>
        public long Divergences { get; private set; }

        /// <summary>Blocks where the microphone was passed through because the filter output was louder than it.</summary>
        public long Bypassed { get; private set; }

        /// <summary>Clears the filter and the reference timeline (a new capture stream or device).</summary>
        public void Reset()
        {
            Array.Clear(_farWindow);
            Array.Clear(_xr);
            Array.Clear(_xi);
            Array.Clear(_wr);
            Array.Clear(_wi);
            Array.Clear(_errorSmoothed);
            Array.Clear(_echoSmoothed);
            Array.Clear(_errorAverage);
            Array.Clear(_echoAverage);
            Array.Clear(_residual);
            _pey = 0;
            _pyy = 0;
            ResetBands();
            _sumAdapt = 0;
            _adapted = false;
            _divergentBlocks = 0;
            _erleNumerator = 0;
            _erleDenominator = 0;
            Leakage = 1f;
            _aligned = false;
            _silentBlocks = 0;
            _idle = false;
        }

        /// <summary>
        /// Capture is starting again after a pause (push to talk): the reference timeline advances by the pause's wall-clock
        /// length so the alignment, and with it the learned echo path, carries over.
        /// </summary>
        public void NoteCaptureRestart() => _captureRestarted = true;

        /// <summary>Records interleaved stereo samples the voice output is about to play (render thread).</summary>
        public void PushRender(ReadOnlySpan<float> stereo)
        {
            if (!_enabled)
            {
                return;
            }

            var written = Volatile.Read(ref _written);
            var frames = stereo.Length / 2;
            for (var i = 0; i < frames; i++)
            {
                _ring[(int)((written + i) & RingMask)] = 0.5f * (stereo[2 * i] + stereo[(2 * i) + 1]);
            }

            Volatile.Write(ref _written, written + frames);
        }

        /// <summary>Removes the echo from one 10 ms microphone block (capture thread, in place).</summary>
        public void Process(Span<float> block)
        {
            if (block.Length != BlockSize)
            {
                throw new ArgumentException($"Blocks are {BlockSize} samples.", nameof(block));
            }

            if (!_enabled)
            {
                _aligned = false;
                FarEndActive = false;
                Array.Clear(_residual);
                return;
            }

            BlocksProcessed++;
            var farEnergy = TakeReference();
            FarEndActive = farEnergy > FarActiveEnergy;
            _silentBlocks = FarEndActive ? 0 : _silentBlocks + 1;
            if (_silentBlocks > Partitions + 2)
            {
                // The reference has been silent for longer than the filter: its output is zero, so skip the transforms
                // (the voice output is usually silent while the user talks alone). Clear the history once so audio that
                // returns starts from a silent past; the residual estimate decays as it would.
                if (!_idle)
                {
                    _idle = true;
                    Array.Clear(_farWindow);
                    Array.Clear(_xr);
                    Array.Clear(_xi);
                }

                IdleBlocks++;
                for (var k = 0; k < Bins; k++)
                {
                    _residual[k] = _residual[k] * 0.6f < 1e-12f ? 0 : _residual[k] * 0.6f;
                }

                return;
            }

            _idle = false;

            // Slide the reference window (544 older + 480 new samples) and add its spectrum as partition 0.
            Array.Copy(_farWindow, BlockSize, _farWindow, 0, FftSize - BlockSize);
            _far.CopyTo(_farWindow, FftSize - BlockSize);
            _farWindow.CopyTo(_re, 0);
            Array.Clear(_im);
            _fft.Forward(_re, _im);
            _head = (_head + Partitions - 1) % Partitions;
            var slot = _head * Bins;
            _re.AsSpan(0, Bins).CopyTo(_xr.AsSpan(slot, Bins));
            _im.AsSpan(0, Bins).CopyTo(_xi.AsSpan(slot, Bins));
            ComputeReferencePower();

            // Echo estimate Y = sum over partitions of W_p · X_(k-p), back to time: the last 480 samples are valid.
            Array.Clear(_yr);
            Array.Clear(_yi);
            for (var p = 0; p < Partitions; p++)
            {
                var x = ((_head + p) % Partitions) * Bins;
                var w = p * Bins;
                MultiplyAccumulate(_wr.AsSpan(w, Bins), _wi.AsSpan(w, Bins), _xr.AsSpan(x, Bins), _xi.AsSpan(x, Bins), _yr, _yi);
            }

            LoadSpectrum(_yr, _yi);
            _fft.Inverse(_re, _im);
            float micEnergy = 0, errorEnergy = 0, estimateEnergy = 0;
            for (var i = 0; i < BlockSize; i++)
            {
                var echo = _re[FftSize - BlockSize + i];
                _echoTime[i] = echo;
                estimateEnergy += echo * echo;
                var mic = block[i];
                micEnergy += mic * mic;
                var error = mic - echo;
                errorEnergy += error * error;
            }

            // E and the echo estimate's own spectrum from one complex FFT: re = [0, e], im = [0, y].
            Array.Clear(_re, 0, FftSize - BlockSize);
            Array.Clear(_im, 0, FftSize - BlockSize);
            for (var i = 0; i < BlockSize; i++)
            {
                _re[FftSize - BlockSize + i] = block[i] - _echoTime[i];
                _im[FftSize - BlockSize + i] = _echoTime[i];
            }

            _fft.Forward(_re, _im);
            for (var k = 0; k < Bins; k++)
            {
                var m = (FftSize - k) & (FftSize - 1);
                _er[k] = 0.5f * (_re[k] + _re[m]);
                _ei[k] = 0.5f * (_im[k] - _im[m]);
                var yr = 0.5f * (_im[k] + _im[m]);
                var yi = 0.5f * (_re[m] - _re[k]);
                _echoSpectrumPower[k] = (yr * yr) + (yi * yi);
            }

            UpdateLeakageAndStep(farEnergy, Math.Min(errorEnergy, micEnergy));
            if (FarEndActive)
            {
                FarActiveBlocks++;
                Adapt();
                ConstrainOnePartition();
            }

            // Divergence guard: an output with twice the microphone's energy means the filter is adding echo, so the
            // microphone is passed instead (a plain "error > microphone" test is a coin flip during double talk, where the
            // near-end/echo cross term dominates, and would let the whole echo through). Half a second of that above an
            // audible microphone resets the filter (quiet pauses do not count: any misadjustment exceeds near silence).
            if (errorEnergy > 2 * micEnergy && estimateEnergy > 0.5f * micEnergy)
            {
                Bypassed++;
                if (micEnergy > FarActiveEnergy)
                {
                    if (++_divergentBlocks >= 50)
                    {
                        Divergences++;
                        ResetFilter();
                    }
                }
            }
            else
            {
                _divergentBlocks = Math.Max(0, _divergentBlocks - 1);
                for (var i = 0; i < BlockSize; i++)
                {
                    block[i] -= _echoTime[i];
                }
            }

            if (FarEndActive)
            {
                _erleNumerator = (0.95f * _erleNumerator) + (0.05f * micEnergy);
                _erleDenominator = (0.95f * _erleDenominator) + (0.05f * Math.Min(errorEnergy, micEnergy));
            }
        }

        /// <summary>Takes the next 480 reference samples on the capture timeline; returns their energy.</summary>
        private float TakeReference()
        {
            var written = Volatile.Read(ref _written);
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!_aligned)
            {
                _read = written - BlockSize;
                _backlogAverage = BlockSize;
                _aligned = true;
            }
            else if (_captureRestarted && _lastBlockTicks != 0)
            {
                var paused = (now - _lastBlockTicks) * VoiceCaptureProcessor.SampleRate / System.Diagnostics.Stopwatch.Frequency;
                _read += Math.Max(0, paused - BlockSize);
            }

            _captureRestarted = false;
            _lastBlockTicks = now;
            var backlog = written - _read;
            if (backlog > MaxBacklog || backlog < -MaxBacklog)
            {
                // A stall or a long pause the wall clock did not cover: jump back next to the newest reference.
                _read = written - BlockSize;
                _backlogAverage = BlockSize;
                backlog = BlockSize;
                Resyncs++;
            }

            // Drift between separate render and capture clocks: the backlog jitters by a render period around its
            // alignment value; when its (slow, ~2 s) average wanders by 0.5 ms, skip or repeat one reference sample.
            _backlogAverage += 0.005f * (backlog - _backlogAverage);
            if (_backlogAverage > BlockSize + 24)
            {
                _read++;
                _backlogAverage--;
                DriftCorrections++;
            }
            else if (_backlogAverage < BlockSize - 24)
            {
                _read--;
                _backlogAverage++;
                DriftCorrections++;
            }

            var energy = 0f;
            for (var i = 0; i < BlockSize; i++)
            {
                var position = _read + i;
                var sample = position >= 0 && position < written && written - position <= RingSize ? _ring[(int)(position & RingMask)] : 0f;
                _far[i] = sample;
                energy += sample * sample;
            }

            _read += BlockSize;
            return energy;
        }

        private void ComputeReferencePower()
        {
            Array.Fill(_xPower, _regularisation);
            for (var p = 0; p < Partitions; p++)
            {
                var x = p * Bins;
                var xr = _xr.AsSpan(x, Bins);
                var xi = _xi.AsSpan(x, Bins);
                for (var k = 0; k < Bins; k++)
                {
                    _xPower[k] += (xr[k] * xr[k]) + (xi[k] * xi[k]);
                }
            }
        }

        private void UpdateLeakageAndStep(float farEnergy, float errorEnergy)
        {
            // Leakage: how much of the echo estimate's power fluctuation shows up in the error (near-end speech is
            // uncorrelated with it and averages out).
            float pey = 0, pyy = 0, errorSum = 0, echoSum = 0;
            Array.Clear(_bandSumPey);
            Array.Clear(_bandSumPyy);
            for (var k = 0; k < Bins; k++)
            {
                var e = (_er[k] * _er[k]) + (_ei[k] * _ei[k]);
                var y = _echoSpectrumPower[k];
                _errorSmoothed[k] = (0.7f * _errorSmoothed[k]) + (0.3f * e);
                _echoSmoothed[k] = (0.7f * _echoSmoothed[k]) + (0.3f * y);
                var eh = e - _errorAverage[k];
                var yh = y - _echoAverage[k];
                _errorAverage[k] += 0.05f * (e - _errorAverage[k]);
                _echoAverage[k] += 0.05f * (y - _echoAverage[k]);
                pey += eh * yh;
                pyy += yh * yh;
                _bandSumPey[BandOfBin[k]] += eh * yh;
                _bandSumPyy[BandOfBin[k]] += yh * yh;
                errorSum += _errorSmoothed[k];
                echoSum += _echoSmoothed[k];
            }

            if (FarEndActive)
            {
                // Learn quickly while the error is small next to the reference (echo only), barely while the near end
                // talks (the error is then mostly near-end speech).
                var share = farEnergy / (farEnergy + (2 * errorEnergy) + 1e-9f);
                var beta = Math.Max(0.05f * share * share, 0.0005f);
                _pey = ((1 - beta) * _pey) + (beta * pey);
                _pyy = ((1 - beta) * _pyy) + (beta * pyy);
                if (_pyy > 1e-9f)
                {
                    Leakage = Math.Clamp(_pey / _pyy, 0.005f, 1f);
                }

                for (var b = 0; b < _bandLeak.Length; b++)
                {
                    _bandPey[b] = ((1 - beta) * _bandPey[b]) + (beta * _bandSumPey[b]);
                    _bandPyy[b] = ((1 - beta) * _bandPyy[b]) + (beta * _bandSumPyy[b]);
                    if (_bandPyy[b] > 1e-12f)
                    {
                        _bandLeak[b] = Math.Clamp(_bandPey[b] / _bandPyy[b], 0.005f, 1f);
                    }
                }
            }

            // Residual echo for the suppressor: hold the larger of the new estimate and a decaying tail.
            for (var k = 0; k < Bins; k++)
            {
                var estimate = FarEndActive || _residual[k] > 0 ? _bandLeak[BandOfBin[k]] * _echoSmoothed[k] : 0f;
                _residual[k] = Math.Max(estimate, 0.6f * _residual[k]);
                if (_residual[k] < 1e-12f)
                {
                    _residual[k] = 0;
                }
            }

            if (!_adapted)
            {
                // Before the first convergence there is no echo estimate to judge double talk by: a fixed step.
                var rate = FarEndActive ? 0.5f : 0f;
                for (var k = 0; k < Bins; k++)
                {
                    _step[k] = rate / _xPower[k];
                }

                if (FarEndActive)
                {
                    _sumAdapt += rate;
                    if (_sumAdapt > Partitions && Leakage * echoSum > 0.03f * echoSum)
                    {
                        _adapted = true;
                    }
                }

                return;
            }

            // Residual-to-error ratio, capped at 0.5: small while the near end talks over the echo.
            var stepLeak = Math.Max(Leakage, StepLeakFloor);
            var ratio = Math.Min(((1e-4f * farEnergy * FftSize) + (3 * stepLeak * echoSum)) / (errorSum + 1e-9f), 0.5f);
            for (var k = 0; k < Bins; k++)
            {
                var residual = Math.Max(_bandLeak[BandOfBin[k]], StepLeakFloor) * _echoSmoothed[k];
                var error = _errorSmoothed[k] + 1e-9f;
                var rate = Math.Min(residual, ratio * error) / error;
                _step[k] = rate / _xPower[k];
            }
        }

        private void Adapt()
        {
            for (var p = 0; p < Partitions; p++)
            {
                var x = ((_head + p) % Partitions) * Bins;
                var w = p * Bins;
                var xr = _xr.AsSpan(x, Bins);
                var xi = _xi.AsSpan(x, Bins);
                var wr = _wr.AsSpan(w, Bins);
                var wi = _wi.AsSpan(w, Bins);
                var count = Vector<float>.Count;
                var k = 0;
                for (; k <= Bins - count; k += count)
                {
                    var vxr = new Vector<float>(xr[k..]);
                    var vxi = new Vector<float>(xi[k..]);
                    var ver = new Vector<float>(_er, k);
                    var vei = new Vector<float>(_ei, k);
                    var mu = new Vector<float>(_step, k);
                    // conj(X) · E
                    (new Vector<float>(wr[k..]) + (mu * ((vxr * ver) + (vxi * vei)))).CopyTo(wr[k..]);
                    (new Vector<float>(wi[k..]) + (mu * ((vxr * vei) - (vxi * ver)))).CopyTo(wi[k..]);
                }

                for (; k < Bins; k++)
                {
                    var mu = _step[k];
                    wr[k] += mu * ((xr[k] * _er[k]) + (xi[k] * _ei[k]));
                    wi[k] += mu * ((xr[k] * _ei[k]) - (xi[k] * _er[k]));
                }
            }
        }

        /// <summary>Keeps one partition's impulse response to its 480 taps (the rest would wrap around).</summary>
        private void ConstrainOnePartition()
        {
            var p = _constrainNext;
            _constrainNext = (_constrainNext + 1) % Partitions;
            var w = p * Bins;
            LoadSpectrum(_wr.AsSpan(w, Bins), _wi.AsSpan(w, Bins));
            _fft.Inverse(_re, _im);
            Array.Clear(_re, BlockSize, FftSize - BlockSize);
            Array.Clear(_im);
            _fft.Forward(_re, _im);
            _re.AsSpan(0, Bins).CopyTo(_wr.AsSpan(w, Bins));
            _im.AsSpan(0, Bins).CopyTo(_wi.AsSpan(w, Bins));
        }

        private void ResetFilter()
        {
            Array.Clear(_wr);
            Array.Clear(_wi);
            _adapted = false;
            _sumAdapt = 0;
            _divergentBlocks = 0;
            _pey = 0;
            _pyy = 0;
            ResetBands();
            Leakage = 1f;
        }

        private void ResetBands()
        {
            Array.Clear(_bandPey);
            Array.Clear(_bandPyy);
            Array.Fill(_bandLeak, 1f);
        }

        private static byte[] BuildBandOfBin()
        {
            var bands = new byte[Bins];
            for (var b = 0; b < BandEdges.Length - 1; b++)
            {
                for (var k = BandEdges[b]; k < BandEdges[b + 1]; k++)
                {
                    bands[k] = (byte)b;
                }
            }

            return bands;
        }

        /// <summary>Fills the full complex spectrum from the one-sided bins (Hermitian mirror).</summary>
        private void LoadSpectrum(ReadOnlySpan<float> re, ReadOnlySpan<float> im)
        {
            re.CopyTo(_re);
            im.CopyTo(_im);
            for (var k = 1; k < FftSize / 2; k++)
            {
                _re[FftSize - k] = re[k];
                _im[FftSize - k] = -im[k];
            }

            _im[0] = 0;
            _im[FftSize / 2] = 0;
        }

        private static void MultiplyAccumulate(ReadOnlySpan<float> wr, ReadOnlySpan<float> wi, ReadOnlySpan<float> xr, ReadOnlySpan<float> xi,
            Span<float> yr, Span<float> yi)
        {
            var count = Vector<float>.Count;
            var k = 0;
            for (; k <= Bins - count; k += count)
            {
                var vwr = new Vector<float>(wr[k..]);
                var vwi = new Vector<float>(wi[k..]);
                var vxr = new Vector<float>(xr[k..]);
                var vxi = new Vector<float>(xi[k..]);
                (new Vector<float>(yr[k..]) + ((vwr * vxr) - (vwi * vxi))).CopyTo(yr[k..]);
                (new Vector<float>(yi[k..]) + ((vwr * vxi) + (vwi * vxr))).CopyTo(yi[k..]);
            }

            for (; k < Bins; k++)
            {
                yr[k] += (wr[k] * xr[k]) - (wi[k] * xi[k]);
                yi[k] += (wr[k] * xi[k]) + (wi[k] * xr[k]);
            }
        }
    }
}
