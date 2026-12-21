using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace LibFopSLop.WebRtc
{
    /// <summary>
    /// A STUN message (RFC 8489) with the ICE attributes (RFC 8445). Encoding appends MESSAGE-INTEGRITY (HMAC-SHA1 over
    /// the message with the length field covering the attribute) and FINGERPRINT (CRC-32 xor 0x5354554E) when asked.
    /// </summary>
    public sealed class StunMessage
    {
        public const int HeaderLength = 20;
        public const uint MagicCookie = 0x2112A442;

        public const ushort BindingRequest = 0x0001;
        public const ushort BindingSuccess = 0x0101;
        public const ushort BindingError = 0x0111;
        public const ushort BindingIndication = 0x0011;

        public const ushort AttrMappedAddress = 0x0001;
        public const ushort AttrUsername = 0x0006;
        public const ushort AttrMessageIntegrity = 0x0008;
        public const ushort AttrErrorCode = 0x0009;
        public const ushort AttrXorMappedAddress = 0x0020;
        public const ushort AttrPriority = 0x0024;
        public const ushort AttrUseCandidate = 0x0025;
        public const ushort AttrSoftware = 0x8022;
        public const ushort AttrFingerprint = 0x8028;
        public const ushort AttrIceControlled = 0x8029;
        public const ushort AttrIceControlling = 0x802A;

        private const uint FingerprintXor = 0x5354554E;

        public ushort Type { get; init; }
        public byte[] TransactionId { get; init; } = NewTransactionId();
        public List<(ushort Type, byte[] Value)> Attributes { get; } = [];

        public static byte[] NewTransactionId()
        {
            return RandomNumberGenerator.GetBytes(12);
        }

        /// <summary>RFC 7983 demultiplexing: a STUN packet starts with 0..3 and carries the magic cookie.</summary>
        public static bool IsStun(ReadOnlySpan<byte> packet)
        {
            return packet.Length >= HeaderLength && packet[0] < 4 && BinaryPrimitives.ReadUInt32BigEndian(packet[4..]) == MagicCookie;
        }

        public byte[]? Get(ushort type)
        {
            foreach (var attribute in Attributes)
            {
                if (attribute.Type == type)
                {
                    return attribute.Value;
                }
            }

            return null;
        }

        public bool Has(ushort type) => Get(type) is not null;

        public string? Username => Get(AttrUsername) is { } value ? Encoding.UTF8.GetString(value) : null;

        public StunMessage Add(ushort type, byte[] value)
        {
            Attributes.Add((type, value));
            return this;
        }

        public StunMessage AddUInt32(ushort type, uint value)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            return Add(type, bytes);
        }

        public StunMessage AddUInt64(ushort type, ulong value)
        {
            var bytes = new byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
            return Add(type, bytes);
        }

        public StunMessage AddString(ushort type, string value) => Add(type, Encoding.UTF8.GetBytes(value));

        public StunMessage AddXorMappedAddress(IPEndPoint endpoint)
        {
            return Add(AttrXorMappedAddress, EncodeXorAddress(endpoint, TransactionId));
        }

        /// <summary>Decodes XOR-MAPPED-ADDRESS (or plain MAPPED-ADDRESS when only that is present).</summary>
        public IPEndPoint? MappedAddress
        {
            get
            {
                if (Get(AttrXorMappedAddress) is { } xor)
                {
                    return DecodeXorAddress(xor, TransactionId);
                }

                if (Get(AttrMappedAddress) is { Length: >= 8 } plain)
                {
                    var port = BinaryPrimitives.ReadUInt16BigEndian(plain.AsSpan(2));
                    var length = plain[1] == 1 ? 4 : 16;
                    return plain.Length >= 4 + length ? new IPEndPoint(new IPAddress(plain.AsSpan(4, length)), port) : null;
                }

                return null;
            }
        }

        internal static byte[] EncodeXorAddress(IPEndPoint endpoint, ReadOnlySpan<byte> transactionId)
        {
            var address = endpoint.Address.GetAddressBytes();
            var value = new byte[4 + address.Length];
            value[1] = address.Length == 4 ? (byte)1 : (byte)2;
            BinaryPrimitives.WriteUInt16BigEndian(value.AsSpan(2), (ushort)(endpoint.Port ^ (MagicCookie >> 16)));
            Span<byte> mask = stackalloc byte[16];
            BinaryPrimitives.WriteUInt32BigEndian(mask, MagicCookie);
            transactionId.CopyTo(mask[4..]);
            for (var index = 0; index < address.Length; index++)
            {
                value[4 + index] = (byte)(address[index] ^ mask[index]);
            }

            return value;
        }

        internal static IPEndPoint? DecodeXorAddress(ReadOnlySpan<byte> value, ReadOnlySpan<byte> transactionId)
        {
            if (value.Length < 8)
            {
                return null;
            }

            var length = value[1] == 1 ? 4 : 16;
            if (value.Length < 4 + length)
            {
                return null;
            }

            var port = (ushort)(BinaryPrimitives.ReadUInt16BigEndian(value[2..]) ^ (MagicCookie >> 16));
            Span<byte> mask = stackalloc byte[16];
            BinaryPrimitives.WriteUInt32BigEndian(mask, MagicCookie);
            transactionId.CopyTo(mask[4..]);
            var address = new byte[length];
            for (var index = 0; index < length; index++)
            {
                address[index] = (byte)(value[4 + index] ^ mask[index]);
            }

            return new IPEndPoint(new IPAddress(address), port);
        }

        /// <summary>Encodes the message; <paramref name="integrityKey"/> adds MESSAGE-INTEGRITY, <paramref name="fingerprint"/> FINGERPRINT.</summary>
        public byte[] Encode(ReadOnlySpan<byte> integrityKey = default, bool fingerprint = true)
        {
            var length = 0;
            foreach (var attribute in Attributes)
            {
                length += 4 + Pad(attribute.Value.Length);
            }

            var total = HeaderLength + length + (integrityKey.IsEmpty ? 0 : 24) + (fingerprint ? 8 : 0);
            var buffer = new byte[total];
            BinaryPrimitives.WriteUInt16BigEndian(buffer, Type);
            BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(4), MagicCookie);
            TransactionId.CopyTo(buffer.AsSpan(8));
            var offset = HeaderLength;
            foreach (var attribute in Attributes)
            {
                BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(offset), attribute.Type);
                BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(offset + 2), (ushort)attribute.Value.Length);
                attribute.Value.CopyTo(buffer.AsSpan(offset + 4));
                offset += 4 + Pad(attribute.Value.Length);
            }

            if (integrityKey.IsEmpty == false)
            {
                BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(2), (ushort)(offset + 24 - HeaderLength));
                BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(offset), AttrMessageIntegrity);
                BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(offset + 2), 20);
                HMACSHA1.HashData(integrityKey, buffer.AsSpan(0, offset), buffer.AsSpan(offset + 4, 20));
                offset += 24;
            }

            if (fingerprint)
            {
                BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(2), (ushort)(offset + 8 - HeaderLength));
                BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(offset), AttrFingerprint);
                BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(offset + 2), 4);
                BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset + 4), Crc32.HashToUInt32(buffer.AsSpan(0, offset)) ^ FingerprintXor);
                offset += 8;
            }

            BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(2), (ushort)(offset - HeaderLength));
            return buffer;
        }

        private static int Pad(int length) => (length + 3) & ~3;

        /// <summary>Parses a STUN packet; null when malformed. The raw packet is kept for integrity checks.</summary>
        public static StunMessage? Parse(ReadOnlySpan<byte> packet)
        {
            if (IsStun(packet) == false)
            {
                return null;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(packet[2..]);
            if ((length & 3) != 0 || HeaderLength + length > packet.Length)
            {
                return null;
            }

            var message = new StunMessage
            {
                Type = BinaryPrimitives.ReadUInt16BigEndian(packet),
                TransactionId = packet.Slice(8, 12).ToArray(),
            };
            var offset = HeaderLength;
            var end = HeaderLength + length;
            while (offset + 4 <= end)
            {
                var type = BinaryPrimitives.ReadUInt16BigEndian(packet[offset..]);
                var valueLength = BinaryPrimitives.ReadUInt16BigEndian(packet[(offset + 2)..]);
                if (offset + 4 + valueLength > end)
                {
                    return null;
                }

                if (type == AttrMessageIntegrity)
                {
                    message.IntegrityOffset = offset;
                }
                else if (type == AttrFingerprint)
                {
                    message.FingerprintOffset = offset;
                }

                message.Attributes.Add((type, packet.Slice(offset + 4, valueLength).ToArray()));
                offset += 4 + Pad(valueLength);
            }

            message.Raw = packet[..end].ToArray();
            return message;
        }

        private byte[] Raw { get; set; } = [];
        private int IntegrityOffset { get; set; } = -1;
        private int FingerprintOffset { get; set; } = -1;

        /// <summary>Checks MESSAGE-INTEGRITY against <paramref name="key"/> (the ICE password for short-term credentials).</summary>
        public bool VerifyIntegrity(ReadOnlySpan<byte> key)
        {
            if (IntegrityOffset < 0 || Raw.Length < IntegrityOffset + 24)
            {
                return false;
            }

            var copy = Raw.AsSpan(0, IntegrityOffset).ToArray();
            BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(2), (ushort)(IntegrityOffset + 24 - HeaderLength));
            Span<byte> mac = stackalloc byte[20];
            HMACSHA1.HashData(key, copy, mac);
            return CryptographicOperations.FixedTimeEquals(mac, Raw.AsSpan(IntegrityOffset + 4, 20));
        }

        /// <summary>Checks FINGERPRINT; true when the attribute is absent is NOT assumed: absent returns false.</summary>
        public bool VerifyFingerprint()
        {
            if (FingerprintOffset < 0 || Raw.Length < FingerprintOffset + 8)
            {
                return false;
            }

            var expected = BinaryPrimitives.ReadUInt32BigEndian(Raw.AsSpan(FingerprintOffset + 4));
            return (Crc32.HashToUInt32(Raw.AsSpan(0, FingerprintOffset)) ^ FingerprintXor) == expected;
        }

        public static IPEndPoint? ToEndPoint(IceCandidate candidate)
        {
            return IPAddress.TryParse(candidate.Address, out var address) ? new IPEndPoint(address, candidate.Port) : null;
        }

        internal static bool IsIPv4(IPEndPoint endpoint) => endpoint.AddressFamily == AddressFamily.InterNetwork;
    }
}
