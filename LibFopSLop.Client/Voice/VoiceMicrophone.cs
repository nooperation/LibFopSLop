using System.Diagnostics;
using LibFopSLop.Opus;

namespace LibFopSLop.Client.Voice
{
    /// <summary>One encoded 20 ms microphone frame; <paramref name="marker"/> is set on the first packet of a talk spurt.</summary>
    public delegate void VoicePacketHandler(ReadOnlySpan<byte> opus, int samples, bool marker);

    /// <summary>
    /// The talk path: capture samples (48 kHz mono, any chunk size) → <see cref="VoiceCaptureProcessor"/> in 10 ms blocks →
    /// Opus (VOIP, 20 ms, complexity 9 like libwebrtc's desktop default, in-band FEC as the answer's useinbandfec=1 asks)
    /// → <see cref="PacketReady"/>. The official sender encodes the mono capture upmixed to stereo at libwebrtc's 64 kbit/s
    /// default because the answer says stereo=1; a mono Opus stream at 32 kbit/s is equally valid for the server and its
    /// stereo decoder, and costs half the uplink. Runs on the capture thread and does not allocate per frame.
    /// </summary>
    public sealed class VoiceMicrophone
    {
        public const int FrameSamples = 960;

        private long _processTicks;
        private long _processBlocks;
        private readonly float[] _block = new float[VoiceCaptureProcessor.BlockSize];
        private readonly float[] _frame = new float[FrameSamples];
        private readonly byte[] _packet = new byte[1275];
        private readonly object _encoderGate = new();
        private readonly OpusEncoder _encoder;
        private int _blockFill;
        private int _frameFill;
        private bool _marker = true;
        private volatile bool _muted = true;
        private float _gain = 1f;
        private int _resetRequested;
        private long _encodeTicks;

        /// <param name="complexity">Opus complexity (libwebrtc: 9 on desktop, 5 on mobile).</param>
        public VoiceMicrophone(VoicePacketHandler? packetReady = null, int complexity = 9)
        {
            PacketReady = packetReady;
            Complexity = complexity;
            _encoder = CreateEncoder(complexity);
            Processor.Gain = 0; // muted until the PTT / mic state opens it
            Processor.Reset(); // start at that gain instead of ramping down from unity
        }

        /// <summary>Microphone DSP (noise suppression level, AGC, gain, level meter).</summary>
        public VoiceCaptureProcessor Processor { get; } = new();

        /// <summary>Receives each encoded packet on the capture thread.</summary>
        public VoicePacketHandler? PacketReady { get; set; }

        public int Complexity { get; }

        /// <summary>Opus target bitrate in bit/s.</summary>
        public int Bitrate
        {
            get => _encoder.Bitrate;
            set
            {
                lock (_encoderGate)
                {
                    _encoder.Bitrate = value;
                }
            }
        }

        /// <summary>Expected uplink loss in percent (drives how much LBRR FEC Opus adds); from RTCP receiver reports.</summary>
        public int PacketLossPercentage
        {
            get => _encoder.PacketLossPercentage;
            set
            {
                lock (_encoderGate)
                {
                    _encoder.PacketLossPercentage = Math.Clamp(value, 0, 100);
                }
            }
        }

        /// <summary>
        /// Applies the uplink loss the server reported (RTCP fraction lost, 0-1), bucketed to 0/1/5/10/20 % with
        /// hysteresis the way libwebrtc's Opus wrapper does, so LBRR FEC turns on when packets are actually being lost.
        /// </summary>
        public void ApplyUplinkLoss(double fraction)
        {
            var bucket = LossBucket(fraction, PacketLossPercentage / 100.0);
            var percent = (int)Math.Round(bucket * 100);
            if (percent != PacketLossPercentage)
            {
                PacketLossPercentage = percent;
            }
        }

        internal static double LossBucket(double loss, double previous)
        {
            static double Margin(double level, double margin, double previous) => level + (margin * (level - previous > 0 ? 1 : -1));
            if (loss >= Margin(0.20, 0.02, previous))
            {
                return 0.20;
            }

            if (loss >= Margin(0.10, 0.01, previous))
            {
                return 0.10;
            }

            if (loss >= Margin(0.05, 0.01, previous))
            {
                return 0.05;
            }

            return loss >= 0.01 ? 0.01 : 0;
        }

        /// <summary>
        /// Mic mute (PTT released, mic muted or hidden). The gain ramps to 0 over 50 ms like LLCustomProcessor; the owner stops
        /// capture <see cref="MuteFadeDelayMs"/> later when StopMicCaptureWhenMuted is on (the official default).
        /// </summary>
        public bool Muted
        {
            get => _muted;
            set
            {
                _muted = value;
                Processor.Gain = value ? 0 : _gain;
            }
        }

        /// <summary>AudioLevelMic (1 = unity).</summary>
        public float Gain
        {
            get => _gain;
            set
            {
                _gain = Math.Max(0, value);
                if (!_muted)
                {
                    Processor.Gain = _gain;
                }
            }
        }

        /// <summary>MUTE_FADE_DELAY_MS: 20 ms fade then silence before capture stops (llvoicewebrtc.cpp:96).</summary>
        public const int MuteFadeDelayMs = 500;

        public long FramesEncoded { get; private set; }

        public long BytesEncoded { get; private set; }

        public long SamplesCaptured { get; private set; }

        /// <summary>Mean encode time per frame in milliseconds.</summary>
        public double EncodeMsAverage => FramesEncoded == 0 ? 0 : _encodeTicks * 1000.0 / Stopwatch.Frequency / FramesEncoded;

        /// <summary>Average processing time per 10 ms block (high-pass, echo canceller, suppressors, gain control), ms.</summary>
        public double ProcessMsAverage => _processBlocks == 0 ? 0 : _processTicks * 1000.0 / Stopwatch.Frequency / _processBlocks;

        /// <summary>The self level for the UI: 0 while muted (predSetMuteMic zeroes it), else the processor's meter.</summary>
        public float Level => _muted ? 0 : Processor.Level;

        /// <summary>
        /// Starts a new talk spurt on the next frame (call when capture restarts): drops partial blocks and sets the RTP marker.
        /// The noise estimate, gain control and encoder state carry over, as the official APM persists across capture
        /// restarts; otherwise every push-to-talk spurt would begin by learning the speaker's first 500 ms as noise.
        /// </summary>
        public void Reset() => Interlocked.Exchange(ref _resetRequested, 1);

        /// <summary>Also clears the processing and encoder state on the next frame (a new device or session).</summary>
        public void ResetProcessing() => Interlocked.Exchange(ref _resetRequested, 2);

        /// <summary>Feeds captured samples (capture thread).</summary>
        public void Push(ReadOnlySpan<float> samples)
        {
            var reset = Interlocked.Exchange(ref _resetRequested, 0);
            if (reset != 0)
            {
                _blockFill = 0;
                _frameFill = 0;
                _marker = true;
                if (reset == 1)
                {
                    Processor.EchoCanceller.NoteCaptureRestart();
                }

                if (reset == 2)
                {
                    Processor.Reset();
                    lock (_encoderGate)
                    {
                        _encoder.ResetState();
                    }
                }
            }

            SamplesCaptured += samples.Length;
            while (!samples.IsEmpty)
            {
                var take = Math.Min(samples.Length, _block.Length - _blockFill);
                samples[..take].CopyTo(_block.AsSpan(_blockFill));
                _blockFill += take;
                samples = samples[take..];
                if (_blockFill < _block.Length)
                {
                    break;
                }

                _blockFill = 0;
                var processStart = Stopwatch.GetTimestamp();
                Processor.Process(_block);
                _processTicks += Stopwatch.GetTimestamp() - processStart;
                _processBlocks++;
                _block.CopyTo(_frame.AsSpan(_frameFill));
                _frameFill += _block.Length;
                if (_frameFill == FrameSamples)
                {
                    _frameFill = 0;
                    EncodeFrame();
                }
            }
        }

        private void EncodeFrame()
        {
            int length;
            var start = Stopwatch.GetTimestamp();
            lock (_encoderGate)
            {
                length = _encoder.EncodeFloat(_frame, FrameSamples, _packet);
            }

            _encodeTicks += Stopwatch.GetTimestamp() - start;
            if (length <= 0)
            {
                return;
            }

            FramesEncoded++;
            BytesEncoded += length;
            PacketReady?.Invoke(_packet.AsSpan(0, length), FrameSamples, _marker);
            _marker = false;
        }

        private static OpusEncoder CreateEncoder(int complexity) => new(48000, 1, OpusApplication.Voip)
        {
            Bitrate = 32000,
            Complexity = complexity,
            InbandFec = 1,
            PacketLossPercentage = 0,
        };
    }
}
