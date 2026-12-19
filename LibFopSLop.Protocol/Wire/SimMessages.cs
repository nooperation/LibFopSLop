using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace LibFopSLop.Protocol.Wire
{
    /// <summary>
    /// RegionHandshake (Low 148) entry snapshot. Trailing blocks are optional: a legacy simulator may stop after
    /// RegionInfo, so RegionId, the CPU/colo/product strings and the extended flags stay null when absent.
    /// </summary>
    public sealed record SimRegionHandshake(uint RegionFlags, byte SimAccess, string SimName, Guid SimOwner, bool IsEstateManager, float WaterHeight, float BillableFactor, Guid CacheId)
    {
        public Guid RegionId { get; init; }
        public int? CpuClassId { get; init; }
        public int? CpuRatio { get; init; }
        public string? ColoName { get; init; }
        public string? ProductSku { get; init; }
        public string? ProductName { get; init; }
        public ulong? RegionFlagsExtended { get; init; }
        public ulong? RegionProtocols { get; init; }
        public IReadOnlyList<Guid> TerrainTextureIds { get; init; } = Array.Empty<Guid>();
        public IReadOnlyList<float> TerrainHeightStarts { get; init; } = Array.Empty<float>();
        public IReadOnlyList<float> TerrainHeightRanges { get; init; } = Array.Empty<float>();

        /// <summary>Bit 0 of RegionProtocols is the server-side bake protocol the appearance code needs.</summary>
        public bool SupportsServerBake => RegionProtocols is { } protocols && (protocols & 1) != 0;

        public override string ToString()
        {
            return nameof(SimRegionHandshake);
        }
    }
    public readonly record struct Movement(Guid Agent, Guid Session, ulong RegionHandle, Vector3 Position, Vector3 LookAt);

    public readonly record struct SimChat(string SenderName, Guid SourceId, Guid OwnerId, byte SourceType, byte ChatType, byte Audible, Vector3 Position, string Text);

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
            return HandshakeReply(agent, session, hasCachedObjects: false);
        }

        /// <summary>
        /// Builds RegionHandshakeReply. Bit 0 asks the simulator to probe the persistent object cache and send
        /// ObjectUpdateCached rows; bit 1 reports an empty cache so the simulator skips probing; bit 2 accepts
        /// self AvatarAppearance.
        /// </summary>
        public static byte[] HandshakeReply(Guid agent, Guid session, bool hasCachedObjects)
        {
            var body = AgentBody(agent, session, sizeof(uint));
            var flags = 0x06u;
            if (hasCachedObjects == true)
            {
                // Probe the cache (bit 0) without claiming it is empty (bit 1 stays clear).
                flags = 0x05u;
            }
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(32), flags);
            return body;
        }

        public static byte[] Chat(Guid agent, Guid session, string text, byte kind = 1, int channel = 0)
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
            body[34 + fieldLength] = kind;
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(35 + fieldLength), channel);
            return body;
        }

        public static byte[] Logout(Guid agent, Guid session)
        {
            return AgentBody(agent, session, 0);
        }

        /// <summary>The viewer's default total simulator bandwidth in Kbps.</summary>
        public const int DefaultThrottleKbps = 3000;

        // Channel shares of the 3000 Kbps default in Resend, Land, Wind, Cloud, Task, Texture, Asset order.
        // It is the 1000 Kbps preset extrapolated by four times the 500->1000 delta.
        private static readonly float[] s_defaultThrottleShares = [300, 220, 44, 44, 1006, 1006, 380];

        public static byte[] Throttle(uint code, Guid agent, Guid session)
        {
            return Throttle(code, agent, session, DefaultThrottleKbps);
        }

        /// <summary>
        /// Builds AgentThrottle for a total simulator bandwidth in Kbps by scaling the viewer's default
        /// channel shares, so a configured bandwidth keeps the same relative texture/asset allocation.
        /// </summary>
        public static byte[] Throttle(uint code, Guid agent, Guid session, int totalKbps)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(totalKbps, 1);
            var scale = totalKbps / (float)DefaultThrottleKbps;
            var rates = new float[s_defaultThrottleShares.Length];
            for (var index = 0; index < rates.Length; index++)
            {
                rates[index] = s_defaultThrottleShares[index] * scale;
            }

            return Throttle(code, agent, session, rates);
        }

        /// <summary>Builds AgentThrottle from per-channel rates in Kbps, in the template's fixed channel order.</summary>
        public static byte[] Throttle(uint code, Guid agent, Guid session, IReadOnlyList<float> ratesKbps)
        {
            ArgumentNullException.ThrowIfNull(ratesKbps);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(ratesKbps.Count, byte.MaxValue / sizeof(float));
            var body = AgentBody(agent, session, 9 + ratesKbps.Count * sizeof(float));
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(32), code);
            body[40] = checked((byte)(ratesKbps.Count * sizeof(float)));
            for (var i = 0; i < ratesKbps.Count; i++)
            {
                var value = ratesKbps[i];
                if (float.IsFinite(value) == false || value < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(ratesKbps));
                }

                BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(41 + i * sizeof(float)), value * 1024);
            }

            return body;
        }

        public static byte[] Update(Guid agent, Guid session, Vector3 cameraCenter, Vector3 lookAt)
        {
            return Update(agent, session, cameraCenter, lookAt, 0);
        }

        /// <summary>
        /// AgentUpdate: cameraCenter is the region-local camera position (the viewer's third-person camera,
        /// not the avatar body), lookAt the camera-at axis; left/up are derived from them. The head rotation
        /// defaults to the body yaw; mouselook passes the camera basis so head-attached objects aim with the
        /// view (LLAgent::getHeadRotation, llagent.cpp:3270).
        /// </summary>
        public static byte[] Update(Guid agent, Guid session, Vector3 cameraCenter, Vector3 lookAt, uint controls, byte state = 0, byte flags = 0, float far = 256f, Quaternion? headRotation = null)
        {
            if (float.IsFinite(far) == false || far <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(far), far, "A positive draw distance is required.");
            }

            var forward = NormalizeOrDefault(lookAt, Vector3.UnitX);
            var left = NormalizeOrDefault(Vector3.Cross(Vector3.UnitZ, forward), Vector3.UnitY);
            var up = Vector3.Cross(forward, left);
            var yaw = MathF.Atan2(-left.X, left.Y);
            var packedYaw = MathF.Sin(yaw / 2);

            var body = AgentBody(agent, session, 82);
            // LLQuaternion sends XYZ only; W is reconstructed as the nonnegative root.
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(40), packedYaw);
            if (headRotation is { } head)
            {
                var normalized = Quaternion.Normalize(head);
                if (normalized.W < 0)
                {
                    normalized = Quaternion.Negate(normalized);
                }

                BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(44), normalized.X);
                BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(48), normalized.Y);
                BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(52), normalized.Z);
            }
            else
            {
                BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(52), packedYaw);
            }

            WriteVector(body.AsSpan(57), cameraCenter);
            WriteVector(body.AsSpan(69), forward);
            WriteVector(body.AsSpan(81), left);
            WriteVector(body.AsSpan(93), up);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(105), far);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(109), controls);
            body[56] = state;
            body[113] = flags;
            return body;
        }

        public static bool TryReadHandshake(ReadOnlySpan<byte> body)
        {
            return TryReadHandshake(body, out SimRegionHandshake _);
        }

        public static bool TryReadHandshake(ReadOnlySpan<byte> body, out bool supportsServerBake)
        {
            var ok = TryReadHandshake(body, out SimRegionHandshake handshake);
            supportsServerBake = ok && handshake.SupportsServerBake;
            return ok;
        }

        public static bool TryReadHandshake(ReadOnlySpan<byte> body, out bool supportsServerBake, out string regionName)
        {
            var ok = TryReadHandshake(body, out SimRegionHandshake handshake);
            supportsServerBake = ok && handshake.SupportsServerBake;
            regionName = ok ? handshake.SimName : string.Empty;
            return ok;
        }

        public static bool TryReadHandshake(ReadOnlySpan<byte> body, out bool supportsServerBake, out string regionName, out ulong regionFlags)
        {
            var ok = TryReadHandshake(body, out SimRegionHandshake handshake);
            supportsServerBake = ok && handshake.SupportsServerBake;
            regionName = ok ? handshake.SimName : string.Empty;
            regionFlags = ok ? handshake.RegionFlagsExtended ?? handshake.RegionFlags : 0;
            return ok;
        }

        /// <summary>
        /// Reads the handshake and the RegionInfo2 region UUID, which RegionHandleRequest needs. Older simulators may stop
        /// before the block, in which case the id stays empty.
        /// </summary>
        public static bool TryReadHandshake(ReadOnlySpan<byte> body, out bool supportsServerBake, out string regionName, out ulong regionFlags, out Guid regionId)
        {
            var ok = TryReadHandshake(body, out SimRegionHandshake handshake);
            supportsServerBake = ok && handshake.SupportsServerBake;
            regionName = ok ? handshake.SimName : string.Empty;
            regionFlags = ok ? handshake.RegionFlagsExtended ?? handshake.RegionFlags : 0;
            regionId = ok ? handshake.RegionId : Guid.Empty;
            return ok;
        }

        /// <summary>
        /// RegionHandshake (Low 148): the region's full entry snapshot. Trailing blocks are optional, so a simulator that
        /// stops early still parses; the estate-manager flag, sim owner, colo and product strings are the observable fields
        /// the viewer keeps from this message (llviewerregion.cpp).
        /// </summary>
        public static bool TryReadHandshake(ReadOnlySpan<byte> body, out SimRegionHandshake handshake)
        {
            handshake = null!;
            var reader = new FieldReader(body);
            if (reader.TryUInt32(out var regionFlags) == false
                || reader.TryUInt8(out var simAccess) == false
                || reader.TryString8(out var simName) == false
                || reader.TryGuid(out var simOwner) == false
                || reader.TryBool(out var isEstateManager) == false
                || reader.TryFloat32(out var waterHeight) == false
                || reader.TryFloat32(out var billableFactor) == false
                || reader.TryGuid(out var cacheId) == false)
            {
                return false;
            }

            const int TerrainTextureCount = 8;
            var terrainTextures = new Guid[TerrainTextureCount];
            for (var index = 0; index < TerrainTextureCount; index++)
            {
                if (reader.TryGuid(out terrainTextures[index]) == false)
                {
                    return false;
                }
            }

            const int TerrainHeightCount = 8;
            var terrainHeights = new float[TerrainHeightCount];
            for (var index = 0; index < TerrainHeightCount; index++)
            {
                if (reader.TryFloat32(out terrainHeights[index]) == false)
                {
                    return false;
                }
            }

            var snapshot = new SimRegionHandshake(regionFlags, simAccess, simName, simOwner, isEstateManager, waterHeight, billableFactor, cacheId)
            {
                TerrainTextureIds = Array.AsReadOnly(terrainTextures),
                TerrainHeightStarts = Array.AsReadOnly(terrainHeights[..4]),
                TerrainHeightRanges = Array.AsReadOnly(terrainHeights[4..]),
            };
            // The template reader permits missing trailing blocks for older simulators.
            if (reader.AtEnd == false)
            {
                if (reader.TryGuid(out var regionId) == false)
                {
                    return false;
                }

                snapshot = snapshot with { RegionId = regionId };
            }

            if (reader.AtEnd == false)
            {
                if (reader.TryInt32(out var cpuClassId) == false
                    || reader.TryInt32(out var cpuRatio) == false
                    || reader.TryString8(out var coloName) == false
                    || reader.TryString8(out var productSku) == false
                    || reader.TryString8(out var productName) == false)
                {
                    return false;
                }

                snapshot = snapshot with
                {
                    CpuClassId = cpuClassId,
                    CpuRatio = cpuRatio,
                    ColoName = coloName,
                    ProductSku = productSku,
                    ProductName = productName,
                };
            }

            if (reader.AtEnd == false)
            {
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
                        snapshot = snapshot with { RegionFlagsExtended = extendedFlags, RegionProtocols = protocols };
                    }
                }
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            handshake = snapshot;
            return true;
        }
        public static bool TryReadMovement(ReadOnlySpan<byte> body, out Movement movement)
        {
            movement = default;
            if (body.Length < 70 || BinaryPrimitives.ReadUInt16LittleEndian(body[68..]) != body.Length - 70)
            {
                return false;
            }

            movement = new Movement(ReadGuid(body), ReadGuid(body[16..]), BinaryPrimitives.ReadUInt64LittleEndian(body[56..]), ReadVector(body[32..]), ReadVector(body[44..]));
            return IsFinitePosition(movement.Position) && IsFinitePosition(movement.LookAt);
        }

        /// <summary>
        /// AgentMovementComplete SimData.ChannelVersion (Variable 2 after the 68-byte AgentData and Data blocks), the
        /// string the official viewer keeps as gLastVersionChannel (llviewermessage.cpp:2993) and shows as the region
        /// version. Null when the body is malformed or the field is empty.
        /// </summary>
        public static string? ReadMovementChannelVersion(ReadOnlySpan<byte> body)
        {
            if (body.Length < 70 || BinaryPrimitives.ReadUInt16LittleEndian(body[68..]) != body.Length - 70 || body.Length == 70)
            {
                return null;
            }

            var version = ReadString(body[70..]);
            return version.Length == 0 ? null : version;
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

            chat = new SimChat(ReadString(name), ReadGuid(fields), ReadGuid(fields[16..]), fields[32], fields[33], fields[34], ReadVector(fields[35..]), ReadString(text));
            return true;
        }

        public static bool IsLogoutReply(ReadOnlySpan<byte> body, Guid agent, Guid session)
        {
            return TryReadLogoutReply(body, out var replyAgent, out var replySession, out _)
                && replyAgent == agent
                && replySession == session;
        }

        internal static bool TryReadLogoutReply(ReadOnlySpan<byte> body, out Guid agent, out Guid session, out Guid[] itemIds)
        {
            agent = Guid.Empty;
            session = Guid.Empty;
            itemIds = [];
            if (body.Length < 33 || body.Length != 33 + body[32] * GuidSize)
            {
                return false;
            }

            var count = body[32];
            var items = new Guid[count];
            for (var index = 0; index < count; index++)
            {
                items[index] = ReadGuid(body[(33 + index * GuidSize)..]);
            }

            agent = ReadGuid(body);
            session = ReadGuid(body[16..]);
            itemIds = items;
            return true;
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
            return new Vector3(BinaryPrimitives.ReadSingleLittleEndian(source), BinaryPrimitives.ReadSingleLittleEndian(source[4..]), BinaryPrimitives.ReadSingleLittleEndian(source[8..]));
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
