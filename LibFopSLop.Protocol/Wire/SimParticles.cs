using System.Buffers.Binary;
using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    /// <summary>The LLPartData flags stored on one particle template (llpartdata.h:93-119).</summary>
    public static class SimParticleFlags
    {
        public const uint InterpolateColor = 0x01;
        public const uint InterpolateScale = 0x02;
        public const uint Bounce = 0x04;
        public const uint Wind = 0x08;
        public const uint FollowSource = 0x10;
        public const uint FollowVelocity = 0x20;
        public const uint TargetPosition = 0x40;
        public const uint TargetLinear = 0x80;
        public const uint Emissive = 0x100;
        public const uint Beam = 0x200;
        public const uint Ribbon = 0x400;
        public const uint GlowBlock = 0x10000;
        public const uint BlendBlock = 0x20000;
    }

    /// <summary>Source flags stored on LLPartSysData (llpartdata.h:193-197).</summary>
    public static class SimParticleSourceFlags
    {
        public const uint ObjectRelative = 0x01;
        public const uint UseNewAngle = 0x02;
    }

    /// <summary>Source emission patterns from LLPartSysData (llpartdata.h:204-212).</summary>
    public static class SimParticlePatterns
    {
        public const byte Drop = 0x01;
        public const byte Explode = 0x02;
        public const byte Angle = 0x04;
        public const byte AngleCone = 0x08;
        public const byte AngleConeEmpty = 0x10;
    }

    /// <summary>The immutable particle template from the packed LLPartData block.</summary>
    public sealed record SimParticleData
    {
        public uint Flags { get; init; }

        public float MaxAge { get; init; }

        public Vector4 StartColor { get; init; } = Vector4.One;

        public Vector4 EndColor { get; init; } = Vector4.One;

        public Vector2 StartScale { get; init; } = Vector2.One;

        public Vector2 EndScale { get; init; } = Vector2.One;

        public float StartGlow { get; init; }

        public float EndGlow { get; init; }

        public byte BlendSource { get; init; }

        public byte BlendDest { get; init; }

        public bool InterpolatesColor => (Flags & SimParticleFlags.InterpolateColor) != 0;

        public bool InterpolatesScale => (Flags & SimParticleFlags.InterpolateScale) != 0;

        public bool Bounces => (Flags & SimParticleFlags.Bounce) != 0;

        public bool UsesWind => (Flags & SimParticleFlags.Wind) != 0;

        public bool FollowsSource => (Flags & SimParticleFlags.FollowSource) != 0;

        public bool FollowsVelocity => (Flags & SimParticleFlags.FollowVelocity) != 0;

        public bool TargetsPosition => (Flags & SimParticleFlags.TargetPosition) != 0;

        public bool TargetsLinear => (Flags & SimParticleFlags.TargetLinear) != 0;

        public bool IsEmissive => (Flags & SimParticleFlags.Emissive) != 0;

        public bool IsBeam => (Flags & SimParticleFlags.Beam) != 0;

        public bool IsRibbon => (Flags & SimParticleFlags.Ribbon) != 0;
    }

    /// <summary>
    /// One object's LLPartSysData decoded from the ObjectUpdate ParticleSystem field. The packed layout is documented
    /// by LLPartSysData::unpack and LLPartData::unpack in llpartdata.cpp; fixed-point values use the viewer's
    /// LLDataPacker rounding where the stored integer is divided by 2^fractional-bits.
    /// </summary>
    public sealed record SimParticleSystem
    {
        public uint Crc { get; init; }

        public uint SourceFlags { get; init; }

        public byte Pattern { get; init; }

        public float MaxAge { get; init; }

        public float StartAge { get; init; }

        public float InnerAngle { get; init; }

        public float OuterAngle { get; init; }

        public float BurstRate { get; init; }

        public float BurstRadius { get; init; }

        public float BurstSpeedMinimum { get; init; }

        public float BurstSpeedMaximum { get; init; }

        public byte BurstPartCount { get; init; }

        public Vector3 AngularVelocity { get; init; }

        public Vector3 Acceleration { get; init; }

        public Guid TextureId { get; init; }

        public Guid TargetId { get; init; }

        public SimParticleData Particle { get; init; } = new();

        public bool IsObjectRelative => (SourceFlags & SimParticleSourceFlags.ObjectRelative) != 0;

        public bool UsesNewAngle => (SourceFlags & SimParticleSourceFlags.UseNewAngle) != 0;

        public bool EmitsDrop => (Pattern & SimParticlePatterns.Drop) != 0;

        public bool EmitsExplosion => (Pattern & SimParticlePatterns.Explode) != 0;

        public bool EmitsAngle => (Pattern & SimParticlePatterns.Angle) != 0;

        public bool EmitsCone => (Pattern & (SimParticlePatterns.AngleCone | SimParticlePatterns.AngleConeEmpty)) != 0;
    }

    public static class SimParticles
    {
        private const int SystemBlockSize = 68;
        private const int LegacyPartBlockSize = 18;
        private const int GlowBlockSize = 2;
        private const int BlendBlockSize = 2;
        private const int LegacyBlockSize = SystemBlockSize + LegacyPartBlockSize;
        private const int MaximumBlockSize = SystemBlockSize + LegacyPartBlockSize + GlowBlockSize + BlendBlockSize + 2 * sizeof(int);

        /// <summary>
        /// Decodes the ObjectUpdate ParticleSystem field. A legacy source is exactly the system and particle blocks with
        /// no lengths; newer sources prefix both blocks with their sizes. The viewer treats a zero CRC as no source.
        /// </summary>
        public static bool TryDecode(ReadOnlySpan<byte> block, out SimParticleSystem? system)
        {
            system = null;
            if (block.IsEmpty == true || block.Length > MaximumBlockSize)
            {
                return false;
            }

            if (block.Length == LegacyBlockSize)
            {
                return TryDecodeLegacy(block, out system);
            }

            if (block.Length < LegacyBlockSize + 2 * sizeof(int))
            {
                return false;
            }

            var systemSize = BinaryPrimitives.ReadInt32LittleEndian(block);
            if (systemSize != SystemBlockSize || block.Length < sizeof(int) + SystemBlockSize + sizeof(int))
            {
                return false;
            }

            var offset = sizeof(int);
            if (TryReadSystem(block.Slice(offset, SystemBlockSize), out var decoded) == false)
            {
                return false;
            }

            offset += SystemBlockSize;
            var particleSize = BinaryPrimitives.ReadInt32LittleEndian(block[offset..]);
            offset += sizeof(int);
            var particleBytes = block[offset..];
            if (particleSize < LegacyPartBlockSize || particleSize > particleBytes.Length)
            {
                return false;
            }

            if (TryReadParticleData(particleBytes[..particleSize], out var particle, out var consumed) == false
                || consumed != particleSize)
            {
                return false;
            }

            if (decoded.Crc == 0)
            {
                return false;
            }

            system = decoded with { Particle = particle };
            return true;
        }

        internal static bool TryDecodeLegacy(ReadOnlySpan<byte> block, out SimParticleSystem? system)
        {
            system = null;
            if (block.Length < LegacyBlockSize)
            {
                return false;
            }

            if (TryReadSystem(block[..SystemBlockSize], out var decoded) == false)
            {
                return false;
            }

            if (TryReadParticleData(block[SystemBlockSize..], out var particle, out _) == false)
            {
                return false;
            }

            if (decoded.Crc == 0)
            {
                return false;
            }

            system = decoded with { Particle = particle };
            return true;
        }

        private static bool TryReadSystem(ReadOnlySpan<byte> block, out SimParticleSystem system)
        {
            system = new SimParticleSystem();
            if (block.Length < SystemBlockSize)
            {
                return false;
            }

            var crc = BinaryPrimitives.ReadUInt32LittleEndian(block);
            var flags = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);
            var pattern = block[8];
            var maxAge = ReadUnsignedFixed16(block[9..]);
            var startAge = ReadUnsignedFixed16(block[11..]);
            var innerAngle = ReadUnsignedFixed8(block[13]);
            var outerAngle = ReadUnsignedFixed8(block[14]);
            var burstRate = Math.Max(0.01f, ReadUnsignedFixed16(block[15..]));
            var burstRadius = ReadUnsignedFixed16(block[17..]);
            var burstSpeedMinimum = ReadUnsignedFixed16(block[19..]);
            var burstSpeedMaximum = ReadUnsignedFixed16(block[21..]);
            var burstPartCount = block[23];
            var angularVelocity = new Vector3(
                ReadSignedFixed(block[24..]),
                ReadSignedFixed(block[26..]),
                ReadSignedFixed(block[28..]));
            var acceleration = new Vector3(
                ReadSignedFixed(block[30..]),
                ReadSignedFixed(block[32..]),
                ReadSignedFixed(block[34..]));
            var textureId = ReadGuid(block[36..]);
            var targetId = ReadGuid(block[52..]);
            system = new SimParticleSystem
            {
                Crc = crc,
                SourceFlags = flags,
                Pattern = pattern,
                MaxAge = maxAge,
                StartAge = startAge,
                InnerAngle = innerAngle,
                OuterAngle = outerAngle,
                BurstRate = burstRate,
                BurstRadius = burstRadius,
                BurstSpeedMinimum = burstSpeedMinimum,
                BurstSpeedMaximum = burstSpeedMaximum,
                BurstPartCount = burstPartCount,
                AngularVelocity = angularVelocity,
                Acceleration = acceleration,
                TextureId = textureId,
                TargetId = targetId,
            };
            return true;
        }

        private static bool TryReadParticleData(ReadOnlySpan<byte> block, out SimParticleData particle, out int consumed)
        {
            particle = new SimParticleData();
            consumed = 0;
            if (block.Length < LegacyPartBlockSize)
            {
                return false;
            }

            var flags = BinaryPrimitives.ReadUInt32LittleEndian(block);
            var maxAge = ReadUnsignedFixed16(block[4..]);
            var startColor = ReadColor(block[6..]);
            var endColor = ReadColor(block[10..]);
            var startScale = new Vector2(ReadSmallFixed(block[14]), ReadSmallFixed(block[15]));
            var endScale = new Vector2(ReadSmallFixed(block[16]), ReadSmallFixed(block[17]));
            var offset = LegacyPartBlockSize;
            var startGlow = 0f;
            var endGlow = 0f;
            if ((flags & SimParticleFlags.GlowBlock) != 0)
            {
                if (block.Length < offset + GlowBlockSize)
                {
                    return false;
                }

                startGlow = block[offset] / (float)byte.MaxValue;
                endGlow = block[offset + 1] / (float)byte.MaxValue;
                offset += GlowBlockSize;
            }

            var blendSource = (byte)7;
            var blendDest = (byte)9;
            if ((flags & SimParticleFlags.BlendBlock) != 0)
            {
                if (block.Length < offset + BlendBlockSize)
                {
                    return false;
                }

                blendSource = block[offset];
                blendDest = block[offset + 1];
                offset += BlendBlockSize;
            }

            particle = new SimParticleData
            {
                Flags = flags,
                MaxAge = maxAge,
                StartColor = startColor,
                EndColor = endColor,
                StartScale = startScale,
                EndScale = endScale,
                StartGlow = startGlow,
                EndGlow = endGlow,
                BlendSource = blendSource,
                BlendDest = blendDest,
            };
            consumed = offset;
            return true;
        }

        /// <summary>LLDataPacker::unpackFixed with eight integer and eight fractional bits stores value * 256.</summary>
        private static float ReadUnsignedFixed16(ReadOnlySpan<byte> block)
        {
            return BinaryPrimitives.ReadUInt16LittleEndian(block) / 256f;
        }

        /// <summary>LLDataPacker::unpackFixed with three integer and five fractional bits stores value * 32.</summary>
        private static float ReadUnsignedFixed8(byte value)
        {
            return value / 32f;
        }

        private static float ReadSmallFixed(byte value)
        {
            return value / 32f;
        }

        /// <summary>
        /// LLDataPacker::unpackFixed with a sign bit and seven fractional bits stores (value + 256) * 128, so the
        /// decoded range is [-256, 256).
        /// </summary>
        private static float ReadSignedFixed(ReadOnlySpan<byte> block)
        {
            return BinaryPrimitives.ReadUInt16LittleEndian(block) / 128f - 256f;
        }

        private static Vector4 ReadColor(ReadOnlySpan<byte> block)
        {
            return new Vector4(
                block[0] / (float)byte.MaxValue,
                block[1] / (float)byte.MaxValue,
                block[2] / (float)byte.MaxValue,
                block[3] / (float)byte.MaxValue);
        }

        private static Guid ReadGuid(ReadOnlySpan<byte> block)
        {
            Span<byte> bytes = stackalloc byte[16];
            block[..16].CopyTo(bytes);
            return new Guid(bytes, bigEndian: true);
        }
    }
}
