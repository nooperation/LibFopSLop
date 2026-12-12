using System.Numerics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AnimeshGeometryTests
{
    [Fact]
    public void AnimeshPoseBuildsFromAnEmptyAppearance()
    {
        // Animesh objects have no AvatarAppearance packet; the pose comes from the default skeleton.
        var pose = SecondLifeAvatarGeometryBuilder.BuildPoseDefault(ReadOnlySpan<byte>.Empty, animationSample: null);

        Assert.NotEmpty(pose.WorldPositions);
        Assert.True(float.IsFinite(pose.WorldPositions[0].X));
        Assert.True(float.IsFinite(pose.WorldPositions[0].Y));
        Assert.True(float.IsFinite(pose.WorldPositions[0].Z));
    }
    [Fact]
    public void AnimeshPalettesSkinTheObjectInTheDynamicMeshAndRemoveItFromStaticCells()
    {
        var id = Guid.NewGuid();
        var scene = new WorldScene();
        var quad = new WorldObjectMesh(
            [new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(1, 1, 0)],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1)],
            [0u, 1u, 2u, 2u, 1u, 3u])
        {
            Skin = new WorldMeshSkin(["mPelvis"], [Matrix4x4.Identity], Matrix4x4.Identity),
            SkinWeights = new WorldMeshSkinWeights(
                [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
                [
                    new Vector4(1, 0, 0, 0),
                    new Vector4(1, 0, 0, 0),
                    new Vector4(1, 0, 0, 0),
                    new Vector4(1, 0, 0, 0),
                ]),
        };
        var worldObject = new WorldSceneObject(
            id,
            7,
            0,
            new Vector3(128, 128, 25),
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One)
        {
            Geometry = quad,
            FaceMaterials = [new WorldSurfaceMaterial()],
        };
        scene.AddOrUpdate(worldObject);
        var snapshot = scene.Capture();
        var camera = new Vector3(128, 128, 30);

        var bindMesh = WorldMeshBuilder.Build(
            snapshot,
            camera,
            100,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static);
        var bindCenter = Center(bindMesh, id);

        // A palette that translates the joint one metre along Second Life +X skins the quad there.
        var palettes = new Dictionary<Guid, Matrix4x4[]>
        {
            [id] = [Matrix4x4.CreateTranslation(1, 0, 0)],
        };
        var animatedMesh = WorldMeshBuilder.Build(
            snapshot,
            camera,
            100,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Flexible,
            animeshPalettes: palettes);
        var animatedCenter = Center(animatedMesh, id);

        var expectedDelta = SecondLifeCoordinates.ToRenderPosition(Vector3.UnitX);
        var delta = animatedCenter - bindCenter;
        Assert.Equal(expectedDelta.X, delta.X, 4);
        Assert.Equal(expectedDelta.Y, delta.Y, 4);
        Assert.Equal(expectedDelta.Z, delta.Z, 4);

        // The static mesh must not also draw the bind-pose copy while the object is animated.
        var staticWithPalette = WorldMeshBuilder.Build(
            snapshot,
            camera,
            100,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            animeshPalettes: palettes);
        Assert.DoesNotContain(staticWithPalette.Vertices, vertex => vertex.ObjectId == id);
    }

    [Fact]
    public void WornAnimeshAttachmentsRenderFromTheDynamicMeshAndLeaveTheOverlay()
    {
        var avatarId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        var (scene, snapshot) = CreateWornAnimeshScene(avatarId, attachmentId);
        var camera = new Vector3(128, 128, 30);
        var palettes = new Dictionary<Guid, Matrix4x4[]>
        {
            [attachmentId] = [Matrix4x4.CreateTranslation(1, 0, 0)],
        };
        var bindPalettes = new Dictionary<Guid, Matrix4x4[]>
        {
            [attachmentId] = [Matrix4x4.Identity],
        };
        var noGeometries = new Dictionary<Guid, WorldAvatarGeometry>();

        // The bind-pose overlay draws the worn attachment when it has no palette.
        var bindOverlay = WorldAvatarOverlayBuilder.Build(
            snapshot,
            noGeometries,
            camera,
            100,
            selfAvatarId: avatarId,
            filter: AvatarOverlayFilter.SelfOnly);
        Center(bindOverlay, attachmentId);

        // With an active ObjectAnimation palette the overlay must not draw its bind-pose copy.
        var animatedOverlay = WorldAvatarOverlayBuilder.Build(
            snapshot,
            noGeometries,
            camera,
            100,
            selfAvatarId: avatarId,
            filter: AvatarOverlayFilter.SelfOnly,
            animeshPalettes: palettes,
            animeshRevision: 1);
        Assert.DoesNotContain(animatedOverlay.Vertices, vertex => vertex.ObjectId == attachmentId);

        // The dynamic prim mesh skins it with its own palette, placed in avatar space. The overlay's
        // rigged path ignores the attachment matrix, so the bind baseline is the dynamic mesh with
        // an identity palette.
        var bindMesh = WorldMeshBuilder.Build(
            snapshot,
            camera,
            100,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Flexible,
            animeshPalettes: bindPalettes);
        var bindCenter = Center(bindMesh, attachmentId);
        var animatedMesh = WorldMeshBuilder.Build(
            snapshot,
            camera,
            100,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Flexible,
            animeshPalettes: palettes);
        var animatedCenter = Center(animatedMesh, attachmentId);
        var expected = SecondLifeCoordinates.ToRenderPosition(Vector3.UnitX);
        var delta = animatedCenter - bindCenter;
        Assert.Equal(expected.X, delta.X, 4);
        Assert.Equal(expected.Y, delta.Y, 4);
        Assert.Equal(expected.Z, delta.Z, 4);
    }

    private static (WorldScene Scene, WorldSceneSnapshot Snapshot) CreateWornAnimeshScene(Guid avatarId, Guid attachmentId)
    {
        var scene = new WorldScene();
        var position = new Vector3(128, 128, 25);
        var avatar = new WorldSceneObject(
            avatarId,
            500,
            0,
            position,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Avatar,
            Vector4.One);
        scene.AddOrUpdate(avatar);
        var quad = new WorldObjectMesh(
            [new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(1, 1, 0)],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1)],
            [0u, 1u, 2u, 2u, 1u, 3u])
        {
            Skin = new WorldMeshSkin(["mPelvis"], [Matrix4x4.Identity], Matrix4x4.Identity),
            SkinWeights = new WorldMeshSkinWeights(
                [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
                [
                    new Vector4(1, 0, 0, 0),
                    new Vector4(1, 0, 0, 0),
                    new Vector4(1, 0, 0, 0),
                    new Vector4(1, 0, 0, 0),
                ]),
        };
        scene.AddOrUpdate(new WorldSceneObject(
            attachmentId,
            501,
            avatar.LocalId,
            // Worn prims carry attachment-local offsets, not region coordinates; the resolver
            // composes them with the avatar root.
            new Vector3(0.5f, 0f, 1f),
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One)
        {
            Geometry = quad,
            FaceMaterials = [new WorldSurfaceMaterial()],
            AttachmentPoint = 6,
        });
        return (scene, scene.Capture());
    }

    private static Vector3 Center(WorldMesh mesh, Guid objectId)
    {
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        var found = false;
        foreach (var vertex in mesh.Vertices)
        {
            if (vertex.ObjectId != objectId)
            {
                continue;
            }

            found = true;
            min = Vector3.Min(min, vertex.Position);
            max = Vector3.Max(max, vertex.Position);
        }

        Assert.True(found, "The mesh did not contain the object's vertices.");
        return (min + max) * 0.5f;
    }
}
