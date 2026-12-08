using System.Numerics;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldSceneTests
{
    [Fact]
    public void CoordinateConversionPreservesRightHandedZUpScene()
    {
        var converted = SecondLifeCoordinates.ToRenderPosition(new Vector3(3, 5, 7));

        Assert.Equal(new Vector3(3, 7, -5), converted);
        var cross = Vector3.Cross(
            SecondLifeCoordinates.ToRenderDirection(Vector3.UnitX),
            SecondLifeCoordinates.ToRenderDirection(Vector3.UnitY));
        Assert.Equal(SecondLifeCoordinates.ToRenderDirection(Vector3.UnitZ), cross);
    }

    [Fact]
    public void TerrainPatchOffsetsMapNeighborRegionsIntoCurrentSceneSpace()
    {
        var current = ((ulong)1000 << 32) | 2000UL;
        var east = ((ulong)(1000 + WorldTerrainCoordinates.RegionSize) << 32) | 2000UL;
        var northEast = ((ulong)(1000 + WorldTerrainCoordinates.RegionSize) << 32)
            | (2000UL + WorldTerrainCoordinates.RegionSize);

        Assert.True(WorldTerrainCoordinates.TryGetPatchOffset(current, current, 16, out var sameX, out var sameY));
        Assert.Equal(0, sameX);
        Assert.Equal(0, sameY);
        Assert.True(WorldTerrainCoordinates.TryGetPatchOffset(current, east, 16, out var eastX, out var eastY));
        Assert.Equal(16, eastX);
        Assert.Equal(0, eastY);
        Assert.True(WorldTerrainCoordinates.TryGetPatchOffset(current, northEast, 16, out var diagonalX, out var diagonalY));
        Assert.Equal(16, diagonalX);
        Assert.Equal(16, diagonalY);
        Assert.False(WorldTerrainCoordinates.TryGetPatchOffset(
            current,
            ((ulong)(1000 + WorldTerrainCoordinates.RegionSize * 2) << 32) | 2000UL,
            16,
            out _,
            out _));
        Assert.False(WorldTerrainCoordinates.TryGetPatchOffset(
            current,
            ((ulong)(1000 + 200) << 32) | 2000UL,
            16,
            out _,
            out _));
    }

    [Fact]
    public void ClassicMeshLodUsesProjectedObjectSizeAndCameraDistance()
    {
        var worldObject = new WorldSceneObject(
            Guid.NewGuid(),
            1,
            0,
            Vector3.Zero,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One);

        Assert.Equal(3, WorldMeshBuilder.SelectMeshLod(worldObject with { Position = new Vector3(1, 0, 0) }, Vector3.Zero));
        Assert.Equal(2, WorldMeshBuilder.SelectMeshLod(worldObject with { Position = new Vector3(10, 0, 0) }, Vector3.Zero));
        Assert.Equal(1, WorldMeshBuilder.SelectMeshLod(worldObject with { Position = new Vector3(30, 0, 0) }, Vector3.Zero));
        Assert.Equal(0, WorldMeshBuilder.SelectMeshLod(worldObject with { Position = new Vector3(100, 0, 0) }, Vector3.Zero));
    }

    [Fact]
    public void CameraOrbitAndZoomRemainBoundedAndPreserveFollowAnchor()
    {
        var camera = new WorldCamera();
        var position = new Vector3(10, 20, 30);
        var heading = Vector3.UnitY;
        camera.Update(position, heading);

        camera.Orbit(20, 20);
        camera.Zoom(100);
        var close = camera.CaptureView();
        camera.Zoom(-200);
        var far = camera.CaptureView();

        Assert.Equal(position, close.Position);
        Assert.Equal(heading, close.Heading);
        Assert.InRange(close.OrbitPitch, -0.15f, 1.2f);
        Assert.Equal(1, close.Distance);
        Assert.Equal(40, far.Distance);
    }

    [Fact]
    public void CameraStartsAtOfficialRearViewOffsetsAndFocusesAheadOfAvatar()
    {
        var camera = new WorldCamera();
        var position = new Vector3(10, 20, 30);
        var heading = Vector3.UnitY;
        camera.Update(position, heading);

        var pose = WorldCamera.CalculateViewPose(camera.CaptureView());

        AssertVector(position - heading * 3 + Vector3.UnitZ * 0.75f, pose.Eye);
        AssertVector(position + heading + Vector3.UnitZ, pose.Focus);
    }

    [Fact]
    public void AvatarSceneObjectsProduceVisibleHumanoidGeometryAndCanBeRemoved()
    {
        var id = Guid.NewGuid();
        var scene = new WorldScene();
        var avatar = new WorldSceneObject(
            id,
            100,
            0,
            new Vector3(128, 128, 24),
            Quaternion.Identity,
            new Vector3(1, 1, 1.5f),
            WorldPrimitiveShape.Avatar,
            Vector4.One);

        scene.AddOrUpdate(avatar);
        var mesh = WorldMeshBuilder.Build(scene.Capture(), avatar.Position, 10);

        Assert.NotEmpty(mesh.Indices);
        Assert.All(mesh.Vertices, vertex => Assert.Equal(id, vertex.ObjectId));
        scene.AddOrUpdate(avatar with { Position = avatar.Position + Vector3.UnitX });
        Assert.Equal(new Vector3(129, 128, 24), Assert.Single(scene.Capture().Objects).Position);
        Assert.True(scene.Remove(id));
        Assert.Empty(scene.Capture().Objects);
    }

    [Fact]
    public void AvatarShapeUsesOfficialTransmittedParameterIndicesAndBoundsProxyScale()
    {
        var parameters = new byte[27];
        parameters[0] = byte.MaxValue;
        parameters[25] = byte.MinValue;
        parameters[26] = byte.MinValue;

        Assert.True(WorldAvatarVisualParameters.TryGetProxyScale(parameters, out var shortScale));
        Assert.Equal(new Vector3(0.85f, 0.85f, 0.85f), shortScale);

        parameters[25] = byte.MaxValue;
        parameters[26] = byte.MaxValue;
        Assert.True(WorldAvatarVisualParameters.TryGetProxyScale(parameters, out var tallScale));
        Assert.Equal(new Vector3(1.15f, 1.15f, 1.15f), tallScale);

        Assert.True(WorldAvatarVisualParameters.TryGetProxyScale(parameters.AsSpan(0, 26), out var partialScale));
        Assert.Equal(new Vector3(1, 1, 1.15f), partialScale);
        Assert.False(WorldAvatarVisualParameters.TryGetProxyScale(parameters.AsSpan(0, 25), out var defaultScale));
        Assert.Equal(Vector3.One, defaultScale);
    }

    [Fact]
    public void AvatarProxyScaleChangesGeneratedWidthAndHeight()
    {
        var avatar = new WorldSceneObject(
            Guid.NewGuid(),
            100,
            0,
            Vector3.Zero,
            Quaternion.Identity,
            new Vector3(0.85f, 0.85f, 1.5f * 0.85f),
            WorldPrimitiveShape.Avatar,
            Vector4.One);
        var scene = new WorldScene();
        scene.AddOrUpdate(avatar);
        var shortMesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        scene.AddOrUpdate(avatar with { Scale = new Vector3(1.15f, 1.15f, 1.5f * 1.15f) });
        var tallMesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);
        var shortWidth = shortMesh.Vertices.Max(vertex => vertex.Position.X) - shortMesh.Vertices.Min(vertex => vertex.Position.X);
        var tallWidth = tallMesh.Vertices.Max(vertex => vertex.Position.X) - tallMesh.Vertices.Min(vertex => vertex.Position.X);
        var shortHeight = shortMesh.Vertices.Max(vertex => vertex.Position.Y) - shortMesh.Vertices.Min(vertex => vertex.Position.Y);
        var tallHeight = tallMesh.Vertices.Max(vertex => vertex.Position.Y) - tallMesh.Vertices.Min(vertex => vertex.Position.Y);

        Assert.True(tallWidth > shortWidth);
        Assert.True(tallHeight > shortHeight);
    }

    [Fact]
    public void AvatarProportionsDecodeTransmittedBodyShapeParameters()
    {
        var parameters = new byte[158];
        parameters[25] = byte.MaxValue;
        parameters[26] = byte.MaxValue;
        parameters[28] = byte.MaxValue;
        parameters[29] = byte.MaxValue;
        parameters[30] = byte.MaxValue;
        parameters[85] = byte.MaxValue;
        parameters[117] = byte.MaxValue;
        parameters[120] = byte.MaxValue;
        parameters[121] = byte.MaxValue;
        parameters[125] = byte.MaxValue;
        parameters[126] = byte.MaxValue;
        parameters[147] = byte.MaxValue;
        parameters[157] = byte.MaxValue;

        Assert.True(WorldAvatarVisualParameters.TryGetProportions(parameters, out var proportions));
        Assert.True(proportions.HeightScale > 1);
        Assert.True(proportions.ThicknessScale > 1);
        Assert.True(proportions.ShoulderScale > 1);
        Assert.True(proportions.HipWidthScale > 1);
        Assert.True(proportions.TorsoScale > 1);
        Assert.True(proportions.LegScale > 1);
        Assert.True(proportions.ArmScale > 1);
        Assert.True(proportions.NeckLengthScale > 1);
        Assert.True(proportions.NeckThicknessScale > 1);
        Assert.True(proportions.HeadScale > 1);
        Assert.True(proportions.HeadLengthScale > 1);
        Assert.True(proportions.HandScale > 1);
        Assert.True(proportions.FootScale > 1);

        Assert.False(WorldAvatarVisualParameters.TryGetProportions([], out var neutral));
        Assert.Equal(WorldAvatarProportions.Neutral, neutral);
    }

    [Fact]
    public void AvatarBodyProportionsChangeProxyGeometry()
    {
        var neutral = new WorldSceneObject(
            Guid.NewGuid(),
            100,
            0,
            Vector3.Zero,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Avatar,
            Vector4.One);
        var broad = neutral with
        {
            Avatar = new WorldAvatarProportions(1, 1, 1.2f, 1.2f, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1),
        };
        var scene = new WorldScene();
        scene.AddOrUpdate(neutral);
        var narrowMesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);
        scene.AddOrUpdate(broad);
        var broadMesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        var narrowWidth = narrowMesh.Vertices.Max(vertex => vertex.Position.X) - narrowMesh.Vertices.Min(vertex => vertex.Position.X);
        var broadWidth = broadMesh.Vertices.Max(vertex => vertex.Position.X) - broadMesh.Vertices.Min(vertex => vertex.Position.X);
        Assert.True(broadWidth > narrowWidth);
    }

    [Fact]
    public void AvatarProxyBuildsDetailedLowPolyGeometryWithValidNormals()
    {
        var avatar = new WorldSceneObject(
            Guid.NewGuid(),
            100,
            0,
            Vector3.Zero,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Avatar,
            Vector4.One);
        var scene = new WorldScene();
        scene.AddOrUpdate(avatar);

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        Assert.True(mesh.Vertices.Length > 500);
        Assert.All(mesh.Vertices, vertex =>
        {
            Assert.InRange(vertex.Normal.Length(), 0.99f, 1.01f);
        });

        for (var index = 0; index < mesh.Indices.Length; index += 3)
        {
            var first = mesh.Vertices[checked((int)mesh.Indices[index])];
            var second = mesh.Vertices[checked((int)mesh.Indices[index + 1])];
            var third = mesh.Vertices[checked((int)mesh.Indices[index + 2])];
            var faceNormal = Vector3.Cross(second.Position - first.Position, third.Position - first.Position);
            if (faceNormal.LengthSquared() > 0.000001f)
            {
                Assert.True(Vector3.Dot(faceNormal, first.Normal + second.Normal + third.Normal) > 0);
            }
        }
    }

    [Fact]
    public void AvatarProxyUsesBakedHeadUpperAndLowerMaterialSlots()
    {
        var headTexture = Guid.NewGuid();
        var upperTexture = Guid.NewGuid();
        var lowerTexture = Guid.NewGuid();
        var materials = Enumerable.Range(0, ObjectSurfaceCodec.MaximumFaceCount)
            .Select(_ => new WorldSurfaceMaterial())
            .ToArray();
        materials[8] = new WorldSurfaceMaterial { TextureId = headTexture };
        materials[9] = new WorldSurfaceMaterial { TextureId = upperTexture };
        materials[10] = new WorldSurfaceMaterial { TextureId = lowerTexture };
        var avatar = new WorldSceneObject(
            Guid.NewGuid(),
            100,
            0,
            Vector3.Zero,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Avatar,
            Vector4.One)
        {
            FaceMaterials = materials,
        };
        var scene = new WorldScene();
        scene.AddOrUpdate(avatar);

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        Assert.Equal(3, mesh.Batches.Count);
        Assert.Contains(mesh.Batches, batch => batch.Material.TextureId == headTexture);
        Assert.Contains(mesh.Batches, batch => batch.Material.TextureId == upperTexture);
        Assert.Contains(mesh.Batches, batch => batch.Material.TextureId == lowerTexture);
        Assert.All(mesh.Vertices, vertex =>
        {
            Assert.InRange(vertex.TextureCoordinate.X, 0, 1);
            Assert.InRange(vertex.TextureCoordinate.Y, 0, 1);
        });
    }

    [Fact]
    public void FixtureResolvesRotatedLinkedChildWithoutParentScale()
    {
        var snapshot = WorldSceneFixture.Create().Capture();
        var objects = snapshot.Objects.ToDictionary(worldObject => worldObject.LocalId);
        var child = objects[101];

        var transform = SecondLifeCoordinates.ResolveObjectTransform(child, objects);
        var childCenter = Vector3.Transform(Vector3.Zero, transform);

        AssertVector(new Vector3(128 + 3 / MathF.Sqrt(2), 128 + 3 / MathF.Sqrt(2), 23), childCenter);
        Assert.Equal(4, snapshot.Terrain.Count);
    }

    [Fact]
    public void FixtureResolvesNestedLinkedChild()
    {
        var snapshot = WorldSceneFixture.Create().Capture();
        var objects = snapshot.Objects.ToDictionary(worldObject => worldObject.LocalId);
        var root = objects[100];
        var child = objects[101];
        var nested = objects[102];
        var childRelative = Vector3.Transform(nested.Position, child.Rotation) + child.Position;
        var expected = Vector3.Transform(childRelative, root.Rotation) + root.Position;

        var transform = SecondLifeCoordinates.ResolveObjectTransform(nested, objects);
        var actual = Vector3.Transform(Vector3.Zero, transform);

        AssertVector(expected, actual);
    }

    [Fact]
    public void AvatarAttachmentsSitOnTheAvatarTransform()
    {
        var avatar = new WorldSceneObject(
            Guid.NewGuid(),
            100,
            0,
            new Vector3(10, 10, 20),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2),
            Vector3.One,
            WorldPrimitiveShape.Avatar,
            Vector4.One);
        var attachment = CreateObject(Guid.NewGuid(), new Vector3(0.2f, 0, 1.2f)) with
        {
            LocalId = 5,
            ParentLocalId = avatar.LocalId,
        };
        var objects = new Dictionary<uint, WorldSceneObject>
        {
            [avatar.LocalId] = avatar,
            [attachment.LocalId] = attachment,
        };

        var transform = SecondLifeCoordinates.ResolveObjectTransform(attachment, objects);
        var position = Vector3.Transform(Vector3.Zero, transform);

        AssertVector(new Vector3(10, 10.2f, 21.2f), position);
    }

    [Fact]
    public void MissingLinkedParentUsesChildTransform()
    {
        var child = CreateObject(Guid.NewGuid(), new Vector3(3, 4, 5)) with
        {
            LocalId = 10,
            ParentLocalId = 999,
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.4f),
        };
        var objects = new Dictionary<uint, WorldSceneObject> { [child.LocalId] = child };

        var transform = SecondLifeCoordinates.ResolveObjectTransform(child, objects);
        var actual = Vector3.Transform(Vector3.Zero, transform);

        AssertVector(child.Position, actual);
    }

    [Fact]
    public void CyclicLinkedParentsTerminateWithFiniteTransform()
    {
        var first = CreateObject(Guid.NewGuid(), new Vector3(1, 0, 0)) with
        {
            LocalId = 10,
            ParentLocalId = 11,
        };
        var second = CreateObject(Guid.NewGuid(), new Vector3(0, 2, 0)) with
        {
            LocalId = 11,
            ParentLocalId = 10,
        };
        var objects = new Dictionary<uint, WorldSceneObject>
        {
            [first.LocalId] = first,
            [second.LocalId] = second,
        };

        var transform = SecondLifeCoordinates.ResolveObjectTransform(first, objects);

        Assert.All(MatrixValues(transform), value => Assert.True(float.IsFinite(value)));
    }

    [Fact]
    public void SceneAddUpdateRemoveAndClearAreDeterministic()
    {
        var scene = new WorldScene();
        var id = new Guid("33333333-3333-3333-3333-333333333333");
        var original = CreateObject(id, new Vector3(1, 2, 3));
        var updated = original with { Position = new Vector3(4, 5, 6) };

        scene.AddOrUpdate(original);
        var added = scene.Capture();
        scene.AddOrUpdate(updated);
        var changed = scene.Capture();
        var removed = scene.Remove(id);
        var afterRemove = scene.Capture();
        scene.Clear();
        var cleared = scene.Capture();

        Assert.Equal(original, Assert.Single(added.Objects));
        Assert.Equal(updated, Assert.Single(changed.Objects));
        Assert.True(removed);
        Assert.Empty(afterRemove.Objects);
        Assert.True(changed.Revision > added.Revision);
        Assert.True(cleared.Generation > afterRemove.Generation);
        Assert.False(scene.IsCurrent(afterRemove.Revision, afterRemove.Generation));
        Assert.True(scene.IsCurrent(cleared.Revision, cleared.Generation));
    }

    [Fact]
    public void StaleRevisionStillBelongsToTheCurrentSceneGeneration()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero));
        var snapshot = scene.Capture();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.UnitX));

        Assert.False(scene.IsCurrent(snapshot.Revision, snapshot.Generation));
        Assert.True(scene.IsCurrentGeneration(snapshot.Generation));

        scene.Clear();
        Assert.False(scene.IsCurrentGeneration(snapshot.Generation));
    }

    [Fact]
    public void DuplicateObjectUpdateDoesNotInvalidatePreparedGeometry()
    {
        var scene = new WorldScene();
        var worldObject = CreateObject(new Guid("44444444-4444-4444-4444-444444444444"), new Vector3(1, 2, 3));
        scene.AddOrUpdate(worldObject);
        var beforeDuplicate = scene.Capture();

        scene.AddOrUpdate(worldObject);

        Assert.True(scene.IsCurrent(beforeDuplicate.Revision, beforeDuplicate.Generation));
    }

    [Fact]
    public void FixtureBuildsTerrainAndOpaquePrimGeometry()
    {
        var scene = WorldSceneFixture.Create().Capture();

        var mesh = WorldMeshBuilder.Build(scene, new Vector3(128, 128, 25), 96);

        Assert.NotEmpty(mesh.Vertices);
        Assert.NotEmpty(mesh.Indices);
        Assert.True(mesh.Indices.Length % 3 == 0);
    }

    [Fact]
    public void FixtureGeometryRetainsIdentityForRootAndLinkedChildPrims()
    {
        var snapshot = WorldSceneFixture.Create().Capture();
        var mesh = WorldMeshBuilder.Build(snapshot, new Vector3(128, 128, 25), 96);
        var rootId = snapshot.Objects.Single(worldObject => worldObject.LocalId == 100).Id;
        var childId = snapshot.Objects.Single(worldObject => worldObject.LocalId == 101).Id;

        Assert.Contains(mesh.Vertices, vertex => vertex.ObjectId == rootId);
        Assert.Contains(mesh.Vertices, vertex => vertex.ObjectId == childId);
        Assert.Contains(mesh.Vertices, vertex => vertex.ObjectId == Guid.Empty);
    }

    [Fact]
    public void AdjacentTerrainPatchesContainTrianglesAcrossTheirSharedEdge()
    {
        var scene = WorldSceneFixture.Create().Capture();
        var mesh = WorldMeshBuilder.Build(scene, new Vector3(128, 128, 25), 96);
        var crossesEastEdge = false;
        for (var index = 0; index < mesh.Indices.Length; index += 3)
        {
            var x0 = mesh.Vertices[mesh.Indices[index]].Position.X;
            var x1 = mesh.Vertices[mesh.Indices[index + 1]].Position.X;
            var x2 = mesh.Vertices[mesh.Indices[index + 2]].Position.X;
            var minimum = MathF.Min(x0, MathF.Min(x1, x2));
            var maximum = MathF.Max(x0, MathF.Max(x1, x2));
            if (minimum < 128 && maximum >= 128)
            {
                crossesEastEdge = true;
                break;
            }
        }

        Assert.True(crossesEastEdge);
    }

    [Fact]
    public void MissingTerrainNeighborDoesNotCreateUnknownCells()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(new WorldTerrainPatch(0, 0, 16, new float[16 * 16]));

        var mesh = WorldMeshBuilder.Build(scene.Capture(), new Vector3(8, 8, 5), 63);

        Assert.All(mesh.Vertices, vertex => Assert.True(vertex.Position.X <= 15));
    }

    [Fact]
    public void TerrainDetailDropsAsDrawDistanceGrows()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(new WorldTerrainPatch(0, 0, 16, new float[16 * 16]));

        var detailed = WorldMeshBuilder.Build(scene.Capture(), new Vector3(8, 8, 5), 63);
        var reduced = WorldMeshBuilder.Build(scene.Capture(), new Vector3(8, 8, 5), 96);

        Assert.True(reduced.Indices.Length < detailed.Indices.Length);
    }

    [Fact]
    public void LegacyFoliageBuildsCheapDoubleSidedGeometry()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            Shape = WorldPrimitiveShape.Tree,
            Variant = 3,
        });
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(2, 0, 0)) with
        {
            LocalId = 2,
            Shape = WorldPrimitiveShape.Grass,
            Variant = 1,
        });

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        Assert.True(mesh.Indices.Length >= 60);
        Assert.All(mesh.Vertices, vertex => Assert.True(IsFinite(vertex.Position)));
        Assert.Contains(mesh.Vertices, vertex => vertex.TextureCoordinate == new Vector2(0, 0));
        Assert.Contains(mesh.Vertices, vertex => vertex.TextureCoordinate == new Vector2(1, 1));
    }

    [Fact]
    public void ObjectGeometryRetainsTextureCoordinatesThroughTheThirdSet()
    {
        var textureCoordinates = new[] { Vector2.Zero, Vector2.UnitX, Vector2.UnitY };
        var textureCoordinates1 = new[] { new Vector2(0.1f, 0.2f), new Vector2(0.3f, 0.4f), new Vector2(0.5f, 0.6f) };
        var textureCoordinates2 = new[] { new Vector2(0.2f, 0.3f), new Vector2(0.4f, 0.5f), new Vector2(0.6f, 0.7f) };
        var textureCoordinates3 = new[] { new Vector2(0.3f, 0.4f), new Vector2(0.5f, 0.6f), new Vector2(0.7f, 0.8f) };
        var geometry = new WorldObjectMesh(
            [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            textureCoordinates,
            [0, 1, 2])
        {
            TextureCoordinates1 = textureCoordinates1,
            TextureCoordinates2 = textureCoordinates2,
            TextureCoordinates3 = textureCoordinates3,
        };
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with { Geometry = geometry });

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        Assert.Equal(textureCoordinates1, mesh.Vertices.Select(vertex => vertex.TextureCoordinate1));
        Assert.Equal(textureCoordinates2, mesh.Vertices.Select(vertex => vertex.TextureCoordinate2));
        Assert.Equal(textureCoordinates3, mesh.Vertices.Select(vertex => vertex.TextureCoordinate3));
    }

    [Fact]
    public void ClassicMeshAppliesMirrorAndInvertSculptFlags()
    {
        var geometry = new WorldObjectMesh(
            [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
            [0, 1, 2]);
        var baseObject = CreateObject(Guid.NewGuid(), Vector3.Zero) with { Geometry = geometry };

        var plainScene = new WorldScene();
        plainScene.AddOrUpdate(baseObject);
        var plain = WorldMeshBuilder.Build(plainScene.Capture(), Vector3.Zero, 10);

        var mirrorScene = new WorldScene();
        mirrorScene.AddOrUpdate(baseObject with { Id = Guid.NewGuid(), SculptType = 0x80 });
        var mirror = WorldMeshBuilder.Build(mirrorScene.Capture(), Vector3.Zero, 10);

        Assert.Equal(-plain.Vertices[1].Position.X, mirror.Vertices[1].Position.X, 4);
        Assert.Equal(new[] { plain.Indices[0], plain.Indices[2], plain.Indices[1] }, mirror.Indices);

        var invertScene = new WorldScene();
        invertScene.AddOrUpdate(baseObject with { Id = Guid.NewGuid(), SculptType = 0x40 });
        var invert = WorldMeshBuilder.Build(invertScene.Capture(), Vector3.Zero, 10);

        Assert.Equal(plain.Vertices[1].Position, invert.Vertices[1].Position);
        Assert.Equal(-plain.Vertices[1].Normal.Y, invert.Vertices[1].Normal.Y, 4);
        Assert.Equal(new[] { plain.Indices[0], plain.Indices[2], plain.Indices[1] }, invert.Indices);

        var bothScene = new WorldScene();
        bothScene.AddOrUpdate(baseObject with { Id = Guid.NewGuid(), SculptType = 0xC0 });
        var both = WorldMeshBuilder.Build(bothScene.Capture(), Vector3.Zero, 10);

        Assert.Equal(plain.Indices, both.Indices);
    }

    [Fact]
    public void AvatarFallbackBuildsRecognizableLowPolyGeometry()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            Shape = WorldPrimitiveShape.Avatar,
            Scale = new Vector3(0.6f, 0.6f, 1.8f),
        });

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        Assert.Equal(4032, mesh.Indices.Length);
        Assert.True(mesh.Vertices.Max(vertex => vertex.Position.Y) > 1.3f);
        Assert.All(mesh.Vertices, vertex => Assert.True(IsFinite(vertex.Position)));
    }

    [Fact]
    public void FlexibleVolumeBendsTowardGravityAndUserForce()
    {
        // A thin strand keeps cross-section rotation from dominating the extents, so the tip position is measured.
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            Scale = new Vector3(0.05f, 0.05f, 1f),
            Parameters = new WorldPrimitiveParameters { PathCurve = 0x80 },
            Flexible = new WorldFlexibleParameters(0.5f, 0.5f, 10f, 4f, new Vector3(0.5f, 0, 0), 3),
        });
        var simulator = new WorldFlexibleSimulator();
        var initial = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10, flexibleSimulator: simulator, timeSeconds: 0);
        var flexible = initial;
        for (var step = 1; step <= 20; step++)
        {
            flexible = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10, flexibleSimulator: simulator, timeSeconds: step * 0.2f);
        }

        Assert.True(initial.HasAnimatedObjects);
        Assert.InRange(initial.Vertices.Max(vertex => vertex.Position.Y), 0.49f, 0.51f);
        Assert.NotEqual(MeshSignature(initial), MeshSignature(flexible));
        Assert.True(flexible.Vertices.Max(vertex => vertex.Position.X) > 0.1f);
        Assert.True(flexible.Vertices.Max(vertex => vertex.Position.Y) < 0.4f);
        Assert.All(flexible.Vertices, vertex => Assert.True(IsFinite(vertex.Position)));
    }

    [Fact]
    public void FlexiblePathCurveIsAnOpenLineBeforeSimulation()
    {
        // LLVolume selects LLDynamicPath for curve type 0x80. Until the flexible sections are
        // simulated, the path is the authored straight line, not a circular sweep (which made
        // flexi skirts render as balloons and flexi hair strands as spirals).
        var line = BuildObjectMesh(new WorldPrimitiveParameters
        {
            PathCurve = 0x10,
            ProfileCurve = 0x00,
            PathScaleX = 25,
        });
        var flexible = BuildObjectMesh(new WorldPrimitiveParameters
        {
            PathCurve = 0x80,
            ProfileCurve = 0x00,
            PathScaleX = 25,
        });

        Assert.Equal(MeshSignature(line), MeshSignature(flexible));
        Assert.InRange(flexible.Vertices.Max(vertex => MathF.Abs(vertex.Position.X)), 0.49f, 0.51f);
        Assert.InRange(flexible.Vertices.Max(vertex => MathF.Abs(vertex.Position.Z)), 0.49f, 0.51f);
    }

    [Fact]
    public void PrimitiveProfilesMatchViewerBoundingExtents()
    {
        var sphere = BuildObjectMesh(new WorldPrimitiveParameters { PathCurve = 0x20, ProfileCurve = 0x05 });
        Assert.InRange(sphere.Vertices.Max(vertex => MathF.Abs(vertex.Position.X)), 0.45f, 0.55f);
        Assert.InRange(sphere.Vertices.Max(vertex => MathF.Abs(vertex.Position.Y)), 0.45f, 0.55f);
        Assert.InRange(sphere.Vertices.Max(vertex => MathF.Abs(vertex.Position.Z)), 0.45f, 0.55f);

        var square = BuildObjectMesh(new WorldPrimitiveParameters { PathCurve = 0x10, ProfileCurve = 0x01 });
        Assert.InRange(square.Vertices.Max(vertex => MathF.Abs(vertex.Position.X)), 0.49f, 0.51f);
        Assert.InRange(square.Vertices.Max(vertex => MathF.Abs(vertex.Position.Z)), 0.49f, 0.51f);

        var triangle = BuildObjectMesh(new WorldPrimitiveParameters { PathCurve = 0x10, ProfileCurve = 0x02 });
        Assert.InRange(triangle.Vertices.Max(vertex => vertex.Position.X), 0.49f, 0.51f);
        Assert.InRange(triangle.Vertices.Min(vertex => vertex.Position.X), -0.26f, -0.24f);
        Assert.InRange(triangle.Vertices.Max(vertex => MathF.Abs(vertex.Position.Z)), 0.42f, 0.45f);
    }

    [Fact]
    public void PrimSideFacesPointOutwardAndWindWithTheirNormals()
    {
        var box = BuildObjectMesh(new WorldPrimitiveParameters());
        Assert.All(
            box.Vertices.Where(vertex => vertex.Position.LengthSquared() > 0.01f),
            vertex => Assert.True(
                Vector3.Dot(Vector3.Normalize(vertex.Position), vertex.Normal) > 0.1f,
                $"Inward box normal {vertex.Normal} at {vertex.Position}"));
        AssertTriangleWindingMatchesNormals(box);

        var sphere = BuildObjectMesh(new WorldPrimitiveParameters { PathCurve = 0x20, ProfileCurve = 0x05 });
        Assert.All(
            sphere.Vertices.Where(vertex => vertex.Position.LengthSquared() > 0.01f),
            vertex => Assert.True(
                Vector3.Dot(Vector3.Normalize(vertex.Position), vertex.Normal) > 0.1f,
                $"Inward sphere normal {vertex.Normal} at {vertex.Position}"));
        AssertTriangleWindingMatchesNormals(sphere);
    }

    private static void AssertTriangleWindingMatchesNormals(WorldMesh mesh)
    {
        for (var index = 0; index + 2 < mesh.Indices.Length; index += 3)
        {
            var a = mesh.Vertices[mesh.Indices[index]];
            var b = mesh.Vertices[mesh.Indices[index + 1]];
            var c = mesh.Vertices[mesh.Indices[index + 2]];
            var cross = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
            if (cross.LengthSquared() < 0.000001f)
            {
                continue;
            }

            Assert.True(
                Vector3.Dot(cross, a.Normal + b.Normal + c.Normal) > 0,
                $"Triangle {index / 3} winds against its normals.");
        }
    }

    [Fact]
    public void PrimMaterialFacesFollowTheViewerFaceOrder()
    {
        // Slot 0 is the terrain material, so an object's faces start at 1.
        Assert.Equal(
            new[] { 1, 2, 3, 4, 5, 6 },
            BuildObjectMeshWithSixFaces(new WorldPrimitiveParameters()));
        Assert.Equal(
            new[] { 1, 2, 3 },
            BuildObjectMeshWithSixFaces(new WorldPrimitiveParameters { ProfileCurve = 0x00 }));
    }

    [Fact]
    public void TextureEntryRotationDecodesAsAFullTurnFraction()
    {
        // llprimitive.cpp packs rotation / 2pi with factor 0x8000.
        Assert.Equal(MathF.PI / 2f, WorldSurfaceMaterial.DecodeTextureEntryRotation(0x2000), 3);
        Assert.Equal(-MathF.Tau, WorldSurfaceMaterial.DecodeTextureEntryRotation(short.MinValue), 3);
        Assert.Equal(0f, WorldSurfaceMaterial.DecodeTextureEntryRotation(0), 3);
    }

    [Fact]
    public void LegacyTextureTransformPivotsOnTheTextureCenter()
    {
        var scaleOnly = WorldSurfaceMaterial.CenterLegacyTextureTransform(
            new Vector2(2, 2),
            Vector2.Zero,
            0);
        Assert.Equal(new Vector2(2, 2), scaleOnly.Scale);
        Assert.True(Vector2.Distance(new Vector2(-0.5f, -0.5f), scaleOnly.Offset) < 0.001f);
        Assert.Equal(0f, scaleOnly.Rotation, 3);

        var rotated = WorldSurfaceMaterial.CenterLegacyTextureTransform(
            Vector2.One,
            Vector2.Zero,
            MathF.PI / 2);
        // The viewer rotates clockwise; the shader applies the equivalent counter-clockwise angle.
        Assert.Equal(-MathF.PI / 2, rotated.Rotation, 3);
        Assert.True(Vector2.Distance(new Vector2(0, 1), rotated.Offset) < 0.001f);

        var legacy = new WorldSurfaceMaterial
        {
            TextureScale = new Vector2(2, 2),
            TextureRotation = 0.3f,
        };
        Assert.Equal(-0.3f, legacy.GetShaderTextureTransform().Rotation, 3);

        var gltf = legacy with { UsesCenteredTextureTransform = false };
        Assert.Equal(legacy.TextureOffset, gltf.GetShaderTextureTransform().Offset);
        Assert.Equal(legacy.TextureRotation, gltf.GetShaderTextureTransform().Rotation);
    }

    [Fact]
    public void ProfileCutUvsFollowThePathInsteadOfRepeatingPerQuad()
    {
        var scene = new WorldScene();
        var materials = Enumerable.Range(0, 5)
            .Select(_ => new WorldSurfaceMaterial { TextureId = Guid.NewGuid() })
            .ToArray();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            // A half-circle profile is an open arc, so the viewer generates profile cuts.
            Parameters = new WorldPrimitiveParameters { ProfileCurve = 0x05 },
            FaceMaterials = materials,
        });
        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        // The two profile cuts follow the side, end cap and begin cap slots.
        var cutUvs = mesh.Vertices
            .Where(vertex => vertex.MaterialSlot is 4 or 5)
            .Select(vertex => vertex.TextureCoordinate)
            .ToArray();
        Assert.NotEmpty(cutUvs);
        Assert.All(cutUvs, uv => Assert.True(uv.X is 0f or 1f, $"Cut U left 0..1: {uv}"));
        Assert.Contains(cutUvs, uv => uv.Y > 0.01f && uv.Y < 0.99f);
    }

    [Fact]
    public void BoxCapUvsUseTheProfilePointMapping()
    {
        var scene = new WorldScene();
        var materials = Enumerable.Range(0, 6)
            .Select(_ => new WorldSurfaceMaterial { TextureId = Guid.NewGuid() })
            .ToArray();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            Parameters = new WorldPrimitiveParameters(),
            FaceMaterials = materials,
        });
        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        foreach (var materialSlot in new[] { 1, 6 })
        {
            var uvs = mesh.Vertices
                .Where(vertex => vertex.MaterialSlot == materialSlot)
                .Select(vertex => vertex.TextureCoordinate)
                .ToArray();
            Assert.NotEmpty(uvs);
            Assert.Contains(uvs, uv => Vector2.Distance(uv, new Vector2(0.5f, 0.5f)) < 0.001f);
            foreach (var corner in new[]
            {
                new Vector2(0, 0),
                new Vector2(1, 0),
                new Vector2(1, 1),
                new Vector2(0, 1),
            })
            {
                Assert.Contains(uvs, uv => Vector2.Distance(uv, corner) < 0.001f);
            }
        }
    }

    private static int[] BuildObjectMeshWithSixFaces(WorldPrimitiveParameters parameters)
    {
        var scene = new WorldScene();
        var materials = Enumerable.Range(0, 6)
            .Select(_ => new WorldSurfaceMaterial { TextureId = Guid.NewGuid() })
            .ToArray();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            Parameters = parameters,
            FaceMaterials = materials,
        });
        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);
        return mesh.Vertices
            .Select(vertex => vertex.MaterialSlot)
            .Distinct()
            .OrderBy(slot => slot)
            .ToArray();
    }

    [Fact]
    public void HollowVolumeAddsInnerWallGeometry()
    {
        var solid = BuildObjectMesh(new WorldPrimitiveParameters());
        var hollow = BuildObjectMesh(new WorldPrimitiveParameters
        {
            ProfileCurve = 0x21,
            ProfileHollow = 20000,
        });

        Assert.True(hollow.Indices.Length > solid.Indices.Length);
        Assert.All(hollow.Vertices, vertex => Assert.True(IsFinite(vertex.Position)));
    }

    [Fact]
    public void LegacyVolumeParametersChangeGeneratedGeometry()
    {
        var baseline = MeshSignature(BuildObjectMesh(new WorldPrimitiveParameters()));
        WorldPrimitiveParameters[] variants =
        [
            new() { ProfileCurve = 0x00 },
            new() { ProfileCurve = 0x03 },
            new() { ProfileBegin = 5000, ProfileEnd = 7000 },
            new() { PathBegin = 4000, PathEnd = 6000 },
            new() { ProfileCurve = 0x11, ProfileHollow = 15000 },
            new() { PathScaleX = 150, PathScaleY = 130 },
            new() { PathTwistBegin = -20, PathTwist = 60 },
            // Taper only applies to circular paths; line paths ignore it in LLPath::genNGon.
            new() { PathCurve = 0x20, ProfileCurve = 0x05, PathTaperX = 35, PathTaperY = -20 },
            new() { PathShearX = 25, PathShearY = 15 },
            new()
            {
                PathCurve = 0x20,
                PathRadiusOffset = 20,
                PathRevolutions = 40,
                PathSkew = 25,
            },
        ];

        foreach (var parameters in variants)
        {
            var mesh = BuildObjectMesh(parameters);

            Assert.NotEmpty(mesh.Indices);
            Assert.All(mesh.Vertices, vertex => Assert.True(IsFinite(vertex.Position)));
            Assert.NotEqual(baseline, MeshSignature(mesh));
        }
    }

    [Fact]
    public void TerrainUsesNeutralVertexColorTwelveMetreUvsAndUpNormals()
    {
        var scene = new WorldScene();
        var heights = Enumerable.Repeat(20f, 16 * 16).ToArray();
        scene.AddOrUpdate(new WorldTerrainPatch(0, 0, 16, heights));

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 64);

        Assert.NotEmpty(mesh.Vertices);
        Assert.All(mesh.Vertices, vertex => Assert.Equal(Vector4.One, vertex.Color));
        Assert.Contains(mesh.Vertices, vertex => Math.Abs(vertex.TextureCoordinate.X - 1f / 12f) < 0.0001f);
        Assert.All(mesh.Vertices, vertex => Assert.InRange(vertex.TextureCoordinate.Y, 0f, 16f / 12f));
        var terrainNormal = mesh.Vertices[0].Normal;
        Assert.InRange(terrainNormal.Y, 0.999f, 1.001f);
    }

    [Fact]
    public void BoxTrianglesUseFrontFacingWinding()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(new Guid("66666666-6666-6666-6666-666666666666"), Vector3.Zero));
        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        for (var index = 0; index < mesh.Indices.Length; index += 3)
        {
            var a = mesh.Vertices[mesh.Indices[index]];
            var b = mesh.Vertices[mesh.Indices[index + 1]];
            var c = mesh.Vertices[mesh.Indices[index + 2]];
            var faceNormal = Vector3.Normalize(Vector3.Cross(b.Position - a.Position, c.Position - a.Position));

            Assert.True(Vector3.Dot(faceNormal, a.Normal) > 0.99f);
        }
    }

    [Fact]
    public void LegacyVolumeBuildsDistinctFaceMaterialBatchesAndSortsBlendLast()
    {
        var materials = Enumerable
            .Range(0, 6)
            .Select(index => new WorldSurfaceMaterial
            {
                TextureId = new Guid(index + 1, 0, 0, new byte[8]),
                Color = new Vector4(index / 6f, 0.5f, 1, index == 2 ? 0.5f : 1),
                TextureScale = new Vector2(index + 1, index + 2),
                TextureOffset = new Vector2(index * 0.1f),
                TextureRotation = index * 0.2f,
                Fullbright = index == 1,
                Glow = index == 3 ? 0.4f : 0,
                Shiny = index == 4 ? (byte)3 : (byte)0,
                Bump = index == 5 ? (byte)2 : (byte)0,
                AlphaMode = index == 2 ? WorldAlphaMode.Blend : WorldAlphaMode.Opaque,
            })
            .ToArray();
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with { FaceMaterials = materials });

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        Assert.Equal(6, mesh.Batches.Count);
        Assert.Equal(WorldAlphaMode.Blend, mesh.Batches[^1].Material.AlphaMode);
        Assert.Contains(mesh.Batches, batch => batch.Material.Fullbright);
        Assert.Contains(mesh.Batches, batch => batch.Material.Glow > 0);
        Assert.Contains(mesh.Batches, batch => batch.Material.Shiny == 3);
        Assert.Contains(mesh.Batches, batch => batch.Material.UsesUnsupportedBumpPlaceholder);
        Assert.All(mesh.Vertices, vertex =>
        {
            // Flat profiles repeat the texture once per side (four for a square, three for a triangle).
            Assert.InRange(vertex.TextureCoordinate.X, 0, 4);
            Assert.InRange(vertex.TextureCoordinate.Y, 0, 1);
        });
    }

    [Fact]
    public void TransparencySortsBackToFrontWithoutSplittingOpaqueBatch()
    {
        var opaque = new WorldSurfaceMaterial { TextureId = Guid.NewGuid() };
        var blend = opaque with { AlphaMode = WorldAlphaMode.Blend, Color = new Vector4(1, 1, 1, 0.5f) };
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(1, 0, 0)) with { LocalId = 1, FaceMaterials = [opaque] });
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(2, 0, 0)) with { LocalId = 2, FaceMaterials = [opaque] });
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(4, 0, 0)) with { LocalId = 3, FaceMaterials = [blend] });
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(8, 0, 0)) with { LocalId = 4, FaceMaterials = [blend] });

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 20);

        Assert.Equal(3, mesh.Batches.Count);
        Assert.Equal(WorldAlphaMode.Opaque, mesh.Batches[0].Material.AlphaMode);
        Assert.Equal(WorldAlphaMode.Blend, mesh.Batches[1].Material.AlphaMode);
        Assert.Equal(WorldAlphaMode.Blend, mesh.Batches[2].Material.AlphaMode);
        Assert.True(mesh.Batches[1].SortCenter.X > mesh.Batches[2].SortCenter.X);
    }

    [Fact]
    public void DecodedTextureAlphaPromotesOpaqueMaterialToBlend()
    {
        var textureId = Guid.NewGuid();
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            FaceMaterials = [new WorldSurfaceMaterial { TextureId = textureId }],
        });
        var generation = scene.Capture().Generation;
        Assert.True(scene.ApplyTexture(generation, new WorldTextureAsset(textureId, 1, 1, [255, 255, 255, 64], true)));

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);

        Assert.Equal(WorldAlphaMode.Blend, Assert.Single(mesh.Batches).Material.AlphaMode);
    }

    [Fact]
    public void TextureApplyRejectsStaleSceneGeneration()
    {
        var scene = new WorldScene();
        var oldGeneration = scene.Capture().Generation;
        scene.Clear();

        var accepted = scene.ApplyTexture(oldGeneration, new WorldTextureAsset(Guid.NewGuid(), 1, 1, [0, 0, 0, 255], false));

        Assert.False(accepted);
        Assert.Empty(scene.Capture().Textures);
    }

    [Fact]
    public void SceneTextureStorageEvictsOldestEntryAtItsBound()
    {
        var scene = new WorldScene();
        var generation = scene.Capture().Generation;
        var ids = Enumerable.Range(0, 4097).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in ids)
        {
            Assert.True(scene.ApplyTexture(generation, new WorldTextureAsset(id, 1, 1, [0, 0, 0, 255], false)));
        }

        var textures = scene.Capture().Textures;

        Assert.Equal(4096, textures.Count);
        Assert.DoesNotContain(ids[0], textures.Keys);
        Assert.Contains(ids[^1], textures.Keys);
    }

    [Fact]
    public void CoincidentIdenticalBlendedPrimsBuildOnceWithStackedAlpha()
    {
        var material = new WorldSurfaceMaterial
        {
            Color = new Vector4(1, 0, 0, 0.5f),
            AlphaMode = WorldAlphaMode.Blend,
        };
        var scene = new WorldScene();
        for (var index = 0; index < 4; index++)
        {
            scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
            {
                LocalId = (uint)(2 + index),
                FaceMaterials = [material],
            });
        }

        var mesh = WorldMeshBuilder.Build(scene.Capture(), new Vector3(0, 8, 0), 64);

        var batch = Assert.Single(mesh.Batches);
        Assert.Equal(0.9375f, batch.Material.Color.W, 3);

        var singleScene = new WorldScene();
        singleScene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with
        {
            LocalId = 2,
            FaceMaterials = [material],
        });
        var single = WorldMeshBuilder.Build(singleScene.Capture(), new Vector3(0, 8, 0), 64);
        Assert.Equal(single.Indices.Length, mesh.Indices.Length);
    }

    [Fact]
    public void RetainedTexturesSurviveEviction()
    {
        var scene = new WorldScene();
        var generation = scene.Capture().Generation;
        var retainedId = Guid.NewGuid();
        scene.ApplyTexture(generation, new WorldTextureAsset(retainedId, 1, 1, [0, 0, 0, 255], false)
        {
            Retain = true,
        });
        var ids = Enumerable.Range(0, 4096).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in ids)
        {
            scene.ApplyTexture(generation, new WorldTextureAsset(id, 1, 1, [0, 0, 0, 255], false));
        }

        var textures = scene.Capture().Textures;

        Assert.Equal(4096, textures.Count);
        Assert.Contains(retainedId, textures.Keys);
        Assert.DoesNotContain(ids[0], textures.Keys);
    }

    [Fact]
    public void MeshBuilderSeparatesProjectedSpotlightsFromPointLights()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(4, 0, 0)) with
        {
            Light = new WorldLocalLight(new Vector3(1, 0.5f, 0.25f), 12, 0, 0.5f),
            LightImage = new WorldLightImageParameters(Guid.NewGuid(), new Vector3(MathF.PI / 2, 0, 0.25f)),
        });

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 32);
        var spot = Assert.Single(mesh.SpotLights);

        Assert.Empty(mesh.Lights);
        Assert.InRange(spot.CosineOuter, 0.69f, 0.72f);
        Assert.Equal(0.25f, spot.Ambiance);
        Assert.Equal(SecondLifeCoordinates.ToRenderDirection(-Vector3.UnitZ), spot.Direction);
    }

    [Fact]
    public void MeshBuilderKeepsTheFourNearestReflectionProbes()
    {
        var scene = new WorldScene();
        for (var index = 0; index < 7; index++)
        {
            scene.AddOrUpdate(CreateObject(Guid.NewGuid(), new Vector3(index * 2, 0, 0)) with
            {
                LocalId = (uint)(index + 1),
                ReflectionProbe = new WorldReflectionProbeParameters(0.25f * index, 32, 1),
            });
        }

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 64);

        Assert.Equal(4, mesh.ReflectionProbes.Count);
        Assert.Equal(0f, mesh.ReflectionProbes[0].Ambiance);
        Assert.Equal(0.75f, mesh.ReflectionProbes[^1].Ambiance);
        Assert.Equal(SecondLifeCoordinates.ToRenderPosition(new Vector3(6, 0, 0)), mesh.ReflectionProbes[^1].Position);
        Assert.True(mesh.ReflectionProbes[0].IsBox);
        Assert.Equal(new Vector3(0.5f), mesh.ReflectionProbes[0].Extents);
    }

    [Fact]
    public void WaterHeightAddsABlendedDoubleSidedPlane()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(new WorldTerrainPatch(0, 0, 16, new float[16 * 16]));
        scene.SetWaterHeight(20);

        var mesh = WorldMeshBuilder.Build(scene.Capture(), new Vector3(8, 8, 5), 32);
        var water = Assert.Single(mesh.Batches, batch => batch.Material.DoubleSided == true);

        Assert.Equal(WorldAlphaMode.Blend, water.Material.AlphaMode);
        Assert.InRange(water.Material.Color.W, 0.6f, 0.7f);
        Assert.Contains(mesh.Vertices, vertex => Math.Abs(vertex.Position.Y - 20) < 0.001f);

        scene.SetWaterHeight(null);
        Assert.DoesNotContain(WorldMeshBuilder.Build(scene.Capture(), new Vector3(8, 8, 5), 32).Batches,
            batch => batch.Material.DoubleSided == true);
    }

    [Fact]
    public void TerrainBatchAdvertisesLegacyBlendTexturesWithoutPbrMaterials()
    {
        var textureIds = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        var scene = new WorldScene();
        scene.AddOrUpdate(new WorldTerrainPatch(0, 0, 16, new float[16 * 16]));
        scene.SetTerrainMaterial(new WorldTerrainMaterial(textureIds, [10, 20, 30, 40], [5, 5, 5, 5])
        {
            PbrAdvertised = true,
            PbrTransformsAdvertised = true,
        });

        var snapshot = scene.Capture();
        var mesh = WorldMeshBuilder.Build(snapshot, new Vector3(8, 8, 5), 63);
        var terrain = Assert.Single(mesh.Batches);

        Assert.True(terrain.IsTerrain);
        Assert.Equal(textureIds, terrain.TerrainTextureIds);
        Assert.Null(terrain.TerrainPbr);
        Assert.Contains(mesh.Vertices, vertex => vertex.TextureCoordinate != new Vector2(-1, -1));
    }

    private static WorldMesh BuildObjectMesh(WorldPrimitiveParameters parameters)
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(CreateObject(Guid.NewGuid(), Vector3.Zero) with { Parameters = parameters });
        return WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 10);
    }

    private static int MeshSignature(WorldMesh mesh)
    {
        var hash = new HashCode();
        hash.Add(mesh.Vertices.Length);
        hash.Add(mesh.Indices.Length);
        foreach (var vertex in mesh.Vertices)
        {
            hash.Add(MathF.Round(vertex.Position.X, 4));
            hash.Add(MathF.Round(vertex.Position.Y, 4));
            hash.Add(MathF.Round(vertex.Position.Z, 4));
        }

        return hash.ToHashCode();
    }

    private static bool IsFinite(Vector3 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }

    private static float[] MatrixValues(Matrix4x4 matrix)
    {
        return
        [
            matrix.M11, matrix.M12, matrix.M13, matrix.M14,
            matrix.M21, matrix.M22, matrix.M23, matrix.M24,
            matrix.M31, matrix.M32, matrix.M33, matrix.M34,
            matrix.M41, matrix.M42, matrix.M43, matrix.M44,
        ];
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

    private static void AssertVector(Vector3 expected, Vector3 actual)
    {
        Assert.InRange(actual.X, expected.X - 0.0001f, expected.X + 0.0001f);
        Assert.InRange(actual.Y, expected.Y - 0.0001f, expected.Y + 0.0001f);
        Assert.InRange(actual.Z, expected.Z - 0.0001f, expected.Z + 0.0001f);
    }
}
