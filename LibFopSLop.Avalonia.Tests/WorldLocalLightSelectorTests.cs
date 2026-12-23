using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldLocalLightSelectorTests
{
    [Fact]
    public void PriorityFollowsCalcLightDist()
    {
        var camera = Vector3.Zero;
        var white = Vector3.One;
        // max(distance - radius, 0)
        Assert.Equal(6f, Priority(camera, new Vector3(10, 0, 0), 4f, white, false), 4);
        Assert.Equal(0f, Priority(camera, new Vector3(3, 0, 0), 4f, white, false), 4);
        // Moving lights: max(dist - radius * 0.25, 0)
        Assert.Equal(5f, Priority(camera, new Vector3(10, 0, 0), 4f, white, true), 4);
        // No colour, no radius, beyond the far clip: excluded.
        Assert.True(Priority(camera, new Vector3(10, 0, 0), 4f, new Vector3(0.01f, 0.01f, 0.01f), false) < 0f);
        Assert.True(Priority(camera, new Vector3(10, 0, 0), 0f, white, false) < 0f);
        Assert.True(Priority(camera, new Vector3(200, 0, 0), 4f, white, false) < 0f);
    }

    [Fact]
    public void LightsBehindTheCameraAreCulledUnlessTheirBoxReachesTheView()
    {
        // Looking down -Z from the origin.
        var view = Matrix4x4.CreateLookAt(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.0f, 1.5f, 0.1f, 64f);
        var frustum = WorldFrustum.FromViewProjection(view * projection);

        Assert.True(frustum.IntersectsBoxNoFarClip(new Vector3(0, 0, -10), 1f));
        Assert.False(frustum.IntersectsBoxNoFarClip(new Vector3(0, 0, 10), 1f));
        // radius * 1.5 box reaching across the near plane stays.
        Assert.True(frustum.IntersectsBoxNoFarClip(new Vector3(0, 0, 3), 4f));
        // Far plane ignored.
        Assert.True(frustum.IntersectsBoxNoFarClip(new Vector3(0, 0, -500), 1f));

        Assert.True(WorldLocalLightSelector<int>.LightPriority(Vector3.Zero, new Vector3(0, 0, 10), 1f, Vector3.One, false, 96f, frustum) < 0f);
        Assert.True(WorldLocalLightSelector<int>.LightPriority(Vector3.Zero, new Vector3(0, 0, -10), 1f, Vector3.One, false, 96f, frustum) >= 0f);
    }

    [Fact]
    public void SelectionKeepsTheBestAndFadesOverTwoTenthsOfASecond()
    {
        var selector = new WorldLocalLightSelector<int>(2, sortByPriority: true);
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        int[] lights = [0, 1, 2];
        WorldLightKey[] keys = [new(ids[0], 5f), new(ids[1], 1f), new(ids[2], 3f)];

        selector.Update(lights, keys, 0.1f, instant: false);
        Assert.Equal(2, selector.Count);
        Assert.Equal(1, selector.LightAt(0));
        Assert.Equal(2, selector.LightAt(1));
        Assert.Equal(0.5f, selector.VisibilityAt(0), 4);

        selector.Update(lights, keys, 0.1f, instant: false);
        Assert.Equal(1f, selector.VisibilityAt(0), 4);
        Assert.Equal(1f, selector.VisibilityAt(1), 4);

        // Light 0 becomes the best: light 2 fades out while holding its slot, then light 0 fades in.
        keys[0] = new(ids[0], 0.5f);
        selector.Update(lights, keys, 0.1f, instant: false);
        Assert.Equal(2, selector.Count);
        Assert.Contains(Enumerable.Range(0, selector.Count), index => selector.LightAt(index) == 2 && selector.VisibilityAt(index) == 0.5f);
        Assert.DoesNotContain(Enumerable.Range(0, selector.Count), index => selector.LightAt(index) == 0);

        selector.Update(lights, keys, 0.1f, instant: false);
        Assert.Equal(2, selector.Count);
        Assert.Equal(0, selector.LightAt(0));
        Assert.Equal(0.5f, selector.VisibilityAt(0), 4);
        Assert.Equal(1, selector.LightAt(1));
    }

    [Fact]
    public void InstantSelectionSkipsTheFadeAndExcludedLightsDrop()
    {
        var selector = new WorldLocalLightSelector<int>(8, sortByPriority: true);
        var id = Guid.NewGuid();
        int[] lights = [7];
        selector.Update(lights, [new WorldLightKey(id, 2f)], 0f, instant: true);
        Assert.Equal(1, selector.Count);
        Assert.Equal(1f, selector.VisibilityAt(0));

        selector.Update(lights, [WorldLightKey.Excluded(id)], 0f, instant: true);
        Assert.Equal(0, selector.Count);
    }

    [Fact]
    public void ProjectorSlotsStayStableAcrossPriorityChanges()
    {
        var selector = new WorldLocalLightSelector<int>(2, sortByPriority: false);
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        int[] lights = [10, 20];
        selector.Update(lights, [new WorldLightKey(a, 1f), new WorldLightKey(b, 2f)], 0f, instant: true);
        Assert.Equal(10, selector.LightAt(0));
        Assert.Equal(20, selector.LightAt(1));

        selector.Update(lights, [new WorldLightKey(a, 9f), new WorldLightKey(b, 0f)], 0f, instant: true);
        Assert.Equal(10, selector.LightAt(0));
        Assert.Equal(20, selector.LightAt(1));
    }

    [Fact]
    public void KeepBestExcludesAllButTheNearestCandidates()
    {
        var keys = new[]
        {
            new WorldLightKey(Guid.NewGuid(), 9f),
            new WorldLightKey(Guid.NewGuid(), 2f),
            WorldLightKey.Excluded(Guid.NewGuid()),
            new WorldLightKey(Guid.NewGuid(), 5f),
            new WorldLightKey(Guid.NewGuid(), 2f),
            new WorldLightKey(Guid.NewGuid(), 7f),
        };
        var ids = keys.Select(key => key.Id).ToArray();

        // More room than candidates: nothing changes.
        var all = keys.ToArray();
        WorldLightKey.KeepBest(all, 5);
        Assert.Equal(keys, all);

        var three = keys.ToArray();
        WorldLightKey.KeepBest(three, 3);
        Assert.Equal([false, true, false, true, true, false], three.Select(key => key.IsCandidate).ToArray());
        Assert.Equal(ids, three.Select(key => key.Id).ToArray());

        // A tie with the last one kept stays, whatever the order.
        var one = keys.ToArray();
        WorldLightKey.KeepBest(one, 1);
        Assert.Equal([false, true, false, false, true, false], one.Select(key => key.IsCandidate).ToArray());

        var none = keys.ToArray();
        WorldLightKey.KeepBest(none, 0);
        Assert.DoesNotContain(none, key => key.IsCandidate);
    }

    private static float Priority(Vector3 camera, Vector3 light, float radius, Vector3 color, bool moving) =>
        WorldLocalLightSelector<int>.LightPriority(camera, light, radius, color, moving, 96f, null);
}
