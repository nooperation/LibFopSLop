using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace LibFopSLop.WebRtc
{
    /// <summary>
    /// A minimal SCTP association over DTLS (RFC 9260, RFC 8261) carrying WebRTC data channels (RFC 8831, DCEP RFC 8832).
    /// The voice server initiates (it is the DTLS client and sends INIT), so this side answers INIT/COOKIE-ECHO, then
    /// exchanges DATA/SACK with retransmission, answers HEARTBEAT and honours FORWARD-TSN. Delivery is in TSN order,
    /// which also satisfies per-stream ordering. No congestion control: data-channel traffic here is a few small JSON
    /// messages per second. Callbacks run on the receive thread.
    /// </summary>
    public sealed class SctpAssociation : IDisposable
    {
        public const uint PpidDcep = 50;
        public const uint PpidString = 51;
        public const uint PpidBinary = 53;
        public const uint PpidStringEmpty = 56;
        public const uint PpidBinaryEmpty = 57;

        private const byte ChunkData = 0;
        private const byte ChunkInit = 1;
        private const byte ChunkInitAck = 2;
        private const byte ChunkSack = 3;
        private const byte ChunkHeartbeat = 4;
        private const byte ChunkHeartbeatAck = 5;
        private const byte ChunkAbort = 6;
        private const byte ChunkShutdown = 7;
        private const byte ChunkShutdownAck = 8;
        private const byte ChunkCookieEcho = 10;
        private const byte ChunkCookieAck = 11;
        private const byte ChunkShutdownComplete = 14;
        private const byte ChunkForwardTsn = 192;

        private const int MaxChunkPayload = 1100;
        private const uint ReceiveWindow = 1024 * 1024;

        private readonly Action<ReadOnlyMemory<byte>> _send;
        private readonly Lock _gate = new();
        private readonly TaskCompletionSource _established = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SortedDictionary<uint, DataChunk> _received = new(Comparer<uint>.Create((left, right) => (int)(left - right)));
        private readonly LinkedList<Outgoing> _unacked = new();
        private readonly Dictionary<ushort, ushort> _nextSsn = [];
        private readonly Dictionary<ushort, string> _channels = [];
        private readonly List<(ushort Stream, uint Ppid, byte[] Data)> _pendingSends = [];
        private readonly MemoryStream _reassembly = new();
        private readonly Timer _timer;
        private readonly uint _localTag;
        private readonly byte[] _cookie = RandomNumberGenerator.GetBytes(32);
        private uint _peerTag;
        private ushort _localPort = 5000;
        private ushort _peerPort = 5000;
        private uint _nextTsn;
        private uint _cumulativeTsn;
        private bool _haveCumulative;
        private bool _established1;
        private bool _closed;
        private ushort _nextLocalStream = 1;
        private readonly List<Action> _callbacks = [];

        private sealed record DataChunk(byte Flags, uint Tsn, ushort Stream, ushort Ssn, uint Ppid, byte[] Data);

        private sealed class Outgoing(uint tsn, byte[] chunk)
        {
            public uint Tsn { get; } = tsn;
            public byte[] Chunk { get; } = chunk;
            public long SentTicks { get; set; } = Environment.TickCount64;
            public int Retransmits { get; set; }
        }

        public SctpAssociation(Action<ReadOnlyMemory<byte>> send)
        {
            _send = send;
            _localTag = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
            _nextTsn = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
            _timer = new Timer(_ => OnTimer(), null, 200, 200);
        }

        public Task Established => _established.Task;

        /// <summary>A channel opened by either side: stream id and label.</summary>
        public event Action<ushort, string>? ChannelOpened;

        /// <summary>A complete message: stream, payload, true when binary.</summary>
        public Action<ushort, byte[], bool>? MessageReceived { get; set; }

        /// <summary>Raised on ABORT or SHUTDOWN from the peer.</summary>
        public event Action<string>? Closed;

        public IReadOnlyDictionary<ushort, string> Channels
        {
            get
            {
                lock (_gate)
                {
                    return new Dictionary<ushort, string>(_channels);
                }
            }
        }

        public int Retransmissions { get; private set; }

        /// <summary>Opens an ordered, reliable channel (DATA_CHANNEL_OPEN). As the DTLS server we use odd stream ids.</summary>
        public ushort OpenChannel(string label, string protocol = "")
        {
            lock (_gate)
            {
                var stream = _nextLocalStream;
                _nextLocalStream += 2;
                var labelBytes = Encoding.UTF8.GetBytes(label);
                var protocolBytes = Encoding.UTF8.GetBytes(protocol);
                var open = new byte[12 + labelBytes.Length + protocolBytes.Length];
                open[0] = 0x03;
                open[1] = 0x00;
                BinaryPrimitives.WriteUInt16BigEndian(open.AsSpan(8), (ushort)labelBytes.Length);
                BinaryPrimitives.WriteUInt16BigEndian(open.AsSpan(10), (ushort)protocolBytes.Length);
                labelBytes.CopyTo(open, 12);
                protocolBytes.CopyTo(open, 12 + labelBytes.Length);
                _channels[stream] = label;
                QueueOrSend(stream, PpidDcep, open);
                return stream;
            }
        }

        public void SendText(ushort stream, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            lock (_gate)
            {
                QueueOrSend(stream, bytes.Length == 0 ? PpidStringEmpty : PpidString, bytes.Length == 0 ? [0] : bytes);
            }
        }

        public void SendBinary(ushort stream, ReadOnlySpan<byte> data)
        {
            lock (_gate)
            {
                QueueOrSend(stream, data.Length == 0 ? PpidBinaryEmpty : PpidBinary, data.Length == 0 ? [0] : data.ToArray());
            }
        }

        private void QueueOrSend(ushort stream, uint ppid, byte[] data)
        {
            if (_closed)
            {
                return;
            }

            if (_established1 == false)
            {
                _pendingSends.Add((stream, ppid, data));
                return;
            }

            SendData(stream, ppid, data);
        }

        private void SendData(ushort stream, uint ppid, byte[] data)
        {
            var ssn = _nextSsn.GetValueOrDefault(stream);
            _nextSsn[stream] = (ushort)(ssn + 1);
            var fragments = Math.Max(1, (data.Length + MaxChunkPayload - 1) / MaxChunkPayload);
            for (var index = 0; index < fragments; index++)
            {
                var offset = index * MaxChunkPayload;
                var length = Math.Min(MaxChunkPayload, data.Length - offset);
                byte flags = 0;
                if (index == 0)
                {
                    flags |= 2;
                }

                if (index == fragments - 1)
                {
                    flags |= 1;
                }

                var chunk = new byte[16 + length];
                chunk[0] = ChunkData;
                chunk[1] = flags;
                BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(2), (ushort)chunk.Length);
                var tsn = _nextTsn++;
                BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(4), tsn);
                BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(8), stream);
                BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(10), ssn);
                BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(12), ppid);
                data.AsSpan(offset, length).CopyTo(chunk.AsSpan(16));
                _unacked.AddLast(new Outgoing(tsn, chunk));
                SendPacket(_peerTag, chunk);
            }
        }

        public void Receive(ReadOnlySpan<byte> packet)
        {
            if (packet.Length < 12)
            {
                return;
            }

            var expected = BinaryPrimitives.ReadUInt32LittleEndian(packet[8..]);
            var copy = packet.ToArray();
            copy[8] = copy[9] = copy[10] = copy[11] = 0;
            if (Crc32.Castagnoli(copy) != expected)
            {
                return;
            }

            var vtag = BinaryPrimitives.ReadUInt32BigEndian(packet[4..]);
            try
            {
                ReceiveLocked(packet, vtag);
            }
            finally
            {
                RunCallbacks();
            }
        }

        /// <summary>Callbacks are queued under the lock and run after it is released, so handlers may take their own locks.</summary>
        private void RunCallbacks()
        {
            Action[] pending;
            lock (_gate)
            {
                if (_callbacks.Count == 0)
                {
                    return;
                }

                pending = [.. _callbacks];
                _callbacks.Clear();
            }

            foreach (var callback in pending)
            {
                callback();
            }
        }

        private void ReceiveLocked(ReadOnlySpan<byte> packet, uint vtag)
        {
            lock (_gate)
            {
                var sawData = false;
                var offset = 12;
                while (offset + 4 <= packet.Length)
                {
                    var type = packet[offset];
                    var flags = packet[offset + 1];
                    var length = BinaryPrimitives.ReadUInt16BigEndian(packet[(offset + 2)..]);
                    if (length < 4 || offset + length > packet.Length)
                    {
                        break;
                    }

                    var value = packet.Slice(offset + 4, length - 4);
                    offset += (length + 3) & ~3;
                    if (type == ChunkInit)
                    {
                        if (vtag == 0)
                        {
                            HandleInit(packet, value);
                        }

                        return;
                    }

                    if (vtag != _localTag && type != ChunkShutdownComplete)
                    {
                        return;
                    }

                    switch (type)
                    {
                        case ChunkCookieEcho:
                            SendPacket(_peerTag, [ChunkCookieAck, 0, 0, 4]);
                            if (_established1 == false && value.SequenceEqual(_cookie))
                            {
                                _established1 = true;
                                foreach (var (stream, ppid, data) in _pendingSends)
                                {
                                    SendData(stream, ppid, data);
                                }

                                _pendingSends.Clear();
                                _established.TrySetResult();
                            }

                            break;
                        case ChunkData when value.Length >= 12:
                            sawData = true;
                            var tsn = BinaryPrimitives.ReadUInt32BigEndian(value);
                            if (_haveCumulative == false || (int)(tsn - _cumulativeTsn) > 0)
                            {
                                _received.TryAdd(tsn, new DataChunk(flags, tsn, BinaryPrimitives.ReadUInt16BigEndian(value[4..]),
                                    BinaryPrimitives.ReadUInt16BigEndian(value[6..]), BinaryPrimitives.ReadUInt32BigEndian(value[8..]), value[12..].ToArray()));
                            }

                            break;
                        case ChunkSack when value.Length >= 12:
                            HandleSack(value);
                            break;
                        case ChunkHeartbeat:
                            var ack = new byte[4 + value.Length];
                            ack[0] = ChunkHeartbeatAck;
                            BinaryPrimitives.WriteUInt16BigEndian(ack.AsSpan(2), (ushort)ack.Length);
                            value.CopyTo(ack.AsSpan(4));
                            SendPacket(_peerTag, ack);
                            break;
                        case ChunkForwardTsn when value.Length >= 4:
                            var forward = BinaryPrimitives.ReadUInt32BigEndian(value);
                            if (_haveCumulative && (int)(forward - _cumulativeTsn) > 0)
                            {
                                foreach (var stale in _received.Keys.Where(key => (int)(key - forward) <= 0).ToArray())
                                {
                                    _received.Remove(stale);
                                }

                                _cumulativeTsn = forward;
                                _reassembly.SetLength(0);
                            }

                            sawData = true;
                            break;
                        case ChunkAbort:
                            CloseLocked("abort");
                            return;
                        case ChunkShutdown:
                            SendPacket(_peerTag, [ChunkShutdownAck, 0, 0, 4]);
                            break;
                        case ChunkShutdownComplete:
                            CloseLocked("shutdown");
                            return;
                    }
                }

                if (sawData)
                {
                    Deliver();
                    SendSack();
                }
            }
        }

        private void HandleInit(ReadOnlySpan<byte> packet, ReadOnlySpan<byte> init)
        {
            if (init.Length < 16)
            {
                return;
            }

            _peerPort = BinaryPrimitives.ReadUInt16BigEndian(packet);
            _localPort = BinaryPrimitives.ReadUInt16BigEndian(packet[2..]);
            _peerTag = BinaryPrimitives.ReadUInt32BigEndian(init);
            var peerOutbound = BinaryPrimitives.ReadUInt16BigEndian(init[8..]);
            var peerInbound = BinaryPrimitives.ReadUInt16BigEndian(init[10..]);
            var initialTsn = BinaryPrimitives.ReadUInt32BigEndian(init[12..]);
            _cumulativeTsn = initialTsn - 1;
            _haveCumulative = true;
            _received.Clear();

            var parameters = new List<byte[]>
            {
                Parameter(0x0007, _cookie),
                Parameter(0xC000, []),
                Parameter(0x8008, [ChunkForwardTsn]),
            };
            var paramLength = parameters.Sum(parameter => (parameter.Length + 3) & ~3);
            var chunk = new byte[20 + paramLength];
            chunk[0] = ChunkInitAck;
            BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(2), (ushort)(20 + paramLength));
            BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(4), _localTag);
            BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8), ReceiveWindow);
            BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(12), Math.Min((ushort)1024, peerInbound));
            BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(14), Math.Min((ushort)1024, peerOutbound));
            BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(16), _nextTsn);
            var offset = 20;
            foreach (var parameter in parameters)
            {
                parameter.CopyTo(chunk, offset);
                offset += (parameter.Length + 3) & ~3;
            }

            SendPacket(_peerTag, chunk);
        }

        private static byte[] Parameter(ushort type, ReadOnlySpan<byte> value)
        {
            var parameter = new byte[4 + value.Length];
            BinaryPrimitives.WriteUInt16BigEndian(parameter, type);
            BinaryPrimitives.WriteUInt16BigEndian(parameter.AsSpan(2), (ushort)parameter.Length);
            value.CopyTo(parameter.AsSpan(4));
            return parameter;
        }

        private void Deliver()
        {
            while (_received.Remove(_cumulativeTsn + 1, out var chunk))
            {
                _cumulativeTsn++;
                if ((chunk.Flags & 2) != 0)
                {
                    _reassembly.SetLength(0);
                }

                _reassembly.Write(chunk.Data);
                if ((chunk.Flags & 1) == 0)
                {
                    continue;
                }

                var message = _reassembly.ToArray();
                _reassembly.SetLength(0);
                HandleMessage(chunk.Stream, chunk.Ppid, message);
            }
        }

        private void HandleMessage(ushort stream, uint ppid, byte[] message)
        {
            switch (ppid)
            {
                case PpidDcep when message.Length >= 12 && message[0] == 0x03:
                    var labelLength = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(8));
                    var label = Encoding.UTF8.GetString(message, 12, Math.Min(labelLength, message.Length - 12));
                    _channels[stream] = label;
                    SendData(stream, PpidDcep, [0x02]);
                    _callbacks.Add(() => ChannelOpened?.Invoke(stream, label));
                    break;
                case PpidDcep when message.Length >= 1 && message[0] == 0x02:
                    if (_channels.TryGetValue(stream, out var opened))
                    {
                        _callbacks.Add(() => ChannelOpened?.Invoke(stream, opened));
                    }

                    break;
                case PpidString:
                    _callbacks.Add(() => MessageReceived?.Invoke(stream, message, false));
                    break;
                case PpidBinary:
                    _callbacks.Add(() => MessageReceived?.Invoke(stream, message, true));
                    break;
                case PpidStringEmpty:
                    _callbacks.Add(() => MessageReceived?.Invoke(stream, [], false));
                    break;
                case PpidBinaryEmpty:
                    _callbacks.Add(() => MessageReceived?.Invoke(stream, [], true));
                    break;
            }
        }

        private void SendSack()
        {
            var gaps = new List<(ushort Start, ushort End)>();
            uint? start = null;
            uint previous = 0;
            foreach (var tsn in _received.Keys)
            {
                var relative = tsn - _cumulativeTsn;
                if (relative > ushort.MaxValue)
                {
                    break;
                }

                if (start is null || tsn != previous + 1)
                {
                    if (start is { } open)
                    {
                        gaps.Add(((ushort)(open - _cumulativeTsn), (ushort)(previous - _cumulativeTsn)));
                    }

                    start = tsn;
                }

                previous = tsn;
            }

            if (start is { } last)
            {
                gaps.Add(((ushort)(last - _cumulativeTsn), (ushort)(previous - _cumulativeTsn)));
            }

            var chunk = new byte[16 + (4 * gaps.Count)];
            chunk[0] = ChunkSack;
            BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(2), (ushort)chunk.Length);
            BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(4), _cumulativeTsn);
            BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8), ReceiveWindow);
            BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(12), (ushort)gaps.Count);
            for (var index = 0; index < gaps.Count; index++)
            {
                BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(16 + (4 * index)), gaps[index].Start);
                BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(18 + (4 * index)), gaps[index].End);
            }

            SendPacket(_peerTag, chunk);
        }

        private void HandleSack(ReadOnlySpan<byte> sack)
        {
            var cumulative = BinaryPrimitives.ReadUInt32BigEndian(sack);
            var gapCount = BinaryPrimitives.ReadUInt16BigEndian(sack[8..]);
            var node = _unacked.First;
            while (node is not null)
            {
                var next = node.Next;
                var tsn = node.Value.Tsn;
                var acked = (int)(tsn - cumulative) <= 0;
                for (var gap = 0; acked == false && gap < gapCount && 12 + (4 * gap) + 4 <= sack.Length; gap++)
                {
                    var gapStart = cumulative + BinaryPrimitives.ReadUInt16BigEndian(sack[(12 + (4 * gap))..]);
                    var gapEnd = cumulative + BinaryPrimitives.ReadUInt16BigEndian(sack[(14 + (4 * gap))..]);
                    acked = (int)(tsn - gapStart) >= 0 && (int)(tsn - gapEnd) <= 0;
                }

                if (acked)
                {
                    _unacked.Remove(node);
                }

                node = next;
            }
        }

        private void OnTimer()
        {
            lock (_gate)
            {
                if (_closed)
                {
                    return;
                }

                var now = Environment.TickCount64;
                foreach (var outgoing in _unacked)
                {
                    var timeout = Math.Min(60000, 1000L << Math.Min(outgoing.Retransmits, 6));
                    if (now - outgoing.SentTicks >= timeout)
                    {
                        outgoing.SentTicks = now;
                        outgoing.Retransmits++;
                        Retransmissions++;
                        SendPacket(_peerTag, outgoing.Chunk);
                    }
                }
            }
        }

        private void SendPacket(uint tag, ReadOnlySpan<byte> chunk)
        {
            var padded = (chunk.Length + 3) & ~3;
            var packet = new byte[12 + padded];
            BinaryPrimitives.WriteUInt16BigEndian(packet, _localPort);
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), _peerPort);
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), tag);
            chunk.CopyTo(packet.AsSpan(12));
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), Crc32.Castagnoli(packet));
            _send(packet);
        }

        private void CloseLocked(string reason)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            _established.TrySetException(new IOException("SCTP " + reason));
            _callbacks.Add(() => Closed?.Invoke(reason));
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_closed == false && _established1)
                {
                    // ABORT with the T bit clear: a courtesy so the server frees the association at once.
                    SendPacket(_peerTag, [ChunkAbort, 0, 0, 4]);
                }

                _closed = true;
            }

            _timer.Dispose();
        }
    }
}
