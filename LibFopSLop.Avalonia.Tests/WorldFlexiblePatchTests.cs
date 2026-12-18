using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldFlexiblePatchTests
{
    [Fact]
    public void RebuildingOneFlexieMatchesTheFullDynamicBuild()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(new WorldSceneObject(
            Guid.NewGuid(),
            7,
            0,
            new Vector3(10f, 12f, 3f),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.4f),
            new Vector3(0.2f, 0.1f, 1.5f),
            WorldPrimitiveShape.Box,
            Vector4.One)
        {
            Parameters = new WorldPrimitiveParameters { PathCurve = 0x80 },
            Flexible = new WorldFlexibleParameters(0.5f, 0.5f, 10f, 4f, new Vector3(0.5f, 0, 0), 3),
            FaceMaterials = [new WorldSurfaceMaterial { Color = Vector4.One }],
        });
        var camera = new Vector3(10f, 8f, 3f);
        var full = new WorldFlexibleSimulator();
        var patched = new WorldFlexibleSimulator();

        // Same history for both simulators, then a full build versus a single-object rebuild at the same instant.
        _ = WorldMeshBuilder.Build(scene.Capture(), camera, 64, flexibleSimulator: full, timeSeconds: 0.5f, geometryFilter: WorldGeometryFilter.Flexible);
        var first = WorldMeshBuilder.Build(scene.Capture(), camera, 64, flexibleSimulator: patched, timeSeconds: 0.5f, geometryFilter: WorldGeometryFilter.Flexible);
        var expected = WorldMeshBuilder.Build(scene.Capture(), camera, 64, flexibleSimulator: full, timeSeconds: 0.7f, geometryFilter: WorldGeometryFilter.Flexible);

        var patch = Assert.Single(first.FlexiblePatches);
        Assert.True(first.AnimationCoveredByFlexiblePatches);
        Assert.Equal(first.Vertices.Length, patch.FirstVertex + patch.VertexCount);
        var vertices = new List<WorldVertex>();
        var result = WorldVolumeMeshBuilder.RebuildFlexible(
            vertices,
            new List<uint>(),
            patch.Object,
            patch.Transform,
            patch.Materials.Count,
            new WorldFlexibleFrame(patched, camera, scene.Capture().Wind, 0.7f),
            patch.Detail);

        Assert.Equal(WorldVolumeMeshBuilder.FlexibleRebuild.Rebuilt, result);
        Assert.Equal(patch.VertexCount, vertices.Count);
        Assert.Equal(expected.Vertices.Length, first.Vertices.Length);
        var moved = false;
        for (var index = 0; index < vertices.Count; index++)
        {
            var target = expected.Vertices[patch.FirstVertex + index];
            Assert.True(Vector3.Distance(target.Position, vertices[index].Position) < 1e-5f, $"vertex {index}");
            Assert.True(Vector3.Distance(target.Normal, vertices[index].Normal) < 1e-4f, $"normal {index}");
            Assert.Equal(target.TextureCoordinate, vertices[index].TextureCoordinate);
            moved |= Vector3.Distance(first.Vertices[patch.FirstVertex + index].Position, target.Position) > 1e-4f;
        }

        Assert.True(moved, "the flexie should have moved between the two instants");
    }

    [Fact]
    public void RebuildingAWornFlexieMatchesTheFullBuildInTheWearersFrame()
    {
        var scene = new WorldScene();
        var avatarId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        scene.AddOrUpdate(new WorldSceneObject(
            avatarId, 30, 0, new Vector3(20, 4, 20), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.7f),
            Vector3.One, WorldPrimitiveShape.Avatar, Vector4.One));
        scene.AddOrUpdate(new WorldSceneObject(
            attachmentId, 40, 30, new Vector3(0, 0, 0.9f), Quaternion.Identity,
            new Vector3(0.05f, 0.05f, 1f), WorldPrimitiveShape.Box, Vector4.One)
        {
            AttachmentPoint = 5,
            Parameters = new WorldPrimitiveParameters { PathCurve = 0x80 },
            Flexible = new WorldFlexibleParameters(0.5f, 0.5f, 10f, 4f, new Vector3(0.5f, 0, 0), 3),
            FaceMaterials = [new WorldSurfaceMaterial { Color = Vector4.One }],
        });
        var snapshot = scene.Capture(includeAttachmentState: true);
        var full = new WorldFlexibleSimulator();
        var patched = new WorldFlexibleSimulator();
        WorldMesh Build(WorldFlexibleSimulator simulator, float time) => WorldMeshBuilder.Build(
            snapshot, Vector3.Zero, 200, includeAvatars: false, flexibleSimulator: simulator, timeSeconds: time,
            geometryFilter: WorldGeometryFilter.Flexible);

        _ = Build(full, 0.5f);
        var first = Build(patched, 0.5f);
        var expected = Build(full, 0.7f);
        var patch = Assert.Single(first.FlexiblePatches);
        // A worn flexie is anchored at the build-time joint pose: the timed rebuild must keep running.
        Assert.False(first.AnimationCoveredByFlexiblePatches);
        Assert.Equal(avatarId, patch.OwnerAvatarId);
        Assert.True(Matrix4x4.Invert(patch.BuildRoot, out var inverseRoot));

        // With the build-time root standing in for the presented root, the transform is the build's.
        var transform = patch.AttachmentLocal * patch.BuildRoot;
        var vertices = new List<WorldVertex>();
        Assert.Equal(
            WorldVolumeMeshBuilder.FlexibleRebuild.Rebuilt,
            WorldVolumeMeshBuilder.RebuildFlexible(vertices, new List<uint>(), patch.Object, transform, patch.Materials.Count,
                new WorldFlexibleFrame(patched, Vector3.Zero, snapshot.Wind, 0.7f), patch.Detail));
        Assert.Equal(patch.VertexCount, vertices.Count);
        for (var index = 0; index < vertices.Count; index++)
        {
            var (position, normal) = WorldMeshBuilder.ToAvatarLocal(vertices[index].Position, vertices[index].Normal, inverseRoot);
            var target = expected.Vertices[patch.FirstVertex + index];
            Assert.True(Vector3.Distance(target.Position, position) < 1e-4f, $"vertex {index}: {target.Position} vs {position}");
            Assert.True(Vector3.Distance(target.Normal, normal) < 1e-3f, $"normal {index}");
            Assert.Equal(avatarId, target.ModelObjectId);
        }
    }

    [Fact]
    public void ANotDueFlexieIsLeftAlone()
    {
        var simulator = new WorldFlexibleSimulator();
        // A small, far object: with a published viewport it falls under the 256 px freeze and never re-steps.
        simulator.SetViewport(pixelsPerRadian: 500f, screenPixelArea: 1920f * 1080f);
        var worldObject = new WorldSceneObject(
            Guid.NewGuid(),
            7,
            0,
            new Vector3(100f, 100f, 3f),
            Quaternion.Identity,
            new Vector3(0.05f, 0.05f, 0.3f),
            WorldPrimitiveShape.Box,
            Vector4.One)
        {
            Parameters = new WorldPrimitiveParameters { PathCurve = 0x80 },
            Flexible = new WorldFlexibleParameters(0.5f, 0.5f, 10f, 4f, Vector3.Zero, 3),
            FaceMaterials = [new WorldSurfaceMaterial { Color = Vector4.One }],
        };
        var transform = Matrix4x4.CreateScale(worldObject.Scale) * Matrix4x4.CreateTranslation(worldObject.Position);
        var camera = new Vector3(0f, 0f, 3f);
        var vertices = new List<WorldVertex>();
        Assert.Equal(
            WorldVolumeMeshBuilder.FlexibleRebuild.Rebuilt,
            WorldVolumeMeshBuilder.RebuildFlexible(vertices, new List<uint>(), worldObject, transform, 1, new WorldFlexibleFrame(simulator, camera, WorldWindField.Default, 1f), 4f));
        vertices.Clear();
        Assert.Equal(
            WorldVolumeMeshBuilder.FlexibleRebuild.NotDue,
            WorldVolumeMeshBuilder.RebuildFlexible(vertices, new List<uint>(), worldObject, transform, 1, new WorldFlexibleFrame(simulator, camera, WorldWindField.Default, 1.1f), 4f));
        Assert.Empty(vertices);
    }
}
