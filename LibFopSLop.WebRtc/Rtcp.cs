using System.Buffers.Binary;
using System.Text;

namespace LibFopSLop.WebRtc
{
    /// <summary>An RTCP reception report block (RFC 3550 6.4.1).</summary>
    public readonly record struct RtcpReportBlock(uint Ssrc, byte FractionLost, int CumulativeLost, uint HighestSequence, uint Jitter, uint LastSenderReport, uint DelaySinceLastSenderReport);

    /// <summary>The sender info of an SR (RFC 3550 6.4.1): NTP and RTP timestamps of the same instant, packet and octet counts.</summary>
    public readonly record struct RtcpSenderInfo(ulong NtpTimestamp, uint RtpTimestamp, uint PacketCount, uint OctetCount);

    /// <summary>What the far end reported about our stream, from the report block that names our SSRC.</summary>
    public readonly record struct RtcpRemoteReport(double FractionLost, int CumulativeLost, uint HighestSequence, double JitterMs, double? RoundTripMs, DateTime ReceivedUtc);

    /// <summary>RTCP compound packets for the voice transport: SR/RR + SDES CNAME writing, and SR/RR parsing.</summary>
    public static class Rtcp
    {
        public const byte SenderReport = 200;
        public const byte ReceiverReport = 201;
        public const byte SourceDescription = 202;
        private static readonly DateTime NtpEpoch = new(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        /// <summary>64-bit NTP timestamp (seconds since 1900 in the high word, fraction in the low word).</summary>
        public static ulong ToNtp(DateTime utc)
        {
            var ticks = (utc - NtpEpoch).Ticks;
            var seconds = (ulong)(ticks / TimeSpan.TicksPerSecond);
            var fraction = (ulong)(ticks % TimeSpan.TicksPerSecond) * (1UL << 32) / (ulong)TimeSpan.TicksPerSecond;
            return (seconds << 32) | fraction;
        }

        /// <summary>The middle 32 bits of an NTP timestamp (the LSR / DLSR clock, 1/65536 s units).</summary>
        public static uint Middle(ulong ntp) => (uint)(ntp >> 16);

        /// <summary>
        /// Writes an SR (when <paramref name="sender"/> is given) or RR from <paramref name="ssrc"/> with the report blocks,
        /// followed by the SDES CNAME chunk a compound packet must carry (RFC 3550 6.1). Returns the length.
        /// </summary>
        public static int WriteCompound(Span<byte> output, uint ssrc, RtcpSenderInfo? sender, ReadOnlySpan<RtcpReportBlock> blocks, string cname)
        {
            if (blocks.Length > 31)
            {
                throw new ArgumentException("At most 31 report blocks.", nameof(blocks));
            }

            var length = 8 + (sender is null ? 0 : 20) + (24 * blocks.Length);
            output[0] = (byte)(0x80 | blocks.Length);
            output[1] = sender is null ? ReceiverReport : SenderReport;
            BinaryPrimitives.WriteUInt16BigEndian(output[2..], (ushort)((length / 4) - 1));
            BinaryPrimitives.WriteUInt32BigEndian(output[4..], ssrc);
            var position = 8;
            if (sender is { } info)
            {
                BinaryPrimitives.WriteUInt64BigEndian(output[position..], info.NtpTimestamp);
                BinaryPrimitives.WriteUInt32BigEndian(output[(position + 8)..], info.RtpTimestamp);
                BinaryPrimitives.WriteUInt32BigEndian(output[(position + 12)..], info.PacketCount);
                BinaryPrimitives.WriteUInt32BigEndian(output[(position + 16)..], info.OctetCount);
                position += 20;
            }

            foreach (var block in blocks)
            {
                BinaryPrimitives.WriteUInt32BigEndian(output[position..], block.Ssrc);
                var lost = Math.Clamp(block.CumulativeLost, -0x800000, 0x7FFFFF) & 0xFFFFFF;
                BinaryPrimitives.WriteUInt32BigEndian(output[(position + 4)..], ((uint)block.FractionLost << 24) | (uint)lost);
                BinaryPrimitives.WriteUInt32BigEndian(output[(position + 8)..], block.HighestSequence);
                BinaryPrimitives.WriteUInt32BigEndian(output[(position + 12)..], block.Jitter);
                BinaryPrimitives.WriteUInt32BigEndian(output[(position + 16)..], block.LastSenderReport);
                BinaryPrimitives.WriteUInt32BigEndian(output[(position + 20)..], block.DelaySinceLastSenderReport);
                position += 24;
            }

            // SDES: one chunk (SSRC, CNAME item, END), padded to a 32-bit boundary.
            var name = Encoding.ASCII.GetBytes(cname);
            if (name.Length > 255)
            {
                throw new ArgumentException("CNAME too long.", nameof(cname));
            }

            var chunk = 4 + 2 + name.Length + 1;
            var padded = (chunk + 3) & ~3;
            var sdes = position;
            output[sdes] = 0x81;
            output[sdes + 1] = SourceDescription;
            BinaryPrimitives.WriteUInt16BigEndian(output[(sdes + 2)..], (ushort)(((4 + padded) / 4) - 1));
            BinaryPrimitives.WriteUInt32BigEndian(output[(sdes + 4)..], ssrc);
            output[sdes + 8] = 1; // CNAME
            output[sdes + 9] = (byte)name.Length;
            name.CopyTo(output[(sdes + 10)..]);
            output.Slice(sdes + 10 + name.Length, padded - (6 + name.Length)).Clear();
            return sdes + 4 + padded;
        }

        /// <summary>
        /// Walks a compound packet. <paramref name="onSenderReport"/> gets each SR's sender SSRC and info;
        /// <paramref name="onReportBlock"/> gets every report block with the reporter's SSRC. Malformed packets end the walk.
        /// </summary>
        public static void Parse(ReadOnlySpan<byte> compound, Action<uint, RtcpSenderInfo>? onSenderReport, Action<uint, RtcpReportBlock>? onReportBlock)
        {
            while (compound.Length >= 8)
            {
                if ((compound[0] >> 6) != 2)
                {
                    return;
                }

                var count = compound[0] & 0x1F;
                var type = compound[1];
                var length = (BinaryPrimitives.ReadUInt16BigEndian(compound[2..]) + 1) * 4;
                if (length > compound.Length)
                {
                    return;
                }

                var packet = compound[..length];
                if (type is SenderReport or ReceiverReport)
                {
                    var reporter = BinaryPrimitives.ReadUInt32BigEndian(packet[4..]);
                    var position = 8;
                    if (type == SenderReport)
                    {
                        if (packet.Length < 28)
                        {
                            return;
                        }

                        onSenderReport?.Invoke(reporter, new RtcpSenderInfo(
                            BinaryPrimitives.ReadUInt64BigEndian(packet[8..]),
                            BinaryPrimitives.ReadUInt32BigEndian(packet[16..]),
                            BinaryPrimitives.ReadUInt32BigEndian(packet[20..]),
                            BinaryPrimitives.ReadUInt32BigEndian(packet[24..])));
                        position = 28;
                    }

                    for (var index = 0; index < count && position + 24 <= packet.Length; index++, position += 24)
                    {
                        var word = BinaryPrimitives.ReadUInt32BigEndian(packet[(position + 4)..]);
                        var lost = (int)(word & 0xFFFFFF);
                        if ((lost & 0x800000) != 0)
                        {
                            lost -= 0x1000000;
                        }

                        onReportBlock?.Invoke(reporter, new RtcpReportBlock(
                            BinaryPrimitives.ReadUInt32BigEndian(packet[position..]),
                            (byte)(word >> 24),
                            lost,
                            BinaryPrimitives.ReadUInt32BigEndian(packet[(position + 8)..]),
                            BinaryPrimitives.ReadUInt32BigEndian(packet[(position + 12)..]),
                            BinaryPrimitives.ReadUInt32BigEndian(packet[(position + 16)..]),
                            BinaryPrimitives.ReadUInt32BigEndian(packet[(position + 20)..])));
                    }
                }

                compound = compound[length..];
            }
        }
    }

    /// <summary>
    /// Reception statistics for one remote SSRC (RFC 3550 A.1, A.3, A.8): extended highest sequence with wrap cycles,
    /// cumulative and interval loss, and interarrival jitter in RTP timestamp units. Not thread safe.
    /// </summary>
    public sealed class RtpReceiveStatistics(uint ssrc, int clockRate = 48000)
    {
        private const int MaxDropout = 3000;
        private const int MaxMisorder = 100;
        private bool _started;
        private ushort _maxSequence;
        private uint _cycles;
        private uint _baseSequence;
        private uint _badSequence = uint.MaxValue;
        private uint _received;
        private uint _expectedPrior;
        private uint _receivedPrior;
        private double _jitter;
        private double _lastTransit;
        private bool _haveTransit;

        public uint Ssrc { get; } = ssrc;

        public uint Received => _received;

        public uint ExtendedHighestSequence => _cycles + _maxSequence;

        /// <summary>Interarrival jitter in milliseconds.</summary>
        public double JitterMs => _jitter * 1000 / clockRate;

        /// <summary>Records a packet; <paramref name="arrivalSeconds"/> is a monotonic arrival clock.</summary>
        public void Update(ushort sequence, uint timestamp, double arrivalSeconds)
        {
            if (!_started)
            {
                Restart(sequence);
            }
            else
            {
                var delta = (ushort)(sequence - _maxSequence);
                if (delta < MaxDropout)
                {
                    if (sequence < _maxSequence)
                    {
                        _cycles += 65536;
                    }

                    _maxSequence = sequence;
                }
                else if (delta <= 65536 - MaxMisorder)
                {
                    // A very large jump: restart only if the next packet continues from it (the sender restarted).
                    if (sequence == _badSequence)
                    {
                        Restart(sequence);
                    }
                    else
                    {
                        _badSequence = (uint)((sequence + 1) & 0xFFFF);
                        return;
                    }
                }

                // Otherwise a duplicate or reordered packet: counted, does not move the maximum.
            }

            _received++;
            var transit = (arrivalSeconds * clockRate) - timestamp;
            if (_haveTransit)
            {
                var d = Math.Abs(transit - _lastTransit);
                // Ignore timestamp jumps (a new talk spurt after a mixer restart) rather than poisoning the estimate.
                if (d < clockRate)
                {
                    _jitter += (d - _jitter) / 16;
                }
            }

            _lastTransit = transit;
            _haveTransit = true;
        }

        /// <summary>A report block for this source; advances the interval counters (call once per report sent).</summary>
        public RtcpReportBlock CreateReportBlock(uint lastSenderReport, uint delaySinceLastSenderReport)
        {
            var extended = ExtendedHighestSequence;
            var expected = extended - _baseSequence + 1;
            var lost = (long)expected - _received;
            var expectedInterval = expected - _expectedPrior;
            var receivedInterval = _received - _receivedPrior;
            _expectedPrior = expected;
            _receivedPrior = _received;
            var lostInterval = (long)expectedInterval - receivedInterval;
            var fraction = expectedInterval == 0 || lostInterval <= 0 ? 0 : (byte)Math.Min(255, (lostInterval << 8) / expectedInterval);
            return new RtcpReportBlock(Ssrc, (byte)fraction, (int)Math.Clamp(lost, -0x800000, 0x7FFFFF), extended, (uint)_jitter, lastSenderReport, delaySinceLastSenderReport);
        }

        private void Restart(ushort sequence)
        {
            _started = true;
            _baseSequence = sequence;
            _maxSequence = sequence;
            _badSequence = uint.MaxValue;
            _cycles = 0;
            _received = 0;
            _expectedPrior = 0;
            _receivedPrior = 0;
        }
    }
}
