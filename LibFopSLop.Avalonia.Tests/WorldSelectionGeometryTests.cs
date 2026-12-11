using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldSelectionGeometryTests
{
    private static readonly IReadOnlyDictionary<Guid, WorldTextureAsset> NoTextures =
        new Dictionary<Guid, WorldTextureAsset>();

    [Fact]
    public void StaticCellExtractionIsolatesTheSelectedObject()
    {
        var selectedId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var selectedCell = new WorldStaticCellLayout(
            0,
            0,
            0,
            [
                CreateVertex(new Vector3(1, 0, 0), selectedId),
                CreateVertex(new Vector3(2, 0, 0), selectedId),
                CreateVertex(new Vector3(1, 1, 0), selectedId),
            ],
            [0u, 1u, 2u],
            [],
            new Vector3(1, 0, 0),
            2,
            Reused: false);
        var otherCell = new WorldStaticCellLayout(
            1,
            1,
            0,
            [
                CreateVertex(new Vector3(40, 0, 0), otherId),
                CreateVertex(new Vector3(41, 0, 0), otherId),
                CreateVertex(new Vector3(40, 1, 0), otherId),
            ],
            [0u, 1u, 2u],
            [],
            new Vector3(40, 0, 0),
            2,
            Reused: false);
        var mesh = new WorldMesh([], [], [], NoTextures, 7)
        {
            StaticCells = [selectedCell, otherCell],
        };

        var geometry = WorldSelectionGeometry.Extract(mesh, null, new HashSet<Guid> { selectedId });

        Assert.False(geometry.IsEmpty);
        Assert.Equal(3, geometry.VertexCount);
        Assert.Equal(3, geometry.IndexCount);
        Assert.Equal(new Vector3(1, 0, 0), geometry.Minimum);
        Assert.Equal(new Vector3(2, 1, 0), geometry.Maximum);
    }

    [Fact]
    public void DynamicModelObjectVerticesAreTransformedIntoRenderSpace()
    {
        var objectId = Guid.NewGuid();
        var transform = Matrix4x4.CreateTranslation(10, 20, 30);
        var mesh = new WorldMesh(
            [
                CreateVertex(Vector3.Zero, objectId, objectId),
                CreateVertex(Vector3.UnitX, objectId, objectId),
                CreateVertex(Vector3.UnitY, objectId, objectId),
            ],
            [0u, 1u, 2u],
            [
                new WorldDrawBatch(
                    0,
                    3,
                    new WorldSurfaceMaterial(),
                    Vector3.Zero,
                    false,
                    Array.Empty<Guid>(),
                    Array.Empty<float>(),
                    Array.Empty<float>())
                {
                    ModelObjectId = objectId,
                },
            ],
            NoTextures,
            11);

        var geometry = WorldSelectionGeometry.Extract(
            null,
            mesh,
            new HashSet<Guid> { objectId },
            _ => transform);

        Assert.False(geometry.IsEmpty);
        Assert.Equal(3, geometry.VertexCount);
        Assert.Equal(new Vector3(10, 20, 30), geometry.Minimum);
        Assert.Equal(new Vector3(11, 21, 30), geometry.Maximum);
        Assert.Equal(new[] { objectId }, geometry.ModelObjectIds);
    }

    [Fact]
    public void TerrainVerticesWithAnEmptyObjectIdAreExcluded()
    {
        var selectedId = Guid.NewGuid();
        var mesh = new WorldMesh(
            [
                CreateVertex(Vector3.Zero, Guid.Empty),
                CreateVertex(Vector3.UnitX, Guid.Empty),
                CreateVertex(Vector3.UnitY, Guid.Empty),
                CreateVertex(new Vector3(4, 0, 0), selectedId),
                CreateVertex(new Vector3(5, 0, 0), selectedId),
                CreateVertex(new Vector3(4, 1, 0), selectedId),
            ],
            [0u, 1u, 2u, 3u, 4u, 5u],
            [],
            NoTextures,
            1);

        var geometry = WorldSelectionGeometry.Extract(mesh, null, new HashSet<Guid> { selectedId });

        Assert.Equal(3, geometry.VertexCount);
        Assert.Equal(3, geometry.IndexCount);
        Assert.Equal(new Vector3(4, 0, 0), geometry.Minimum);
    }

    [Fact]
    public void CombineRebasesDynamicIndicesOntoStaticGeometry()
    {
        var selectedId = Guid.NewGuid();
        var staticMesh = new WorldMesh(
            [
                CreateVertex(Vector3.Zero, selectedId),
                CreateVertex(Vector3.UnitX, selectedId),
                CreateVertex(Vector3.UnitY, selectedId),
            ],
            [0u, 1u, 2u],
            [],
            NoTextures,
            1);
        var dynamicMesh = new WorldMesh(
            [
                CreateVertex(new Vector3(0, 0, 4), selectedId, selectedId),
                CreateVertex(new Vector3(1, 0, 4), selectedId, selectedId),
                CreateVertex(new Vector3(0, 1, 4), selectedId, selectedId),
            ],
            [0u, 1u, 2u],
            [],
            NoTextures,
            2);

        var staticGeometry = WorldSelectionGeometry.Extract(staticMesh, null, new HashSet<Guid> { selectedId });
        var dynamicGeometry = WorldSelectionGeometry.Extract(
            null,
            dynamicMesh,
            new HashSet<Guid> { selectedId },
            _ => Matrix4x4.CreateTranslation(0, 0, 10));
        var combined = WorldSelectionGeometry.Combine(staticGeometry, dynamicGeometry);

        Assert.Equal(6, combined.VertexCount);
        Assert.Equal(6, combined.IndexCount);
        Assert.Equal(new uint[] { 0, 1, 2, 3, 4, 5 }, combined.Indices);
        Assert.Equal(new Vector3(0, 0, 0), combined.Minimum);
        Assert.Equal(new Vector3(1, 1, 14), combined.Maximum);
        Assert.Equal(new[] { selectedId }, combined.ModelObjectIds);
    }

    [Fact]
    public void CacheKeyChangesWithEveryGeometryInput()
    {
        var selectedId = Guid.NewGuid();
        var key = WorldSelectionGeometry.CreateCacheKey(selectedId, 1, 2, 3, 4);

        Assert.NotEqual(key, WorldSelectionGeometry.CreateCacheKey(Guid.NewGuid(), 1, 2, 3, 4));
        Assert.NotEqual(key, WorldSelectionGeometry.CreateCacheKey(selectedId, 9, 2, 3, 4));
        Assert.NotEqual(key, WorldSelectionGeometry.CreateCacheKey(selectedId, 1, 9, 3, 4));
        Assert.NotEqual(key, WorldSelectionGeometry.CreateCacheKey(selectedId, 1, 2, 9, 4));
        Assert.NotEqual(key, WorldSelectionGeometry.CreateCacheKey(selectedId, 1, 2, 3, 9));
        Assert.Equal(key, WorldSelectionGeometry.CreateCacheKey(selectedId, 1, 2, 3, 4));
    }

    [Fact]
    public void BoundingBoxFallbackBuildsTwelveLinesAroundTheTransform()
    {
        var transform = Matrix4x4.CreateScale(2, 4, 6) * Matrix4x4.CreateTranslation(10, 20, 30);

        var geometry = WorldSelectionGeometry.CreateBoundingBox(transform);

        Assert.True(geometry.IsLineGeometry);
        Assert.Equal(8, geometry.VertexCount);
        Assert.Equal(24, geometry.IndexCount);
        Assert.Equal(new Vector3(9, 18, 27), geometry.Minimum);
        Assert.Equal(new Vector3(11, 22, 33), geometry.Maximum);
        Assert.Empty(geometry.ModelObjectIds);
    }

    [Fact]
    public void FamilyCollectionIncludesRootAndDescendants()
    {
        var rootId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var grandchildId = Guid.NewGuid();
        var siblingId = Guid.NewGuid();
        var unrelatedId = Guid.NewGuid();
        WorldSceneObject[] objects =
        [
            CreateObject(rootId, 10, 0),
            CreateObject(childId, 11, 10),
            CreateObject(grandchildId, 12, 11),
            CreateObject(siblingId, 13, 10),
            CreateObject(unrelatedId, 14, 0),
        ];

        var family = WorldSelectionGeometry.CollectFamily(objects, childId);

        Assert.Contains(rootId, family);
        Assert.Contains(childId, family);
        Assert.Contains(grandchildId, family);
        Assert.Contains(siblingId, family);
        Assert.DoesNotContain(unrelatedId, family);
    }

    [Fact]
    public void FamilyCollectionLeavesAvatarsAndUnknownObjectsAlone()
    {
        var avatarId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        WorldSceneObject[] objects =
        [
            CreateObject(avatarId, 20, 0, WorldPrimitiveShape.Avatar),
            CreateObject(attachmentId, 21, 20),
        ];

        Assert.Equal(new[] { avatarId }, WorldSelectionGeometry.CollectFamily(objects, avatarId));

        var unknownId = Guid.NewGuid();
        Assert.Equal(new[] { unknownId }, WorldSelectionGeometry.CollectFamily(objects, unknownId));
    }

    private static WorldVertex CreateVertex(
        Vector3 position,
        Guid objectId,
        Guid modelObjectId = default)
    {
        return new WorldVertex(position, Vector3.UnitZ, Vector2.Zero, Vector4.One)
        {
            ObjectId = objectId,
            ModelObjectId = modelObjectId,
        };
    }

    private static WorldSceneObject CreateObject(
        Guid id,
        uint localId,
        uint parentLocalId,
        WorldPrimitiveShape shape = WorldPrimitiveShape.Box)
    {
        return new WorldSceneObject(
            id,
            localId,
            parentLocalId,
            Vector3.Zero,
            Quaternion.Identity,
            Vector3.One,
            shape,
            Vector4.One);
    }
}
