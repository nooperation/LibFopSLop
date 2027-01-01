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

    [Fact]
    public void ParticlesOutsideTheViewAreLeftOutAndRibbonsAreNot()
    {
        // Looking along +X (render space), 90 degrees wide
        var view = Matrix4x4.CreateLookAt(Vector3.Zero, Vector3.UnitX, Vector3.UnitY);
        var visible = WorldFrustum.FromViewProjection(view * Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2f, 1f, 0.1f, 200f));
        WorldParticleEmitter At(float x, float y, uint flags)
        {
            var system = CreateSystem() with { Particle = CreateSystem().Particle with { Flags = flags } };
            return new WorldParticleEmitter(Guid.NewGuid(), new Vector3(x, y, 0), Quaternion.Identity, system, Vector3.Zero);
        }

        int Drawn(params WorldParticleEmitter[] emitters)
        {
            var simulator = new WorldParticleSimulator();
            simulator.SyncEmitters(emitters, generation: 1);
            simulator.Update(0.01f, Vector3.Zero);
            var all = simulator.CaptureBatches(Vector3.Zero, 1000, -Vector3.UnitX).Sum(batch => batch.VertexCount / 6);
            var seen = simulator.CaptureBatches(Vector3.Zero, 1000, -Vector3.UnitX, visible: visible).Sum(batch => batch.VertexCount / 6);
            Assert.Equal(simulator.ParticleCount, all);
            Assert.Equal(all - seen, simulator.LastOutsideView);
            return seen;
        }

        Assert.Equal(5, Drawn(At(10, 0, 0)));
        Assert.Equal(0, Drawn(At(-10, 0, 0)));
        Assert.Equal(5, Drawn(At(10, 0, 0), At(-10, 0, 0), At(10, 30, 0)));
        // Its middle is just outside, its corner reaches in
        Assert.Equal(5, Drawn(At(10, 10.2f, 0)));
        Assert.Equal(5, Drawn(At(-10, 0, 0x400)));
    }

    [Fact]
    public void TheSearchForDrawGroupsGoesOnFromTheLastFrameAndFindsItsWayBack()
    {
        WorldParticleEmitter Emitter()
        {
            var system = CreateSystem() with { Pattern = 0x02, BurstRadius = 1f, BurstPartCount = 60, BurstSpeedMinimum = 1, BurstSpeedMaximum = 6, TextureId = Guid.NewGuid() };
            return new WorldParticleEmitter(Guid.NewGuid(), new Vector3(20, 0, 0), Quaternion.Identity, system, Vector3.Zero);
        }

        var simulator = new WorldParticleSimulator();
        var emitters = Enumerable.Range(0, 4).Select(_ => Emitter()).ToArray();
        simulator.SyncEmitters(emitters, generation: 1);
        simulator.Update(0.2f, Vector3.Zero);
        var first = simulator.CaptureBatches(Vector3.Zero, 1000, -Vector3.UnitX).Select(batch => batch.VertexCount).ToArray();
        var needed = simulator.LastRunOverlapTolerance;
        Assert.True(needed > 0.125f);
        Assert.Equal(first, simulator.CaptureBatches(Vector3.Zero, 1000, -Vector3.UnitX).Select(batch => batch.VertexCount));
        Assert.Equal(needed, simulator.LastRunOverlapTolerance);

        simulator.SyncEmitters([], generation: 2);
        simulator.SyncEmitters([emitters[0]], generation: 2);
        simulator.Update(0.2f, Vector3.Zero);
        for (var frame = 0; frame < 8; frame++)
        {
            simulator.CaptureBatches(Vector3.Zero, 1000, -Vector3.UnitX);
        }

        Assert.Equal(0f, simulator.LastRunOverlapTolerance);
    }

    [Theory]
    [InlineData(new[] { 2f, 5f, 20f }, 100f, float.PositiveInfinity)]
    [InlineData(new[] { 500f, 5f, 300f, 15f }, 100f, 40f)]
    [InlineData(new[] { 50f, 50f }, 20f, 10f)]
    [InlineData(new float[0], 20f, float.PositiveInfinity)]
    public void EverySourceMayKeepTheSameNumber(float[] wanted, float available, float share)
    {
        Assert.Equal(share, WorldParticleSimulator.FindFairShare([.. wanted], available));
    }

    [Fact]
    public void ACloudShareThinsTheLoadingCloudAndNothingElse()
    {
        int Count(Guid texture)
        {
            var simulator = new WorldParticleSimulator { CloudShare = 0.25f };
            var system = CreateSystem() with { BurstPartCount = 1, BurstRate = 0.05f, TextureId = texture };
            simulator.SyncEmitters([new WorldParticleEmitter(Guid.NewGuid(), Vector3.Zero, Quaternion.Identity, system, Vector3.Zero)], generation: 1);
            for (var step = 0; step < 400; step++)
            {
                simulator.Update(0.02f, Vector3.Zero);
            }

            return simulator.CaptureBatches(Vector3.Zero, 1000).Sum(batch => batch.VertexCount / 6);
        }

        var whole = Count(Guid.NewGuid());
        Assert.InRange(Count(WorldCloudParticleTexture.Id), whole / 5, whole / 3);
    }

    [Fact]
    public void PuffsOnTopOfEachOtherAreThinnedAndEachStandsForMore()
    {
        var system = CreateSystem() with { BurstPartCount = 1, BurstRate = 0.02f };
        system = system with { Particle = system.Particle with { StartColor = new Vector4(1, 1, 1, 0.3f), EndColor = new Vector4(1, 1, 1, 0.3f) } };
        (int Count, float Alpha, float Wanted, float Drawn) Capture(float limit, float distance)
        {
            var simulator = new WorldParticleSimulator { CoverLimit = limit };
            simulator.SyncEmitters([new WorldParticleEmitter(Guid.NewGuid(), Vector3.Zero, Quaternion.Identity, system, Vector3.Zero)], generation: 1);
            var view = WorldParticleView.Create(new Vector3(0, 0, distance), -Vector3.UnitZ, 1f, 1f);
            IReadOnlyList<WorldParticleBatch> batches = [];
            for (var step = 0; step < 400; step++)
            {
                simulator.Update(0.02f, Vector3.Zero);
                batches = simulator.CaptureBatches(view.Position, 1000, Vector3.UnitZ, view: view);
            }

            return (batches.Sum(batch => batch.VertexCount / 6), batches.Max(batch => batch.Vertices.Take(batch.VertexCount).Max(vertex => vertex.Color.W)),
                simulator.Cover.Wanted, simulator.Cover.Drawn);
        }

        var whole = Capture(float.PositiveInfinity, 1f);
        var thinned = Capture(2f, 1f);
        Assert.True(thinned.Wanted > 4f);
        Assert.InRange(thinned.Drawn, 1f, 2.6f);
        Assert.True(thinned.Count < whole.Count / 2);
        Assert.Equal(0.3f, whole.Alpha, 3);
        Assert.InRange(thinned.Alpha, 0.6f, 1f);

        // From afar they cover little
        Assert.Equal(whole.Count, Capture(2f, 20f).Count);
    }

    [Fact]
    public void AParticleCoversWhatIsSeenOfIt()
    {
        var view = WorldParticleView.Create(Vector3.Zero, -Vector3.UnitZ, MathF.PI / 2, 1f);
        Assert.Equal(1f, view.CoveredShare(new Vector3(0, 0, -1), new Vector2(50, 50)), 3);
        Assert.Equal(0.25f, view.CoveredShare(new Vector3(0, 0, -1), new Vector2(1, 1)), 3);
        // Half of it is beside the picture
        Assert.Equal(0.125f, view.CoveredShare(new Vector3(1, 0, -1), new Vector2(1, 1)), 3);
        Assert.Equal(0f, view.CoveredShare(new Vector3(5, 0, -1), new Vector2(1, 1)), 3);
    }

    [Fact]
    public void ALowLimitThinsTheCloudAndLeavesTheSmallEffectWhole()
    {
        var small = CreateSystem() with { BurstPartCount = 1, BurstRate = 0.2f };
        var cloud = CreateSystem() with { BurstPartCount = 50, BurstRate = 0.05f };
        (int Small, int Cloud) Count(bool fair)
        {
            var simulator = new WorldParticleSimulator { Limit = 100, SharesFairly = fair };
            simulator.SyncEmitters(
                [
                    new WorldParticleEmitter(Guid.NewGuid(), Vector3.Zero, Quaternion.Identity, cloud, Vector3.Zero),
                    new WorldParticleEmitter(Guid.NewGuid(), Vector3.One, Quaternion.Identity, small, Vector3.Zero),
                ],
                generation: 1);
            for (var step = 0; step < 400; step++)
            {
                simulator.Update(0.02f, Vector3.Zero);
            }

            var batches = simulator.CaptureBatches(Vector3.Zero, 1000);
            int Of(Guid texture) => batches.Where(batch => batch.TextureId == texture).Sum(batch => batch.VertexCount / 6);
            return (Of(small.TextureId), Of(cloud.TextureId));
        }

        var fair = Count(true);
        Assert.InRange(fair.Small, 4, 6);
        Assert.InRange(fair.Cloud, 40, 95);
        Assert.True(Count(false).Small < fair.Small);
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
