using System.Buffers.Binary;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        public const int XferMaximumPayload = 60_000;

        /// <summary>LL_XFER_LARGE_PAYLOAD; the viewer rejects inbound packets larger than this plus four bytes.</summary>
        public const int XferLargePayload = 7680;

        private const uint XferLastPacketFlag = 0x8000_0000;
        private const uint XferPacketNumberMask = 0x0FFF_FFFF;

        /// <summary>RequestXfer for one simulator file; Filename is relative to the ELLPath directory.</summary>
        internal static byte[] RequestXfer(ulong id, string filename, byte filePath, bool useBigPackets)
        {
            ArgumentNullException.ThrowIfNull(filename);
            var fileBytes = StringPayloadSize(filename);
            // XferID(8) + Filename(1 + bytes) + FilePath + DeleteOnCompletion + UseBigPackets + VFileID + VFileType.
            var body = new byte[sizeof(ulong) + sizeof(byte) + fileBytes + sizeof(byte) * 3 + GuidSize + sizeof(short)];
            var writer = new FieldWriter(body);
            writer.UInt64(id);
            writer.String8(filename);
            writer.UInt8(filePath);
            writer.Bool(false);
            writer.Bool(useBigPackets);
            writer.Guid(Guid.Empty);
            writer.UInt16(unchecked((ushort)-1));
            return body;
        }

        internal static byte[] ConfirmXferPacket(ulong id, uint packet)
        {
            var body = new byte[sizeof(ulong) + sizeof(uint)];
            BinaryPrimitives.WriteUInt64LittleEndian(body, id);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(sizeof(ulong)), packet);
            return body;
        }

        internal static byte[] AbortXfer(ulong id, int result)
        {
            var body = new byte[sizeof(ulong) + sizeof(int)];
            BinaryPrimitives.WriteUInt64LittleEndian(body, id);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(sizeof(ulong)), result);
            return body;
        }

        /// <summary>Reads AbortXfer XferID { ID, Result }.</summary>
        internal static bool TryReadAbortXfer(ReadOnlySpan<byte> body, out ulong id, out int result)
        {
            id = 0;
            result = 0;
            var reader = new FieldReader(body);
            if (reader.TryUInt64(out var readId) == false
                || reader.TryInt32(out var readResult) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            id = readId;
            result = readResult;
            return true;
        }

        /// <summary>Reads one SendXferPacket row: the xfer id, encoded packet number and payload bytes.</summary>
        internal static bool TryReadSendXferPacket(ReadOnlySpan<byte> body, out ulong id, out uint packet, out ReadOnlySpan<byte> data)
        {
            id = 0;
            packet = 0;
            data = default;
            var reader = new FieldReader(body);
            if (reader.TryUInt64(out var readId) == false
                || reader.TryUInt32(out var readPacket) == false
                || reader.TryUInt16(out var length) == false
                || body.Length < sizeof(ulong) + sizeof(uint) + sizeof(ushort) + length)
            {
                return false;
            }

            id = readId;
            packet = readPacket;
            data = body.Slice(sizeof(ulong) + sizeof(uint) + sizeof(ushort), length);
            return true;
        }

        /// <summary>Packet numbers carry the last-packet bit above the 28-bit sequence.</summary>
        internal static uint XferPacketNumber(uint encoded)
        {
            return encoded & XferPacketNumberMask;
        }

        internal static bool IsLastXferPacket(uint encoded)
        {
            return (encoded & XferLastPacketFlag) != 0;
        }
    }
}
