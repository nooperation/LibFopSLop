using System.Numerics;
using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldParticleTests
{
    [Fact]
    public void CapturedVerticesCarryTheViewNormalInTheGpuLayout()
    {
        var system = CreateSystem();
        var emitter = new WorldParticleEmitter(Guid.NewGuid(), Vector3.Zero, Quaternion.Identity, system, Vector3.Zero);
        var simulator = new WorldParticleSimulator();
        simulator.SyncEmitters([emitter], generation: 1);
        simulator.Update(0.05f, Vector3.Zero);

        var viewNormal = Vector3.Normalize(new Vector3(0.3f, 1f, -0.2f));
        var batches = simulator.CaptureBatches(new Vector3(0, 0, 10), 1000, viewNormal);
        var vertices = batches
            .SelectMany(batch => batch.Vertices.Take(batch.VertexCount))
            .ToArray();
        Assert.NotEmpty(vertices);
        Assert.All(vertices, vertex =>
            Assert.InRange(Vector3.Distance(vertex.Normal, viewNormal), 0f, 0.0005f));

        // The renderer uploads this struct as-is (position, normal, UV, colour), so its size is
        // part of the GPU contract: 12 floats = the particle shader's vertex stride.
        Assert.Equal(12 * sizeof(float), Marshal.SizeOf<WorldParticleVertex>());
    }

    [Fact]
    public void TheLimitStopsNewParticlesAndZeroRemovesAll()
    {
        var emitter = new WorldParticleEmitter(Guid.NewGuid(), Vector3.Zero, Quaternion.Identity, CreateSystem(), Vector3.Zero);
        var simulator = new WorldParticleSimulator { Limit = 3 };
        simulator.SyncEmitters([emitter], generation: 1);

        simulator.Update(0.01f, Vector3.Zero);
        Assert.Equal(3, simulator.ParticleCount);

        simulator.Limit = 0;
        Assert.Equal(0, simulator.ParticleCount);
        simulator.Update(0.25f, Vector3.Zero);
        Assert.Equal(0, simulator.ParticleCount);

        simulator.Limit = WorldParticleSimulator.UsualLimit;
        for (var update = 0; update < 8; update++)
        {
            simulator.Update(0.25f, Vector3.Zero);
        }

        Assert.NotEqual(0, simulator.ParticleCount);
    }

    [Fact]
    public void EmitterBurstsGenerateCameraFacingBillboardsAndExpire()
    {
        var system = CreateSystem() with { MaxAge = 0.5f };
        var emitter = new WorldParticleEmitter(Guid.NewGuid(), Vector3.Zero, Quaternion.Identity, system, Vector3.Zero);
        var simulator = new WorldParticleSimulator();
        simulator.SyncEmitters([emitter], generation: 1);

        simulator.Update(0.01f, Vector3.Zero);
        var batches = simulator.CaptureBatches(new Vector3(0, 0, 10), 64);

        Assert.Equal(5, simulator.ParticleCount);
        var batch = Assert.Single(batches);
        Assert.Equal(system.TextureId, batch.TextureId);
        Assert.Equal(7, batch.BlendSource);
        Assert.Equal(9, batch.BlendDest);
        Assert.Equal(30, batch.VertexCount);
        var vertices = batch.Vertices.AsSpan(0, batch.VertexCount).ToArray();
        Assert.Contains(vertices, vertex => vertex.TextureCoordinate == Vector2.Zero);
        Assert.Contains(vertices, vertex => vertex.TextureCoordinate == Vector2.One);
        Assert.All(vertices, vertex => Assert.True(float.IsFinite(vertex.Position.X)));

        for (var update = 0; update < 8; update++)
        {
            simulator.Update(0.25f, Vector3.Zero);
        }

        Assert.Equal(0, simulator.ParticleCount);
    }

    [Fact]
    public void EmitterStateSurvivesSceneSyncButResetsAcrossGenerations()
    {
        var system = CreateSystem();
        var emitter = new WorldParticleEmitter(Guid.NewGuid(), Vector3.Zero, Quaternion.Identity, system, Vector3.Zero);
        var simulator = new WorldParticleSimulator();
        simulator.SyncEmitters([emitter], generation: 1);
        simulator.Update(0.01f, Vector3.Zero);

        simulator.SyncEmitters([emitter with { Position = new Vector3(4, 0, 0) }], generation: 1);
        Assert.Equal(1, simulator.EmitterCount);
        Assert.Equal(5, simulator.ParticleCount);

        simulator.SyncEmitters([emitter], generation: 2);
        Assert.Equal(1, simulator.EmitterCount);
        Assert.Equal(0, simulator.ParticleCount);
    }

    [Fact]
    public void EmittersOwnedByMutedResidentsStopAndResume()
    {
        // LLViewerPartSim stops updating a source whose owner is on the mute list
        // (llviewerpartsim.cpp:738-746). Worn attachments carry the avatar's owner id.
        var mutedOwner = new Guid("11111111-2222-3333-4444-555555555555");
        var openOwner = new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa");
        var system = CreateSystem();
        var muted = new WorldParticleEmitter(Guid.NewGuid(), Vector3.Zero, Quaternion.Identity, system, Vector3.Zero)
        {
            OwnerId = mutedOwner,
        };
        var open = new WorldParticleEmitter(Guid.NewGuid(), new Vector3(4, 0, 0), Quaternion.Identity, system, Vector3.Zero)
        {
            OwnerId = openOwner,
        };
        var mutedOwners = new HashSet<Guid> { mutedOwner };
        var simulator = new WorldParticleSimulator();

        simulator.SyncEmitters([muted, open], generation: 1, mutedOwners);
        simulator.Update(0.01f, Vector3.Zero);
        Assert.Equal(1, simulator.EmitterCount);
        Assert.Equal(5, simulator.ParticleCount);

        // Unmuting brings the source back on the next sync without a scene generation change.
        simulator.SyncEmitters([muted, open], generation: 1);
        Assert.Equal(2, simulator.EmitterCount);

        // Owner-less sources (fixture/local content) are never filtered.
        var ownerless = new WorldParticleEmitter(Guid.NewGuid(), Vector3.Zero, Quaternion.Identity, system, Vector3.Zero);
        simulator.SyncEmitters([ownerless], generation: 2, mutedOwners);
        Assert.Equal(1, simulator.EmitterCount);
    }

    [Fact]
    public void ParticleRaysReportTheSourceOwner()
    {
        // The right-click particle pick walks the live particles and returns the source owner for
        // Block Particle Owner (LLViewerWindow's mParticleOwnerID).
        var ownerId = new Guid("12345678-1234-1234-1234-123456789abc");
        var system = CreateSystem();
        var emitter = new WorldParticleEmitter(
            Guid.NewGuid(),
            new Vector3(10, 20, 30),
            Quaternion.Identity,
            system,
            new Vector3(10, 20, 30))
        {
            OwnerId = ownerId,
        };
        var simulator = new WorldParticleSimulator();
        simulator.SyncEmitters([emitter], generation: 1);
        simulator.Update(0.01f, Vector3.Zero);
        Assert.True(simulator.ParticleCount > 0);

        // A ray through the burst (region coords, looking along +Y) hits the particles.
        Assert.True(simulator.TryPickParticleOwner(
            new WorldRay(new Vector3(10, 10, 30), Vector3.UnitY),
            out var pickedOwner));
        Assert.Equal(ownerId, pickedOwner);

        // A ray far to the side misses every billboard.
        Assert.False(simulator.TryPickParticleOwner(
            new WorldRay(new Vector3(90, 10, 30), Vector3.UnitY),
            out _));
    }

    [Fact]
    public void TargetsPositionParticlesFollowAMovingSource()
    {
        // A source with no target object targets its own render position every frame
        // (llviewerpartsource.cpp:187-190), so existing particles must follow the source too.
        var system = CreateSystem() with
        {
            Pattern = 0x01,
            BurstRate = 100f,
            Particle = new WorldParticleData
            {
                MaxAge = 2f,
                Flags = 0x40,
                StartColor = Vector4.One,
                EndColor = Vector4.One,
                StartScale = new Vector2(0.1f, 0.1f),
                EndScale = new Vector2(0.1f, 0.1f),
            },
        };
        var emitter = new WorldParticleEmitter(Guid.NewGuid(), Vector3.Zero, Quaternion.Identity, system, Vector3.Zero);
        var simulator = new WorldParticleSimulator();
        simulator.SyncEmitters([emitter], generation: 1);
        simulator.Update(0.01f, Vector3.Zero);
        Assert.True(simulator.ParticleCount > 0);

        simulator.MoveEmitter(emitter.ObjectId, new Vector3(4, 0, 0), Quaternion.Identity);
        for (var step = 0; step < 20; step++)
        {
            simulator.Update(0.05f, Vector3.Zero);
        }

        var positions = simulator.CaptureBatches(new Vector3(0, 0, 10), 1000)
            .SelectMany(batch => batch.Vertices.Take(batch.VertexCount))
            .Select(vertex => vertex.Position)
            .ToArray();
        Assert.NotEmpty(positions);
        // The particles started at the origin and must now be pulled toward the moved source (+X).
        Assert.All(positions, position => Assert.True(position.X > 0.5f, $"position was {position}"));
    }

    [Fact]
    public void StartAgeTicksPreserveLiveEmitterState()
    {
        var system = CreateSystem();
        var emitter = new WorldParticleEmitter(Guid.NewGuid(), Vector3.Zero, Quaternion.Identity, system, Vector3.Zero);
        var simulator = new WorldParticleSimulator();
        simulator.SyncEmitters([emitter], generation: 1);
        simulator.Update(0.01f, Vector3.Zero);

        // Worn emitters resync regularly; their source age advances with the object clock.
        var ticked = emitter with
        {
            Position = new Vector3(1, 0, 0),
            System = system with { StartAge = system.StartAge + 0.5f },
        };
        simulator.SyncEmitters([ticked], generation: 1);

        Assert.Equal(1, simulator.EmitterCount);
        Assert.Equal(5, simulator.ParticleCount);
    }

    [Fact]
    public void ParticleSimulationIsDeterministicForTheSameEmitterAndStepSequence()
    {
        var first = SimulateExplosion();
        var second = SimulateExplosion();

        Assert.Equal(first.Count, second.Count);
        for (var index = 0; index < first.Count; index++)
        {
            Assert.Equal(first[index], second[index]);
        }
    }

    [Fact]
    public void MeshBuilderCollectsParticleEmittersAndResolvesTargets()
    {
        var emitterId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var textureId = Guid.NewGuid();
        var particles = CreateSystem() with { TextureId = textureId, TargetId = targetId };
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(emitterId, new Vector3(10, 10, 20)) with
        {
            LocalId = 1,
            Particles = particles,
        });
        scene.AddOrUpdate(CreateObject(targetId, new Vector3(14, 10, 22)) with
        {
            LocalId = 2,
        });

        var mesh = WorldMeshBuilder.Build(scene.Capture(), new Vector3(10, 10, 22), 64);

        var emitter = Assert.Single(mesh.ParticleEmitters);
        Assert.Equal(new Vector3(10, 10, 20), emitter.Position);
        Assert.Equal(new Vector3(14, 10, 22), emitter.TargetPosition);
        Assert.Equal(textureId, emitter.System.TextureId);
    }

    [Fact]
    public void MeshBuilderKeepsEveryLocalLightAsANearestFirstCandidate()
    {
        var scene = new WorldScene();
        for (var index = 0; index < 12; index++)
        {
            scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(index * 2, 0, 0)) with
            {
                LocalId = (uint)(index + 1),
                Light = new WorldLocalLight(new Vector3(1, 0.5f, 0.25f), 10, 0, 0.5f),
            });
        }

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 64);

        // The renderer picks the eight it uploads every frame; the mesh keeps all candidates (up to 256).
        Assert.Equal(12, mesh.Lights.Count);
        Assert.Equal(SecondLifeCoordinates.ToRenderPosition(Vector3.Zero), mesh.Lights[0].Position);
        Assert.Equal(SecondLifeCoordinates.ToRenderPosition(new Vector3(22, 0, 0)), mesh.Lights[^1].Position);
        Assert.All(mesh.Lights, light => Assert.NotEqual(Guid.Empty, light.ObjectId));
    }

    [Fact]
    public void LightsAndParticleSourcesOnAttachmentsAreFlagged()
    {
        // RenderAttachedLights/RenderAttachedParticles test the source prim's own attachment state
        // (LLVOVolume::isAttachment), so the flag must reach the light and emitter candidates.
        var scene = new WorldScene();
        var avatarId = Guid.NewGuid();
        var groundId = Guid.NewGuid();
        var wornId = Guid.NewGuid();
        scene.AddOrUpdate(new WorldSceneObject(avatarId, 50, 0, new Vector3(10, 10, 20), Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Avatar, Vector4.One));
        scene.AddOrUpdate(CreateObject(groundId, new Vector3(12, 10, 20)) with
        {
            LocalId = 51,
            Light = new WorldLocalLight(Vector3.One, 10, 0, 0.5f),
            Particles = CreateSystem(),
        });
        scene.AddOrUpdate(CreateObject(wornId, Vector3.Zero) with
        {
            LocalId = 52,
            ParentLocalId = 50,
            AttachmentPoint = 2,
            Light = new WorldLocalLight(Vector3.One, 10, 0, 0.5f),
            Particles = CreateSystem(),
        });

        var mesh = WorldMeshBuilder.Build(scene.Capture(), new Vector3(10, 10, 22), 64);

        Assert.False(Assert.Single(mesh.Lights, light => light.ObjectId == groundId).IsAttachment);
        Assert.True(Assert.Single(mesh.Lights, light => light.ObjectId == wornId).IsAttachment);
        Assert.False(Assert.Single(mesh.ParticleEmitters, emitter => emitter.ObjectId == groundId).IsAttachment);
        Assert.True(Assert.Single(mesh.ParticleEmitters, emitter => emitter.ObjectId == wornId).IsAttachment);
    }

    [Fact]
    public void VelocityOrientedParticlesStretchAlongTheirMotion()
    {
        var system = CreateSystem() with
        {
            Pattern = 0x04,
            BurstPartCount = 1,
            BurstSpeedMinimum = 1,
            BurstSpeedMaximum = 1,
            Particle = CreateSystem().Particle with
            {
                Flags = 0x20,
                StartScale = new Vector2(1, 4),
                EndScale = new Vector2(1, 4),
            },
        };
        var emitter = new WorldParticleEmitter(
            Guid.NewGuid(),
            Vector3.Zero,
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2),
            system,
            Vector3.Zero);
        var simulator = new WorldParticleSimulator();
        simulator.SyncEmitters([emitter], generation: 1);
        simulator.Update(0.01f, Vector3.Zero);

        var batch = Assert.Single(simulator.CaptureBatches(new Vector3(0, 0, 10), 64));
        var vertices = batch.Vertices.AsSpan(0, batch.VertexCount).ToArray();

        var xExtent = vertices.Max(vertex => vertex.Position.X) - vertices.Min(vertex => vertex.Position.X);
        var yExtent = vertices.Max(vertex => vertex.Position.Y) - vertices.Min(vertex => vertex.Position.Y);
        Assert.InRange(xExtent, 3.9f, 4.1f);
        Assert.InRange(yExtent, 0.9f, 1.1f);
    }

    [Fact]
    public void BeamFlagParticlesAreOrdinaryBillboards()
    {
        // LL_PART_BEAM_MASK is declared (llpartdata.h:111) but read nowhere in the official viewer.
        var system = CreateSystem() with
        {
            Particle = CreateSystem().Particle with
            {
                Flags = 0x200,
                StartScale = new Vector2(1, 1),
                EndScale = new Vector2(1, 1),
            },
        };
        var emitter = new WorldParticleEmitter(
            Guid.NewGuid(),
            Vector3.Zero,
            Quaternion.Identity,
            system,
            new Vector3(0, 0, 5));
        var simulator = new WorldParticleSimulator();
        simulator.SyncEmitters([emitter], generation: 1);
        simulator.Update(0.01f, Vector3.Zero);

        var batch = Assert.Single(simulator.CaptureBatches(new Vector3(0, 0, 10), 64));
        var vertices = batch.Vertices.AsSpan(0, batch.VertexCount).ToArray();

        var xExtent = vertices.Max(vertex => vertex.Position.X) - vertices.Min(vertex => vertex.Position.X);
        var yExtent = vertices.Max(vertex => vertex.Position.Y) - vertices.Min(vertex => vertex.Position.Y);
        Assert.InRange(xExtent, 0.9f, 1.1f);
        Assert.InRange(yExtent, 0.9f, 1.1f);
    }

    [Fact]
    public void CapturedParticlesAreOrderedFarthestFirst()
    {
        var texture = Guid.NewGuid();
        var nearSystem = CreateSystem() with { TextureId = texture, BurstPartCount = 1 };
        var farSystem = CreateSystem() with { TextureId = texture, BurstPartCount = 1 };
        var simulator = new WorldParticleSimulator();
        simulator.SyncEmitters(
        [
            new WorldParticleEmitter(
                new Guid("00000000-0000-0000-0000-000000000001"),
                Vector3.Zero,
                Quaternion.Identity,
                nearSystem,
                Vector3.Zero),
            new WorldParticleEmitter(
                new Guid("00000000-0000-0000-0000-000000000002"),
                new Vector3(0, 0, -10),
                Quaternion.Identity,
                farSystem,
                Vector3.Zero),
        ], generation: 1);
        simulator.Update(0.01f, Vector3.Zero);

        var batch = Assert.Single(simulator.CaptureBatches(new Vector3(0, 0, 10), 64));
        Assert.Equal(12, batch.VertexCount);
        var vertices = batch.Vertices;
        var firstQuadCenter = (vertices[0].Position + vertices[1].Position + vertices[2].Position
            + vertices[3].Position + vertices[4].Position + vertices[5].Position) / 6f;
        var expectedFar = SecondLifeCoordinates.ToRenderPosition(new Vector3(0, 0, -10));
        Assert.InRange(Vector3.Distance(firstQuadCenter, expectedFar), 0f, 0.01f);
    }

    [Fact]
    public void ParticleBlendFunctionsMapToOpenGlEnums()
    {
        Assert.Equal(0x0001u, MapBlend(0));
        Assert.Equal(0x0000u, MapBlend(1));
        Assert.Equal(0x0306u, MapBlend(2));
        Assert.Equal(0x0300u, MapBlend(3));
        Assert.Equal(0x0307u, MapBlend(4));
        Assert.Equal(0x0301u, MapBlend(5));
        Assert.Equal(0x0302u, MapBlend(7));
        Assert.Equal(0x0303u, MapBlend(9));
        Assert.Equal(0x0302u, MapBlend(6));
    }

    [Fact]
    public void InstancedBillboardsMatchLegacyQuadsAndUseCompactLayout()
    {
        var system = CreateSystem();
        var simulator = new WorldParticleSimulator();
        simulator.SyncEmitters(
        [
            new WorldParticleEmitter(Guid.NewGuid(), Vector3.Zero, Quaternion.Identity, system, Vector3.Zero),
            new WorldParticleEmitter(Guid.NewGuid(), new Vector3(3, 0, 0), Quaternion.Identity, system, Vector3.Zero),
        ], generation: 1);
        simulator.Update(0.01f, Vector3.Zero);
        var viewNormal = Vector3.Normalize(new Vector3(0.2f, 0.9f, -0.3f));
        var camera = new Vector3(0, 0, 10);

        var legacySnapshot = simulator.CaptureBatches(camera, 1000, viewNormal)
            .Select(batch => (
                batch.TextureId,
                batch.BlendSource,
                batch.BlendDest,
                batch.Fullbright,
                VertexCount: batch.VertexCount,
                Vertices: batch.Vertices.AsSpan(0, batch.VertexCount).ToArray()))
            .ToArray();
        var instancedBatches = simulator.CaptureBatches(camera, 1000, viewNormal, instancedBillboards: true);

        Assert.Equal(13 * sizeof(float), Marshal.SizeOf<WorldParticleInstance>());
        Assert.Equal(legacySnapshot.Length, instancedBatches.Count);
        for (var batchIndex = 0; batchIndex < legacySnapshot.Length; batchIndex++)
        {
            var legacy = legacySnapshot[batchIndex];
            var instanced = instancedBatches[batchIndex];
            Assert.True(instanced.UsesInstancing);
            Assert.Equal(0, instanced.VertexCount);
            Assert.Equal(legacy.VertexCount / 6, instanced.InstanceCount);
            Assert.Equal(legacy.TextureId, instanced.TextureId);
            Assert.Equal(legacy.BlendSource, instanced.BlendSource);
            Assert.Equal(legacy.BlendDest, instanced.BlendDest);
            Assert.Equal(legacy.Fullbright, instanced.Fullbright);

            int[] corners = [-1, -1, 1, -1, 1, 1, -1, -1, 1, 1, -1, 1];
            var instances = instanced.Instances.AsSpan(0, instanced.InstanceCount);
            for (var instanceIndex = 0; instanceIndex < instances.Length; instanceIndex++)
            {
                var instance = instances[instanceIndex];
                for (var corner = 0; corner < 6; corner++)
                {
                    var vertex = legacy.Vertices[instanceIndex * 6 + corner];
                    var reconstructed = instance.Position
                        + instance.Right * corners[corner * 2]
                        + instance.Up * corners[corner * 2 + 1];
                    Assert.InRange(Vector3.Distance(reconstructed, vertex.Position), 0f, 0.0005f);
                    Assert.InRange(Vector4.Distance(instance.Color, vertex.Color), 0f, 0.0005f);
                    Assert.Equal(vertex.TextureCoordinate, new Vector2((corners[corner * 2] + 1) / 2f, (corners[corner * 2 + 1] + 1) / 2f));
                }
            }
        }
    }

    [Fact]
    public void InstancedCaptureFallsBackToLegacyVerticesForRibbons()
    {
        var beamSystem = CreateSystem() with
        {
            Particle = CreateSystem().Particle with
            {
                Flags = 0x400,
                StartScale = new Vector2(1, 1),
                EndScale = new Vector2(1, 1),
            },
        };
        var simulator = new WorldParticleSimulator();
        simulator.SyncEmitters(
        [
            new WorldParticleEmitter(Guid.NewGuid(), Vector3.Zero, Quaternion.Identity, beamSystem, new Vector3(0, 0, 5)),
        ], generation: 1);
        simulator.Update(0.01f, Vector3.Zero);

        var legacy = Assert.Single(simulator.CaptureBatches(new Vector3(0, 0, 10), 64));
        var fallback = Assert.Single(simulator.CaptureBatches(new Vector3(0, 0, 10), 64, instancedBillboards: true));
        Assert.False(fallback.UsesInstancing);
        Assert.Equal(legacy.VertexCount, fallback.VertexCount);
        Assert.Equal(fallback.VertexCount, fallback.Vertices.AsSpan(0, fallback.VertexCount).Length);
        Assert.Same(legacy.Vertices, fallback.Vertices);
    }

    [Fact]
    public void ParticlesSampleTheirOwnRegionsWindLattice()
    {
        // A source in a neighbour region must use that region's wind (llviewerpartsim.cpp:347 samples
        // regionp->mWind); the agent region's field is only a fallback.
        var drifted = SimulateWindDrift(useRegionWind: true);
        var still = SimulateWindDrift(useRegionWind: false);
        Assert.True(drifted > still + 0.1f, $"expected neighbour-region wind drift, got {drifted:0.###} vs {still:0.###}");
    }

    private static float SimulateWindDrift(bool useRegionWind)
    {
        var regionHandle = 0x0000040100000800UL;
        var system = CreateSystem() with
        {
            Particle = new WorldParticleData
            {
                Flags = 0x08, // wind
                MaxAge = 10,
                StartColor = Vector4.One,
                EndColor = Vector4.One,
                StartScale = new Vector2(0.5f, 0.5f),
                EndScale = new Vector2(0.5f, 0.5f),
            },
        };
        var emitter = new WorldParticleEmitter(Guid.NewGuid(), Vector3.Zero, Quaternion.Identity, system, Vector3.Zero)
        {
            RegionHandle = regionHandle,
        };
        var simulator = new WorldParticleSimulator();
        simulator.SyncEmitters([emitter], generation: 1);
        var regionWinds = useRegionWind
            ? new Dictionary<ulong, WorldWindField> { [regionHandle] = UniformWind(10f) }
            : null;
        for (var step = 0; step < 40; step++)
        {
            simulator.Update(0.05f, UniformWind(0f), regionWinds);
        }

        var batches = simulator.CaptureBatches(new Vector3(0, 0, 10), 1000);
        return batches.SelectMany(batch => batch.Vertices.Take(batch.VertexCount)).Average(vertex => vertex.Position.X);
    }

    private static WorldWindField UniformWind(float velocity)
    {
        var velocityX = new float[16 * 16];
        var velocityY = new float[16 * 16];
        Array.Fill(velocityX, velocity);
        Array.Fill(velocityY, 0f);
        return new WorldWindField(velocityX, velocityY);
    }

    [Fact]
    public void RecycledParticlesStartFromTheirNewSourceWithoutStaleFollowOffsets()
    {
        // Fast follow-source particles build large PositionOffsets, expire and return to the pool.
        var simulator = new WorldParticleSimulator();
        var fast = CreateSystem() with
        {
            Pattern = 0x02,
            BurstSpeedMinimum = 20,
            BurstSpeedMaximum = 20,
            BurstPartCount = 30,
            Particle = CreateSystem().Particle with { Flags = 0x10, MaxAge = 0.2f },
        };
        simulator.SyncEmitters([new WorldParticleEmitter(Guid.NewGuid(), new Vector3(10, 10, 10), Quaternion.Identity, fast, Vector3.Zero)], generation: 1);
        for (var step = 0; step < 5; step++)
        {
            simulator.Update(0.05f, Vector3.Zero);
        }

        simulator.SyncEmitters([], generation: 1);
        for (var step = 0; step < 10; step++)
        {
            simulator.Update(0.05f, Vector3.Zero);
        }

        Assert.Empty(simulator.CaptureBatches(Vector3.Zero, 1000, Vector3.UnitY, instancedBillboards: true));

        // A still follow-source drop emitter elsewhere reuses those instances; every particle must sit on it.
        var source = new Vector3(50, 60, 20);
        var still = CreateSystem() with { Particle = CreateSystem().Particle with { Flags = 0x10, MaxAge = 10 } };
        simulator.SyncEmitters([new WorldParticleEmitter(Guid.NewGuid(), source, Quaternion.Identity, still, Vector3.Zero)], generation: 1);
        simulator.Update(0.05f, Vector3.Zero);
        simulator.Update(0.05f, Vector3.Zero);

        var instances = simulator.CaptureBatches(Vector3.Zero, 1000, Vector3.UnitY, instancedBillboards: true)
            .SelectMany(batch => batch.Instances!.Take(batch.InstanceCount))
            .ToArray();
        Assert.NotEmpty(instances);
        var expected = SecondLifeCoordinates.ToRenderPosition(source);
        Assert.All(instances, instance => Assert.InRange(Vector3.Distance(instance.Position, expected), 0f, 0.0001f));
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

    private static List<Vector3> SimulateExplosion()
    {
        var system = CreateSystem() with
        {
            Pattern = 0x02,
            BurstSpeedMinimum = 1,
            BurstSpeedMaximum = 3,
            BurstRadius = 1,
        };
        var emitter = new WorldParticleEmitter(Guid.NewGuid(), new Vector3(1, 2, 3), Quaternion.Identity, system, Vector3.Zero);
        var simulator = new WorldParticleSimulator();
        simulator.SyncEmitters([emitter], generation: 1);
        var positions = new List<Vector3>();
        for (var step = 0; step < 10; step++)
        {
            simulator.Update(0.05f, Vector3.Zero);
            var batches = simulator.CaptureBatches(Vector3.Zero, 1000);
            positions.AddRange(batches
                .SelectMany(batch => batch.Vertices.Take(batch.VertexCount))
                .Select(vertex => vertex.Position));
        }

        return positions;
    }

    private static uint MapBlend(byte blend)
    {
        var method = typeof(WorldViewport).GetMethod(
            "ToOpenGlBlend",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(method);
        return Assert.IsType<uint>(method.Invoke(null, [blend, false]));
    }

    private static WorldSceneObject CreateObject(Guid id, Vector3 position)
    {
        return new WorldSceneObject(
            id,
            1,
            0,
            position,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One);
    }
}
