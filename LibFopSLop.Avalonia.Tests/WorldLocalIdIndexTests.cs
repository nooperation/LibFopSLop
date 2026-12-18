using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldLocalIdIndexTests
{
    private static WorldSceneObject Prim(uint localId, uint parentLocalId, Vector3 position, float yaw = 0f) =>
        new(Guid.NewGuid(), localId, parentLocalId, position, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, yaw), new Vector3(1, 2, 3), WorldPrimitiveShape.Box, Vector4.One);

    [Fact]
    public void LookupsMatchADictionaryIncludingDuplicatesAndMisses()
    {
        var objects = new List<WorldSceneObject>();
        for (uint localId = 1; localId <= 40_000; localId += 3)
        {
            objects.Add(Prim(localId, 0, Vector3.Zero));
        }

        // A repeated local id keeps the last object, like the dictionary indexer.
        var duplicate = Prim(7, 0, Vector3.One);
        objects.Add(duplicate);
        var source = objects.ToArray();
        var index = new WorldLocalIdIndex(source);
        var expected = new Dictionary<uint, WorldSceneObject>();
        foreach (var worldObject in source)
        {
            expected[worldObject.LocalId] = worldObject;
        }

        Assert.Equal(expected.Count, index.Count);
        Assert.Same(duplicate, index[7]);
        for (uint localId = 0; localId <= 40_010; localId++)
        {
            Assert.Equal(expected.TryGetValue(localId, out var want), index.TryGetValue(localId, out var got));
            Assert.Same(want, got);
        }

        Assert.Equal(expected.OrderBy(pair => pair.Key), index.OrderBy(pair => pair.Key));
        Assert.Empty(new WorldLocalIdIndex(Array.Empty<WorldSceneObject>()));
    }

    [Fact]
    public void SnapshotTransformsMatchTheUncachedResolverAndIgnoreForeignObjects()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(Prim(10, 0, new Vector3(100, 50, 20), 0.7f));
        scene.AddOrUpdate(Prim(11, 10, new Vector3(1, 2, 0), -0.3f));
        scene.AddOrUpdate(Prim(12, 11, new Vector3(0, 0, 4), 1.1f));
        scene.AddOrUpdate(Prim(13, 99, new Vector3(5, 5, 5)));
        var snapshot = scene.Capture();
        var shared = WorldSnapshotIndex.ObjectsByLocalId(snapshot);
        var plain = snapshot.Objects.ToDictionary(item => item.LocalId);

        // A moved copy of the middle prim that is not in this snapshot resolves against its ancestors,
        // and must not poison the cached entry of the snapshot's own prim.
        var foreign = snapshot.Objects.Single(item => item.LocalId == 11) with { Position = new Vector3(9, 9, 9) };
        Assert.True(WorldSnapshotIndex.TryResolveObjectTransform(foreign, shared, out var foreignTransform));
        Assert.Equal(SecondLifeCoordinates.ResolveObjectTransform(foreign, plain), foreignTransform);

        foreach (var worldObject in snapshot.Objects.Where(item => item.LocalId != 13))
        {
            var reference = SecondLifeCoordinates.ResolveObjectTransform(worldObject, plain);
            Assert.True(WorldSnapshotIndex.TryResolveObjectTransform(worldObject, shared, out var first));
            Assert.True(WorldSnapshotIndex.TryResolveObjectTransform(worldObject, shared, out var memoized));
            Assert.Equal(reference, first);
            Assert.Equal(reference, memoized);
        }

        Assert.True(WorldSnapshotIndex.IsOrphan(snapshot.Objects.Single(item => item.LocalId == 13), shared));
        Assert.False(WorldSnapshotIndex.IsOrphan(snapshot.Objects.Single(item => item.LocalId == 12), shared));
    }
}
