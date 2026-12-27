using System.Buffers.Binary;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Protocol.Udp
{
    /// <summary>
    /// Single-owner LLUDP state. Use monotonically increasing elapsed time and drain the output and expiration queues.
    /// </summary>
    /// <remarks>
    /// The send window holds 256 reliable packets, including undrained expirations. Each packet can be retried
    /// three times before expiring, after five times the measured ping but at least a second (llcircuit.cpp:354-357). The
    /// startup exchanges are repeated nine times at two-second intervals: four tries in the official twenty seconds are too
    /// few on a poor network, and the simulator ignores the repeats it does not need.
    /// The receive history remembers the last 4096 distinct
    /// reliable packets. Up to 4096 distinct ACKs and 1024 outgoing datagrams can be queued; application sends
    /// are limited to the first 768 output slots to leave room for protocol traffic. An overloaded ACK queue
    /// leaves new packets unacknowledged so the sender can retry. Send throws when its window or queue is full.
    /// </remarks>
    public sealed class ReliableCircuit
    {
        private const uint SequenceMask = 0x00FF_FFFF;
        private const int ReliableWindowSize = 256;
        private const int ReceiveHistorySize = 4096;
        private const int AckQueueSize = 4096;
        private const int OutputQueueSize = 1024;
        private const int ApplicationQueueSize = 768;
        private const int MaxAcksPerPacket = 250;
        private const int AckMtu = 1200;
        private const int MaxRetries = 3;
        private const int MaxStartupRetries = 9;
        private const int RetryPingFactor = 5;
        private static readonly TimeSpan s_retryInterval = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan s_startupRetryInterval = TimeSpan.FromSeconds(2);

        private readonly Dictionary<uint, LinkedListNode<PendingSend>> _pending = [];
        private readonly LinkedList<PendingSend> _sendOrder = new();
        private readonly Queue<Outgoing> _output = new();
        private readonly Queue<uint> _expired = new();

        private readonly Queue<uint> _receivedOrder = new();
        private readonly HashSet<uint> _received = [];
        private readonly Queue<uint> _ackQueue = new();
        private readonly HashSet<uint> _queuedAcks = [];

        private uint _sequence;
        private uint _highestReceived;

        // Ping timing (LLCircuitData::pingTimerStart/Stop, llcircuit.cpp:1370-1400; averaging alpha 0.2 and the
        // 2 s cap from llcircuit.h:46-48) and inbound loss accounting.
        private const double PingAverageAlpha = 0.2;
        private static readonly TimeSpan s_maximumAveragedPing = TimeSpan.FromSeconds(2);
        private readonly TimeSpan[] _pingSentAt = new TimeSpan[256];
        private readonly CircuitLossTracker _loss = new();
        private TimeSpan _lastNow;
        private TimeSpan _lastPingSent;
        private TimeSpan? _pingDelay;
        private TimeSpan? _pingDelayAveraged;
        private bool _pingInTransit;

        public uint Send(MessageId message, byte[] body, bool reliable, bool zeroCode, TimeSpan now, int? maxRetries = null)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(maxRetries ?? 0);
            ArgumentNullException.ThrowIfNull(body);
            if (_output.Count >= ApplicationQueueSize)
            {
                throw new InvalidOperationException("The UDP output queue is full.");
            }
            if (reliable && _pending.Count + _expired.Count >= ReliableWindowSize)
            {
                throw new InvalidOperationException("The reliable UDP send window is full.");
            }

            var sequence = NextSequence();
            var flags = reliable ? PacketFlags.Reliable : PacketFlags.None;

            // The viewer only compresses messages whose template encoding is Zerocoded; the
            // caller's preference must not override that table.
            var datagram = PacketCodec.Encode(message, sequence, body, flags, MessageEncoding.UsesZeroCoding(message));
            PendingSend? pending = null;
            if (reliable)
            {
                var isStartupMessage = message is MessageId.UseCircuitCode or MessageId.RegionHandshakeReply or MessageId.CompleteAgentMovement;
                var retries = maxRetries ?? (isStartupMessage ? MaxStartupRetries : MaxRetries);
                pending = new PendingSend(sequence, datagram, now, isStartupMessage ? s_startupRetryInterval : null, retries);
                _pending.Add(sequence, _sendOrder.AddLast(pending));
            }

            _sequence = sequence;
            QueueDatagram(datagram, pending, appendAcks: message != MessageId.PacketAck);
            return sequence;
        }

        public bool Receive(byte[] datagram, out Packet packet)
        {
            return Receive(datagram, out packet, out _);
        }

        public bool Receive(byte[] datagram, out Packet packet, out bool duplicate)
        {
            duplicate = false;
            if (!PacketCodec.TryDecode(datagram, out packet) || !HasValidControlBody(packet))
            {
                packet = null!;
                return false;
            }

            BytesIn += datagram.Length;
            TotalPacketsIn++;
            _loss.Observe(packet.Sequence, (packet.Flags & PacketFlags.Resent) != 0, _lastNow);

            // Even a duplicate reliable packet can carry new piggybacked ACKs.
            foreach (var ack in packet.Acks)
            {
                Acknowledge(ack);
            }

            if ((packet.Flags & PacketFlags.Reliable) != 0)
            {
                QueueAck(packet.Sequence);
                if (!_received.Add(packet.Sequence))
                {
                    duplicate = true;
                    packet = null!;
                    return false;
                }

                _receivedOrder.Enqueue(packet.Sequence);
                if (unchecked((int)(packet.Sequence - _highestReceived)) > 0)
                {
                    _highestReceived = packet.Sequence;
                }

                if (_receivedOrder.Count > ReceiveHistorySize)
                {
                    _received.Remove(_receivedOrder.Dequeue());
                }
            }

            switch (packet.Message)
            {
                case MessageId.PacketAck:
                    for (var i = 0; i < packet.Body[0]; i++)
                    {
                        Acknowledge(BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(1 + i * sizeof(uint))));
                    }
                    break;
                case MessageId.StartPingCheck:
                    if (packet.Body.Length == 5)
                    {
                        // LLViewer clears duplicate suppression for sequences older than OldestUnacked.
                        var oldest = BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(1));
                        if (unchecked((int)(oldest - _highestReceived)) < 0)
                        {
                            _received.RemoveWhere(sequence => unchecked((int)(oldest - sequence)) > 0);
                            var kept = _receivedOrder.Where(sequence => unchecked((int)(oldest - sequence)) <= 0).ToArray();
                            _receivedOrder.Clear();
                            foreach (var sequence in kept)
                            {
                                _receivedOrder.Enqueue(sequence);
                            }
                        }
                    }

                    if (_output.Count < OutputQueueSize && packet.Body.Length >= 1)
                    {
                        SendControl(MessageId.CompletePingCheck, packet.Body.AsSpan(0, 1));
                    }
                    break;
            }

            return true;
        }

        public bool IsPending(uint sequence)
        {
            return _pending.ContainsKey(sequence);
        }

        /// <summary>The last measured round trip, or the time the outstanding ping has waited if longer (getPingDelay).</summary>
        public TimeSpan? PingDelay(TimeSpan now)
        {
            var transit = _pingInTransit ? now - _lastPingSent : TimeSpan.Zero;
            return _pingDelay is { } delay ? (transit > delay ? transit : delay) : (_pingInTransit ? transit : null);
        }

        /// <summary>getPingDelayAveraged: max(in-transit, running average), capped at 2 s.</summary>
        public TimeSpan PingDelayAveraged(TimeSpan now)
        {
            var transit = _pingInTransit ? now - _lastPingSent : TimeSpan.Zero;
            var averaged = _pingDelayAveraged ?? TimeSpan.Zero;
            var value = transit > averaged ? transit : averaged;
            return value > s_maximumAveragedPing ? s_maximumAveragedPing : value;
        }

        public long PacketsIn => _loss.PacketsIn;

        public long PacketsLost => _loss.PacketsLost;

        /// <summary>Every received datagram that decoded, duplicates and resends included (unlike <see cref="PacketsIn"/>).</summary>
        public long TotalPacketsIn { get; private set; }

        /// <summary>Datagrams handed to the transport (TryDequeue), resends and ACK-only packets included.</summary>
        public long PacketsOut { get; private set; }

        /// <summary>Bytes of every received datagram that decoded, duplicates included (the Statistics "Actual In").</summary>
        public long BytesIn { get; private set; }

        /// <summary>Bytes of every datagram handed to the transport (the Statistics "Actual Out").</summary>
        public long BytesOut { get; private set; }

        /// <summary>Records a CompletePingCheck for a ping this circuit sent.</summary>
        public void CompletePing(byte pingId, TimeSpan now)
        {
            var sentAt = _pingSentAt[pingId];
            if (sentAt == default || sentAt > now)
            {
                return;
            }

            var delay = now - sentAt;
            _pingDelay = delay;
            _pingDelayAveraged = _pingDelayAveraged is { } average
                ? TimeSpan.FromTicks((long)((average.Ticks * (1 - PingAverageAlpha)) + (delay.Ticks * PingAverageAlpha)))
                : delay;
            _pingInTransit = false;
            _pingSentAt[pingId] = default;
        }

        public void Ping(byte pingId, TimeSpan now)
        {
            _lastNow = now;
            // Lost-packet accounting runs with each ping, as LLCircuitData::checkPeriodTime does.
            _loss.Expire(now, PingDelayAveraged(now));
            _pingSentAt[pingId] = now;
            _lastPingSent = now;
            _pingInTransit = true;
            var body = new byte[5];
            body[0] = pingId;
            var oldest = _sendOrder.First?.Value.Sequence ?? _sequence;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1), oldest);
            Send(MessageId.StartPingCheck, body, reliable: false, zeroCode: false, now);
        }

        public void FlushAcks()
        {
            Span<byte> body = stackalloc byte[1 + MaxAcksPerPacket * sizeof(uint)];
            while (_ackQueue.Count > 0 && _output.Count < OutputQueueSize)
            {
                var count = Math.Min(_ackQueue.Count, MaxAcksPerPacket);
                body[0] = (byte)count;
                for (var i = 0; i < count; i++)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(body[(1 + i * sizeof(uint))..], DequeueAck());
                }

                SendControl(MessageId.PacketAck, body[..(1 + count * sizeof(uint))]);
            }
        }

        public void Tick(TimeSpan now)
        {
            _lastNow = now;
            FlushAcks();

            // The average alone: a ping whose answer was lost would otherwise slow every repeat down
            var retryInterval = (_pingDelayAveraged ?? TimeSpan.Zero) * RetryPingFactor;
            if (retryInterval < s_retryInterval)
            {
                retryInterval = s_retryInterval;
            }

            for (var node = _sendOrder.First; node is not null;)
            {
                var pending = node.Value;
                node = node.Next;
                if (now - pending.LastQueued < (pending.RetryAfter ?? retryInterval))
                {
                    continue;
                }
                if (pending.Retries >= pending.MaxRetries)
                {
                    Acknowledge(pending.Sequence);
                    _expired.Enqueue(pending.Sequence);
                    continue;
                }
                if (pending.Queued || _output.Count >= OutputQueueSize)
                {
                    continue;
                }

                var datagram = (byte[])pending.Datagram.Clone();
                datagram[0] |= (byte)PacketFlags.Resent;
                pending.Retries++;
                pending.LastQueued = now;
                QueueDatagram(datagram, pending, appendAcks: false);
            }
        }

        public bool TryDequeue(out byte[] datagram)
        {
            while (_output.TryDequeue(out var outgoing))
            {
                if (outgoing.Pending is PendingSend pending)
                {
                    pending.Queued = false;
                    if (!outgoing.HasAppendedAcks && (!_pending.TryGetValue(pending.Sequence, out var node) || node.Value != pending))
                    {
                        continue;
                    }
                }

                datagram = outgoing.Datagram;
                PacketsOut++;
                BytesOut += datagram.Length;
                return true;
            }

            datagram = null!;
            return false;
        }

        public bool TryGetExpired(out uint sequence)
        {
            return _expired.TryDequeue(out sequence);
        }

        private static bool HasValidControlBody(Packet packet)
        {
            return packet.Message switch
            {
                MessageId.PacketAck => packet.Body.Length >= 1 && packet.Body.Length == 1 + packet.Body[0] * sizeof(uint),
                MessageId.StartPingCheck => packet.Body.Length == 5,
                MessageId.CompletePingCheck => packet.Body.Length == 1,
                MessageId.CloseCircuit => packet.Body.Length == 0,
                _ => true,
            };
        }

        private uint NextSequence()
        {
            var sequence = (_sequence + 1) & SequenceMask;
            while (_pending.ContainsKey(sequence))
            {
                sequence = (sequence + 1) & SequenceMask;
            }

            return sequence;
        }

        private void Acknowledge(uint sequence)
        {
            if (_pending.Remove(sequence, out var node))
            {
                _sendOrder.Remove(node);
            }
        }

        private void QueueAck(uint sequence)
        {
            if (_ackQueue.Count < AckQueueSize && _queuedAcks.Add(sequence))
            {
                _ackQueue.Enqueue(sequence);
            }
        }

        private uint DequeueAck()
        {
            var sequence = _ackQueue.Dequeue();
            _queuedAcks.Remove(sequence);
            return sequence;
        }

        private void SendControl(MessageId message, ReadOnlySpan<byte> body)
        {
            _sequence = NextSequence();
            var datagram = PacketCodec.Encode(message, _sequence, body);
            QueueDatagram(datagram, pending: null, appendAcks: message != MessageId.PacketAck);
        }

        private void QueueDatagram(byte[] datagram, PendingSend? pending, bool appendAcks)
        {
            var ackCount = 0;
            if (appendAcks && _ackQueue.Count > 0 && datagram.Length < AckMtu)
            {
                var space = (AckMtu - datagram.Length - 1) / sizeof(uint);
                ackCount = Math.Min(Math.Min(space, MaxAcksPerPacket), _ackQueue.Count);
                if (ackCount > 0)
                {
                    Span<uint> acks = stackalloc uint[ackCount];
                    for (var i = 0; i < acks.Length; i++)
                    {
                        acks[i] = DequeueAck();
                    }

                    datagram = PacketCodec.AppendAcks(datagram, acks);
                }
            }

            if (pending is not null)
            {
                pending.Queued = true;
                if (ReferenceEquals(datagram, pending.Datagram))
                {
                    datagram = (byte[])datagram.Clone();
                }
            }

            _output.Enqueue(new Outgoing(datagram, pending, ackCount > 0));
        }

        private readonly record struct Outgoing(byte[] Datagram, PendingSend? Pending, bool HasAppendedAcks);

        private sealed class PendingSend(uint sequence, byte[] datagram, TimeSpan now, TimeSpan? retryAfter, int maxRetries)
        {
            public uint Sequence { get; } = sequence;
            public byte[] Datagram { get; } = datagram;
            /// <summary>Null for the interval that follows the ping.</summary>
            public TimeSpan? RetryAfter { get; } = retryAfter;
            public TimeSpan LastQueued { get; set; } = now;
            public int MaxRetries { get; } = maxRetries;
            public int Retries { get; set; }
            public bool Queued { get; set; }
        }
    }
}
