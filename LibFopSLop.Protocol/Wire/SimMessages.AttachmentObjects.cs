using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace LibFopSLop.Protocol.Wire
{
    internal readonly record struct SimSceneObject(uint LocalId, uint ParentId, Guid Id, Guid ItemId, bool IsAvatar, Vector3? Position);

    public static partial class SimMessages
    {
        internal static byte[] DetachObject(Guid agent, Guid session, uint localId)
        {
            var body = AgentBody(agent, session, BlockCountSize + sizeof(uint));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(1); // ObjectData
            writer.UInt32(localId);
            return body;
        }

        internal static bool TryReadSceneObjects(Packet packet, ulong region, out SimSceneObject[] objects)
        {
            objects = [];
            ReadOnlySpan<byte> body = packet.Body;
            if (ReadObjectHeader(ref body, region, out var count) == false)
            {
                return false;
            }

            var entries = new List<SimSceneObject>(count);
            for (var i = 0; i < count; i++)
            {
                if (packet.Message == MessageId.ObjectUpdateCompressed)
                {
                    if (TryReadField(ref body, 4, 2, out var compressed) == false || ReadCompressedObject(compressed, entries) == false)
                    {
                        return false;
                    }

                    continue;
                }

                var header = body;
                if (TryReadField(ref body, 40, 1, out var transform) == false || body.Length < 4)
                {
                    return false;
                }

                var parent = BinaryPrimitives.ReadUInt32LittleEndian(body);
                if (TrySkipObjectFields(ref body, out var nameValues) == false)
                {
                    return false;
                }

                if (header[25] is 9 or 47)
                {
                    var position = transform.Length switch
                    {
                        76 or 140 => FinitePosition(transform[16..]),
                        60 or 124 => FinitePosition(transform),
                        _ => null,
                    };
                    entries.Add(new SimSceneObject(BinaryPrimitives.ReadUInt32LittleEndian(header), parent, ReadGuid(header[5..]),
                        AttachmentItemId(nameValues), header[25] == 47, position));
                }
            }

            objects = entries.ToArray();
            return body.IsEmpty;
        }

        private static bool ReadCompressedObject(ReadOnlySpan<byte> body, List<SimSceneObject> entries)
        {
            if (body.Length < 22)
            {
                return false;
            }
            if (body[20] != 9)
            {
                return true;
            }
            if (body.Length < 84)
            {
                return false;
            }

            var flags = BinaryPrimitives.ReadUInt32LittleEndian(body[64..]);
            var parentOffset = (flags & 0x80) != 0 ? 96 : 84;
            var parent = 0u;
            if ((flags & 0x20) != 0)
            {
                if (body.Length < parentOffset + 4)
                {
                    return false;
                }

                parent = BinaryPrimitives.ReadUInt32LittleEndian(body[parentOffset..]);
                parentOffset += 4;
            }

            if (body.Length < parentOffset)
            {
                return false;
            }

            var item = (flags & 0x100) != 0 ? ReadCompressedAttachmentItem(body[parentOffset..], flags) : Guid.Empty;
            entries.Add(new SimSceneObject(BinaryPrimitives.ReadUInt32LittleEndian(body[16..]), parent, ReadGuid(body), item, false, FinitePosition(body[40..])));
            return true;
        }

        private static Vector3? FinitePosition(ReadOnlySpan<byte> bytes)
        {
            var position = ReadVector(bytes);
            return IsFinitePosition(position) ? position : null;
        }

        internal static bool TryReadSceneDeltas(ReadOnlySpan<byte> body, ulong region, out (uint Id, bool IsAvatar, Vector3 Position)[] deltas)
        {
            deltas = [];
            if (ReadObjectHeader(ref body, region, out var count) == false)
            {
                return false;
            }

            var rows = new List<(uint, bool, Vector3)>(count);
            for (var i = 0; i < count; i++)
            {
                if (TryReadField(ref body, 0, 1, out var transform) == false || TryReadField(ref body, 0, 2, out _) == false
                    || transform.Length < 6 || transform[5] > 1)
                {
                    return false;
                }

                var avatar = transform[5] == 1;
                var offset = avatar ? 22 : 6;
                if (transform.Length < offset + 12)
                {
                    return false;
                }

                if (FinitePosition(transform[offset..]) is { } position)
                {
                    rows.Add((BinaryPrimitives.ReadUInt32LittleEndian(transform), avatar, position));
                }
            }

            deltas = rows.ToArray();
            return body.IsEmpty;
        }

        private static Guid ReadCompressedAttachmentItem(ReadOnlySpan<byte> tail, uint flags)
        {
            if ((flags & 2) != 0)
            {
                if (SkipBytes(ref tail, 1) == false)
                {
                    return Guid.Empty;
                }
            }
            else if ((flags & 1) != 0 && SkipPackedBinary(ref tail) == false)
            {
                return Guid.Empty;
            }

            // Hover text and RGBA, media URL, then legacy particle data.
            if (((flags & 4) != 0 && (TryReadPackedString(ref tail, out _) == false || SkipBytes(ref tail, 4) == false))
                || ((flags & 0x200) != 0 && TryReadPackedString(ref tail, out _) == false)
                || ((flags & 8) != 0 && SkipBytes(ref tail, 86) == false)
                || tail.IsEmpty)
            {
                return Guid.Empty;
            }

            var parameters = tail[0];
            tail = tail[1..];
            for (var i = 0; i < parameters; i++)
            {
                if (SkipBytes(ref tail, 2) == false || SkipPackedBinary(ref tail) == false)
                {
                    return Guid.Empty;
                }
            }

            if ((flags & 0x10) != 0 && SkipBytes(ref tail, 25) == false)
            {
                return Guid.Empty;
            }

            return TryReadPackedString(ref tail, out var nameValues) ? AttachmentItemId(nameValues) : Guid.Empty;
        }

        private static bool TryReadPackedString(ref ReadOnlySpan<byte> tail, out ReadOnlySpan<byte> text)
        {
            var end = tail.IndexOf((byte)0);
            if (end < 0)
            {
                text = default;
                return false;
            }

            text = tail[..end];
            tail = tail[(end + 1)..];
            return true;
        }

        private static bool SkipPackedBinary(ref ReadOnlySpan<byte> tail)
        {
            if (tail.Length < 4)
            {
                return false;
            }

            var length = BinaryPrimitives.ReadInt32LittleEndian(tail);
            tail = tail[4..];
            return SkipBytes(ref tail, length);
        }

        private static bool SkipBytes(ref ReadOnlySpan<byte> tail, int length)
        {
            if (length < 0 || length > tail.Length)
            {
                return false;
            }

            tail = tail[length..];
            return true;
        }

        private static bool TrySkipObjectFields(ref ReadOnlySpan<byte> body, out ReadOnlySpan<byte> nameValues)
        {
            nameValues = default;
            if (TryReadField(ref body, 31, 2, out _) == false
                || TryReadField(ref body, 0, 1, out _) == false
                || TryReadField(ref body, 0, 2, out nameValues) == false
                || TryReadField(ref body, 0, 2, out _) == false
                || TryReadField(ref body, 0, 1, out _) == false
                || TryReadField(ref body, 4, 1, out _) == false
                || TryReadField(ref body, 0, 1, out _) == false
                || TryReadField(ref body, 0, 1, out _) == false
                || body.Length < 66)
            {
                return false;
            }

            body = body[66..];
            return true;
        }

        private static Guid AttachmentItemId(ReadOnlySpan<byte> nameValues)
        {
            if (nameValues.IndexOf("AttachItemID "u8) < 0)
            {
                return Guid.Empty;
            }

            var text = Encoding.ASCII.GetString(nameValues).TrimEnd('\0');
            foreach (var line in text.Split('\n'))
            {
                var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (fields is ["AttachItemID", "STRING", _, _, var value] && Guid.TryParseExact(value, "D", out var itemId))
                {
                    return itemId;
                }
            }

            return Guid.Empty;
        }
    }
}
