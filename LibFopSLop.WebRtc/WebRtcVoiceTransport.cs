using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace LibFopSLop.WebRtc
{
    /// <summary>A received RTP audio packet after SRTP: header fields and the Opus payload.</summary>
    public readonly record struct RtpAudioPacket(uint Ssrc, ushort Sequence, uint Timestamp, bool Marker, byte PayloadType, ReadOnlyMemory<byte> Payload);

    /// <summary>
    /// One WebRTC voice connection to the Second Life voice server, transport only: our offer, then ICE, DTLS, SRTP and
    /// the "SLData" data channel once the answer is applied. Signaling (ProvisionVoiceAccountRequest and
    /// VoiceSignalingRequest) is the caller's job. Events run on the network receive thread; keep handlers short.
    /// </summary>
    public sealed class WebRtcVoiceTransport : IDisposable
    {
        public const string DataChannelLabel = "SLData";

        private readonly DtlsIdentity _identity = DtlsIdentity.Create();
        private readonly IceTransport _ice;
        private readonly Lock _sendGate = new();
        private DtlsTransport? _dtls;
        private SctpAssociation? _sctp;
        private SrtpContext? _srtpIn;
        private SrtpContext? _srtpOut;
        private ushort _dataStream;
        private ushort _sendSequence = (ushort)RandomNumberGenerator.GetInt32(0, 65536);
        private uint _sendTimestamp = (uint)RandomNumberGenerator.GetInt32(0, int.MaxValue);
        private int _opusPayload = SessionDescription.OpusPayloadType;
        private bool _disposed;

        // RTCP (V4b): reports every 5 s randomised to 2.5-7.5 s (RFC 3550 6.2; libwebrtc's audio interval).
        private const int RtcpIntervalMs = 5000;
        private readonly string _cname = SessionDescription.CreateCname();
        private readonly Lock _rtcpGate = new();
        private readonly Dictionary<uint, RtpReceiveStatistics> _receiveStats = [];
        private readonly byte[] _rtcpOut = new byte[512];
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private Timer? _rtcpTimer;
        private uint _remoteSrMiddle;
        private double _remoteSrArrival;
        private uint _remoteSrSsrc;
        private long _octetsSent;
        private long _lastSendTicks;
        private uint _lastSendTimestamp;
        private bool _sentSinceReport;
        private RtcpRemoteReport? _remoteReport;
        private RtcpReportBlock? _lastLocalBlock;

        public WebRtcVoiceTransport()
        {
            var (ufrag, password) = SessionDescription.CreateIceCredentials();
            _ice = new IceTransport(ufrag, password);
            LocalSsrc = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
            LocalCandidates = _ice.GetHostCandidates();
            Offer = SessionDescription.WriteOffer(ufrag, password, _identity.Fingerprint, LocalSsrc, LocalCandidates, _cname);
            _ice.Failed += reason => Failed?.Invoke("ice:" + reason);
        }

        public string Offer { get; }
        public IReadOnlyList<IceCandidate> LocalCandidates { get; }
        public uint LocalSsrc { get; }
        public SessionDescription? Answer { get; private set; }

        /// <summary>A text (JSON) message from the server on any data channel.</summary>
        public event Action<string>? DataReceived;

        /// <summary>A decrypted RTP audio packet.</summary>
        public event Action<RtpAudioPacket>? AudioReceived;

        /// <summary>The connection failed or closed (ICE consent, DTLS alert, SCTP abort).</summary>
        public event Action<string>? Failed;

        public long RtpReceived;
        public long RtpRejected;
        public long RtcpReceived;
        public long RtpSent;
        public long RtcpSent;
        public long DataMessagesReceived;

        /// <summary>The server's latest reception report about our stream (loss, jitter, round trip once it has our SR), or null.</summary>
        public RtcpRemoteReport? RemoteReport
        {
            get { lock (_rtcpGate) { return _remoteReport; } }
        }

        /// <summary>The report block we last sent about the server's stream (our view of its loss and jitter), or null.</summary>
        public RtcpReportBlock? LastLocalReport
        {
            get { lock (_rtcpGate) { return _lastLocalBlock; } }
        }

        /// <summary>Raised on the receive thread when a new <see cref="RemoteReport"/> arrives.</summary>
        public event Action<RtcpRemoteReport>? RemoteReportReceived;

        public bool DataChannelOpen { get; private set; }
        public string? DtlsFailure => _dtls?.FailureReason;
        public System.Net.IPEndPoint? Remote => _ice.SelectedRemote;

        /// <summary>Milliseconds since the voice server last answered an ICE consent check (0 until checks start).</summary>
        public long ConsentAgeMs => _ice.ConsentAgeMs;

        /// <summary>Gaps over 60 ms between consecutive received SRTP packets (V14; talk pauses count too).</summary>
        public long RtpGapsOver60Ms => _ice.RtpGapsOver60Ms;

        /// <summary>Largest gap between received SRTP packets since the last call, in milliseconds; resets.</summary>
        public double TakeMaxRtpGapMs() => _ice.TakeMaxRtpGapMs();

        /// <summary>True when packets are read on the dedicated high-priority receive thread.</summary>
        public bool DedicatedReceiveThread => _ice.DedicatedReceiveThread;

        /// <summary>Applies the answer and connects; completes when the data channel is open.</summary>
        public async Task ConnectAsync(string answerSdp, CancellationToken token)
        {
            var answer = SessionDescription.Parse(answerSdp);
            Answer = answer;
            _opusPayload = answer.OpusPayload;
            if (answer.Setup != "active")
            {
                throw new NotSupportedException("Only setup:active answers are supported (we are the DTLS server); got " + answer.Setup);
            }

            var dtls = new DtlsTransport(_identity, answer.Fingerprint, packet => _ice.Send(packet.Span));
            var sctp = new SctpAssociation(packet => dtls.Send(packet.Span));
            var channelOpen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            dtls.ApplicationData = packet => sctp.Receive(packet.Span);
            dtls.Closed += reason => Failed?.Invoke("dtls:" + reason);
            sctp.Closed += reason => Failed?.Invoke("sctp:" + reason);
            sctp.ChannelOpened += (stream, label) =>
            {
                // llwebrtc.cpp:1843-1850 switches to a channel the server opens; our own opens on its ACK.
                _dataStream = stream;
                DataChannelOpen = true;
                channelOpen.TrySetResult();
            };
            sctp.MessageReceived = (stream, data, binary) =>
            {
                Interlocked.Increment(ref DataMessagesReceived);
                if (binary == false)
                {
                    DataReceived?.Invoke(Encoding.UTF8.GetString(data));
                }
            };
            _dtls = dtls;
            _sctp = sctp;
            _ice.DtlsReceived = packet => dtls.Receive(packet.Span);
            _ice.RtpReceived = OnRtp;
            await _ice.ConnectAsync(answer.IceUfrag, answer.IcePassword, answer.Candidates, token).ConfigureAwait(false);
            await dtls.Connected.WaitAsync(TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
            var keys = dtls.SrtpKeys ?? throw new InvalidOperationException("DTLS finished without SRTP keys.");
            lock (_sendGate)
            {
                _srtpOut = new SrtpContext(keys.LocalKey, keys.LocalSalt);
            }

            Volatile.Write(ref _srtpIn, new SrtpContext(keys.RemoteKey, keys.RemoteSalt));
            await sctp.Established.WaitAsync(TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
            sctp.OpenChannel(DataChannelLabel);
            await channelOpen.Task.WaitAsync(TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
            lock (_sendGate)
            {
                // First report after a short randomised delay (RFC 3550 6.2: half the interval for the first).
                _rtcpTimer ??= new Timer(_ => SendRtcpReport(), null, NextRtcpDelay() / 2, Timeout.Infinite);
            }
        }

        private static int NextRtcpDelay() => (int)(RtcpIntervalMs * (0.5 + Random.Shared.NextDouble()));

        /// <summary>Sends an SR (if we sent audio since the last report) or RR, with a block per received source and our CNAME.</summary>
        private void SendRtcpReport()
        {
            try
            {
                lock (_sendGate)
                {
                    if (_srtpOut is null || _disposed)
                    {
                        return;
                    }

                    Span<RtcpReportBlock> blocks = stackalloc RtcpReportBlock[4];
                    var count = 0;
                    var now = _clock.Elapsed.TotalSeconds;
                    lock (_rtcpGate)
                    {
                        foreach (var stats in _receiveStats.Values)
                        {
                            if (count == blocks.Length)
                            {
                                break;
                            }

                            var haveSr = stats.Ssrc == _remoteSrSsrc && _remoteSrMiddle != 0;
                            var delay = haveSr ? (uint)((now - _remoteSrArrival) * 65536) : 0;
                            blocks[count] = stats.CreateReportBlock(haveSr ? _remoteSrMiddle : 0, delay);
                            _lastLocalBlock = blocks[count];
                            count++;
                        }
                    }

                    RtcpSenderInfo? sender = null;
                    if (_sentSinceReport)
                    {
                        // The RTP timestamp of "now", extrapolated from the last packet at 48 kHz.
                        var elapsed = (System.Diagnostics.Stopwatch.GetTimestamp() - _lastSendTicks) / (double)System.Diagnostics.Stopwatch.Frequency;
                        sender = new RtcpSenderInfo(Rtcp.ToNtp(DateTime.UtcNow), _lastSendTimestamp + (uint)(elapsed * 48000), (uint)RtpSent, (uint)_octetsSent);
                        _sentSinceReport = false;
                    }

                    var length = Rtcp.WriteCompound(_rtcpOut, LocalSsrc, sender, blocks[..count], _cname);
                    _ice.Send(_srtpOut.ProtectRtcp(_rtcpOut.AsSpan(0, length)));
                    RtcpSent++;
                    _rtcpTimer?.Change(NextRtcpDelay(), Timeout.Infinite);
                }
            }
            catch (ObjectDisposedException)
            {
            }
        }

        /// <summary>Applies a decrypted compound RTCP packet: remembers the server's SR for our LSR/DLSR and reads its report on our stream.</summary>
        private void OnRtcp(ReadOnlySpan<byte> compound)
        {
            var now = _clock.Elapsed.TotalSeconds;
            RtcpRemoteReport? report = null;
            lock (_rtcpGate)
            {
                Rtcp.Parse(
                    compound,
                    (ssrc, info) =>
                    {
                        _remoteSrSsrc = ssrc;
                        _remoteSrMiddle = Rtcp.Middle(info.NtpTimestamp);
                        _remoteSrArrival = now;
                    },
                    (_, block) =>
                    {
                        if (block.Ssrc != LocalSsrc)
                        {
                            return;
                        }

                        double? roundTrip = null;
                        if (block.LastSenderReport != 0)
                        {
                            // RFC 3550 6.4.1: A - LSR - DLSR in 1/65536 s.
                            var rtt = Rtcp.Middle(Rtcp.ToNtp(DateTime.UtcNow)) - block.LastSenderReport - block.DelaySinceLastSenderReport;
                            if (rtt < 65536 * 10)
                            {
                                roundTrip = rtt * 1000.0 / 65536;
                            }
                        }

                        report = new RtcpRemoteReport(block.FractionLost / 256.0, block.CumulativeLost, block.HighestSequence, block.Jitter * 1000.0 / 48000, roundTrip, DateTime.UtcNow);
                        _remoteReport = report;
                    });
            }

            if (report is { } received)
            {
                RemoteReportReceived?.Invoke(received);
            }
        }

        private void OnRtp(ReadOnlyMemory<byte> packet)
        {
            var srtp = Volatile.Read(ref _srtpIn);
            if (srtp is null)
            {
                return;
            }

            var span = packet.Span;
            if (SrtpContext.IsRtcp(span))
            {
                if (srtp.UnprotectRtcp(span) is { } rtcp)
                {
                    Interlocked.Increment(ref RtcpReceived);
                    OnRtcp(rtcp);
                }

                return;
            }

            var plain = srtp.UnprotectRtp(span);
            if (plain is null)
            {
                Interlocked.Increment(ref RtpRejected);
                return;
            }

            Interlocked.Increment(ref RtpReceived);
            var ssrc = BinaryPrimitives.ReadUInt32BigEndian(plain.AsSpan(8));
            lock (_rtcpGate)
            {
                if (!_receiveStats.TryGetValue(ssrc, out var stats))
                {
                    stats = new RtpReceiveStatistics(ssrc);
                    _receiveStats[ssrc] = stats;
                }

                stats.Update(BinaryPrimitives.ReadUInt16BigEndian(plain.AsSpan(2)), BinaryPrimitives.ReadUInt32BigEndian(plain.AsSpan(4)), _clock.Elapsed.TotalSeconds);
            }

            var header = 12 + (4 * (plain[0] & 0x0F));
            if ((plain[0] & 0x10) != 0 && plain.Length >= header + 4)
            {
                header += 4 + (4 * BinaryPrimitives.ReadUInt16BigEndian(plain.AsSpan(header + 2)));
            }

            var end = plain.Length;
            if ((plain[0] & 0x20) != 0 && end > header)
            {
                end -= plain[^1];
            }

            if (end < header)
            {
                return;
            }

            AudioReceived?.Invoke(new RtpAudioPacket(
                ssrc,
                BinaryPrimitives.ReadUInt16BigEndian(plain.AsSpan(2)),
                BinaryPrimitives.ReadUInt32BigEndian(plain.AsSpan(4)),
                (plain[1] & 0x80) != 0,
                (byte)(plain[1] & 0x7F),
                plain.AsMemory(header, end - header)));
        }

        /// <summary>Sends a JSON message on the data channel (dropped until it is open).</summary>
        public void SendData(string json)
        {
            if (DataChannelOpen && _sctp is { } sctp)
            {
                sctp.SendText(_dataStream, json);
            }
        }

        /// <summary>Sends one Opus packet; <paramref name="samples"/> is its duration at 48 kHz (960 for 20 ms).</summary>
        private const int MaxOpusPacket = 1275 * 3; // a 120 ms packet of maximal frames, well under the path MTU in practice
        private readonly byte[] _rtpOut = new byte[12 + MaxOpusPacket];
        private readonly byte[] _srtpOutBuffer = new byte[12 + MaxOpusPacket + 10];

        public void SendAudio(ReadOnlySpan<byte> opus, int samples, bool marker = false)
        {
            lock (_sendGate)
            {
                if (_srtpOut is null || _disposed)
                {
                    return;
                }

                if (opus.Length > MaxOpusPacket)
                {
                    return;
                }

                var packet = _rtpOut.AsSpan(0, 12 + opus.Length);
                packet[0] = 0x80;
                packet[1] = (byte)((marker ? 0x80 : 0) | _opusPayload);
                BinaryPrimitives.WriteUInt16BigEndian(packet[2..], _sendSequence++);
                BinaryPrimitives.WriteUInt32BigEndian(packet[4..], _sendTimestamp);
                BinaryPrimitives.WriteUInt32BigEndian(packet[8..], LocalSsrc);
                opus.CopyTo(packet[12..]);
                _lastSendTimestamp = _sendTimestamp;
                _lastSendTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                _octetsSent += opus.Length;
                _sentSinceReport = true;
                _sendTimestamp += (uint)samples;
                var length = _srtpOut.ProtectRtp(packet, _srtpOutBuffer);
                _ice.Send(_srtpOutBuffer.AsSpan(0, length));
                RtpSent++;
            }
        }

        /// <summary>Advances the RTP clock without sending (silence / DTX gap).</summary>
        public void SkipAudio(int samples)
        {
            lock (_sendGate)
            {
                _sendTimestamp += (uint)samples;
            }
        }

        public void Dispose()
        {
            lock (_sendGate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _rtcpTimer?.Dispose();
                _rtcpTimer = null;
            }

            _sctp?.Dispose();
            _dtls?.Dispose();
            _ice.Dispose();
            _srtpIn?.Dispose();
            _srtpOut?.Dispose();
            _identity.Dispose();
        }
    }
}
