using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace LibFopSLop.Protocol.Wire
{
    public readonly record struct Movement(Guid Agent, Guid Session, ulong RegionHandle, Vector3 Position, Vector3 LookAt);

    public readonly record struct SimChat(
        string SenderName,
        Guid SourceId,
        Guid OwnerId,
        byte SourceType,
        byte ChatType,
        byte Audible,
        string Text);

    public static partial class SimMessages
    {
        public const int MaxChatUtf8Bytes = 1023;

        private const int GuidSize = 16;
        private const int AgentDataSize = 2 * GuidSize;

        public static byte[] UseCircuit(uint code, Guid agent, Guid session)
        {
            var body = new byte[sizeof(uint) + AgentDataSize];
            BinaryPrimitives.WriteUInt32LittleEndian(body, code);
            WriteGuid(body.AsSpan(4), session);
            WriteGuid(body.AsSpan(20), agent);
            return body;
        }

        public static byte[] MovementRequest(uint code, Guid agent, Guid session)
        {
            var body = AgentBody(agent, session, sizeof(uint));
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(32), code);
            return body;
        }

        public static byte[] HandshakeReply(Guid agent, Guid session)
        {
            var body = AgentBody(agent, session, sizeof(uint));
            // Empty object cache (bit 1); accept self AvatarAppearance (bit 2).
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(32), 0x06);
            return body;
        }

        public static byte[] Chat(Guid agent, Guid session, string text, byte kind = 1)
        {
            ArgumentNullException.ThrowIfNull(text);
            if (text.Contains('\0'))
            {
                throw new ArgumentException("Chat text cannot contain a NUL character.", nameof(text));
            }

            var utf8Length = Encoding.UTF8.GetByteCount(text);
            if (utf8Length > MaxChatUtf8Bytes)
            {
                throw new ArgumentOutOfRangeException(nameof(text), "Chat text exceeds the UTF-8 byte limit.");
            }

            var fieldLength = utf8Length == 0 ? 0 : utf8Length + 1;
            var body = AgentBody(agent, session, sizeof(ushort) + fieldLength + sizeof(byte) + sizeof(int));
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(32), (ushort)fieldLength);
            Encoding.UTF8.GetBytes(text.AsSpan(), body.AsSpan(34, utf8Length));
            body[34 + fieldLength] = kind; // Public channel is zero.
            return body;
        }

        public static byte[] Logout(Guid agent, Guid session)
        {
            return AgentBody(agent, session, 0);
        }

        public static byte[] Throttle(uint code, Guid agent, Guid session)
        {
            // Viewer 50 Kbps preset in Resend, Land, Wind, Cloud, Task, Texture, Asset order.
            ReadOnlySpan<float> rates = [5, 10, 3, 3, 10, 10, 9];
            var body = AgentBody(agent, session, 9 + rates.Length * sizeof(float));
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(32), code);
            body[40] = (byte)(rates.Length * sizeof(float));
            for (var i = 0; i < rates.Length; i++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(41 + i * sizeof(float)), rates[i] * 1024);
            }

            return body;
        }

        public static byte[] Update(Guid agent, Guid session, Vector3 position, Vector3 lookAt)
        {
            return Update(agent, session, position, lookAt, 0);
        }

        public static byte[] Update(Guid agent, Guid session, Vector3 position, Vector3 lookAt, uint controls)
        {
            var forward = NormalizeOrDefault(lookAt, Vector3.UnitX);
            var left = NormalizeOrDefault(Vector3.Cross(Vector3.UnitZ, forward), Vector3.UnitY);
            var up = Vector3.Cross(forward, left);
            var yaw = MathF.Atan2(-left.X, left.Y);
            var packedYaw = MathF.Sin(yaw / 2);

            var body = AgentBody(agent, session, 82);
            // LLQuaternion sends XYZ only; W is reconstructed as the nonnegative root.
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(40), packedYaw);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(52), packedYaw);
            WriteVector(body.AsSpan(57), position);
            WriteVector(body.AsSpan(69), forward);
            WriteVector(body.AsSpan(81), left);
            WriteVector(body.AsSpan(93), up);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(105), 64f);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(109), controls);
            return body;
        }

        public static bool TryReadHandshake(ReadOnlySpan<byte> body)
        {
            return TryReadHandshake(body, out _);
        }

        public static bool TryReadHandshake(ReadOnlySpan<byte> body, out bool supportsServerBake)
        {
            return TryReadHandshake(body, out supportsServerBake, out _);
        }

        public static bool TryReadHandshake(ReadOnlySpan<byte> body, out bool supportsServerBake, out string regionName)
        {
            return TryReadHandshake(body, out supportsServerBake, out regionName, out _);
        }

        public static bool TryReadHandshake(ReadOnlySpan<byte> body, out bool supportsServerBake, out string regionName,
            out ulong regionFlags)
        {
            return TryReadHandshake(body, out supportsServerBake, out regionName, out regionFlags, out _);
        }

        /// <summary>
        /// Reads the handshake and the RegionInfo2 region UUID, which RegionHandleRequest needs. Older simulators may stop
        /// before the block, in which case the id stays empty.
        /// </summary>
        public static bool TryReadHandshake(ReadOnlySpan<byte> body, out bool supportsServerBake, out string regionName,
            out ulong regionFlags, out Guid regionId)
        {
            supportsServerBake = false;
            regionName = string.Empty;
            regionFlags = 0;
            regionId = Guid.Empty;
            var reader = new FieldReader(body);
            if (reader.TryUInt32(out var legacyRegionFlags) == false
                || reader.TryUInt8(out var ignoredSimAccess) == false
                || reader.TryString8(out var name) == false
                || reader.TryGuid(out var ignoredSimOwner) == false
                || reader.TryBool(out var ignoredIsEstateManager) == false
                || reader.TryFloat32(out var ignoredWaterHeight) == false
                || reader.TryFloat32(out var ignoredBillableFactor) == false
                || reader.TryGuid(out var ignoredCacheId) == false)
            {
                return false;
            }

            const int TerrainTextureCount = 8;
            for (var index = 0; index < TerrainTextureCount; index++)
            {
                if (reader.TryGuid(out var ignoredTerrainTexture) == false)
                {
                    return false;
                }
            }

            const int TerrainHeightCount = 8;
            for (var index = 0; index < TerrainHeightCount; index++)
            {
                if (reader.TryFloat32(out var ignoredTerrainHeight) == false)
                {
                    return false;
                }
            }

            regionName = name;
            regionFlags = legacyRegionFlags;
            // The template reader permits missing trailing blocks for older simulators.
            if (reader.AtEnd == true)
            {
                return true;
            }
            if (reader.TryGuid(out var readRegionId) == false)
            {
                return false;
            }

            regionId = readRegionId;

            if (reader.AtEnd == true)
            {
                return true;
            }
            if (reader.TryInt32(out var ignoredCpuClassId) == false
                || reader.TryInt32(out var ignoredCpuRatio) == false
                || reader.TryString8(out var ignoredColoName) == false
                || reader.TryString8(out var ignoredProductSku) == false
                || reader.TryString8(out var ignoredProductName) == false)
            {
                return false;
            }

            if (reader.AtEnd == true)
            {
                return true;
            }
            if (reader.TryBlockCount(out var regionInfo4Count) == false || reader.Remaining != regionInfo4Count * 2 * sizeof(ulong))
            {
                return false;
            }

            for (var index = 0; index < regionInfo4Count; index++)
            {
                if (reader.TryUInt64(out var extendedFlags) == false || reader.TryUInt64(out var protocols) == false)
                {
                    return false;
                }

                if (index == 0)
                {
                    regionFlags = extendedFlags;
                    supportsServerBake = (protocols & 1) != 0;
                }
            }

            return true;
        }

        public static bool TryReadMovement(ReadOnlySpan<byte> body, out Movement movement)
        {
            movement = default;
            if (body.Length < 70 || BinaryPrimitives.ReadUInt16LittleEndian(body[68..]) != body.Length - 70)
            {
                return false;
            }

            movement = new Movement(
                ReadGuid(body),
                ReadGuid(body[16..]),
                BinaryPrimitives.ReadUInt64LittleEndian(body[56..]),
                ReadVector(body[32..]),
                ReadVector(body[44..]));
            return IsFinitePosition(movement.Position) && IsFinitePosition(movement.LookAt);
        }

        public static bool TryReadChat(ReadOnlySpan<byte> body, out SimChat chat)
        {
            chat = default;
            if (!TryReadField(ref body, 0, 1, out var name))
            {
                return false;
            }

            var fields = body;
            if (!TryReadField(ref body, 47, 2, out var text) || !body.IsEmpty)
            {
                return false;
            }

            chat = new SimChat(
                ReadString(name),
                ReadGuid(fields),
                ReadGuid(fields[16..]),
                fields[32],
                fields[33],
                fields[34],
                ReadString(text));
            return true;
        }

        public static bool IsLogoutReply(ReadOnlySpan<byte> body, Guid agent, Guid session)
        {
            return body.Length >= 33 && body.Length == 33 + body[32] * GuidSize && ReadGuid(body) == agent && ReadGuid(body[16..]) == session;
        }

        private static bool TryReadField(ref ReadOnlySpan<byte> body, int skip, int prefixSize, out ReadOnlySpan<byte> field)
        {
            field = default;
            var start = skip + prefixSize;
            if (body.Length < start)
            {
                return false;
            }

            int length = prefixSize == 1 ? body[skip] : BinaryPrimitives.ReadUInt16LittleEndian(body[skip..]);
            if (length > body.Length - start)
            {
                return false;
            }

            field = body.Slice(start, length);
            body = body[(start + length)..];
            return true;
        }

        private static byte[] AgentBody(Guid agent, Guid session, int extraBytes)
        {
            var body = new byte[AgentDataSize + extraBytes];
            WriteGuid(body, agent);
            WriteGuid(body.AsSpan(GuidSize), session);
            return body;
        }

        private static void WriteGuid(Span<byte> destination, Guid guid)
        {
            guid.TryWriteBytes(destination, bigEndian: true, out _);
        }

        private static Guid ReadGuid(ReadOnlySpan<byte> source)
        {
            return new Guid(source[..GuidSize], bigEndian: true);
        }

        private static string ReadString(ReadOnlySpan<byte> field)
        {
            var terminator = field.IndexOf((byte)0);
            return Encoding.UTF8.GetString(terminator < 0 ? field : field[..terminator]);
        }

        private static void WriteVector(Span<byte> destination, Vector3 value)
        {
            BinaryPrimitives.WriteSingleLittleEndian(destination, value.X);
            BinaryPrimitives.WriteSingleLittleEndian(destination[4..], value.Y);
            BinaryPrimitives.WriteSingleLittleEndian(destination[8..], value.Z);
        }

        private static Vector3 ReadVector(ReadOnlySpan<byte> source)
        {
            return new Vector3(
                BinaryPrimitives.ReadSingleLittleEndian(source),
                BinaryPrimitives.ReadSingleLittleEndian(source[4..]),
                BinaryPrimitives.ReadSingleLittleEndian(source[8..]));
        }

        private static Vector3 NormalizeOrDefault(Vector3 value, Vector3 fallback)
        {
            var length = value.Length();
            if (length <= 0 || !float.IsFinite(length))
            {
                return fallback;
            }

            return value / length;
        }
    }
}
