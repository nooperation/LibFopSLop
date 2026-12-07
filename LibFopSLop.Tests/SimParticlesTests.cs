using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests;

public sealed class SimParticlesTests
{
    [Fact]
    public void ModernParticleSystemDecodesSystemAndParticleBlocks()
    {
        var block = BuildSystem(glow: false, blend: false);

        Assert.True(SimParticles.TryDecode(block, out var system));
        Assert.NotNull(system);
        Assert.Equal(0x10203040u, system.Crc);
        Assert.Equal(SimParticleSourceFlags.ObjectRelative | SimParticleSourceFlags.UseNewAngle, system.SourceFlags);
        Assert.Equal(SimParticlePatterns.AngleCone, system.Pattern);
        Assert.Equal(3f, system.MaxAge);
        Assert.Equal(0.5f, system.StartAge);
        Assert.Equal(0.25f, system.InnerAngle);
        Assert.Equal(0.75f, system.OuterAngle);
        Assert.Equal(0.5f, system.BurstRate);
        Assert.Equal(2f, system.BurstRadius);
        Assert.Equal(1f, system.BurstSpeedMinimum);
        Assert.Equal(4f, system.BurstSpeedMaximum);
        Assert.Equal(5, system.BurstPartCount);
        Assert.Equal(new Vector3(1f, -1f, 0.5f), system.AngularVelocity);
        Assert.InRange(system.Acceleration.Z, -9.81f, -9.79f);
        Assert.Equal(new Guid("11111111-1111-1111-1111-111111111111"), system.TextureId);
        Assert.Equal(new Guid("22222222-2222-2222-2222-222222222222"), system.TargetId);
        Assert.True(system.IsObjectRelative);
        Assert.True(system.UsesNewAngle);
        Assert.True(system.EmitsCone);
        Assert.Equal(2f, system.Particle.MaxAge);
        Assert.Equal(1f, system.Particle.StartColor.X);
        Assert.InRange(system.Particle.StartColor.Y, 0.5f, 0.51f);
        Assert.Equal(0f, system.Particle.StartColor.Z);
        Assert.Equal(1f, system.Particle.StartColor.W);
        Assert.Equal(new Vector4(0f, 0f, 1f, 0f), system.Particle.EndColor);
        Assert.Equal(new Vector2(0.5f, 0.25f), system.Particle.StartScale);
        Assert.Equal(new Vector2(1f, 2f), system.Particle.EndScale);
        Assert.True(system.Particle.InterpolatesColor);
        Assert.True(system.Particle.InterpolatesScale);
        Assert.True(system.Particle.FollowsSource);
        Assert.True(system.Particle.IsEmissive);
        Assert.False(system.Particle.Bounces);
        Assert.Equal(7, system.Particle.BlendSource);
        Assert.Equal(9, system.Particle.BlendDest);
    }

    [Fact]
    public void LegacyParticleSystemUsesUnsizedSystemAndParticleBlocks()
    {
        var block = BuildSystem(glow: false, blend: false);
        var legacy = new byte[86];
        block.AsSpan(4, 68).CopyTo(legacy);
        block.AsSpan(76, 18).CopyTo(legacy.AsSpan(68));

        Assert.True(SimParticles.TryDecode(legacy, out var system));
        Assert.NotNull(system);
        Assert.Equal(0x10203040u, system.Crc);
        Assert.Equal(2f, system.Particle.MaxAge);

        Assert.True(SimParticles.TryDecodeLegacy(legacy, out var direct));
        Assert.Equal(system, direct);
    }

    [Fact]
    public void GlowAndBlendBlocksExtendParticleData()
    {
        var block = BuildSystem(glow: true, blend: true);

        Assert.True(SimParticles.TryDecode(block, out var system));
        Assert.NotNull(system);
        Assert.InRange(system.Particle.StartGlow, 0.24f, 0.26f);
        Assert.InRange(system.Particle.EndGlow, 0.74f, 0.76f);
        Assert.Equal(3, system.Particle.BlendSource);
        Assert.Equal(4, system.Particle.BlendDest);
        Assert.Equal(22, BinaryPrimitives.ReadInt32LittleEndian(block.AsSpan(72)));
    }

    [Fact]
    public void ZeroCrcMeansNoParticleSource()
    {
        var block = BuildSystem(glow: false, blend: false);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(4), 0);

        Assert.False(SimParticles.TryDecode(block, out var system));
        Assert.Null(system);
    }

    [Fact]
    public void UnknownSystemSizeAndTruncatedBlocksAreRejected()
    {
        var block = BuildSystem(glow: false, blend: false);
        BinaryPrimitives.WriteInt32LittleEndian(block, 70);

        Assert.False(SimParticles.TryDecode(block, out _));
        Assert.False(SimParticles.TryDecode(block.AsSpan(0, 80), out _));
        Assert.False(SimParticles.TryDecode([], out _));
    }

    [Fact]
    public void ParticleSizesMustMatchTheFlagsExactly()
    {
        var block = BuildSystem(glow: true, blend: false);
        BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(72), 22);

        Assert.False(SimParticles.TryDecode(block, out _));
    }

    private static byte[] BuildSystem(bool glow, bool blend)
    {
        var glowBytes = glow ? 2 : 0;
        var blendBytes = blend ? 2 : 0;
        var particleSize = 18 + glowBytes + blendBytes;
        var block = new byte[4 + 68 + 4 + particleSize];
        BinaryPrimitives.WriteInt32LittleEndian(block, 68);
        var system = block.AsSpan(4, 68);
        BinaryPrimitives.WriteUInt32LittleEndian(system, 0x10203040u);
        BinaryPrimitives.WriteUInt32LittleEndian(system[4..], SimParticleSourceFlags.ObjectRelative | SimParticleSourceFlags.UseNewAngle);
        system[8] = SimParticlePatterns.AngleCone;
        WriteUnsignedFixed(system[9..], 3f);
        WriteUnsignedFixed(system[11..], 0.5f);
        system[13] = (byte)(0.25f * 32);
        system[14] = (byte)(0.75f * 32);
        WriteUnsignedFixed(system[15..], 0.5f);
        WriteUnsignedFixed(system[17..], 2f);
        WriteUnsignedFixed(system[19..], 1f);
        WriteUnsignedFixed(system[21..], 4f);
        system[23] = 5;
        WriteSignedFixed(system[24..], 1f);
        WriteSignedFixed(system[26..], -1f);
        WriteSignedFixed(system[28..], 0.5f);
        WriteSignedFixed(system[30..], 0f);
        WriteSignedFixed(system[32..], 0f);
        WriteSignedFixed(system[34..], -9.8f);
        new Guid("11111111-1111-1111-1111-111111111111").TryWriteBytes(system[36..], bigEndian: true, out _);
        new Guid("22222222-2222-2222-2222-222222222222").TryWriteBytes(system[52..], bigEndian: true, out _);

        var particleSizeOffset = 4 + 68;
        BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(particleSizeOffset), particleSize);
        var particle = block.AsSpan(particleSizeOffset + 4);
        var flags = SimParticleFlags.InterpolateColor | SimParticleFlags.InterpolateScale | SimParticleFlags.FollowSource | SimParticleFlags.Emissive;
        if (glow)
        {
            flags |= SimParticleFlags.GlowBlock;
        }
        if (blend)
        {
            flags |= SimParticleFlags.BlendBlock;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(particle, flags);
        WriteUnsignedFixed(particle[4..], 2f);
        particle[6] = 255;
        particle[7] = 128;
        particle[8] = 0;
        particle[9] = 255;
        particle[10] = 0;
        particle[11] = 0;
        particle[12] = 255;
        particle[13] = 0;
        particle[14] = (byte)(0.5f * 32);
        particle[15] = (byte)(0.25f * 32);
        particle[16] = (byte)(1f * 32);
        particle[17] = (byte)(2f * 32);
        var offset = 18;
        if (glow)
        {
            particle[offset] = 64;
            particle[offset + 1] = 191;
            offset += 2;
        }
        if (blend)
        {
            particle[offset] = 3;
            particle[offset + 1] = 4;
        }

        return block;
    }

    private static void WriteUnsignedFixed(Span<byte> destination, float value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(destination, (ushort)MathF.Round(value * 256f));
    }

    private static void WriteSignedFixed(Span<byte> destination, float value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(destination, (ushort)MathF.Round((value + 256f) * 128f));
    }
}
