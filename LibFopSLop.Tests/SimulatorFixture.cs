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

        public ValueTask SendAsync(byte[] datagram, CancellationToken token)
        {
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
        private Action? _tick;
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp()
        {
            return Interlocked.Read(ref _timestamp);
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var registration = new TimerRegistration(this);
            var previous = Interlocked.Exchange(ref _tick, () => callback(state));
            Assert.Null(previous);
            return registration;
        }

        public void Advance(TimeSpan duration)
        {
            Interlocked.Add(ref _timestamp, duration.Ticks);
            Volatile.Read(ref _tick)?.Invoke();
        }

        private sealed class TimerRegistration(ManualClock clock) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                throw new NotSupportedException("The session uses a fixed periodic timer.");
            }

            public void Dispose()
            {
                Interlocked.Exchange(ref clock._tick, null);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}