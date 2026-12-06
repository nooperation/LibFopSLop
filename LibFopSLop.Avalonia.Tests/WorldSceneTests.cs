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
            new() { PathTaperX = 35, PathTaperY = -20 },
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
            Assert.InRange(vertex.TextureCoordinate.X, 0, 1);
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
        var ids = Enumerable.Range(0, 97).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in ids)
        {
            Assert.True(scene.ApplyTexture(generation, new WorldTextureAsset(id, 1, 1, [0, 0, 0, 255], false)));
        }

        var textures = scene.Capture().Textures;

        Assert.Equal(96, textures.Count);
        Assert.DoesNotContain(ids[0], textures.Keys);
        Assert.Contains(ids[^1], textures.Keys);
    }

    [Fact]
    public void TerrainBatchAdvertisesLegacyBlendTexturesAndPbrPlaceholder()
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
        Assert.True(snapshot.TerrainMaterial.UsesUnsupportedPbrPlaceholder);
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
