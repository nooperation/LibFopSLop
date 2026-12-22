using System.Diagnostics;
using LibFopSLop.Opus;
using LibFopSLop.WebRtc;

namespace LibFopSLop.Client.Voice
{
    /// <summary>Counters and levels of a <see cref="VoicePlayback"/> (snapshot).</summary>
    public readonly record struct VoicePlaybackStats(
        long PacketsReceived,
        long Late,
        long Duplicates,
        long Lost,
        long FecRecovered,
        long Concealed,
        long Underruns,
        long Trimmed,
        long DecodeErrors,
        int BufferedMs,
        int TargetDelayMs,
        double JitterMs,
        float Level,
        float Peak,
        bool Playing);

    /// <summary>
    /// The receive side of a voice connection: an adaptive jitter buffer in front of an Opus decoder, pulled by the audio
    /// device at 48 kHz stereo. The voice server mixes everyone into one stream, so there is one playback per connection.
    /// Packets are reordered by RTP sequence number. A missing packet is recovered from the next packet's in-band FEC when
    /// it has one, otherwise concealed (PLC). An empty buffer is concealed for up to 100 ms and then goes silent and
    /// re-buffers; the server sends no RTP while everyone is silent. The target delay follows the RFC 3550 inter-arrival
    /// jitter, and excess latency is trimmed by dropping the oldest packets.
    /// </summary>
    public sealed class VoicePlayback : IVoiceAudioSource
    {
        public const int SampleRate = 48000;
        public const int Channels = 2;
        private const int MaxFrameSamples = 5760;
        private const int MinTargetMs = 40;
        private const int MaxTargetMs = 200;
        private const int MaxConcealedFrames = 5;

        private readonly object _gate = new();
        private readonly Func<double> _clockMs;
        private readonly SortedDictionary<long, Packet> _packets = new();
        private readonly float[] _pcm = new float[MaxFrameSamples * Channels];
        private OpusDecoder _decoder = new(SampleRate, Channels);
        private uint? _ssrc;
        private long _highestSeq = -1;
        private long _nextSeq;
        private bool _playing;
        private int _pcmOffset;
        private int _pcmFrames;
        private int _queuedSamples;
        private int _concealedInRow;
        private bool _inUnderrun;
        private double? _lastArrivalMs;
        private uint _lastTimestamp;
        private long _lastArrivalSeq = -1;
        private double _jitterMs;
        private float _level;
        private float _peak;

        private long _received;
        private long _late;
        private long _duplicates;
        private long _lost;
        private long _fecRecovered;
        private long _concealed;
        private long _underruns;
        private long _trimmed;
        private long _decodeErrors;

        private readonly record struct Packet(byte[] Payload, uint Timestamp, int Samples);

        public VoicePlayback()
            : this(null)
        {
        }

        /// <summary>Creates a playback with a custom millisecond clock (tests); null uses a monotonic stopwatch.</summary>
        public VoicePlayback(Func<double>? clockMs)
        {
            if (clockMs == null)
            {
                var stopwatch = Stopwatch.StartNew();
                clockMs = () => stopwatch.Elapsed.TotalMilliseconds;
            }

            _clockMs = clockMs;
        }

        /// <summary>Output gain (1 = unity). Applied after decoding.</summary>
        public float Volume { get; set; } = 1f;

        /// <summary>Muted playback still decodes (so levels and state stay current) but outputs silence.</summary>
        public bool Muted { get; set; }

        public VoicePlaybackStats Stats
        {
            get
            {
                lock (_gate)
                {
                    return new VoicePlaybackStats(_received, _late, _duplicates, _lost, _fecRecovered, _concealed, _underruns, _trimmed,
                        _decodeErrors, BufferedMsLocked(), TargetDelayMsLocked(), _jitterMs, _level, _peak, _playing);
                }
            }
        }

        /// <summary>Queues one received RTP packet (any thread).</summary>
        public void Push(RtpAudioPacket packet)
        {
            if (packet.Payload.IsEmpty)
            {
                return;
            }

            var samples = OpusDecoder.GetNbSamples(packet.Payload.Span, SampleRate);
            lock (_gate)
            {
                if (_ssrc != packet.Ssrc)
                {
                    if (_ssrc != null)
                    {
                        ResetLocked();
                    }

                    _ssrc = packet.Ssrc;
                }

                if (samples <= 0 || samples > MaxFrameSamples)
                {
                    _decodeErrors++;
                    return;
                }

                var seq = ExtendSequence(packet.Sequence);
                _received++;
                UpdateJitter(seq, packet.Timestamp);
                if (_playing && seq < _nextSeq)
                {
                    _late++;
                    return;
                }

                if (_packets.ContainsKey(seq))
                {
                    _duplicates++;
                    return;
                }

                _packets.Add(seq, new Packet(packet.Payload.ToArray(), packet.Timestamp, samples));
                _queuedSamples += samples;
                TrimLocked();
            }
        }

        /// <summary>Clears the buffer and decoder (new stream or reconnect).</summary>
        public void Reset()
        {
            lock (_gate)
            {
                ResetLocked();
                _ssrc = null;
            }
        }

        /// <inheritdoc />
        public int BufferedFrames
        {
            get
            {
                lock (_gate)
                {
                    // Not playing: Read returns silence (idle or re-buffering), which never runs short.
                    if (!_playing)
                    {
                        return int.MaxValue;
                    }

                    // Only in-order audio: a missing next packet keeps its reordering slack until the device must
                    // pull anyway (then it is concealed as before).
                    var frames = _pcmFrames;
                    for (var seq = _nextSeq; _packets.TryGetValue(seq, out var packet); seq++)
                    {
                        frames += packet.Samples;
                    }

                    return frames;
                }
            }
        }

        /// <inheritdoc />
        public void Read(Span<float> stereo)
        {
            lock (_gate)
            {
                var written = 0;
                while (written < stereo.Length)
                {
                    if (_pcmFrames > 0)
                    {
                        var frames = Math.Min(_pcmFrames, (stereo.Length - written) / Channels);
                        if (frames == 0)
                        {
                            break;
                        }

                        _pcm.AsSpan(_pcmOffset * Channels, frames * Channels).CopyTo(stereo[written..]);
                        _pcmOffset += frames;
                        _pcmFrames -= frames;
                        written += frames * Channels;
                        continue;
                    }

                    if (!_playing)
                    {
                        if (_packets.Count > 0 && BufferedMsLocked() >= TargetDelayMsLocked())
                        {
                            _playing = true;
                            _nextSeq = _packets.Keys.First();
                            _concealedInRow = 0;
                        }
                        else
                        {
                            break;
                        }
                    }

                    if (!ProduceFrameLocked())
                    {
                        break;
                    }
                }

                stereo[written..].Clear();
                ApplyGainAndMeter(stereo);
            }
        }

        /// <summary>Decodes (or conceals) the next frame into the PCM queue. False when playback stops for re-buffering.</summary>
        private bool ProduceFrameLocked()
        {
            int decoded;
            if (_packets.Remove(_nextSeq, out var packet))
            {
                _queuedSamples -= packet.Samples;
                decoded = _decoder.Decode(packet.Payload, _pcm, MaxFrameSamples);
                _nextSeq++;
                _concealedInRow = 0;
                _inUnderrun = false;
                if (decoded < 0)
                {
                    _decodeErrors++;
                    decoded = ConcealLocked(packet.Samples);
                }
            }
            else if (_packets.Count > 0)
            {
                // A later packet is here, so this one is lost (or later than the buffer can wait for). Long gaps
                // (sender restart, burst loss) are skipped instead of concealed frame by frame.
                var oldest = _packets.Keys.First();
                if (oldest - _nextSeq > MaxConcealedFrames)
                {
                    _lost += oldest - _nextSeq;
                    _nextSeq = oldest;
                    return ProduceFrameLocked();
                }

                _lost++;
                var frameSamples = _decoder.LastPacketDuration > 0 ? _decoder.LastPacketDuration : 960;
                decoded = -1;
                if (_packets.TryGetValue(_nextSeq + 1, out var next) && OpusDecoder.PacketHasLbrr(next.Payload))
                {
                    frameSamples = next.Samples;
                    decoded = _decoder.Decode(next.Payload, _pcm, frameSamples, fec: true);
                    if (decoded > 0)
                    {
                        _fecRecovered++;
                    }
                }

                if (decoded <= 0)
                {
                    decoded = ConcealLocked(frameSamples);
                }

                _nextSeq++;
            }
            else
            {
                // Buffer empty: conceal briefly (a late packet may still arrive), then go silent and re-buffer.
                if (!_inUnderrun)
                {
                    _inUnderrun = true;
                    _underruns++;
                }

                if (_concealedInRow >= MaxConcealedFrames)
                {
                    _playing = false;
                    return false;
                }

                _concealedInRow++;
                decoded = ConcealLocked(_decoder.LastPacketDuration > 0 ? _decoder.LastPacketDuration : 960);
            }

            _pcmOffset = 0;
            _pcmFrames = Math.Max(0, decoded);
            return true;
        }

        private int ConcealLocked(int samples)
        {
            _concealed++;
            var decoded = _decoder.Decode(ReadOnlySpan<byte>.Empty, _pcm, Math.Clamp(samples, 120, MaxFrameSamples));
            if (decoded < 0)
            {
                _decodeErrors++;
                _pcm.AsSpan(0, 960 * Channels).Clear();
                return 960;
            }

            return decoded;
        }

        private void ApplyGainAndMeter(Span<float> stereo)
        {
            var gain = Muted ? 0f : Volume;
            var sum = 0.0;
            var peak = 0f;
            for (var i = 0; i < stereo.Length; i++)
            {
                var sample = stereo[i];
                sum += sample * sample;
                var magnitude = Math.Abs(sample);
                if (magnitude > peak)
                {
                    peak = magnitude;
                }

                stereo[i] = sample * gain;
            }

            _level = stereo.Length > 0 ? (float)Math.Sqrt(sum / stereo.Length) : 0f;
            // Peak hold with a ~1 s decay at typical 10-20 ms device periods.
            _peak = Math.Max(peak, _peak * 0.95f);
        }

        private long ExtendSequence(ushort sequence)
        {
            if (_highestSeq < 0)
            {
                _highestSeq = sequence + 65536L;
                return _highestSeq;
            }

            var extended = (_highestSeq & ~0xFFFFL) | sequence;
            if (extended < _highestSeq - 32768)
            {
                extended += 65536;
            }
            else if (extended > _highestSeq + 32768)
            {
                extended -= 65536;
            }

            if (extended > _highestSeq)
            {
                _highestSeq = extended;
            }

            return extended;
        }

        private void UpdateJitter(long seq, uint timestamp)
        {
            var now = _clockMs();
            if (_lastArrivalMs is { } last && seq > _lastArrivalSeq)
            {
                var transitMs = (int)(timestamp - _lastTimestamp) / (double)(SampleRate / 1000);
                // Skip discontinuities (talk spurts after silence carry big timestamp jumps).
                if (Math.Abs(transitMs) < 1000)
                {
                    var d = (now - last) - transitMs;
                    _jitterMs += (Math.Abs(d) - _jitterMs) / 16.0;
                }
            }

            if (seq > _lastArrivalSeq)
            {
                _lastArrivalMs = now;
                _lastTimestamp = timestamp;
                _lastArrivalSeq = seq;
            }
        }

        private int TargetDelayMsLocked() => Math.Clamp((int)Math.Ceiling(20 + (3 * _jitterMs)), MinTargetMs, MaxTargetMs);

        private int BufferedMsLocked() => (_queuedSamples + _pcmFrames) / (SampleRate / 1000);

        private void TrimLocked()
        {
            var target = TargetDelayMsLocked();
            if (BufferedMsLocked() <= Math.Max(2 * target, target + 80))
            {
                return;
            }

            while (_packets.Count > 1 && BufferedMsLocked() > target + 20)
            {
                var oldest = _packets.Keys.First();
                _queuedSamples -= _packets[oldest].Samples;
                _packets.Remove(oldest);
                _trimmed++;
                if (_playing && oldest >= _nextSeq)
                {
                    _nextSeq = oldest + 1;
                }
            }
        }

        private void ResetLocked()
        {
            _packets.Clear();
            _queuedSamples = 0;
            _pcmFrames = 0;
            _pcmOffset = 0;
            _playing = false;
            _highestSeq = -1;
            _lastArrivalMs = null;
            _lastArrivalSeq = -1;
            _jitterMs = 0;
            _concealedInRow = 0;
            _inUnderrun = false;
            _decoder = new OpusDecoder(SampleRate, Channels);
        }
    }
}
