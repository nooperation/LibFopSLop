using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldViewerEffectsTests
{
    [Fact]
    public void PointEffectSpawnsAOneMetreHelixAroundItsPosition()
    {
        var source = new Vector3(100, 100, 20);
        var effect = new WorldViewerEffect
        {
            EffectId = Guid.NewGuid(),
            Type = WorldViewerEffectKinds.Point,
            Duration = 0.5f,
            Color = Vector4.One,
            Position = source,
            HasPosition = true,
        };
        var simulator = new WorldViewerEffectSimulator();
        simulator.Sync([effect], _ => null, 0.025f);
        simulator.Sync([effect], _ => null, 0.025f);

        Assert.Equal(2, simulator.ParticleCount);
        var camera = SecondLifeCoordinates.ToRenderPosition(source + new Vector3(0, 0, 10));
        var vertices = simulator.CaptureVertices(camera, 64, out var vertexCount);
        Assert.Equal(12, vertexCount);

        for (var quad = 0; quad < vertexCount / 6; quad++)
        {
            var renderCenter = Vector3.Zero;
            for (var vertex = 0; vertex < 6; vertex++)
            {
                renderCenter += vertices[(quad * 6) + vertex].Position;
            }

            renderCenter /= 6;
            var center = SecondLifeCoordinates.ToSecondLifePosition(renderCenter);
            var horizontalRadius = new Vector2(center.X - source.X, center.Y - source.Y).Length();
            Assert.InRange(horizontalRadius, 0.99f, 1.01f);
            Assert.InRange(center.Z, source.Z - 0.51f, source.Z + 0.51f);
        }
    }

    [Fact]
    public void BeamParticlesInterpolateFromSourceToTargetAndExpire()
    {
        var sourceId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var source = new Vector3(10, 0, 5);
        var target = new Vector3(20, 0, 5);
        var effect = new WorldViewerEffect
        {
            EffectId = Guid.NewGuid(),
            Type = WorldViewerEffectKinds.Beam,
            Duration = 1f,
            Color = Vector4.One,
            SourceId = sourceId,
            TargetId = targetId,
        };
        Vector3? Resolve(Guid id)
        {
            return id == sourceId ? source : id == targetId ? target : null;
        }

        var simulator = new WorldViewerEffectSimulator();
        simulator.Sync([effect], Resolve, 0.025f);
        simulator.Sync([effect], Resolve, 0.25f);
        Assert.True(simulator.ParticleCount > 1);

        var camera = SecondLifeCoordinates.ToRenderPosition(new Vector3(15, 0, 15));
        var vertices = simulator.CaptureVertices(camera, 64, out var vertexCount);
        Assert.True(vertexCount > 0);
        var sawMidpoint = false;
        for (var quad = 0; quad < vertexCount / 6; quad++)
        {
            var renderCenter = Vector3.Zero;
            for (var vertex = 0; vertex < 6; vertex++)
            {
                renderCenter += vertices[(quad * 6) + vertex].Position;
            }

            renderCenter /= 6;
            var center = SecondLifeCoordinates.ToSecondLifePosition(renderCenter);
            Assert.InRange(center.X, source.X - 0.01f, target.X + 0.01f);
            Assert.InRange(center.Y, -0.01f, 0.01f);
            Assert.InRange(center.Z, source.Z - 0.01f, source.Z + 0.01f);
            sawMidpoint |= center.X > source.X + 0.5f && center.X < target.X - 0.5f;
        }

        Assert.True(sawMidpoint);

        // Stop the effect; the remaining particles live at most half a second.
        for (var update = 0; update < 16 && simulator.ParticleCount > 0; update++)
        {
            simulator.Sync([], Resolve, 0.25f);
        }

        Assert.Equal(0, simulator.ParticleCount);
        Assert.Equal(0, simulator.ActiveEffectCount);
    }

    [Fact]
    public void EffectsWithAnUnknownSourceAndNoPositionAreIgnored()
    {
        var effect = new WorldViewerEffect
        {
            EffectId = Guid.NewGuid(),
            Type = WorldViewerEffectKinds.Spiral,
            Duration = 1f,
            Color = Vector4.One,
            SourceId = Guid.NewGuid(),
        };
        var simulator = new WorldViewerEffectSimulator();
        simulator.Sync([effect], _ => null, 0.25f);
        Assert.Equal(0, simulator.ParticleCount);
        Assert.Equal(0, simulator.ActiveEffectCount);
    }

    [Fact]
    public void CaptureDropsParticlesBeyondTheDrawDistance()
    {
        var source = new Vector3(10, 10, 10);
        var effect = new WorldViewerEffect
        {
            EffectId = Guid.NewGuid(),
            Type = WorldViewerEffectKinds.Point,
            Duration = 1f,
            Color = Vector4.One,
            Position = source,
            HasPosition = true,
        };
        var simulator = new WorldViewerEffectSimulator();
        simulator.Sync([effect], _ => null, 0.1f);
        Assert.True(simulator.ParticleCount > 0);
        simulator.CaptureVertices(SecondLifeCoordinates.ToRenderPosition(source), 1f, out var vertexCount);
        Assert.Equal(0, vertexCount);
    }

    [Fact]
    public void StoreKeepsTheLatestRowPerEffectAndClears()
    {
        var store = new WorldViewerEffectStore();
        var effectId = Guid.NewGuid();
        store.Add(new WorldViewerEffect
        {
            EffectId = effectId,
            Type = WorldViewerEffectKinds.Point,
            Duration = 1f,
            Color = Vector4.One,
        });
        store.Add(new WorldViewerEffect
        {
            EffectId = effectId,
            Type = WorldViewerEffectKinds.Sphere,
            Duration = 2f,
            Color = Vector4.One,
        });
        var snapshot = store.Capture();
        var effect = Assert.Single(snapshot);
        Assert.Equal(WorldViewerEffectKinds.Sphere, effect.Type);
        Assert.Equal(1, store.Count);

        store.Clear();
        Assert.Empty(store.Capture());
        Assert.Equal(0, store.Count);
    }
}
