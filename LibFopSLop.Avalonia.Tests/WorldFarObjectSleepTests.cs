using System.Numerics;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldFarObjectSleepTests
{
    private const float Range = 80f;

    private static WorldSceneObject Prim(uint localId, uint parent = 0) =>
        new(Guid.NewGuid(), localId, parent, Vector3.Zero, Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Box, Vector4.One);

    /// <summary>One pass; returns the ids of the objects that were looked at.</summary>
    private static uint[] Pass(WorldFarObjectSleep sleep, IEnumerable<WorldSceneObject> objects, float beyond, float cameraX = 0, long generation = 1, float range = Range)
    {
        var seen = new List<uint>();
        sleep.Begin(generation, range, new Vector3(cameraX, 0, 0));
        foreach (var worldObject in objects)
        {
            if (sleep.IsAsleep(worldObject) == false)
            {
                seen.Add(worldObject.LocalId);
                sleep.Record(worldObject, beyond);
            }
        }

        return [.. seen];
    }

    [Fact]
    public void AFarObjectSleepsUntilTheCameraCouldHaveReachedIt()
    {
        var sleep = new WorldFarObjectSleep();
        WorldSceneObject[] objects = [Prim(1), Prim(2)];

        Assert.Equal([1u, 2u], Pass(sleep, objects, beyond: 10));
        Assert.Empty(Pass(sleep, objects, beyond: 10, cameraX: 6));
        Assert.Equal(2, sleep.Sleeping);
        // There and back: 12 m travelled, though the camera stands where it began
        Assert.Equal([1u, 2u], Pass(sleep, objects, beyond: 10, cameraX: 0));
    }

    [Fact]
    public void AnObjectInRangeNeverSleeps()
    {
        var sleep = new WorldFarObjectSleep();
        WorldSceneObject[] objects = [Prim(1)];

        Assert.Equal([1u], Pass(sleep, objects, beyond: 0));
        Assert.Equal([1u], Pass(sleep, objects, beyond: 0));
        Assert.Equal([1u], Pass(sleep, objects, beyond: float.NaN));
        Assert.Equal([1u], Pass(sleep, objects, beyond: 10));
    }

    [Fact]
    public void AChangedObjectWakesWithItsParts()
    {
        var sleep = new WorldFarObjectSleep();
        // The part of 3 comes before it in the list
        WorldSceneObject[] objects = [Prim(1), Prim(2, parent: 1), Prim(4, parent: 3), Prim(3), Prim(5)];
        // All are new in the first pass, so the parts are looked at once more
        Pass(sleep, objects, beyond: 100);
        Assert.Equal([2u, 4u], Pass(sleep, objects, beyond: 100));

        objects[0] = objects[0] with { Position = Vector3.UnitX };
        objects[3] = objects[3] with { Position = Vector3.UnitX };
        Assert.Equal([1u, 2u, 3u], Pass(sleep, objects, beyond: 100));
        Assert.Equal([2u, 4u], Pass(sleep, objects, beyond: 100));
        Assert.Empty(Pass(sleep, objects, beyond: 100));
    }

    [Fact]
    public void OthersSleepOnWhenAnObjectLeavesOrComes()
    {
        var sleep = new WorldFarObjectSleep();
        var objects = Enumerable.Range(1, 200).Select(id => Prim((uint)id)).ToList();
        Pass(sleep, objects, beyond: 100);

        objects.RemoveRange(20, 5);
        objects[50] = Prim(900);
        objects.Add(Prim(901));
        Assert.Equal([900u, 901u], Pass(sleep, objects, beyond: 100));
    }

    [Fact]
    public void EveryObjectIsLookedAtNowAndThen()
    {
        var sleep = new WorldFarObjectSleep();
        var objects = Enumerable.Range(1, 64).Select(id => Prim((uint)id)).ToArray();
        Pass(sleep, objects, beyond: 1000);
        var seen = new HashSet<uint>();
        var most = 0;
        for (var pass = 0; pass < 2 * WorldFarObjectSleep.MaximumPasses; pass++)
        {
            var looked = Pass(sleep, objects, beyond: 1000);
            most = Math.Max(most, looked.Length);
            seen.UnionWith(looked);
        }

        Assert.Equal(64, seen.Count);
        Assert.True(most <= 8, $"{most} woke in one pass");
    }

    [Fact]
    public void AnotherSceneOrRangeWakesEverything()
    {
        var sleep = new WorldFarObjectSleep();
        WorldSceneObject[] objects = [Prim(1)];
        Pass(sleep, objects, beyond: 100);
        Assert.Empty(Pass(sleep, objects, beyond: 100));

        Assert.Equal([1u], Pass(sleep, objects, beyond: 100, range: Range + 16));
        Assert.Equal([1u], Pass(sleep, objects, beyond: 100, range: Range + 16, generation: 2));
        Assert.Empty(Pass(sleep, objects, beyond: 100, range: Range + 16, generation: 2));
        sleep.Clear();
        Assert.Equal([1u], Pass(sleep, objects, beyond: 100, range: Range + 16, generation: 2));
    }

    [Fact]
    public void OnlyWhatTheRegionPlacedMaySleep()
    {
        var avatar = Prim(1) with { Shape = WorldPrimitiveShape.Avatar };
        var worn = Prim(2, parent: 1) with { AttachmentPoint = 5 };
        var wornPart = Prim(3, parent: 2);
        var sitting = Prim(4) with { Shape = WorldPrimitiveShape.Avatar };
        var root = Prim(5);
        var part = Prim(6, parent: 5);
        var orphan = Prim(7, parent: 99);
        WorldSceneObject[] all = [avatar, worn, wornPart, sitting, root, part, orphan];
        var byLocalId = all.ToDictionary(item => item.LocalId);

        Assert.Equal([5u, 6u], all.Where(item => WorldAttachmentHierarchy.IsPlacedInWorld(item, byLocalId)).Select(item => item.LocalId));
    }

    [Fact]
    public void ADrawnTextureThatIsGoneIsReported()
    {
        var scene = new WorldScene();
        var missing = new HashSet<Guid> { Guid.NewGuid() };
        scene.CollectMissingActiveTextures(missing);
        Assert.Empty(missing);

        var gone = Guid.NewGuid();
        scene.SetActiveTextureIds(new HashSet<Guid> { gone, Guid.Empty });
        scene.CollectMissingActiveTextures(missing);
        Assert.Equal([gone], missing);
    }
}
