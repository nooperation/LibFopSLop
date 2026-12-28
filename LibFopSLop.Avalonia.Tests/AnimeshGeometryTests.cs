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
            animeshPalettes: palettes);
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

    [Fact]
    public void WornAnimeshSkinsWithoutThePrimScale()
    {
        // LLControlAvatar::matchVolumeTransform gives the control avatar root the attachment's position and rotation
        // only; a rigged mesh never takes its prim's scale. The worn donkey pet (prim scale 0.63 x 0.40 x 0.88) drew
        // squashed into a stick figure when it did.
        var avatarId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        var (_, snapshot) = CreateWornAnimeshScene(avatarId, attachmentId, new Vector3(0.25f, 4f, 2f));
        var mesh = WorldMeshBuilder.Build(
            snapshot,
            new Vector3(128, 128, 30),
            100,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Flexible,
            animeshPalettes: new Dictionary<Guid, Matrix4x4[]> { [attachmentId] = [Matrix4x4.Identity] });

        var extent = Extent(mesh, attachmentId);
        Assert.Equal(1f, extent.X, 4);
        Assert.Equal(1f, extent.Z, 4);
    }

    [Fact]
    public void RegionAnimeshSkinsWithoutThePrimScaleAndTurnsByTheBindShapeRotation()
    {
        var id = Guid.NewGuid();
        var scene = new WorldScene();
        var bindTurn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f);
        var quad = SkinnedQuad(Matrix4x4.CreateScale(3f) * Matrix4x4.CreateFromQuaternion(bindTurn));
        var worldObject = new WorldSceneObject(
            id,
            7,
            0,
            new Vector3(128, 128, 25),
            Quaternion.Identity,
            new Vector3(5f, 0.2f, 1f),
            WorldPrimitiveShape.Box,
            Vector4.One)
        {
            Geometry = quad,
            FaceMaterials = [new WorldSurfaceMaterial()],
        };
        scene.AddOrUpdate(worldObject);
        var snapshot = scene.Capture();

        // The root transform is bind_rot * obj_rot at the volume position, with no scale (llcontrolavatar.cpp:225-244).
        var root = SecondLifeCoordinates.ResolveAnimeshRootTransform(worldObject, new Dictionary<uint, WorldSceneObject> { [7] = worldObject });
        Assert.True(Matrix4x4.Decompose(root, out var rootScale, out var rootRotation, out var rootTranslation));
        Assert.Equal(1f, rootScale.X, 4);
        Assert.Equal(1f, rootScale.Y, 4);
        Assert.Equal(1f, rootScale.Z, 4);
        Assert.Equal(new Vector3(128, 128, 25), rootTranslation);
        Assert.True(MathF.Abs(Quaternion.Dot(rootRotation, bindTurn)) > 0.9999f);

        // Skinned with an identity palette, the quad keeps its bind-shape size (3 m) whatever the prim scale.
        var mesh = WorldMeshBuilder.Build(
            snapshot,
            new Vector3(128, 128, 30),
            100,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Flexible,
            animeshPalettes: new Dictionary<Guid, Matrix4x4[]> { [id] = [Matrix4x4.Identity] });
        var extent = Extent(mesh, id);
        Assert.Equal(3f, extent.X, 3);
        Assert.Equal(3f, extent.Z, 3);
    }

    [Fact]
    public void AnAnimatedWornLinksetIsLeftOutOfTheWearersJointOverrides()
    {
        // LLVOAvatar::rebuildAttachmentOverrides skips attached animated objects (llvoavatar.cpp:6723-6727); the flag
        // lives on the root, and both the root and its children belong to the animesh.
        var root = new WorldSceneObject(Guid.NewGuid(), 10, 1, Vector3.Zero, Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Box, Vector4.One)
        {
            AttachmentPoint = 40,
            IsAnimatedMesh = true,
        };
        var child = new WorldSceneObject(Guid.NewGuid(), 11, 10, Vector3.Zero, Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Box, Vector4.One)
        {
            // Children can carry the attachment point too; the root still decides.
            AttachmentPoint = 40,
        };
        var plain = new WorldSceneObject(Guid.NewGuid(), 12, 1, Vector3.Zero, Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Box, Vector4.One)
        {
            AttachmentPoint = 6,
        };
        var avatar = new WorldSceneObject(Guid.NewGuid(), 1, 0, Vector3.Zero, Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Avatar, Vector4.One);
        var worn = new[] { avatar, root, child, plain }.ToDictionary(static item => item.LocalId);

        Assert.True(LibFopSLop.Avalonia.ViewModels.MainViewModel.IsInWornAnimatedLinkset(root, worn));
        Assert.True(LibFopSLop.Avalonia.ViewModels.MainViewModel.IsInWornAnimatedLinkset(child, worn));
        Assert.False(LibFopSLop.Avalonia.ViewModels.MainViewModel.IsInWornAnimatedLinkset(plain, worn));
    }

    [Fact]
    public void ARiggedChildIsSkinnedByTheLinksetRootsTransform()
    {
        var rootId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var scene = new WorldScene();
        var root = new WorldSceneObject(rootId, 7, 0, new Vector3(128, 128, 25), Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Box, Vector4.One)
        {
            FaceMaterials = [new WorldSurfaceMaterial()],
            IsAnimatedMesh = true,
        };
        // The child sits 4 m along X from the root and is turned; neither may move its skinned vertices.
        var child = new WorldSceneObject(
            childId,
            8,
            7,
            new Vector3(4, 0, 0),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1f),
            new Vector3(2f, 2f, 2f),
            WorldPrimitiveShape.Box,
            Vector4.One)
        {
            Geometry = SkinnedQuad(Matrix4x4.Identity),
            FaceMaterials = [new WorldSurfaceMaterial()],
        };
        scene.AddOrUpdate(root);
        scene.AddOrUpdate(child);

        var members = new List<WorldSceneObject>();
        scene.CollectLinksetMembers(rootId, members);
        Assert.Equal([rootId, childId], members.Select(member => member.Id));

        var byLocalId = new Dictionary<uint, WorldSceneObject> { [7] = root, [8] = child };
        Assert.Same(root, SecondLifeCoordinates.FindLinksetRoot(child, byLocalId));
        var transform = SecondLifeCoordinates.ResolveAnimeshRootTransform(child, byLocalId);
        Assert.Equal(new Vector3(128, 128, 25), transform.Translation);
        Assert.True(transform.IsIdentity == false && MathF.Abs(transform.M11 - 1f) < 0.0001f);

        var mesh = WorldMeshBuilder.Build(
            scene.Capture(),
            new Vector3(128, 128, 30),
            100,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Flexible,
            animeshPalettes: new Dictionary<Guid, Matrix4x4[]> { [childId] = [Matrix4x4.Identity] });
        var min = new Vector3(float.PositiveInfinity);
        foreach (var vertex in mesh.Vertices)
        {
            if (vertex.ObjectId == childId)
            {
                min = Vector3.Min(min, vertex.Position);
            }
        }

        // Render space is (x, z, -y): the unit quad at the root's position, not 4 m along X at the child's.
        Assert.Equal(new Vector3(128, 25, -129), min);
        Assert.Equal(1f, Extent(mesh, childId).X, 3);
    }

    [Fact]
    public void ConstraintFixupsPullAFarAnimationBackAndShrinkAHugeOne()
    {
        // Within limits: no change.
        Assert.Equal((Vector3.Zero, 1f), AnimeshConstraints.Compute(new Vector3(-1), new Vector3(1), positionLimited: true));

        // The box starts 10 m along +X: pulled back so its near face is 3 m away (llcontrolavatar.cpp:130-136).
        var (translation, scale) = AnimeshConstraints.Compute(new Vector3(10, -1, -1), new Vector3(12, 1, 1), positionLimited: true);
        Assert.Equal(1f, scale);
        Assert.Equal(-7f, translation.X, 4);
        Assert.Equal(0f, translation.Y, 4);

        // A worn object gets no position limit.
        Assert.Equal(Vector3.Zero, AnimeshConstraints.Compute(new Vector3(10, -1, -1), new Vector3(12, 1, 1), positionLimited: false).Translation);

        // A 128 m box is halved; the position limit then measures the scaled box.
        (translation, scale) = AnimeshConstraints.Compute(new Vector3(-64, -1, -1), new Vector3(64, 1, 1), positionLimited: true);
        Assert.Equal(0.5f, scale, 5);
        Assert.Equal(Vector3.Zero, translation);

        // Not settled yet (an empty or non-finite box): nothing.
        Assert.Equal((Vector3.Zero, 1f), AnimeshConstraints.Compute(Vector3.Zero, Vector3.Zero, positionLimited: true));
        Assert.Equal((Vector3.Zero, 1f), AnimeshConstraints.Compute(new Vector3(float.NaN), Vector3.One, positionLimited: true));
    }

    [Fact]
    public void AnimationExtentsFollowTheJointBoxesThroughThePalette()
    {
        var quad = SkinnedQuad(Matrix4x4.CreateScale(2f));
        AnimeshConstraints.Begin(Vector3.Zero, Matrix4x4.Identity, out var min, out var max);
        Assert.Equal(new Vector3(-0.25f), min);

        // The single joint moved 20 m up: the box now spans the pelvis start and the quad up there.
        AnimeshConstraints.Accumulate(quad, [Matrix4x4.CreateTranslation(0, 0, 20)], Matrix4x4.Identity, ref min, ref max);
        Assert.Equal(new Vector3(-0.25f, -0.25f, -0.25f), min);
        Assert.Equal(new Vector3(2f, 2f, 20f), max);

        // The pelvis start keeps the box touching the origin, so only size can trigger a fixup here.
        var (translation, scale) = AnimeshConstraints.Compute(min, max, positionLimited: true);
        Assert.Equal(Vector3.Zero, translation);
        Assert.Equal(1f, scale);
    }

    private static WorldObjectMesh SkinnedQuad(Matrix4x4 bindShape)
    {
        return new WorldObjectMesh(
            [new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(1, 1, 0)],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1)],
            [0u, 1u, 2u, 2u, 1u, 3u])
        {
            Skin = new WorldMeshSkin(["mPelvis"], [Matrix4x4.Identity], bindShape),
            SkinWeights = new WorldMeshSkinWeights(
                [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
                [
                    new Vector4(1, 0, 0, 0),
                    new Vector4(1, 0, 0, 0),
                    new Vector4(1, 0, 0, 0),
                    new Vector4(1, 0, 0, 0),
                ]),
        };
    }

    private static Vector3 Extent(WorldMesh mesh, Guid objectId)
    {
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        foreach (var vertex in mesh.Vertices)
        {
            if (vertex.ObjectId == objectId)
            {
                min = Vector3.Min(min, vertex.Position);
                max = Vector3.Max(max, vertex.Position);
            }
        }

        Assert.True(min.X <= max.X, "The mesh did not contain the object's vertices.");
        return max - min;
    }

    private static (WorldScene Scene, WorldSceneSnapshot Snapshot) CreateWornAnimeshScene(Guid avatarId, Guid attachmentId, Vector3? scale = null)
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
            scale ?? Vector3.One,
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
