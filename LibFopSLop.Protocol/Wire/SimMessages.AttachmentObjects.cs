using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace LibFopSLop.Protocol.Wire
{
    internal readonly record struct SimSceneObject(uint LocalId, uint ParentId, Guid Id, Guid ItemId, bool IsAvatar, Vector3? Position)
    {
        public Vector3? Scale { get; init; }
        public Quaternion? Rotation { get; init; }
        public uint UpdateFlags { get; init; }
        public Guid OwnerId { get; init; }
        public byte? Material { get; init; }
        public byte? ClickAction { get; init; }
        public SimPrimitiveShape? Shape { get; init; }
        public bool ShapeIsPacked { get; init; }
        public ReadOnlyMemory<byte> TextureEntry { get; init; }
        public string? MediaUrl { get; init; }
        public string? Text { get; init; }
        public byte[]? TextColor { get; init; }

        /// <summary>True when this update carried the text field; compressed updates omit it unless FLAGS_TEXT is set.</summary>
        public bool HasText { get; init; }
        public SimExtraParams? ExtraParams { get; init; }
    }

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
                    var compressedUpdateFlags = body.Length >= sizeof(uint) ? BinaryPrimitives.ReadUInt32LittleEndian(body) : 0;
                    if (TryReadField(ref body, 4, 2, out var compressed) == false || ReadCompressedObject(compressed, compressedUpdateFlags, entries) == false)
                    {
                        return false;
                    }

                    continue;
                }

                var header = body;
                if (TryReadField(ref body, 40, 1, out var transform) == false || body.Length < 2 * sizeof(uint))
                {
                    return false;
                }

                var fields = new FieldReader(header);
                if (fields.TryUInt32(out var localId) == false
                    || fields.TryUInt8(out var ignoredState) == false
                    || fields.TryGuid(out var objectId) == false
                    || fields.TryUInt32(out var ignoredCrc) == false
                    || fields.TryUInt8(out var pcode) == false
                    || fields.TryUInt8(out var material) == false
                    || fields.TryUInt8(out var clickAction) == false
                    || fields.TryVector(out var scale) == false)
                {
                    return false;
                }

                var parent = BinaryPrimitives.ReadUInt32LittleEndian(body);
                var updateFlags = BinaryPrimitives.ReadUInt32LittleEndian(body[sizeof(uint)..]);
                const int ParentAndFlagsSize = 2 * sizeof(uint);
                const int PrimitiveShapeSize = 23;
                if (body.Length < ParentAndFlagsSize + PrimitiveShapeSize
                    || TryReadPrimitiveShape(body.Slice(ParentAndFlagsSize, PrimitiveShapeSize), packed: false, out var shape) == false
                    || TrySkipObjectFields(ref body, out var nameValues, out var ownerId, out var sculpted, out var textureEntry, out var mediaUrl, out var extraParams, out var text, out var textColor) == false)
                {
                    return false;
                }

                if (pcode is 9 or 47)
                {
                    var position = transform.Length switch
                    {
                        76 or 140 => FinitePosition(transform[16..]),
                        60 or 124 => FinitePosition(transform),
                        _ => null,
                    };
                    var rotationOffset = transform.Length is 76 or 140 ? 52 : 36;
                    var rotation = transform.Length is 60 or 76 or 124 or 140 ? ReadObjectRotation(transform[rotationOffset..]) : null;
                    entries.Add(new SimSceneObject(localId, parent, objectId,
                        AttachmentItemId(nameValues), pcode == 47, position)
                    {
                        Scale = IsFinitePosition(scale) == true ? scale : null,
                        Rotation = rotation,
                        UpdateFlags = updateFlags,
                        OwnerId = ownerId,
                        Material = material,
                        ClickAction = clickAction,
                        Shape = sculpted == true ? null : shape,
                        TextureEntry = textureEntry.IsEmpty == true ? ReadOnlyMemory<byte>.Empty : textureEntry.ToArray(),
                        MediaUrl = mediaUrl,
                        Text = text,
                        TextColor = textColor.IsEmpty == true ? null : textColor.ToArray(),
                        HasText = true,
                        ExtraParams = extraParams,
                    });
                }
            }

            objects = entries.ToArray();
            return body.IsEmpty;
        }

        private static bool ReadCompressedObject(ReadOnlySpan<byte> body, uint updateFlags, List<SimSceneObject> entries)
        {
            var fields = new FieldReader(body);
            if (fields.TryGuid(out var objectId) == false || fields.TryUInt32(out var localId) == false
                || fields.TryUInt8(out var pcode) == false || fields.TryUInt8(out var ignoredState) == false)
            {
                return false;
            }
            if (pcode != 9)
            {
                return true;
            }
            if (body.Length < 84)
            {
                return false;
            }
            if (fields.TryUInt32(out var ignoredCrc) == false
                || fields.TryUInt8(out var material) == false
                || fields.TryUInt8(out var clickAction) == false)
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

            var item = ReadCompressedObjectDetails(body[parentOffset..], flags, out var shape, out var text, out var textColor);
            entries.Add(new SimSceneObject(localId, parent, objectId, item, false, FinitePosition(body[40..]))
            {
                Scale = FinitePosition(body[28..]),
                Rotation = ReadObjectRotation(body[52..]),
                UpdateFlags = updateFlags,
                OwnerId = ReadGuid(body[68..]),
                Material = material,
                ClickAction = clickAction,
                Shape = shape,
                ShapeIsPacked = shape is not null,
                Text = text,
                TextColor = textColor,
                HasText = (flags & 4) != 0,
            });
            return true;
        }

        private static Vector3? FinitePosition(ReadOnlySpan<byte> bytes)
        {
            var position = ReadVector(bytes);
            return IsFinitePosition(position) ? position : null;
        }

        /// <summary>One ImprovedTerseObjectUpdate row. Velocity, acceleration and angular velocity are in region units per second.</summary>
        internal readonly record struct SimSceneDelta(uint Id, bool IsAvatar, Vector3 Position, Quaternion? Rotation,
            Vector3? Velocity, Vector3? Acceleration, Vector3? AngularVelocity);

        internal static bool TryReadSceneDeltas(ReadOnlySpan<byte> body, ulong region, out SimSceneDelta[] deltas)
        {
            deltas = [];
            if (ReadObjectHeader(ref body, region, out var count) == false)
            {
                return false;
            }

            const int CollisionPlaneSize = 4 * sizeof(float);
            const float VelocityLimit = 128f;
            const float AccelerationLimit = 64f;
            const float AngularVelocityLimit = 64f;
            var rows = new List<SimSceneDelta>(count);
            for (var i = 0; i < count; i++)
            {
                if (TryReadField(ref body, 0, 1, out var transform) == false || TryReadField(ref body, 0, 2, out _) == false
                    || transform.Length < 6 || transform[5] > 1)
                {
                    return false;
                }

                var fields = new FieldReader(transform);
                if (fields.TryUInt32(out var localId) == false
                    || fields.TryUInt8(out var ignoredState) == false
                    || fields.TryBool(out var avatar) == false
                    || (avatar == true && fields.TrySkip(CollisionPlaneSize) == false)
                    || fields.TryVector(out var position) == false)
                {
                    return false;
                }

                // LLViewerObject::unpackUpdate always reads velocity, acceleration, rotation and angular velocity.
                Vector3? velocity = null;
                Vector3? acceleration = null;
                Quaternion? rotation = null;
                Vector3? angularVelocity = null;
                if (TryReadPackedVector(ref fields, VelocityLimit, out var packedVelocity) == true
                    && TryReadPackedVector(ref fields, AccelerationLimit, out var packedAcceleration) == true
                    && fields.TryPackedQuaternion(out var packedRotation) == true
                    && TryReadPackedVector(ref fields, AngularVelocityLimit, out var packedAngularVelocity) == true)
                {
                    velocity = packedVelocity;
                    acceleration = packedAcceleration;
                    rotation = packedRotation;
                    angularVelocity = packedAngularVelocity;
                }

                if (IsFinitePosition(position) == true)
                {
                    rows.Add(new SimSceneDelta(localId, avatar, position, rotation, velocity, acceleration, angularVelocity));
                }
            }

            deltas = rows.ToArray();
            return body.IsEmpty;
        }

        /// <summary>LLQuantize::U16_to_F32: value / 65535 * (upper - lower) + lower.</summary>
        private static float U16ToFloat(ushort value, float lower, float upper)
        {
            return value * (1f / ushort.MaxValue) * (upper - lower) + lower;
        }

        private static bool TryReadPackedVector(ref FieldReader fields, float limit, out Vector3 value)
        {
            value = default;
            if (fields.TryUInt16(out var x) == false || fields.TryUInt16(out var y) == false || fields.TryUInt16(out var z) == false)
            {
                return false;
            }

            value = new Vector3(U16ToFloat(x, -limit, limit), U16ToFloat(y, -limit, limit), U16ToFloat(z, -limit, limit));
            return true;
        }
        private static Guid ReadCompressedObjectDetails(ReadOnlySpan<byte> tail, uint flags, out SimPrimitiveShape? shape,
            out string? text, out byte[]? textColor)
        {
            shape = null;
            text = null;
            textColor = null;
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
            if ((flags & 4) != 0)
            {
                if (TryReadPackedString(ref tail, out var textField) == false || tail.Length < 4)
                {
                    return Guid.Empty;
                }

                var trimmed = Encoding.UTF8.GetString(textField).TrimEnd('\0');
                text = trimmed.Length == 0 ? null : trimmed;
                textColor = tail[..4].ToArray();
                tail = tail[4..];
            }

            if (((flags & 0x200) != 0 && TryReadPackedString(ref tail, out _) == false)
                || ((flags & 8) != 0 && SkipBytes(ref tail, 86) == false)
                || tail.IsEmpty)
            {
                return Guid.Empty;
            }

            var parameters = tail[0];
            tail = tail[1..];
            const ushort SculptParameterType = 0x30;
            var sculpted = false;
            for (var i = 0; i < parameters; i++)
            {
                if (tail.Length < sizeof(ushort))
                {
                    return Guid.Empty;
                }

                var parameterType = BinaryPrimitives.ReadUInt16LittleEndian(tail);
                sculpted |= parameterType == SculptParameterType;
                if (SkipBytes(ref tail, sizeof(ushort)) == false || SkipPackedBinary(ref tail) == false)
                {
                    return Guid.Empty;
                }
            }

            if ((flags & 0x10) != 0 && SkipBytes(ref tail, 25) == false)
            {
                return Guid.Empty;
            }

            var itemId = Guid.Empty;
            if ((flags & 0x100) != 0)
            {
                if (TryReadPackedString(ref tail, out var nameValues) == false)
                {
                    return Guid.Empty;
                }

                itemId = AttachmentItemId(nameValues);
            }

            const int PrimitiveShapeSize = 23;
            if (sculpted == false && tail.Length >= PrimitiveShapeSize)
            {
                TryReadPrimitiveShape(tail[..PrimitiveShapeSize], packed: true, out shape);
            }

            return itemId;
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
            return TrySkipObjectFields(ref body, out nameValues, out _, out _, out _, out _, out _, out _, out _);
        }

        private static bool TrySkipObjectFields(ref ReadOnlySpan<byte> body, out ReadOnlySpan<byte> nameValues, out Guid ownerId)
        {
            return TrySkipObjectFields(ref body, out nameValues, out ownerId, out _, out _, out _, out _, out _, out _);
        }

        private static bool TrySkipObjectFields(ref ReadOnlySpan<byte> body, out ReadOnlySpan<byte> nameValues, out Guid ownerId, out bool sculpted)
        {
            return TrySkipObjectFields(ref body, out nameValues, out ownerId, out sculpted, out _, out _, out _, out _, out _);
        }

        private static bool TrySkipObjectFields(ref ReadOnlySpan<byte> body, out ReadOnlySpan<byte> nameValues, out Guid ownerId, out bool sculpted,
            out ReadOnlySpan<byte> textureEntry, out string? mediaUrl, out SimExtraParams extraParams, out string? text, out ReadOnlySpan<byte> textColor)
        {
            nameValues = default;
            ownerId = Guid.Empty;
            sculpted = false;
            textureEntry = default;
            mediaUrl = null;
            extraParams = new SimExtraParams();
            text = null;
            textColor = default;
            if (TryReadField(ref body, 31, 2, out var textureField) == false
                || TryReadField(ref body, 0, 1, out _) == false
                || TryReadField(ref body, 0, 2, out nameValues) == false
                || TryReadField(ref body, 0, 2, out _) == false
                || TryReadField(ref body, 0, 1, out var textField) == false)
            {
                return false;
            }

            // TextColor is a fixed four-byte LLColor4U with no length prefix.
            if (body.Length < 4)
            {
                return false;
            }

            var textColorField = body[..4];
            body = body[4..];
            if (TryReadField(ref body, 0, 1, out var mediaField) == false
                || TryReadField(ref body, 0, 1, out _) == false
                || TryReadField(ref body, 0, 1, out var extraParameters) == false
                || body.Length < 66)
            {
                return false;
            }

            ownerId = ReadGuid(body[GuidSize..]);
            if (TryReadExtraParams(extraParameters, out extraParams) == false)
            {
                return false;
            }

            sculpted = extraParams.Sculpt is not null;
            textColor = textColorField;
            text = Encoding.UTF8.GetString(textField).TrimEnd('\0');
            if (text.Length == 0)
            {
                text = null;
            }

            textureEntry = textureField;
            mediaUrl = Encoding.UTF8.GetString(mediaField).TrimEnd('\0');
            body = body[66..];
            return true;
        }

        private static bool HasSculptParameters(ReadOnlySpan<byte> parameters)
        {
            const ushort SculptParameterType = 0x30;
            if (parameters.IsEmpty == true)
            {
                return false;
            }

            var reader = new FieldReader(parameters);
            if (reader.TryBlockCount(out var count) == false)
            {
                return true;
            }

            for (var index = 0; index < count; index++)
            {
                if (reader.TryUInt16(out var type) == false
                    || reader.TryUInt32(out var size) == false
                    || size > int.MaxValue
                    || reader.TrySkip((int)size) == false
                    || type == SculptParameterType)
                {
                    return true;
                }
            }

            return reader.Remaining != 0;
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
