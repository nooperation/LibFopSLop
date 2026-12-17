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
    public void PackedStaticCellExtractionUsesPickTagsInsteadOfRetainedVertices()
    {
        var selectedId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        WorldVertex[] vertices =
        [
            CreateVertex(new Vector3(1, 0, 0), selectedId),
            CreateVertex(new Vector3(2, 0, 0), selectedId),
            CreateVertex(new Vector3(1, 1, 0), selectedId),
            CreateVertex(new Vector3(40, 0, 0), otherId),
            CreateVertex(new Vector3(41, 0, 0), otherId),
            CreateVertex(new Vector3(40, 1, 0), otherId),
        ];
        var packed = new byte[vertices.Length * WorldVertexPacker.Stride];
        for (var index = 0; index < vertices.Length; index++)
        {
            WorldVertexPacker.Write(packed, index * WorldVertexPacker.Stride, vertices[index]);
        }

        var cell = new WorldStaticCellLayout(
            0,
            0,
            0,
            [],
            [0u, 1u, 2u, 3u, 4u, 5u],
            [],
            new Vector3(1, 0, 0),
            2,
            Reused: false)
        {
            PackedVertices = packed,
            // Object index 0 (selected) for the first triangle, index 1 (other) for the second.
            PickTags = [1u << 8, 1u << 8, 1u << 8, 2u << 8, 2u << 8, 2u << 8],
            PickVertexObjects =
            [
                new WorldPickVertexObject(selectedId, 0),
                new WorldPickVertexObject(otherId, 0),
            ],
        };
        var mesh = new WorldMesh([], [], [], NoTextures, 12)
        {
            StaticCells = [cell],
        };

        var geometry = WorldSelectionGeometry.Extract(mesh, null, new HashSet<Guid> { selectedId });

        Assert.False(geometry.IsEmpty);
        Assert.Equal(3, geometry.VertexCount);
        Assert.Equal(new Vector3(1, 0, 0), geometry.Minimum);
        Assert.Equal(new Vector3(2, 1, 0), geometry.Maximum);
        Assert.Equal(new[] { selectedId }, geometry.ModelObjectIds);
        Assert.Equal(1f, geometry.Normals[2], 3);
    }

    [Fact]
    public void PackedExtractionWalksOnlyTheSelectedObjectsPickRuns()
    {
        var selectedId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        WorldVertex[] vertices =
        [
            CreateVertex(new Vector3(1, 0, 0), selectedId),
            CreateVertex(new Vector3(2, 0, 0), selectedId),
            CreateVertex(new Vector3(1, 1, 0), selectedId),
            CreateVertex(new Vector3(2, 1, 0), selectedId),
            CreateVertex(new Vector3(40, 0, 0), otherId),
            CreateVertex(new Vector3(41, 0, 0), otherId),
            CreateVertex(new Vector3(40, 1, 0), otherId),
        ];
        var packed = new byte[vertices.Length * WorldVertexPacker.Stride];
        for (var index = 0; index < vertices.Length; index++)
        {
            WorldVertexPacker.Write(packed, index * WorldVertexPacker.Stride, vertices[index]);
        }

        // Batched draw order interleaves the objects; the pick table keeps each object's run contiguous.
        uint[] pickIndices = [0u, 1u, 2u, 1u, 3u, 2u, 4u, 5u, 6u];
        var cell = new WorldStaticCellLayout(
            0,
            0,
            0,
            [],
            [4u, 5u, 6u, 1u, 3u, 2u, 0u, 1u, 2u],
            [],
            new Vector3(1, 0, 0),
            2,
            Reused: false)
        {
            PackedVertices = packed,
            PickTags = [1u << 8, 1u << 8, 1u << 8, 1u << 8, 2u << 8, 2u << 8, 2u << 8],
            PickVertexObjects =
            [
                new WorldPickVertexObject(selectedId, 0),
                new WorldPickVertexObject(otherId, 0),
            ],
            PickTable = new WorldPickTable(
                [
                    new WorldPickObject(selectedId, new Vector3(1.5f, 0.5f, 0), 1, 0, 6),
                    new WorldPickObject(otherId, new Vector3(40.5f, 0.5f, 0), 1, 6, 3),
                ],
                pickIndices,
                hasUntrackedTriangles: false),
        };
        var selected = new HashSet<Guid> { selectedId };

        var withRuns = WorldSelectionGeometry.Extract(new WorldMesh([], [], [], NoTextures, 12) { StaticCells = [cell] }, null, selected);
        var scanned = WorldSelectionGeometry.Extract(new WorldMesh([], [], [], NoTextures, 12) { StaticCells = [cell with { PickTable = null }] }, null, selected);

        Assert.Equal(6, withRuns.IndexCount);
        Assert.Equal(4, withRuns.VertexCount);
        Assert.Equal(scanned.IndexCount, withRuns.IndexCount);
        Assert.Equal(scanned.VertexCount, withRuns.VertexCount);
        Assert.Equal(scanned.Minimum, withRuns.Minimum);
        Assert.Equal(scanned.Maximum, withRuns.Maximum);
        Assert.Equal(new[] { selectedId }, withRuns.ModelObjectIds);
    }

    [Fact]
    public void PackedCellPrefilterConsultsBothPickTables()
    {
        var selectedId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        WorldVertex[] vertices =
        [
            CreateVertex(new Vector3(1, 0, 0), selectedId),
            CreateVertex(new Vector3(2, 0, 0), selectedId),
            CreateVertex(new Vector3(1, 1, 0), selectedId),
        ];
        var packed = new byte[vertices.Length * WorldVertexPacker.Stride];
        for (var index = 0; index < vertices.Length; index++)
        {
            WorldVertexPacker.Write(packed, index * WorldVertexPacker.Stride, vertices[index]);
        }

        var cell = new WorldStaticCellLayout(
            0,
            0,
            0,
            [],
            [0u, 1u, 2u],
            [],
            new Vector3(1, 0, 0),
            2,
            Reused: false)
        {
            PackedVertices = packed,
            PickTags = [1u << 8, 1u << 8, 1u << 8],
            PickVertexObjects = [new WorldPickVertexObject(selectedId, 0)],
            // The coarse pick table is deliberately missing the selected object; the per-vertex
            // tags are authoritative for extraction, so the cell must not be skipped.
            PickTable = new WorldPickTable(
                [new WorldPickObject(otherId, Vector3.Zero, 1f, 0, 0)],
                [],
                hasUntrackedTriangles: false),
        };
        var mesh = new WorldMesh([], [], [], NoTextures, 12)
        {
            StaticCells = [cell],
        };

        var geometry = WorldSelectionGeometry.Extract(mesh, null, new HashSet<Guid> { selectedId });

        Assert.False(geometry.IsEmpty);
        Assert.Equal(3, geometry.VertexCount);
        Assert.Equal(new[] { selectedId }, geometry.ModelObjectIds);
    }

    [Fact]
    public void LegacyCellWithARetainedVertexArrayIsScannedEvenWithoutAPickMatch()
    {
        var selectedId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var cell = new WorldStaticCellLayout(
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
            Reused: false)
        {
            // Legacy cells do not keep packed pick tags, so the coarse table cannot pre-filter them.
            PickTable = new WorldPickTable(
                [new WorldPickObject(otherId, Vector3.Zero, 1f, 0, 3)],
                [0u, 1u, 2u],
                hasUntrackedTriangles: false),
        };
        var mesh = new WorldMesh([], [], [], NoTextures, 13)
        {
            StaticCells = [cell],
        };

        var geometry = WorldSelectionGeometry.Extract(mesh, null, new HashSet<Guid> { selectedId });

        Assert.False(geometry.IsEmpty);
        Assert.Equal(3, geometry.VertexCount);
        Assert.Equal(new[] { selectedId }, geometry.ModelObjectIds);
    }

    [Fact]
    public void FaceExtractionSelectsOnlyTheRequestedTextureEntry()
    {
        var objectId = Guid.NewGuid();
        var mesh = new WorldMesh(
            [
                // Global material slots 7 and 9; the mapping resolves them to faces 0 and 1.
                CreateVertex(new Vector3(0, 0, 0), objectId, materialSlot: 7),
                CreateVertex(new Vector3(1, 0, 0), objectId, materialSlot: 7),
                CreateVertex(new Vector3(0, 1, 0), objectId, materialSlot: 7),
                CreateVertex(new Vector3(10, 0, 0), objectId, materialSlot: 9),
                CreateVertex(new Vector3(11, 0, 0), objectId, materialSlot: 9),
                CreateVertex(new Vector3(10, 1, 0), objectId, materialSlot: 9),
            ],
            [0u, 1u, 2u, 3u, 4u, 5u],
            [],
            NoTextures,
            21)
        {
            MaterialFaceIndices = [-1, -1, -1, -1, -1, -1, -1, 0, -1, 1],
        };

        var geometry = WorldSelectionGeometry.ExtractFaces(
            mesh,
            null,
            new HashSet<WorldFaceSelection> { new(objectId, 1) });

        Assert.False(geometry.IsEmpty);
        Assert.Equal(3, geometry.VertexCount);
        Assert.Equal(new Vector3(10, 0, 0), geometry.Minimum);
        Assert.Equal(new Vector3(11, 1, 0), geometry.Maximum);
        Assert.Equal(new[] { objectId }, geometry.ModelObjectIds);
    }

    [Fact]
    public void PackedFaceExtractionUsesTheRelativeFaceSlot()
    {
        var objectId = Guid.NewGuid();
        WorldVertex[] vertices =
        [
            CreateVertex(new Vector3(0, 0, 0), objectId, materialSlot: 5),
            CreateVertex(new Vector3(1, 0, 0), objectId, materialSlot: 5),
            CreateVertex(new Vector3(0, 1, 0), objectId, materialSlot: 5),
            CreateVertex(new Vector3(10, 0, 0), objectId, materialSlot: 6),
            CreateVertex(new Vector3(11, 0, 0), objectId, materialSlot: 6),
            CreateVertex(new Vector3(10, 1, 0), objectId, materialSlot: 6),
        ];
        var packed = new byte[vertices.Length * WorldVertexPacker.Stride];
        for (var index = 0; index < vertices.Length; index++)
        {
            WorldVertexPacker.Write(packed, index * WorldVertexPacker.Stride, vertices[index]);
        }

        var cell = new WorldStaticCellLayout(
            0,
            0,
            0,
            [],
            [0u, 1u, 2u, 3u, 4u, 5u],
            [],
            new Vector3(0, 0, 0),
            20,
            Reused: false)
        {
            PackedVertices = packed,
            // The tag's low byte is the face index relative to the object's first material slot
            // (5), not the cell material slot. Selecting face 1 keeps only the second triangle.
            PickTags = [1u << 8, 1u << 8, 1u << 8, (1u << 8) | 1u, (1u << 8) | 1u, (1u << 8) | 1u],
            PickVertexObjects = [new WorldPickVertexObject(objectId, 5)],
        };
        var mesh = new WorldMesh([], [], [], NoTextures, 22)
        {
            StaticCells = [cell],
        };

        var geometry = WorldSelectionGeometry.ExtractFaces(
            mesh,
            null,
            new HashSet<WorldFaceSelection> { new(objectId, 1) });

        Assert.False(geometry.IsEmpty);
        Assert.Equal(3, geometry.VertexCount);
        Assert.Equal(new Vector3(10, 0, 0), geometry.Minimum);
        Assert.Equal(new Vector3(11, 1, 0), geometry.Maximum);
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
    public void ModelTransformsResolveOncePerObjectRunWithInverseTransposeNormals()
    {
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var transforms = new Dictionary<Guid, Matrix4x4>
        {
            [firstId] = Matrix4x4.CreateScale(2, 1, 4) * Matrix4x4.CreateRotationY(0.7f) * Matrix4x4.CreateTranslation(1, 2, 3),
            [secondId] = Matrix4x4.CreateRotationX(-1.1f) * Matrix4x4.CreateTranslation(-5, 0, 2),
        };
        var calls = 0;
        var vertices = new List<WorldVertex>();
        foreach (var id in new[] { firstId, firstId, secondId })
        {
            vertices.Add(CreateVertex(new Vector3(0, 0, 0), id, id));
            vertices.Add(CreateVertex(new Vector3(1, 0, 0), id, id));
            vertices.Add(CreateVertex(new Vector3(0, 1, 0), id, id));
        }

        var mesh = new WorldMesh(
            [.. vertices],
            [.. Enumerable.Range(0, vertices.Count).Select(index => (uint)index)],
            [
                new WorldDrawBatch(0, vertices.Count, new WorldSurfaceMaterial(), Vector3.Zero, false, Array.Empty<Guid>(), Array.Empty<float>(), Array.Empty<float>())
                {
                    ModelObjectId = firstId,
                },
            ],
            NoTextures,
            12);

        var geometry = WorldSelectionGeometry.Extract(
            null,
            mesh,
            new HashSet<Guid> { firstId, secondId },
            id =>
            {
                calls++;
                return transforms[id];
            });

        Assert.Equal(vertices.Count, geometry.VertexCount);
        Assert.True(calls <= 2, $"model transform resolved {calls} times for two contiguous objects");
        for (var index = 0; index < vertices.Count; index++)
        {
            var model = transforms[vertices[index].ModelObjectId];
            Assert.True(Matrix4x4.Invert(model, out var inverse));
            var expectedNormal = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, Matrix4x4.Transpose(inverse)));
            var expectedPosition = Vector3.Transform(vertices[index].Position, model);
            var position = new Vector3(geometry.Positions[index * 3], geometry.Positions[index * 3 + 1], geometry.Positions[index * 3 + 2]);
            var normal = new Vector3(geometry.Normals[index * 3], geometry.Normals[index * 3 + 1], geometry.Normals[index * 3 + 2]);
            Assert.True(Vector3.Distance(expectedPosition, position) < 0.0001f);
            Assert.True(Vector3.Distance(expectedNormal, normal) < 0.0001f);
        }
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
    public void FamilyCollectionIsScopedByRegionForRepeatedLocalIds()
    {
        var rootA = Guid.NewGuid();
        var childA = Guid.NewGuid();
        var rootB = Guid.NewGuid();
        var childB = Guid.NewGuid();
        WorldSceneObject[] objects =
        [
            CreateObject(rootA, 10, 0, regionHandle: 1),
            CreateObject(childA, 11, 10, regionHandle: 1),
            CreateObject(rootB, 10, 0, regionHandle: 2),
            CreateObject(childB, 11, 10, regionHandle: 2),
        ];

        var family = WorldSelectionGeometry.CollectFamily(objects, rootA);

        Assert.Equal(new[] { rootA, childA }.Order().ToArray(), family);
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

    [Fact]
    public void MultiFamilyCollectionUnionsEverySelectedLinkset()
    {
        var rootA = Guid.NewGuid();
        var childA = Guid.NewGuid();
        var grandchildA = Guid.NewGuid();
        var rootB = Guid.NewGuid();
        var childB = Guid.NewGuid();
        var unrelated = Guid.NewGuid();
        WorldSceneObject[] objects =
        [
            CreateObject(rootA, 30, 0),
            CreateObject(childA, 31, 30),
            CreateObject(grandchildA, 32, 31),
            CreateObject(rootB, 40, 0),
            CreateObject(childB, 41, 40),
            CreateObject(unrelated, 50, 0),
        ];

        var families = WorldSelectionGeometry.CollectFamilies(objects, [childA, childB]);

        Assert.Equal(
            new[] { rootA, childA, grandchildA, rootB, childB }.Order().ToArray(),
            families);
        Assert.DoesNotContain(unrelated, families);
        Assert.Empty(WorldSelectionGeometry.CollectFamilies(objects, []));
    }

    [Fact]
    public void MultiFamilyCollectionKeepsUnknownIdsAndSkipsAvatarAttachments()
    {
        var avatarId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        var unknownId = Guid.NewGuid();
        WorldSceneObject[] objects =
        [
            CreateObject(avatarId, 60, 0, WorldPrimitiveShape.Avatar),
            CreateObject(attachmentId, 61, 60),
        ];

        var families = WorldSelectionGeometry.CollectFamilies(objects, [avatarId, unknownId]);

        Assert.Equal(new[] { avatarId, unknownId }.Order().ToArray(), families);
        Assert.DoesNotContain(attachmentId, families);
    }

    [Fact]
    public void SceneIndexFamiliesMatchTheCapturedCollection()
    {
        var rootA = Guid.NewGuid();
        var childA = Guid.NewGuid();
        var grandchildA = Guid.NewGuid();
        var rootB = Guid.NewGuid();
        var childB = Guid.NewGuid();
        var neighbourRoot = Guid.NewGuid();
        var neighbourChild = Guid.NewGuid();
        var avatarId = Guid.NewGuid();
        var attachmentRoot = Guid.NewGuid();
        var attachmentChild = Guid.NewGuid();
        var unknown = Guid.NewGuid();
        WorldSceneObject[] objects =
        [
            CreateObject(rootA, 30, 0, regionHandle: 1),
            CreateObject(childA, 31, 30, regionHandle: 1),
            CreateObject(grandchildA, 32, 31, regionHandle: 1),
            CreateObject(rootB, 40, 0, regionHandle: 1),
            CreateObject(childB, 41, 40, regionHandle: 1),
            // A neighbouring region reuses the same local ids; its linkset must not join.
            CreateObject(neighbourRoot, 30, 0, regionHandle: 2),
            CreateObject(neighbourChild, 31, 30, regionHandle: 2),
            CreateObject(avatarId, 60, 0, WorldPrimitiveShape.Avatar, regionHandle: 1),
            CreateObject(attachmentRoot, 61, 60, regionHandle: 1),
            CreateObject(attachmentChild, 62, 61, regionHandle: 1),
        ];
        var scene = new WorldScene();
        foreach (var worldObject in objects)
        {
            scene.AddOrUpdate(worldObject);
        }

        Guid[][] selections =
        [
            [childA],
            [grandchildA, childB],
            [neighbourChild],
            [avatarId, unknown],
            [attachmentChild],
            [attachmentRoot, rootB],
            [],
        ];
        foreach (var selection in selections)
        {
            Assert.Equal(WorldSelectionGeometry.CollectFamilies(objects, selection), scene.CollectSelectionFamilies(selection));
        }

        Assert.Equal(new[] { rootA, childA, grandchildA }.Order().ToArray(), scene.CollectSelectionFamilies([childA]));
        Assert.Equal(new[] { neighbourRoot, neighbourChild }.Order().ToArray(), scene.CollectSelectionFamilies([neighbourChild]));

        // Selecting a worn prim selects its attachment linkset, not the wearer and every other attachment.
        Assert.Equal(new[] { attachmentRoot, attachmentChild }.Order().ToArray(), scene.CollectSelectionFamilies([attachmentChild]));
    }

    private static WorldVertex CreateVertex(
        Vector3 position,
        Guid objectId,
        Guid modelObjectId = default,
        int materialSlot = 0)
    {
        return new WorldVertex(position, Vector3.UnitZ, Vector2.Zero, Vector4.One)
        {
            ObjectId = objectId,
            ModelObjectId = modelObjectId,
            MaterialSlot = materialSlot,
        };
    }

    private static WorldSceneObject CreateObject(
        Guid id,
        uint localId,
        uint parentLocalId,
        WorldPrimitiveShape shape = WorldPrimitiveShape.Box,
        ulong regionHandle = 0)
    {
        return new WorldSceneObject(
            id,
            localId,
            parentLocalId,
            Vector3.Zero,
            Quaternion.Identity,
            Vector3.One,
            shape,
            Vector4.One)
        {
            RegionHandle = regionHandle,
        };
    }
}
