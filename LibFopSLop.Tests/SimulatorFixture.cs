using System.Buffers.Binary;
using System.Threading.Channels;
using LibFopSLop.Protocol.Udp;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    internal sealed class SimulatorFixture : IDatagramTransport
    {
        private readonly Channel<byte[]> _incoming = Channel.CreateUnbounded<byte[]>();
        private readonly Channel<byte[]> _outgoing = Channel.CreateUnbounded<byte[]>();

        public ValueTask<byte[]> ReceiveAsync(CancellationToken token)
        {
            return _incoming.Reader.ReadAsync(token);
        }

        /// <summary>The computer has no network: Windows refuses every packet.</summary>
        public bool RefusesPackets { get; set; }

        public ValueTask SendAsync(byte[] datagram, CancellationToken token)
        {
            if (RefusesPackets)
            {
                return ValueTask.FromException(new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.NetworkUnreachable));
            }

            return _outgoing.Writer.WriteAsync(datagram, token);
        }

        public void Inject(byte[] datagram)
        {
            Assert.True(_incoming.Writer.TryWrite(datagram));
        }

        public void Send(MessageId id, uint sequence, byte[] body, PacketFlags flags = PacketFlags.Reliable)
        {
            Inject(PacketCodec.Encode(id, sequence, body, flags));
        }

        public void Ack(uint inboundSequence, uint acknowledged)
        {
            var body = new byte[5];
            body[0] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1), acknowledged);
            Send(MessageId.PacketAck, inboundSequence, body, PacketFlags.None);
        }

        public async Task<Packet> ExpectAsync(MessageId message, CancellationToken token)
        {
            while (true)
            {
                var bytes = await _outgoing.Reader.ReadAsync(token);
                Assert.True(PacketCodec.TryDecode(bytes, out var packet));
                if (packet.Message == message)
                {
                    return packet;
                }
            }
        }

        /// <summary>Waits for the next packet that is any of <paramref name="messages"/>.</summary>
        public async Task<Packet> ExpectAnyAsync(IReadOnlyCollection<MessageId> messages, CancellationToken token)
        {
            while (true)
            {
                var bytes = await _outgoing.Reader.ReadAsync(token);
                Assert.True(PacketCodec.TryDecode(bytes, out var packet));
                if (messages.Contains(packet.Message))
                {
                    return packet;
                }
            }
        }

        /// <summary>Waits for one message, returning null when the bounded wait expires without it.</summary>
        public async Task<Packet?> TryExpectAsync(MessageId message, TimeSpan wait, CancellationToken token)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(wait);
            try
            {
                return await ExpectAsync(message, timeout.Token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                return null;
            }
        }

        public void Dispose()
        {
            _incoming.Writer.TryComplete();
            _outgoing.Writer.TryComplete();
        }

        public void ClosePeer()
        {
            _incoming.Writer.TryWrite(PacketCodec.Encode(MessageId.CloseCircuit, 200, []));
        }
    }

    internal sealed class ManualClock : TimeProvider
    {
        private readonly Lock _gate = new();
        private readonly HashSet<TimerRegistration> _timers = [];
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp()
        {
            return Interlocked.Read(ref _timestamp);
        }

        private readonly DateTimeOffset _start = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _start + TimeSpan.FromTicks(GetTimestamp());

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var registration = new TimerRegistration(this, callback, state);
            registration.Change(dueTime, period);
            return registration;
        }

        public int TimerCount
        {
            get
            {
                lock (_gate)
                {
                    return _timers.Count;
                }
            }
        }

        public bool HasOneShotTimer(TimeSpan dueTime)
        {
            lock (_gate)
            {
                return _timers.Any(timer => timer.IsOneShotDueAt(_timestamp + dueTime.Ticks));
            }
        }

        public void Advance(TimeSpan duration)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(duration, TimeSpan.Zero);
            List<Action> callbacks = [];
            lock (_gate)
            {
                Interlocked.Add(ref _timestamp, duration.Ticks);
                foreach (var timer in _timers)
                {
                    if (timer.TakeDueCallback(_timestamp) is { } callback)
                    {
                        callbacks.Add(callback);
                    }
                }
            }

            foreach (var callback in callbacks)
            {
                callback();
            }
        }

        private sealed class TimerRegistration(ManualClock clock, TimerCallback callback, object? state) : ITimer
        {
            private long _due = long.MaxValue;
            private long _period;
            private bool _disposed;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (clock._gate)
                {
                    if (_disposed == true)
                    {
                        return false;
                    }

                    _due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : clock._timestamp + dueTime.Ticks;
                    _period = period == Timeout.InfiniteTimeSpan ? 0 : period.Ticks;
                    clock._timers.Add(this);
                    return true;
                }
            }

            public bool IsOneShotDueAt(long due)
            {
                return _disposed == false && _period == 0 && _due == due;
            }

            public Action? TakeDueCallback(long now)
            {
                if (_disposed == true || now < _due)
                {
                    return null;
                }

                _due = _period > 0 ? _due + ((now - _due) / _period + 1) * _period : long.MaxValue;
                return () => callback(state);
            }

            public void Dispose()
            {
                lock (clock._gate)
                {
                    _disposed = true;
                    clock._timers.Remove(this);
                }
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
