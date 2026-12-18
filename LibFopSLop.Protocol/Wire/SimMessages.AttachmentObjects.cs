using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace LibFopSLop.Protocol.Wire
{
    internal readonly record struct SimSceneObject(uint LocalId, uint ParentId, Guid Id, Guid ItemId, bool IsAvatar, Vector3? Position)
    {
        public Vector3? Scale { get; init; }
        public Quaternion? Rotation { get; init; }

        /// <summary>An avatar's CollisionPlane from the 76/140/48-byte ObjectData (llviewerobject.cpp:1383-1391).</summary>
        public Vector4? FootPlane { get; init; }
        public uint UpdateFlags { get; init; }
        public Guid OwnerId { get; init; }
        public byte? Material { get; init; }
        public byte? ClickAction { get; init; }
        public SimPrimitiveShape? Shape { get; init; }
        public bool ShapeIsPacked { get; init; }
        public ReadOnlyMemory<byte> TextureEntry { get; init; }

        /// <summary>The 16-byte TextureAnim block from a full update; empty when absent or cleared.</summary>
        public ReadOnlyMemory<byte> TextureAnimation { get; init; }

        /// <summary>True for a full update, which replaces the animation; compressed/terse rows preserve it.</summary>
        public bool HasTextureAnimation { get; init; }

        public string? MediaUrl { get; init; }

        /// <summary>True when the row carried MediaURL; a compressed update without the flag clears the URL.</summary>
        public bool HasMediaUrl { get; init; }
        public string? Text { get; init; }
        public byte[]? TextColor { get; init; }

        /// <summary>True when this update carried the text field; compressed updates omit it unless FLAGS_TEXT is set.</summary>
        public bool HasText { get; init; }
        public SimExtraParams? ExtraParams { get; init; }

        /// <summary>The object's packed particle source, null when the row has none or it failed to decode.</summary>
        public SimParticleSystem? ParticleSystem { get; init; }

        /// <summary>True when the row replaces the object's particle source; a compressed row without the particle flag preserves it.</summary>
        public bool HasParticleSystem { get; init; }

        public Vector3? Velocity { get; init; }
        public Vector3? Acceleration { get; init; }
        public Vector3? AngularVelocity { get; init; }

        /// <summary>The ObjectUpdate State byte; the viewer stores it as the attachment state.</summary>
        public byte? AttachmentState { get; init; }

        /// <summary>All name-value pairs from the update, null when the row carried no replacement list.</summary>
        public IReadOnlyDictionary<string, string>? NameValues { get; init; }

        /// <summary>Names in <see cref="NameValues"/> whose class is read-only; NameValuePair may not replace them.</summary>
        public IReadOnlyCollection<string>? ReadOnlyNameValues { get; init; }

        /// <summary>The object's CRC from a full or compressed update, used to probe ObjectUpdateCached rows.</summary>
        public uint Crc { get; init; }

        /// <summary>The update's PCode byte; 9 is a primitive and 47 an avatar, other values are legacy objects.</summary>
        public byte? Pcode { get; init; }

        /// <summary>
        /// Opaque generic Data field: genome bytes for trees (pcodes 255/111), otherwise the first byte is the
        /// linkset prim count on roots when present (llviewerobject.cpp:1466-1509, 1825-1845).
        /// </summary>
        public ReadOnlyMemory<byte> GenericData { get; init; }

        /// <summary>True when the row carried the attached-sound block; full updates always do, compressed only with flag 0x10.</summary>
        public bool HasAttachedSound { get; init; }
        public Guid SoundId { get; init; }

        /// <summary>Gain and radius in the wire units the viewer stores on the object.</summary>
        public float SoundGain { get; init; }
        public byte SoundFlags { get; init; }
        public float SoundRadius { get; init; }
    }

    public static partial class SimMessages
    {
        internal static byte[] DetachObject(Guid agent, Guid session, uint localId)
        {
            return DetachObject(agent, session, [localId]);
        }

        /// <summary>ObjectDetach packs one ObjectData row per attachment root (llagentwearables.cpp:1414-1432).</summary>
        internal static byte[] DetachObject(Guid agent, Guid session, IReadOnlyList<uint> localIds)
        {
            ArgumentNullException.ThrowIfNull(localIds);
            if (localIds.Count is 0 or > byte.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(localIds), "ObjectDetach requires 1-255 local ids.");
            }

            var body = AgentBody(agent, session, BlockCountSize + sizeof(uint) * localIds.Count);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(checked((byte)localIds.Count)); // ObjectData
            foreach (var localId in localIds)
            {
                writer.UInt32(localId);
            }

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
                    || fields.TryUInt8(out var state) == false
                    || fields.TryGuid(out var objectId) == false
                    || fields.TryUInt32(out var crc) == false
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
                    || TrySkipObjectFields(
                        ref body,
                        out var nameValues,
                        out var ownerId,
                        out _,
                        out var textureEntry,
                        out var textureAnimation,
                        out var mediaUrl,
                        out var particleSystem,
                        out var extraParams,
                        out var text,
                        out var textColor,
                        out var genericData,
                        out var soundId,
                        out var soundGain,
                        out var soundFlags,
                        out var soundRadius) == false)
                {
                    return false;
                }

                // The viewer creates an object for every pcode, including trees and grass; only the OBJECTDATA
                // motion blob is decoded by length and may be absent for those legacy shapes.
                var motionOffset = transform.Length is 76 or 140 or 48 ? 16 : 0;
                var hasFullMotion = transform.Length is 60 or 76 or 124 or 140 && transform.Length >= motionOffset + 60;
                Vector3? position;
                Vector3? velocity;
                Vector3? acceleration;
                Quaternion? rotation;
                Vector3? angularVelocity;
                if (transform.Length is 48 or 32 or 16)
                {
                    // 16-bit (32, or 48 with the avatar foot plane) and 8-bit (16) quantized full updates. The
                    // current viewer only warns about them; Second Life never sends them, but other grids may.
                    ReadQuantizedMotion(transform[motionOffset..], wide: transform.Length != 16,
                        out position, out velocity, out acceleration, out rotation, out angularVelocity);
                }
                else
                {
                    position = hasFullMotion ? FinitePosition(transform[motionOffset..]) : null;
                    velocity = hasFullMotion ? FiniteVector(transform[(motionOffset + 12)..]) : null;
                    acceleration = hasFullMotion ? FiniteVector(transform[(motionOffset + 24)..]) : null;
                    rotation = hasFullMotion ? ReadObjectRotation(transform[(motionOffset + 36)..]) : null;
                    angularVelocity = hasFullMotion ? FiniteVector(transform[(motionOffset + 48)..]) : null;
                }
                entries.Add(new SimSceneObject(localId, parent, objectId, AttachmentItemId(nameValues), pcode == 47, position)
                {
                    Scale = IsFinitePosition(scale) == true ? scale : null,
                    Rotation = rotation,
                    Velocity = velocity,
                    Acceleration = acceleration,
                    AngularVelocity = angularVelocity,
                    FootPlane = pcode == 47 && motionOffset == 16 ? ReadFootPlane(transform[..16]) : null,
                    AttachmentState = state,
                    NameValues = ParseNameValueList(nameValues, out var fullReadOnly),
                    ReadOnlyNameValues = fullReadOnly,
                    Crc = crc,
                    UpdateFlags = updateFlags,
                    OwnerId = ownerId,
                    Material = material,
                    ClickAction = clickAction,
                    Pcode = pcode,
                    // The volume parameters are needed for sculpted prims too: the viewer unpacks the
                    // shape block before applying the sculpt extra parameter (llvovolume.cpp:424), and
                    // the path/profile curves drive the sculpted surface's UV layout and face slots.
                    Shape = shape,
                    TextureEntry = textureEntry.IsEmpty == true ? ReadOnlyMemory<byte>.Empty : textureEntry.ToArray(),
                    TextureAnimation = textureAnimation.IsEmpty == true ? ReadOnlyMemory<byte>.Empty : textureAnimation.ToArray(),
                    HasTextureAnimation = true,
                    MediaUrl = mediaUrl,
                    HasMediaUrl = true,
                    Text = text,
                    TextColor = textColor.IsEmpty == true ? null : InvertTextColorAlpha(textColor),
                    HasText = true,
                    ExtraParams = extraParams,
                    ParticleSystem = particleSystem,
                    HasParticleSystem = true,
                    GenericData = genericData.IsEmpty == true ? default : genericData.ToArray(),
                    HasAttachedSound = true,
                    SoundId = soundId,
                    SoundGain = soundGain,
                    SoundFlags = soundFlags,
                    SoundRadius = soundRadius,
                });
            }

            objects = entries.ToArray();
            return body.IsEmpty;
        }

        private static bool ReadCompressedObject(ReadOnlySpan<byte> body, uint updateFlags, List<SimSceneObject> entries)
        {
            var fields = new FieldReader(body);
            if (fields.TryGuid(out var objectId) == false || fields.TryUInt32(out var localId) == false
                || fields.TryUInt8(out var pcode) == false || fields.TryUInt8(out var state) == false)
            {
                return false;
            }
            if (pcode == 0)
            {
                return true;
            }
            if (body.Length < 84)
            {
                return false;
            }
            if (fields.TryUInt32(out var crc) == false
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

            var omega = (flags & 0x80) != 0 ? FiniteVector(body[84..]) : null;

            // LLViewerObject::processUpdateMessage reads the generic tail (scratchpad or tree species, text, media,
            // legacy particles, extra parameters, sound and name values) for every pcode; only LLVOVolume goes on to
            // the volume parameters, texture entry, texture animation and new-format particles.
            var volume = pcode == 9;
            var item = ReadCompressedObjectDetails(body[parentOffset..], flags, volume, out var shape, out var text, out var textColor,
                out var nameValues, out var readOnlyNameValues, out var extraParams, out var textureEntry, out var mediaUrl,
                out var particleSystem, out var hasParticleSystem, out var genericData, out var soundId, out var soundGain,
                out var soundFlags, out var soundRadius, out var textureAnimation);
            entries.Add(new SimSceneObject(localId, parent, objectId, item, pcode == 47, FinitePosition(body[40..]))
            {
                // A missing 0x40 flag clears a volume's texture animation (llvovolume.cpp processUpdateMessage).
                TextureAnimation = textureAnimation,
                HasTextureAnimation = volume,
                Scale = FinitePosition(body[28..]),
                Rotation = ReadObjectRotation(body[52..]),
                UpdateFlags = updateFlags,
                OwnerId = ReadGuid(body[68..]),
                Material = material,
                ClickAction = clickAction,
                Shape = shape,
                ShapeIsPacked = shape is not null,
                Pcode = pcode,
                Text = text,
                TextColor = textColor,
                HasText = (flags & 4) != 0,
                GenericData = genericData,
                HasAttachedSound = (flags & 0x10) != 0,
                SoundId = soundId,
                SoundGain = soundGain,
                SoundFlags = soundFlags,
                SoundRadius = soundRadius,
                MediaUrl = mediaUrl,
                HasMediaUrl = (flags & 0x200) != 0,
                AttachmentState = state,
                NameValues = nameValues,
                ReadOnlyNameValues = readOnlyNameValues,
                ExtraParams = extraParams,
                ParticleSystem = particleSystem,
                HasParticleSystem = hasParticleSystem,
                TextureEntry = textureEntry,
                Crc = crc,
                // The viewer resets acceleration on every compressed full update and only replaces omega when present.
                Acceleration = Vector3.Zero,
                AngularVelocity = omega,
            });
            return true;
        }

        private static Vector3? FinitePosition(ReadOnlySpan<byte> bytes)
        {
            var position = ReadVector(bytes);
            return IsFinitePosition(position) ? position : null;
        }

        private static Vector3? FiniteVector(ReadOnlySpan<byte> bytes)
        {
            var vector = ReadVector(bytes);
            return IsFinitePosition(vector) ? vector : null;
        }

        /// <summary>An avatar CollisionPlane: four little-endian floats (normal, then distance); null unless all are finite.</summary>
        private static Vector4? ReadFootPlane(ReadOnlySpan<byte> bytes)
        {
            var plane = new Vector4(
                BinaryPrimitives.ReadSingleLittleEndian(bytes),
                BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]),
                BinaryPrimitives.ReadSingleLittleEndian(bytes[8..]),
                BinaryPrimitives.ReadSingleLittleEndian(bytes[12..]));
            return float.IsFinite(plane.X) && float.IsFinite(plane.Y) && float.IsFinite(plane.Z) && float.IsFinite(plane.W)
                ? plane
                : null;
        }

        /// <summary>One ImprovedTerseObjectUpdate row. Velocity, acceleration and angular velocity are in region units per second.</summary>
        internal readonly record struct SimSceneDelta(uint Id, bool IsAvatar, Vector3 Position, Quaternion? Rotation, Vector3? Velocity, Vector3? Acceleration, Vector3? AngularVelocity)
        {
            /// <summary>
            /// TextureEntry bytes when the terse row carries them, without the field's S32 length prefix; empty when
            /// the field is absent, empty or malformed.
            /// </summary>
            public ReadOnlyMemory<byte> TextureEntry { get; init; }

            /// <summary>The row's State byte; the viewer stores it as the attachment state on every terse update.</summary>
            public byte AttachmentState { get; init; }

            /// <summary>
            /// An avatar row's CollisionPlane (normal xyz, distance w; region frame): LLVOAvatar::setFootPlane
            /// (llviewerobject.cpp:1733-1735). Null for objects and for non-finite planes.
            /// </summary>
            public Vector4? FootPlane { get; init; }
        }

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
                if (TryReadField(ref body, 0, 1, out var transform) == false || TryReadField(ref body, 0, 2, out var textureEntry) == false
                    || transform.Length < 6 || transform[5] > 1)
                {
                    return false;
                }

                var fields = new FieldReader(transform);
                Vector4? footPlane = null;
                if (fields.TryUInt32(out var localId) == false
                    || fields.TryUInt8(out var state) == false
                    || fields.TryBool(out var avatar) == false)
                {
                    return false;
                }

                if (avatar == true)
                {
                    if (transform.Length < 6 + CollisionPlaneSize)
                    {
                        return false;
                    }

                    footPlane = ReadFootPlane(transform.Slice(6, CollisionPlaneSize));
                    fields.TrySkip(CollisionPlaneSize);
                }

                if (fields.TryVector(out var position) == false)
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
                    var entry = TerseTextureEntry(textureEntry);
                    rows.Add(new SimSceneDelta(localId, avatar, position, rotation, velocity, acceleration, angularVelocity)
                    {
                        TextureEntry = entry.IsEmpty ? default : entry.ToArray(),
                        AttachmentState = state,
                        FootPlane = footPlane,
                    });
                }
            }

            deltas = rows.ToArray();
            return body.IsEmpty;
        }

        /// <summary>
        /// The terse TextureEntry field holds an LLDataPacker binary block: an S32 length, then the packed entry
        /// (LLVOVolume::processUpdateMessage hands the field to unpackTEMessage(LLDataPacker&amp;)). A length outside
        /// the field is rejected there, and a zero length changes nothing.
        /// </summary>
        internal static ReadOnlySpan<byte> TerseTextureEntry(ReadOnlySpan<byte> field)
        {
            if (field.Length < sizeof(int))
            {
                return default;
            }

            var length = BinaryPrimitives.ReadInt32LittleEndian(field);
            return length >= 0 && length <= field.Length - sizeof(int) ? field.Slice(sizeof(int), length) : default;
        }

        /// <summary>
        /// LLQuantize::U16_to_F32: value / 65535 * (upper - lower) + lower, snapped to zero when within one
        /// quantum of it so an encoded zero comes through as exactly zero.
        /// </summary>
        internal static float U16ToFloat(ushort value, float lower, float upper)
        {
            var delta = upper - lower;
            var result = value * (1f / ushort.MaxValue) * delta + lower;
            return MathF.Abs(result) < delta * (1f / ushort.MaxValue) ? 0f : result;
        }

        /// <summary>LLQuantize::U8_to_F32 with the same zero snap as <see cref="U16ToFloat"/>.</summary>
        internal static float U8ToFloat(byte value, float lower, float upper)
        {
            var delta = upper - lower;
            var result = value * (1f / byte.MaxValue) * delta + lower;
            return MathF.Abs(result) < delta * (1f / byte.MaxValue) ? 0f : result;
        }

        // Ranges of the legacy quantized full-update ObjectData (old LLViewerObject::processUpdateMessage): a 256 m
        // region, heights from -width to MAX_OBJECT_Z, and motion within +/- the region width.
        private const float QuantizedRegionWidth = 256f;
        private const float QuantizedMaximumHeight = 4096f;

        /// <summary>
        /// Decodes a 16-bit (32 bytes) or 8-bit (16 bytes) quantized ObjectData block: position, velocity,
        /// acceleration, rotation (X, Y, Z, W) and angular velocity.
        /// </summary>
        private static void ReadQuantizedMotion(ReadOnlySpan<byte> data, bool wide, out Vector3? position, out Vector3? velocity,
            out Vector3? acceleration, out Quaternion? rotation, out Vector3? angularVelocity)
        {
            const float Width = QuantizedRegionWidth;
            Span<float> values = stackalloc float[16];
            for (var index = 0; index < values.Length; index++)
            {
                var (lower, upper) = index switch
                {
                    0 or 1 => (-0.5f * Width, 1.5f * Width),
                    2 => (-Width, QuantizedMaximumHeight),
                    >= 9 and <= 12 => (-1f, 1f),
                    _ => (-Width, Width),
                };
                values[index] = wide
                    ? U16ToFloat(BinaryPrimitives.ReadUInt16LittleEndian(data[(index * sizeof(ushort))..]), lower, upper)
                    : U8ToFloat(data[index], lower, upper);
            }

            position = new Vector3(values[0], values[1], values[2]);
            velocity = new Vector3(values[3], values[4], values[5]);
            acceleration = new Vector3(values[6], values[7], values[8]);
            var packed = new Quaternion(values[9], values[10], values[11], values[12]);
            // processUpdateMessage normalizes the rotation (normQuat) before applying it.
            rotation = packed.LengthSquared() > 1e-6f ? Quaternion.Normalize(packed) : Quaternion.Identity;
            angularVelocity = new Vector3(values[13], values[14], values[15]);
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
        private static Guid ReadCompressedObjectDetails(ReadOnlySpan<byte> tail, uint flags, bool volume, out SimPrimitiveShape? shape,
            out string? text, out byte[]? textColor, out IReadOnlyDictionary<string, string>? nameValues,
            out IReadOnlyCollection<string>? readOnlyNameValues, out SimExtraParams extraParams,
            out ReadOnlyMemory<byte> textureEntry, out string? mediaUrl, out SimParticleSystem? particleSystem,
            out bool hasParticleSystem, out ReadOnlyMemory<byte> genericData,
            out Guid soundId, out float soundGain, out byte soundFlags, out float soundRadius,
            out ReadOnlyMemory<byte> textureAnimation)
        {
            textureAnimation = ReadOnlyMemory<byte>.Empty;
            shape = null;
            text = null;
            textColor = null;
            nameValues = null;
            readOnlyNameValues = null;
            extraParams = new SimExtraParams();
            textureEntry = ReadOnlyMemory<byte>.Empty;
            mediaUrl = null;
            particleSystem = null;
            hasParticleSystem = false;
            genericData = default;
            soundId = Guid.Empty;
            soundGain = 0;
            soundFlags = 0;
            soundRadius = 0;
            if ((flags & 2) != 0)
            {
                // Legacy tree update: one genome byte.
                if (tail.IsEmpty == true)
                {
                    return Guid.Empty;
                }

                genericData = tail[..1].ToArray();
                tail = tail[1..];
            }
            else if ((flags & 1) != 0)
            {
                // Generic data: U32 ScratchPadSize, then an LLDataPacker binary block (S32 length + bytes)
                // (llviewerobject.cpp unpackU32 + unpackBinaryData); the first byte is the linkset prim count on roots.
                if (tail.Length < 2 * sizeof(int))
                {
                    return Guid.Empty;
                }

                tail = tail[sizeof(uint)..];
                var dataLength = BinaryPrimitives.ReadInt32LittleEndian(tail);
                if (dataLength < 0 || dataLength > tail.Length - sizeof(int))
                {
                    return Guid.Empty;
                }

                genericData = tail.Slice(sizeof(int), dataLength).ToArray();
                tail = tail[(sizeof(int) + dataLength)..];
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
                textColor = InvertTextColorAlpha(tail[..4]);
                tail = tail[4..];
            }

            if ((flags & 0x200) != 0)
            {
                if (TryReadPackedString(ref tail, out var mediaField) == false)
                {
                    return Guid.Empty;
                }

                mediaUrl = Encoding.UTF8.GetString(mediaField).TrimEnd('\0');
            }

            // The legacy 86-byte particle block (0x8) comes here. Without it the source is cleared unless 0x400 marks
            // a new-format source, which a volume reads after its texture animation (llviewerobject.cpp:1883-1894).
            hasParticleSystem = (flags & 0x400) == 0;
            if ((flags & 8) != 0)
            {
                if (tail.Length < 86)
                {
                    return Guid.Empty;
                }

                hasParticleSystem = true;
                SimParticles.TryDecodeLegacy(tail[..86], out particleSystem);
                tail = tail[86..];
            }

            if (tail.IsEmpty)
            {
                return Guid.Empty;
            }

            var extraStart = tail;
            var parameters = tail[0];
            tail = tail[1..];
            for (var i = 0; i < parameters; i++)
            {
                if (tail.Length < sizeof(ushort))
                {
                    return Guid.Empty;
                }

                if (SkipBytes(ref tail, sizeof(ushort)) == false || SkipPackedBinary(ref tail) == false)
                {
                    return Guid.Empty;
                }
            }

            var extraField = extraStart[..(extraStart.Length - tail.Length)];
            if (TryReadExtraParams(extraField, out var parsedExtra) == false)
            {
                parsedExtra = new SimExtraParams();
            }

            extraParams = parsedExtra;

            if ((flags & 0x10) != 0)
            {
                // SoundUUID, Gain, SoundFlags and Radius; the owner comes from the fixed Owner field.
                if (tail.Length < 25)
                {
                    return Guid.Empty;
                }

                soundId = ReadGuid(tail);
                soundGain = BinaryPrimitives.ReadSingleLittleEndian(tail[16..]);
                soundFlags = tail[20];
                soundRadius = BinaryPrimitives.ReadSingleLittleEndian(tail[21..]);
                tail = tail[25..];
            }

            var itemId = Guid.Empty;
            if ((flags & 0x100) != 0)
            {
                if (TryReadPackedString(ref tail, out var nameValueField) == false)
                {
                    return Guid.Empty;
                }

                itemId = AttachmentItemId(nameValueField);
                nameValues = ParseNameValueList(nameValueField, out var compressedReadOnly);
                readOnlyNameValues = compressedReadOnly;
            }

            // The derived volume handler always unpacks the packed volume parameters and then the
            // texture entry, including for sculpted objects (llvovolume.cpp: LLVolumeMessage::
            // unpackVolumeParams followed by unpackTEMessage). A sculpted prim's path/profile curves
            // still drive the surface's UV parameterization and face layout even though the sculpt
            // map supplies the positions, so dropping them leaves every sculpt sampled with default
            // line/square curves and misplaces its texture-entry crops.
            const int PrimitiveShapeSize = 23;
            if (volume == false || tail.Length < PrimitiveShapeSize)
            {
                return itemId;
            }

            TryReadPrimitiveShape(tail[..PrimitiveShapeSize], packed: true, out shape);
            tail = tail[PrimitiveShapeSize..];
            if (TryReadPackedBinary(ref tail, out var textureField) == false)
            {
                return itemId;
            }

            if (textureField.IsEmpty == false)
            {
                textureEntry = textureField.ToArray();
            }

            if ((flags & 0x40) != 0)
            {
                // LLTextureAnim::unpackTAMessage(LLDataPacker&): an S32 length and the 16-byte block; any other
                // length leaves the animation with mode 0 (stopped).
                if (TryReadPackedBinary(ref tail, out var animationField) == false)
                {
                    return itemId;
                }

                if (animationField.Length == TextureAnimationBlockSize)
                {
                    textureAnimation = animationField.ToArray();
                }
            }

            if ((flags & 0x400) != 0)
            {
                // New-format particle source: [S32 system size][system][S32 particle size][particle], the same
                // bytes a full update's PSBlock carries. A source that fails to unpack is removed.
                hasParticleSystem = true;
                var start = tail;
                if (SkipPackedBinary(ref tail) == true && SkipPackedBinary(ref tail) == true)
                {
                    SimParticles.TryDecode(start[..(start.Length - tail.Length)], out particleSystem);
                }
            }

            return itemId;
        }

        private const int TextureAnimationBlockSize = 16;

        /// <summary>Reads an LLDataPacker binary block: an S32 length followed by that many bytes.</summary>
        private static bool TryReadPackedBinary(ref ReadOnlySpan<byte> tail, out ReadOnlySpan<byte> value)
        {
            value = default;
            if (tail.Length < sizeof(int))
            {
                return false;
            }

            var length = BinaryPrimitives.ReadInt32LittleEndian(tail);
            if (length < 0 || length > tail.Length - sizeof(int))
            {
                return false;
            }

            value = tail.Slice(sizeof(int), length);
            tail = tail[(sizeof(int) + length)..];
            return true;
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

        /// <summary>The wire flips hover-text alpha for zero-coding; the viewer un-flips it before use.</summary>
        private static byte[] InvertTextColorAlpha(ReadOnlySpan<byte> color)
        {
            var result = color.ToArray();
            if (result.Length >= 4)
            {
                result[3] = (byte)(255 - result[3]);
            }

            return result;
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
            return TrySkipObjectFields(ref body, out nameValues, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _);
        }

        private static bool TrySkipObjectFields(ref ReadOnlySpan<byte> body, out ReadOnlySpan<byte> nameValues, out Guid ownerId)
        {
            return TrySkipObjectFields(ref body, out nameValues, out ownerId, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _);
        }

        private static bool TrySkipObjectFields(ref ReadOnlySpan<byte> body, out ReadOnlySpan<byte> nameValues, out Guid ownerId, out bool sculpted)
        {
            return TrySkipObjectFields(ref body, out nameValues, out ownerId, out sculpted, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _);
        }

        private static bool TrySkipObjectFields(ref ReadOnlySpan<byte> body, out ReadOnlySpan<byte> nameValues, out Guid ownerId, out bool sculpted,
            out ReadOnlySpan<byte> textureEntry, out string? mediaUrl, out SimExtraParams extraParams, out string? text, out ReadOnlySpan<byte> textColor)
        {
            return TrySkipObjectFields(
                ref body,
                out nameValues,
                out ownerId,
                out sculpted,
                out textureEntry,
                out _,
                out mediaUrl,
                out _,
                out extraParams,
                out text,
                out textColor,
                out _,
                out _,
                out _,
                out _,
                out _);
        }

        private static bool TrySkipObjectFields(ref ReadOnlySpan<byte> body, out ReadOnlySpan<byte> nameValues, out Guid ownerId, out bool sculpted,
            out ReadOnlySpan<byte> textureEntry, out ReadOnlySpan<byte> textureAnimation, out string? mediaUrl, out SimParticleSystem? particleSystem,
            out SimExtraParams extraParams, out string? text, out ReadOnlySpan<byte> textColor,
            out ReadOnlySpan<byte> genericData, out Guid soundId, out float soundGain, out byte soundFlags, out float soundRadius)
        {
            nameValues = default;
            ownerId = Guid.Empty;
            sculpted = false;
            textureEntry = default;
            textureAnimation = default;
            mediaUrl = null;
            particleSystem = null;
            extraParams = new SimExtraParams();
            text = null;
            textColor = default;
            genericData = default;
            soundId = Guid.Empty;
            soundGain = 0;
            soundFlags = 0;
            soundRadius = 0;
            if (TryReadField(ref body, 31, 2, out var textureField) == false
                || TryReadField(ref body, 0, 1, out var textureAnimationField) == false
                || TryReadField(ref body, 0, 2, out nameValues) == false
                || TryReadField(ref body, 0, 2, out var dataField) == false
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
                || TryReadField(ref body, 0, 1, out var particleField) == false
                || TryReadField(ref body, 0, 1, out var extraParameters) == false
                || body.Length < 66)
            {
                return false;
            }

            if (particleField.IsEmpty == false)
            {
                SimParticles.TryDecode(particleField, out particleSystem);
            }

            ownerId = ReadGuid(body[GuidSize..]);
            // Sound, OwnerID (already captured above), Gain, Flags, Radius, JointType, JointPivot and JointAxis.
            soundId = ReadGuid(body);
            soundGain = BinaryPrimitives.ReadSingleLittleEndian(body[32..]);
            soundFlags = body[36];
            soundRadius = BinaryPrimitives.ReadSingleLittleEndian(body[37..]);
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

            genericData = dataField;
            textureEntry = textureField;
            textureAnimation = textureAnimationField;
            mediaUrl = Encoding.UTF8.GetString(mediaField).TrimEnd('\0');
            body = body[66..];
            return true;
        }

        /// <summary>
        /// Parses the viewer's newline-separated name-value list ("Name Type [R|RW] [S|DS|SV|DSV] value"). A read-only
        /// pair already present is not replaced, matching LLViewerObject::addNVPair.
        /// </summary>
        private static IReadOnlyDictionary<string, string>? ParseNameValueList(ReadOnlySpan<byte> blob, out IReadOnlyCollection<string>? readOnlyNames)
        {
            readOnlyNames = null;
            if (blob.IsEmpty == true)
            {
                return null;
            }

            var text = Encoding.UTF8.GetString(blob).TrimEnd('\0');
            var pairs = new Dictionary<string, string>(StringComparer.Ordinal);
            var readOnly = new HashSet<string>(StringComparer.Ordinal);
            foreach (var line in text.Split('\n'))
            {
                if (TryParseNameValuePair(line, out var name, out var value, out var isReadOnly) == false)
                {
                    continue;
                }

                if (pairs.ContainsKey(name) == true && readOnly.Contains(name) == true)
                {
                    continue;
                }

                pairs[name] = value;
                if (isReadOnly == true)
                {
                    readOnly.Add(name);
                }
                else
                {
                    readOnly.Remove(name);
                }
            }

            if (readOnly.Count > 0)
            {
                readOnlyNames = readOnly;
            }

            return pairs;
        }

        /// <summary>Parses one NameValueData.NVPair line: "Name Type [R|RW] [S|DS|SV|DSV] value".</summary>
        internal static bool TryParseNameValuePair(ReadOnlySpan<char> line, out string name, out string value, out bool readOnly)
        {
            name = string.Empty;
            value = string.Empty;
            readOnly = false;
            var remaining = line.Trim(" \t\r\0");
            if (remaining.IsEmpty == true)
            {
                return false;
            }

            var nameText = ReadNameValueWord(ref remaining);
            var type = ReadNameValueWord(ref remaining);
            if (nameText.IsEmpty == true || type.IsEmpty == true)
            {
                return false;
            }

            var token = PeekNameValueWord(remaining);
            readOnly = token.SequenceEqual("R");
            if (readOnly == true || token.SequenceEqual("RW") == true)
            {
                ReadNameValueWord(ref remaining);
            }

            token = PeekNameValueWord(remaining);
            if (token.SequenceEqual("S") == true || token.SequenceEqual("DS") == true
                || token.SequenceEqual("SV") == true || token.SequenceEqual("DSV") == true)
            {
                ReadNameValueWord(ref remaining);
            }

            name = nameText.ToString();
            value = remaining.TrimStart(" \t\r").ToString();
            return true;
        }

        /// <summary>Reads NameValuePair/RemoveNameValuePair: TaskData.ID plus a variable list of NVPair strings.</summary>
        internal static bool TryReadNameValuePairMessage(ReadOnlySpan<byte> body, out Guid objectId, out IReadOnlyList<string> pairs)
        {
            objectId = Guid.Empty;
            pairs = Array.Empty<string>();
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var id) == false || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new string[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryString16(out var pair) == false)
                {
                    return false;
                }

                rows[index] = pair;
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            objectId = id;
            pairs = Array.AsReadOnly(rows);
            return true;
        }

        private static ReadOnlySpan<char> ReadNameValueWord(ref ReadOnlySpan<char> text)
        {
            text = text.TrimStart(" \t\r");
            var end = 0;
            while (end < text.Length && text[end] is not (' ' or '\t' or '\r'))
            {
                end++;
            }

            var word = text[..end];
            text = text[end..];
            return word;
        }

        private static ReadOnlySpan<char> PeekNameValueWord(ReadOnlySpan<char> text)
        {
            text = text.TrimStart(" \t\r");
            var end = 0;
            while (end < text.Length && text[end] is not (' ' or '\t' or '\r'))
            {
                end++;
            }

            return text[..end];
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
