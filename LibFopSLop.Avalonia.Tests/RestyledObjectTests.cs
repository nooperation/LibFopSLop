using System.Numerics;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>Objects a script keeps changing the look of are drawn apart from the static mesh.</summary>
public sealed class RestyledObjectTests
{
    private static WorldSceneObject Box(uint localId, Vector3 position, float size = 1f) => new(
        Guid.NewGuid(),
        localId,
        0,
        position,
        Quaternion.Identity,
        new Vector3(size),
        WorldPrimitiveShape.Box,
        Vector4.One);

    private static WorldSceneObject Get(WorldScene scene, Guid id) => scene.Capture().Objects.Single(item => item.Id == id);

    /// <summary>Four changes of colour, as the simulator sends them: without what the scene knows about the object.</summary>
    private static void Blink(WorldScene scene, WorldSceneObject sign, int times = 4)
    {
        for (var index = 0; index < times; index++)
        {
            scene.AddOrUpdate(sign with { Color = new Vector4(index % 2, 0.5f, 0, 1) });
        }
    }

    private static WorldMesh Build(WorldScene scene, WorldGeometryFilter filter, long published = -1) => WorldMeshBuilder.Build(
        scene.Capture(),
        new Vector3(10, 10, 0),
        100,
        includeAvatars: false,
        geometryFilter: filter,
        publishedStaticRevision: published,
        staticCellCache: filter == WorldGeometryFilter.Static ? new WorldStaticCellCache() : null);

    [Fact]
    public void AnObjectThatKeepsChangingItsLookLeavesTheStaticMesh()
    {
        var scene = new WorldScene();
        var sign = Box(1, new Vector3(12, 10, 0));
        scene.AddOrUpdate(sign);
        scene.AddOrUpdate(Box(2, new Vector3(20, 10, 0)));
        Blink(scene, sign, 3);
        Assert.False(Get(scene, sign.Id).IsRestyled);
        Assert.False(scene.HasObjectsApart);
        var before = scene.StaticRevision;

        scene.AddOrUpdate(sign with { Color = new Vector4(0, 0, 1, 1) });
        var marked = Get(scene, sign.Id);
        Assert.True(marked.IsRestyled);
        Assert.False(marked.IsMoving);
        Assert.True(scene.HasObjectsApart);
        Assert.NotEqual(before, scene.StaticRevision);

        var published = scene.CaptureVersion().Revision;
        Assert.DoesNotContain(Build(scene, WorldGeometryFilter.Static).StaticCells, cell => cell.ContainsObject(sign.Id));
        Assert.Equal(0, Build(scene, WorldGeometryFilter.Flexible, published - 1).EffectiveVertexCount);
        Assert.True(Build(scene, WorldGeometryFilter.Flexible, published).EffectiveVertexCount > 0);

        // From now on it causes no static build, but the scene counts as changed for the dynamic one.
        var revision = scene.StaticRevision;
        var cells = scene.Capture().StaticCellSerials.ToArray();
        Blink(scene, sign);
        Assert.Equal(revision, scene.StaticRevision);
        Assert.Equal(cells, scene.Capture().StaticCellSerials);
        Assert.True(scene.CaptureVersion().Revision > published);
        Assert.True(Get(scene, sign.Id).IsRestyled);
        Assert.Equal(marked.MovingSinceRevision, Get(scene, sign.Id).MovingSinceRevision);

        // Anything else about it still does.
        scene.AddOrUpdate(sign with { Position = new Vector3(14, 10, 0), Color = Vector4.One });
        Assert.NotEqual(revision, scene.StaticRevision);

        scene.Remove(sign.Id);
        Assert.False(scene.HasObjectsApart);
    }

    [Fact]
    public void AMarkedObjectThatBeginsToMoveTakesItsChildrenAlongAndIsNeverMissing()
    {
        var scene = new WorldScene();
        var sign = Box(1, new Vector3(12, 10, 0));
        var child = Box(2, new Vector3(2, 0, 0)) with { ParentLocalId = 1 };
        scene.AddOrUpdate(sign);
        scene.AddOrUpdate(child);
        Blink(scene, sign);
        var since = Get(scene, sign.Id).MovingSinceRevision;
        Assert.False(Get(scene, child.Id).IsApart);

        var last = sign with { Color = new Vector4(1, 0.5f, 0, 1) };
        Assert.True(scene.IsMotionOnlyUpdate(sign.Id, last with { Position = new Vector3(13, 10, 0) }));
        scene.AddOrUpdate(last with { Position = new Vector3(13, 10, 0) });
        var moving = Get(scene, sign.Id);
        Assert.True(moving.IsMoving);
        Assert.Equal(since, moving.MovingSinceRevision);
        Assert.True(Get(scene, child.Id).IsMoving);
        Assert.True(Get(scene, child.Id).MovingSinceRevision > since);
    }

    [Fact]
    public void AFlexiblePrimThatChangesItsColourNeedsNoStaticBuild()
    {
        var scene = new WorldScene();
        var flag = Box(1, new Vector3(12, 10, 0)) with { Parameters = new WorldPrimitiveParameters { PathCurve = 0x80 } };
        scene.AddOrUpdate(flag);
        var revision = scene.StaticRevision;
        Blink(scene, flag, 1);
        Assert.Equal(revision, scene.StaticRevision);
        Assert.False(Get(scene, flag.Id).IsApart);

        scene.AddOrUpdate(flag with { Light = new WorldLocalLight(Vector3.One, 10, 0, 1) });
        Assert.NotEqual(revision, scene.StaticRevision);
    }

    [Fact]
    public void TheLightOfAMarkedObjectIsReadAsItIs()
    {
        var scene = new WorldScene();
        var post = Box(1, new Vector3(12, 10, 0));
        var lamp = Box(2, new Vector3(0, 0, 3)) with { ParentLocalId = 1, Light = new WorldLocalLight(Vector3.One, 10, 0, 1) };
        scene.AddOrUpdate(post);
        scene.AddOrUpdate(lamp);
        Assert.Single(Build(scene, WorldGeometryFilter.Static).Lights);
        var points = new List<WorldPointLight>();
        var spots = new List<WorldSpotLight>();
        scene.CaptureApartLights(points, spots, null);
        Assert.Empty(points);

        for (var index = 1; index <= 4; index++)
        {
            scene.AddOrUpdate(lamp with { Light = new WorldLocalLight(new Vector3(index * 0.1f), 10, 0, 1) });
        }

        Assert.Empty(Build(scene, WorldGeometryFilter.Static).Lights);
        scene.CaptureApartLights(points, spots, null);
        var light = Assert.Single(points);
        Assert.Equal(new Vector3(0.4f), light.Color);
        Assert.Equal(SecondLifeCoordinates.ToRenderPosition(new Vector3(12, 10, 3)), light.Position);

        // Switched off, and on again, without a static build
        var revision = scene.StaticRevision;
        scene.AddOrUpdate(lamp with { Light = null });
        points.Clear();
        scene.CaptureApartLights(points, spots, null);
        Assert.Empty(points);
        scene.AddOrUpdate(lamp);
        scene.CaptureApartLights(points, spots, null);
        Assert.Equal(Vector3.One, Assert.Single(points).Color);
        Assert.Equal(revision, scene.StaticRevision);

        points.Clear();
        scene.CaptureApartLights(points, spots, new HashSet<Guid> { lamp.Id });
        Assert.Empty(points);
    }
}
