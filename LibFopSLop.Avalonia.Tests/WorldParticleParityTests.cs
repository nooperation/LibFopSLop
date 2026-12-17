using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>Particle behaviour checked against the official viewer (llvopartgroup / llviewerpartsource / llviewerpartsim).</summary>
public sealed class WorldParticleParityTests
{
    [Fact]
    public void RibbonQuadsShareOneDiagonalAndRunUAlongTheRibbon()
    {
        var system = CreateSystem() with
        {
            BurstPartCount = 1,
            Particle = CreateSystem().Particle with { Flags = 0x400 },
        };
        var simulator = new WorldParticleSimulator();
        simulator.SyncEmitters([new WorldParticleEmitter(Guid.NewGuid(), Vector3.Zero, Quaternion.Identity, system, Vector3.Zero)], generation: 1);
        simulator.Update(0.01f, Vector3.Zero);
        for (var step = 0; step < 3; step++)
        {
            simulator.Update(0.12f, new Vector3(0, 0, 0));
        }

        var batch = Assert.Single(simulator.CaptureBatches(new Vector3(0, 0, 10), 64));
        Assert.True(batch.VertexCount >= 12);
        var vertices = batch.Vertices.AsSpan(0, batch.VertexCount);
        for (var quad = 0; quad < batch.VertexCount / 6; quad++)
        {
            var v = vertices.Slice(quad * 6, 6);
            // Official vertices parent+, parent-, current+, current- with UVs (0,1), (0,0), (1,1),
            // (1,0) and indices (0,1,2), (1,3,2) (llvopartgroup.cpp:465-513,708-731).
            Assert.Equal(new Vector2(0, 1), v[0].TextureCoordinate);
            Assert.Equal(new Vector2(0, 0), v[1].TextureCoordinate);
            Assert.Equal(new Vector2(1, 1), v[2].TextureCoordinate);
            Assert.Equal(v[1], v[3]);
            Assert.Equal(new Vector2(1, 0), v[4].TextureCoordinate);
            Assert.Equal(v[2], v[5]);
        }
    }

    [Fact]
    public void GlowLeavesTheColourUnchangedAndFeedsTheEmissiveStream()
    {
        var color = new Vector4(0.5f, 0.4f, 0.3f, 0.8f);
        var system = CreateSystem() with
        {
            Particle = CreateSystem().Particle with
            {
                StartColor = color,
                EndColor = color,
                StartGlow = 0.5f,
                EndGlow = 0.5f,
            },
        };
        var simulator = new WorldParticleSimulator();
        simulator.SyncEmitters([new WorldParticleEmitter(Guid.NewGuid(), Vector3.Zero, Quaternion.Identity, system, Vector3.Zero)], generation: 1);
        simulator.Update(0.01f, Vector3.Zero);

        var batch = Assert.Single(simulator.CaptureBatches(new Vector3(0, 0, 10), 64));
        var vertices = batch.Vertices.AsSpan(0, batch.VertexCount).ToArray();
        Assert.All(vertices, vertex => Assert.InRange(Vector4.Distance(vertex.Color, color), 0f, 0.0001f));
        Assert.True(batch.HasGlow);
        Assert.Equal(batch.VertexCount, batch.GlowVertexCount);
        var glow = batch.GlowVertices!.AsSpan(0, batch.GlowVertexCount);
        for (var index = 0; index < glow.Length; index++)
        {
            Assert.Equal(vertices[index].Position, glow[index].Position);
            Assert.Equal(vertices[index].TextureCoordinate, glow[index].TextureCoordinate);
            Assert.Equal(new Vector4(0, 0, 0, 0.5f), glow[index].Color);
        }

        var instanced = Assert.Single(simulator.CaptureBatches(new Vector3(0, 0, 10), 64, instancedBillboards: true));
        Assert.Equal(instanced.InstanceCount, instanced.GlowInstanceCount);
        Assert.All(
            instanced.Instances!.Take(instanced.InstanceCount),
            instance => Assert.InRange(Vector4.Distance(instance.Color, color), 0f, 0.0001f));
        Assert.All(
            instanced.GlowInstances!.Take(instanced.GlowInstanceCount),
            instance => Assert.Equal(0.5f, instance.Color.W));
    }

    [Fact]
    public void ParticlesWithoutGlowHaveNoEmissiveStream()
    {
        var simulator = new WorldParticleSimulator();
        simulator.SyncEmitters([new WorldParticleEmitter(Guid.NewGuid(), Vector3.Zero, Quaternion.Identity, CreateSystem(), Vector3.Zero)], generation: 1);
        simulator.Update(0.01f, Vector3.Zero);

        var batch = Assert.Single(simulator.CaptureBatches(new Vector3(0, 0, 10), 64));
        Assert.False(batch.HasGlow);
        Assert.Null(batch.GlowVertices);
    }

    [Fact]
    public void ObjectRelativeSourcesDoNotRotateTheAcceleration()
    {
        // llviewerpartsource.cpp:349 copies mPartAccel unconditionally.
        var system = CreateSystem() with
        {
            SourceFlags = 0x01,
            BurstPartCount = 1,
            Acceleration = new Vector3(0, 0, -2),
        };
        var identity = Simulate(Quaternion.Identity);
        var rotated = Simulate(Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f));
        Assert.Equal(identity.Length, rotated.Length);
        for (var index = 0; index < identity.Length; index++)
        {
            Assert.InRange(Vector3.Distance(identity[index], rotated[index]), 0f, 0.0001f);
        }

        Vector3[] Simulate(Quaternion rotation)
        {
            var simulator = new WorldParticleSimulator();
            simulator.SyncEmitters([new WorldParticleEmitter(new Guid("00000000-0000-0000-0000-0000000000aa"), Vector3.Zero, rotation, system, Vector3.Zero)], generation: 1);
            simulator.Update(0.01f, Vector3.Zero);
            simulator.Update(0.05f, Vector3.Zero);
            simulator.Update(0.05f, Vector3.Zero);
            return simulator.CaptureBatches(new Vector3(0, 0, 10), 64, Vector3.UnitY, instancedBillboards: true)
                .SelectMany(batch => batch.Instances!.Take(batch.InstanceCount))
                .Select(instance => instance.Position)
                .ToArray();
        }
    }

    [Fact]
    public void SourcesWhoseParticlesCannotCoverAPixelEmitNothing()
    {
        // max_short_side * pixel_meter_ratio < 0.25 stops the source (llviewerpartsource.cpp:262-268).
        var system = CreateSystem() with
        {
            Particle = CreateSystem().Particle with { StartScale = new Vector2(0.1f, 0.1f), EndScale = new Vector2(0.1f, 0.1f) },
        };
        var simulator = new WorldParticleSimulator();
        simulator.SetViewer(Vector3.Zero, pixelMeterRatio: 2f);
        simulator.SyncEmitters([new WorldParticleEmitter(Guid.NewGuid(), new Vector3(1, 0, 0), Quaternion.Identity, system, Vector3.Zero)], generation: 1);
        simulator.Update(0.01f, Vector3.Zero);
        Assert.Equal(0, simulator.ParticleCount);

        simulator.SetViewer(Vector3.Zero, pixelMeterRatio: 0f);
        simulator.Update(0.2f, Vector3.Zero);
        Assert.True(simulator.ParticleCount > 0);
    }

    [Fact]
    public void DistantSourcesAreThrottledByTheirVisibleDistance()
    {
        // max_dist = 0.5 m * 100 px/m = 50 m. At 200 m (200 - 50) * 0.0625 > maxAge - 0.2 stops the
        // source; at 55 m each particle is skipped with probability (5 * 0.0625) / maxAge.
        var simulator = new WorldParticleSimulator();
        simulator.SetViewer(Vector3.Zero, pixelMeterRatio: 100f);
        simulator.SyncEmitters([new WorldParticleEmitter(Guid.NewGuid(), new Vector3(200, 0, 0), Quaternion.Identity, CreateSystem(), Vector3.Zero)], generation: 1);
        for (var step = 0; step < 10; step++)
        {
            simulator.Update(0.1f, Vector3.Zero);
        }

        Assert.Equal(0, simulator.ParticleCount);

        var near = new WorldParticleSimulator();
        near.SetViewer(Vector3.Zero, pixelMeterRatio: 100f);
        var system = CreateSystem() with { BurstPartCount = 100, Particle = CreateSystem().Particle with { MaxAge = 10 } };
        near.SyncEmitters([new WorldParticleEmitter(Guid.NewGuid(), new Vector3(55, 0, 0), Quaternion.Identity, system, Vector3.Zero)], generation: 1);
        for (var step = 0; step < 10; step++)
        {
            near.Update(0.1f, Vector3.Zero);
        }

        // 10 or 11 bursts of 100; about 97% survive the 3.125% throttle.
        Assert.InRange(near.ParticleCount, 900, 1090);
        Assert.True(near.ParticleCount < 1100);
    }

    [Fact]
    public void TinyParticlesBeyondFiveMetresAreNotDrawn()
    {
        // scale.x * scale.y / dist^2 < 0.005^2 beyond 5 m is skipped (llvopartgroup.cpp:341-347).
        var system = CreateSystem() with
        {
            BurstPartCount = 1,
            Particle = CreateSystem().Particle with { StartScale = new Vector2(0.03125f, 0.03125f), EndScale = new Vector2(0.03125f, 0.03125f) },
        };
        Assert.Equal(1, Count(4f));
        Assert.Equal(1, Count(6f));
        Assert.Equal(0, Count(10f));

        int Count(float distance)
        {
            var simulator = new WorldParticleSimulator();
            simulator.SyncEmitters([new WorldParticleEmitter(Guid.NewGuid(), Vector3.Zero, Quaternion.Identity, system, Vector3.Zero)], generation: 1);
            simulator.Update(0.01f, Vector3.Zero);
            var camera = SecondLifeCoordinates.ToRenderPosition(Vector3.Zero) + new Vector3(distance, 0, 0);
            return simulator.CaptureBatches(camera, 1000).Sum(batch => batch.VertexCount / 6);
        }
    }

    [Fact]
    public void BurstRateSteersAFullSimulatorBelowTheCap()
    {
        var system = CreateSystem() with
        {
            BurstRate = 0.01f,
            BurstPartCount = 255,
            Particle = CreateSystem().Particle with { MaxAge = 30 },
        };
        var simulator = new WorldParticleSimulator();
        simulator.SyncEmitters([new WorldParticleEmitter(Guid.NewGuid(), Vector3.Zero, Quaternion.Identity, system, Vector3.Zero)], generation: 1);
        Assert.Equal(1f, simulator.BurstRate);
        for (var step = 0; step < 64; step++)
        {
            simulator.Update(0.02f, Vector3.Zero);
        }

        Assert.True(simulator.BurstRate < 1f);
        Assert.True(simulator.AdaptiveRate > 0.0625f);
    }

    [Fact]
    public void PixelMeterRatioMatchesTheOfficialCamera()
    {
        // LLViewerCamera: view height / (2 tan(fov / 2)).
        Assert.InRange(WorldParticleSimulator.PixelMeterRatio(1080, MathF.PI / 3f), 935.2f, 935.4f);
        Assert.Equal(0f, WorldParticleSimulator.PixelMeterRatio(0, MathF.PI / 3f));
    }

    [Fact]
    public void DefaultParticleSpriteIsTheOfficialPixieSmall()
    {
        var asset = WorldDefaultParticleTexture.Asset;
        Assert.True(WorldDefaultParticleTexture.IsOfficialSprite);
        Assert.Equal(WorldDefaultParticleTexture.Id, asset.Id);
        Assert.Equal(128, asset.Width);
        Assert.Equal(128, asset.Height);
        Assert.True(asset.HasAlpha);
        var center = ((64 * 128) + 64) * 4;
        Assert.Equal(255, asset.Rgba[center + 3]);
        Assert.Equal(255, asset.Rgba[center]);
        Assert.True(asset.Rgba[3] < 16);
        var fallback = WorldDefaultParticleTexture.CreateProceduralDot();
        Assert.True(fallback.Rgba[((32 * 64) + 32) * 4 + 3] > 200);
        Assert.True(fallback.Rgba[3] < 8);
    }

    private static WorldParticleSystem CreateSystem()
    {
        return new WorldParticleSystem
        {
            Crc = 1234,
            Pattern = 0x01,
            BurstRate = 0.1f,
            BurstPartCount = 5,
            Particle = new WorldParticleData
            {
                MaxAge = 1,
                StartColor = Vector4.One,
                EndColor = Vector4.One,
                StartScale = new Vector2(0.5f, 0.5f),
                EndScale = new Vector2(0.5f, 0.5f),
            },
            TextureId = Guid.NewGuid(),
        };
    }
}
