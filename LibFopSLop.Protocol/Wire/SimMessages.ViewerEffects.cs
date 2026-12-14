using System.Buffers.Binary;
using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    /// <summary>
    /// One viewer effect broadcast to nearby viewers (ViewerEffect, Medium 17). Type values are the
    /// LLHUDObject object-type ordinals the official viewer packs (llhudobject.h), not a separate enum.
    /// </summary>
    public sealed record SimViewerEffect(
        Guid EffectId,
        Guid AgentId,
        byte Type,
        float Duration,
        Vector4 Color,
        Guid SourceId,
        Guid TargetId,
        double GlobalX,
        double GlobalY,
        double GlobalZ,
        bool HasGlobalPosition,
        byte[] TypeData)
    {
        /// <summary>True for the spiral/beam family whose TypeData is 56 bytes (llhudeffecttrail.cpp).</summary>
        public bool IsSpiralFamily => SimMessages.IsSpiralViewerEffect(Type);
    }

    public static partial class SimMessages
    {
        // llhudobject.h LLHUDObject::LL_HUDObjectType ordinals carried in the Type byte.
        public const byte ViewerEffectBeam = 7;
        public const byte ViewerEffectGlow = 8;
        public const byte ViewerEffectPoint = 9;
        public const byte ViewerEffectTrail = 10;
        public const byte ViewerEffectSphere = 11;
        public const byte ViewerEffectSpiral = 12;
        public const byte ViewerEffectEdit = 13;
        public const byte ViewerEffectLookAt = 14;
        public const byte ViewerEffectPointAt = 15;
        public const byte ViewerEffectVoiceVisualizer = 16;
        public const byte ViewerEffectBlob = 18;
        public const byte ViewerEffectResetSkeleton = 19;

        /// <summary>The TypeData size of the spiral family: source UUID, target UUID and a global position.</summary>
        public const int SpiralEffectDataTypeSize = 56;

        public static bool IsSpiralViewerEffect(byte type)
        {
            return type is ViewerEffectBeam or ViewerEffectPoint or ViewerEffectSphere or ViewerEffectSpiral or ViewerEffectEdit;
        }

        /// <summary>
        /// Reads every Effect block of a ViewerEffect message. The AgentData block authenticates the
        /// sender and is skipped; the TypeData layout is only interpreted for the spiral family.
        /// </summary>
        public static bool TryReadViewerEffects(ReadOnlySpan<byte> body, int maximumRows, out SimViewerEffect[] effects)
        {
            effects = [];
            var reader = new FieldReader(body);
            if (reader.TryGuid(out _) == false
                || reader.TryGuid(out _) == false
                || reader.TryBlockCount(out var count) == false
                || count == 0
                || count > maximumRows)
            {
                return false;
            }

            var rows = new SimViewerEffect[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryGuid(out var effectId) == false
                    || reader.TryGuid(out var agentId) == false
                    || reader.TryUInt8(out var type) == false
                    || reader.TryFloat32(out var duration) == false
                    || reader.TryUInt8(out var red) == false
                    || reader.TryUInt8(out var green) == false
                    || reader.TryUInt8(out var blue) == false
                    || reader.TryUInt8(out var alpha) == false
                    || reader.TryBinary8(out var typeData) == false)
                {
                    return false;
                }

                var color = new Vector4(red / 255f, green / 255f, blue / 255f, alpha / 255f);
                var sourceId = Guid.Empty;
                var targetId = Guid.Empty;
                double globalX = 0;
                double globalY = 0;
                double globalZ = 0;
                var hasGlobalPosition = false;
                if (IsSpiralViewerEffect(type) == true && typeData.Length == SpiralEffectDataTypeSize)
                {
                    sourceId = ReadGuid(typeData);
                    targetId = ReadGuid(typeData[16..]);
                    globalX = BinaryPrimitives.ReadDoubleLittleEndian(typeData[32..]);
                    globalY = BinaryPrimitives.ReadDoubleLittleEndian(typeData[40..]);
                    globalZ = BinaryPrimitives.ReadDoubleLittleEndian(typeData[48..]);
                    hasGlobalPosition = globalX != 0 || globalY != 0 || globalZ != 0;
                }
                else if (type == ViewerEffectLookAt && typeData.Length == LookAtEffectDataTypeSize)
                {
                    // LOOK_AT carries a global target position only when it has no target object
                    // (llhudeffectlookat.cpp:636-711); a target object turns the fields into an offset.
                    sourceId = ReadGuid(typeData);
                    targetId = ReadGuid(typeData[16..]);
                    if (targetId == Guid.Empty)
                    {
                        globalX = BinaryPrimitives.ReadDoubleLittleEndian(typeData[32..]);
                        globalY = BinaryPrimitives.ReadDoubleLittleEndian(typeData[40..]);
                        globalZ = BinaryPrimitives.ReadDoubleLittleEndian(typeData[48..]);
                        hasGlobalPosition = globalX != 0 || globalY != 0 || globalZ != 0;
                    }
                }

                rows[index] = new SimViewerEffect(
                    effectId,
                    agentId,
                    type,
                    duration,
                    color,
                    sourceId,
                    targetId,
                    globalX,
                    globalY,
                    globalZ,
                    hasGlobalPosition,
                    typeData.ToArray());
            }

            if (reader.Remaining != 0)
            {
                return false;
            }

            effects = rows;
            return true;
        }

        /// <summary>
        /// LLHUDEffectPointAt packs 57 bytes: source avatar, target object, a target position, and the
        /// point-at type byte (llhudeffectpointat.cpp). The position is an object-local offset when the
        /// target object is set and global metres otherwise.
        /// </summary>
        public const int PointAtEffectDataTypeSize = 57;

        // EPointAtType in llhudeffectpointat.h. CLEAR (3) is never packed: setPointAt clears the state
        // before sendEffects packs it, so a clear arrives as NONE with a null target and zero position.
        public const byte PointAtTargetNone = 0;
        public const byte PointAtTargetSelect = 1;
        public const byte PointAtTargetGrab = 2;
        public const byte PointAtTargetClear = 3;

        /// <summary>Packs the TypeData LLHUDEffectPointAt::packData appends (llhudeffectpointat.cpp).</summary>
        internal static byte[] PointAtEffectData(Guid sourceId, Guid targetId, double x, double y, double z, byte targetType)
        {
            var data = new byte[PointAtEffectDataTypeSize];
            sourceId.TryWriteBytes(data, bigEndian: true, out _);
            targetId.TryWriteBytes(data.AsSpan(16), bigEndian: true, out _);
            BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(32), x);
            BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(40), y);
            BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(48), z);
            data[56] = targetType;
            return data;
        }

        /// <summary>
        /// Reads a POINTAT TypeData block (57 bytes). X/Y/Z are an object-local offset when
        /// <paramref name="targetId"/> is non-empty, and global metres otherwise.
        /// </summary>
        public static bool TryReadPointAtEffectData(
            ReadOnlySpan<byte> typeData,
            out Guid sourceId,
            out Guid targetId,
            out double x,
            out double y,
            out double z,
            out byte targetType)
        {
            sourceId = Guid.Empty;
            targetId = Guid.Empty;
            x = 0;
            y = 0;
            z = 0;
            targetType = PointAtTargetNone;
            if (typeData.Length != PointAtEffectDataTypeSize)
            {
                return false;
            }

            sourceId = ReadGuid(typeData);
            targetId = ReadGuid(typeData[16..]);
            x = BinaryPrimitives.ReadDoubleLittleEndian(typeData[32..]);
            y = BinaryPrimitives.ReadDoubleLittleEndian(typeData[40..]);
            z = BinaryPrimitives.ReadDoubleLittleEndian(typeData[48..]);
            targetType = typeData[56];
            return true;
        }

        /// <summary>
        /// LLHUDEffectLookAt packs 57 bytes: source avatar, target object, a target position and the
        /// look-at type byte (llhudeffectlookat.cpp:50-54, packData). The position is an object-local
        /// offset when the target object is set and a global position otherwise.
        /// </summary>
        public const int LookAtEffectDataTypeSize = 57;

        // ELookAtType (llhudeffectlookat.h). CLEAR is normally never packed; NONE clears the target.
        public const byte LookAtTargetNone = 0;
        public const byte LookAtTargetIdle = 1;
        public const byte LookAtTargetAutoListen = 2;
        public const byte LookAtTargetFreeLook = 3;
        public const byte LookAtTargetRespond = 4;
        public const byte LookAtTargetHover = 5;
        public const byte LookAtTargetConversation = 6;
        public const byte LookAtTargetSelect = 7;
        public const byte LookAtTargetFocus = 8;
        public const byte LookAtTargetMouselook = 9;
        public const byte LookAtTargetClear = 10;

        /// <summary>Packs the TypeData LLHUDEffectLookAt::packData appends (llhudeffectlookat.cpp).</summary>
        internal static byte[] LookAtEffectData(Guid sourceId, Guid targetId, double x, double y, double z, byte targetType)
        {
            var data = new byte[LookAtEffectDataTypeSize];
            sourceId.TryWriteBytes(data, bigEndian: true, out _);
            targetId.TryWriteBytes(data.AsSpan(16), bigEndian: true, out _);
            BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(32), x);
            BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(40), y);
            BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(48), z);
            data[56] = targetType;
            return data;
        }

        /// <summary>
        /// Reads a LOOK_AT TypeData block (57 bytes). X/Y/Z are an object-local offset when
        /// <paramref name="targetId"/> is non-empty, and global metres otherwise
        /// (llhudeffectlookat.cpp:636-711).
        /// </summary>
        public static bool TryReadLookAtEffectData(
            ReadOnlySpan<byte> typeData,
            out Guid sourceId,
            out Guid targetId,
            out double x,
            out double y,
            out double z,
            out byte targetType)
        {
            sourceId = Guid.Empty;
            targetId = Guid.Empty;
            x = 0;
            y = 0;
            z = 0;
            targetType = LookAtTargetNone;
            if (typeData.Length != LookAtEffectDataTypeSize)
            {
                return false;
            }

            sourceId = ReadGuid(typeData);
            targetId = ReadGuid(typeData[16..]);
            x = BinaryPrimitives.ReadDoubleLittleEndian(typeData[32..]);
            y = BinaryPrimitives.ReadDoubleLittleEndian(typeData[40..]);
            z = BinaryPrimitives.ReadDoubleLittleEndian(typeData[48..]);
            targetType = typeData[56];
            return true;
        }

        /// <summary>
        /// LLHUDEffectResetSkeleton packs 17 bytes: the target object UUID and a reset-animations flag
        /// (llhudeffectresetskeleton.cpp). The effect's AgentID block field is the source avatar.
        /// </summary>
        public const int ResetSkeletonEffectDataTypeSize = 17;

        /// <summary>Packs the TypeData LLHUDEffectResetSkeleton::packData appends.</summary>
        internal static byte[] ResetSkeletonEffectData(Guid targetId, bool resetAnimations)
        {
            var data = new byte[ResetSkeletonEffectDataTypeSize];
            targetId.TryWriteBytes(data, bigEndian: true, out _);
            data[16] = resetAnimations ? (byte)1 : (byte)0;
            return data;
        }

        /// <summary>Reads a RESET_SKELETON TypeData block (17 bytes).</summary>
        public static bool TryReadResetSkeletonEffectData(
            ReadOnlySpan<byte> typeData,
            out Guid targetId,
            out bool resetAnimations)
        {
            targetId = Guid.Empty;
            resetAnimations = false;
            if (typeData.Length != ResetSkeletonEffectDataTypeSize)
            {
                return false;
            }

            targetId = ReadGuid(typeData);
            // The official treats the byte as flags and uses only bit 1 (llhudeffectresetskeleton.cpp).
            resetAnimations = (typeData[16] & 1) != 0;
            return true;
        }

        /// <summary>Packs the TypeData an LLHUDEffectSpiral subclass appends (llhudeffecttrail.cpp packData).</summary>
        internal static byte[] SpiralEffectData(Guid sourceId, Guid targetId, double globalX, double globalY, double globalZ)
        {
            var data = new byte[SpiralEffectDataTypeSize];
            sourceId.TryWriteBytes(data, bigEndian: true, out _);
            targetId.TryWriteBytes(data.AsSpan(16), bigEndian: true, out _);
            BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(32), globalX);
            BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(40), globalY);
            BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(48), globalZ);
            return data;
        }

        /// <summary>Packs a single-effect ViewerEffect message (AgentData plus one Effect block).</summary>
        internal static byte[] ViewerEffect(
            Guid agentId,
            Guid sessionId,
            Guid effectId,
            byte type,
            float duration,
            Vector4 color,
            ReadOnlySpan<byte> typeData)
        {
            const int headerSize = 2 * GuidSize + sizeof(byte);
            var body = new byte[headerSize + GuidSize + GuidSize + sizeof(byte) + sizeof(float) + 4 + sizeof(byte) + typeData.Length];
            var writer = new FieldWriter(body);
            writer.Guid(agentId);
            writer.Guid(sessionId);
            writer.BlockCount(1);
            writer.Guid(effectId);
            writer.Guid(agentId);
            writer.UInt8(type);
            writer.Float32(duration);
            writer.UInt8(ToByte(color.X));
            writer.UInt8(ToByte(color.Y));
            writer.UInt8(ToByte(color.Z));
            writer.UInt8(ToByte(color.W));
            writer.Binary8(typeData);
            return body;
        }

        private static byte ToByte(float value)
        {
            return (byte)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);
        }
    }
}
