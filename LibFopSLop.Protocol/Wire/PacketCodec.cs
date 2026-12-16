using System.Buffers.Binary;

namespace LibFopSLop.Protocol.Wire
{
    public static class PacketCodec
    {
        private const int HeaderSize = 6;
        private const int MaxPacketSize = 8192;

        // Zero-code expansion scratch. TryExpand writes every output byte (zero runs are cleared
        // explicitly), so reusing a per-thread buffer avoids zero-filling 8 KB of stack per packet.
        [ThreadStatic]
        private static byte[]? t_expandScratch;

        public static bool TryDecode(ReadOnlySpan<byte> datagram, out Packet packet)
        {
            packet = null!;
            if (datagram.Length <= HeaderSize || datagram.Length > MaxPacketSize)
            {
                return false;
            }

            var flags = (PacketFlags)datagram[0];
            var sequence = BinaryPrimitives.ReadUInt32BigEndian(datagram[1..]);
            int offset = datagram[5];
            var payloadEnd = datagram.Length;
            ReadOnlySpan<byte> ackBytes = default;

            // Appended ACKs are outside the zero-coded portion and go on the wire in network order.
            if ((flags & PacketFlags.AppendedAcks) != 0)
            {
                int ackCount = datagram[^1];
                payloadEnd -= 1 + ackCount * sizeof(uint);
                if (ackCount == 0 || payloadEnd <= HeaderSize)
                {
                    return false;
                }

                ackBytes = datagram[payloadEnd..^1];
            }

            scoped ReadOnlySpan<byte> payload = datagram[HeaderSize..payloadEnd];
            if ((flags & PacketFlags.ZeroCoded) != 0)
            {
                var expanded = t_expandScratch ??= new byte[MaxPacketSize - HeaderSize];
                if (!TryExpand(payload, expanded, out var length))
                {
                    return false;
                }

                payload = expanded.AsSpan(0, length);
            }

            if (!TryReadMessageId(payload, out var message, out var idLength) || payload.Length < idLength + offset)
            {
                return false;
            }

            var acks = ackBytes.IsEmpty ? Array.Empty<uint>() : new uint[ackBytes.Length / sizeof(uint)];
            for (var i = 0; i < acks.Length; i++)
            {
                acks[i] = BinaryPrimitives.ReadUInt32BigEndian(ackBytes[(i * sizeof(uint))..]);
            }

            packet = new Packet(message, sequence, payload[(idLength + offset)..].ToArray(), flags, acks);
            return true;
        }

        public static byte[] Encode(MessageId message, uint sequence, ReadOnlySpan<byte> body, PacketFlags flags = 0, bool zeroCode = false, ReadOnlySpan<uint> acks = default)
        {
            var id = (uint)message;
            var idLength = GetIdLength(id);
            if (body.Length > MaxPacketSize - HeaderSize - idLength)
            {
                throw new ArgumentOutOfRangeException(nameof(body));
            }
            if (acks.Length > byte.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(acks));
            }

            var datagram = new byte[HeaderSize + idLength + body.Length];
            datagram[0] = (byte)(flags & ~(PacketFlags.ZeroCoded | PacketFlags.AppendedAcks));
            BinaryPrimitives.WriteUInt32BigEndian(datagram.AsSpan(1), sequence);
            var payload = datagram.AsSpan(HeaderSize);

            switch (idLength)
            {
                case 1:
                    payload[0] = (byte)id;
                    break;
                case 2:
                    BinaryPrimitives.WriteUInt16BigEndian(payload, (ushort)id);
                    break;
                case 4:
                    BinaryPrimitives.WriteUInt32BigEndian(payload, id);
                    break;
            }

            body.CopyTo(payload[idLength..]);
            if (zeroCode || (flags & PacketFlags.ZeroCoded) != 0)
            {
                Span<byte> compressed = stackalloc byte[payload.Length];
                if (TryCompress(payload, compressed, out var compressedLength))
                {
                    datagram[0] |= (byte)PacketFlags.ZeroCoded;
                    compressed[..compressedLength].CopyTo(payload);
                    Array.Resize(ref datagram, HeaderSize + compressedLength);
                }
            }

            return acks.IsEmpty ? datagram : AppendAcks(datagram, acks);
        }

        internal static byte[] AppendAcks(byte[] datagram, ReadOnlySpan<uint> acks)
        {
            var length = datagram.Length + 1 + acks.Length * sizeof(uint);
            if (length > MaxPacketSize)
            {
                throw new ArgumentOutOfRangeException(nameof(acks));
            }

            var combined = new byte[length];
            datagram.CopyTo(combined, 0);
            combined[0] |= (byte)PacketFlags.AppendedAcks;

            var tail = combined.AsSpan(datagram.Length);
            for (var i = 0; i < acks.Length; i++)
            {
                BinaryPrimitives.WriteUInt32BigEndian(tail[(i * sizeof(uint))..], acks[i]);
            }

            tail[^1] = (byte)acks.Length;
            return combined;
        }

        private static bool TryReadMessageId(ReadOnlySpan<byte> payload, out MessageId message, out int length)
        {
            message = default;
            length = 0;
            if (payload.IsEmpty)
            {
                return false;
            }

            if (payload[0] != byte.MaxValue)
            {
                message = (MessageId)payload[0];
                length = 1;
                return true;
            }
            if (payload.Length < 2)
            {
                return false;
            }
            if (payload[1] != byte.MaxValue)
            {
                message = (MessageId)BinaryPrimitives.ReadUInt16BigEndian(payload);
                length = 2;
                return true;
            }
            if (payload.Length < 4)
            {
                return false;
            }

            message = (MessageId)BinaryPrimitives.ReadUInt32BigEndian(payload);
            length = 4;
            return true;
        }

        private static int GetIdLength(uint id)
        {
            if (id < byte.MaxValue)
            {
                return 1;
            }
            if (id is >= 0xFF00 and < 0xFFFF)
            {
                return 2;
            }
            if ((id & 0xFFFF0000) == 0xFFFF0000)
            {
                return 4;
            }

            throw new ArgumentOutOfRangeException(nameof(id), "Message ID does not have a valid frequency prefix.");
        }

        private static bool TryCompress(ReadOnlySpan<byte> source, Span<byte> destination, out int length)
        {
            length = 0;
            for (var i = 0; i < source.Length;)
            {
                if (source[i] != 0)
                {
                    if (length == destination.Length)
                    {
                        return false;
                    }

                    destination[length++] = source[i++];
                    continue;
                }

                var count = 1;
                while (count < byte.MaxValue && i + count < source.Length && source[i + count] == 0)
                {
                    count++;
                }

                if (length + 2 > destination.Length)
                {
                    return false;
                }

                destination[length++] = 0;
                destination[length++] = (byte)count;
                i += count;
            }

            return length < source.Length;
        }

        private static bool TryExpand(ReadOnlySpan<byte> source, Span<byte> destination, out int length)
        {
            length = 0;
            for (var i = 0; i < source.Length; i++)
            {
                if (length == destination.Length)
                {
                    return false;
                }
                if (source[i] != 0)
                {
                    destination[length++] = source[i];
                    continue;
                }

                var count = 0;
                while (++i < source.Length && source[i] == 0)
                {
                    // llzerocode.h's decoder writes one zero plus 255 padding bytes per continuation.
                    count += 256;
                }

                if (i == source.Length || count + source[i] > destination.Length - length)
                {
                    return false;
                }

                count += source[i];
                destination.Slice(length, count).Clear();
                length += count;
            }

            return true;
        }
    }
}
