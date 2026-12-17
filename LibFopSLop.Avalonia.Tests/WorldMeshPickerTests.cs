using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldMeshPickerTests
{
    [Fact]
    public void TryCreateRayUnprojectsPointerFromViewportCoordinates()
    {
        var created = WorldMeshPicker.TryCreateRay(
            new Vector2(50, 50),
            new Vector2(100, 100),
            Matrix4x4.Identity,
            out var ray);

        Assert.True(created);
        Assert.Equal(Vector3.Zero, ray.Origin);
        Assert.Equal(Vector3.UnitZ, ray.Direction);
    }

    [Fact]
    public void PickSurfaceReportsAuthoredStFromUv1ForBakedTextureTransforms()
    {
        var objectId = Guid.NewGuid();
        var material = new WorldSurfaceMaterial
        {
            TextureTransformBaked = true,
            Color = Vector4.One,
            TextureId = Guid.NewGuid(),
        };
        WorldVertex[] vertices =
        [
            new(new Vector3(0, 0, 2), Vector3.UnitZ, new Vector2(0.25f, 0.25f), Vector4.One)
            {
                TextureCoordinate1 = Vector2.Zero,
                ObjectId = objectId,
                MaterialSlot = 0,
            },
            new(new Vector3(2, 0, 2), Vector3.UnitZ, new Vector2(0.75f, 0.25f), Vector4.One)
            {
                TextureCoordinate1 = Vector2.UnitX,
                ObjectId = objectId,
                MaterialSlot = 0,
            },
            new(new Vector3(0, 2, 2), Vector3.UnitZ, new Vector2(0.25f, 0.75f), Vector4.One)
            {
                TextureCoordinate1 = Vector2.UnitY,
                ObjectId = objectId,
                MaterialSlot = 0,
            },
        ];
        var batch = new WorldDrawBatch(
            0,
            3,
            material,
            new Vector3(0.5f, 0.5f, 2),
            false,
            Array.Empty<Guid>(),
            Array.Empty<float>(),
            Array.Empty<float>());
        var mesh = new WorldMesh(
            vertices,
            [0u, 1u, 2u],
            [batch],
            new Dictionary<Guid, WorldTextureAsset>(),
            0);

        var picked = WorldMeshPicker.TryPickSurface(
            mesh,
            new WorldRay(new Vector3(0.5f, 0.5f, 0), Vector3.UnitZ),
            out var pick);

        Assert.True(picked);
        // Baked UV0 is texture-space (0.375), UV1 keeps the authored surface coordinate (0.25).
        Assert.Equal(0.25f, pick.StCoordinate.X, 4);
        Assert.Equal(0.25f, pick.StCoordinate.Y, 4);
        Assert.Equal(0.375f, pick.UvCoordinate.X, 4);
        Assert.Equal(0.375f, pick.UvCoordinate.Y, 4);
    }

    [Fact]
    public void PackedStaticCellSurfacePickReportsAuthoredStForBakedTransforms()
    {
        var objectId = Guid.NewGuid();
        var material = new WorldSurfaceMaterial
        {
            TextureTransformBaked = true,
            Color = Vector4.One,
            TextureId = Guid.NewGuid(),
        };
        WorldVertex[] vertices =
        [
            new(new Vector3(0, 0, 2), Vector3.UnitZ, new Vector2(0.25f, 0.25f), Vector4.One)
            {
                TextureCoordinate1 = Vector2.Zero,
                ObjectId = objectId,
                MaterialSlot = 0,
            },
            new(new Vector3(2, 0, 2), Vector3.UnitZ, new Vector2(0.75f, 0.25f), Vector4.One)
            {
                TextureCoordinate1 = Vector2.UnitX,
                ObjectId = objectId,
                MaterialSlot = 0,
            },
            new(new Vector3(0, 2, 2), Vector3.UnitZ, new Vector2(0.25f, 0.75f), Vector4.One)
            {
                TextureCoordinate1 = Vector2.UnitY,
                ObjectId = objectId,
                MaterialSlot = 0,
            },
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
            new Vector3(0.5f, 0.5f, 2),
            4,
            Reused: false)
        {
            PackedVertices = packed,
            PickTags = [1u << 8, 1u << 8, 1u << 8],
            PickVertexObjects = [new WorldPickVertexObject(objectId, 0)],
            Materials = [material],
            PickTable = new WorldPickTable(
                [new WorldPickObject(objectId, new Vector3(0.5f, 0.5f, 2), 2f, 0, 3)],
                [0u, 1u, 2u],
                hasUntrackedTriangles: false),
        };
        var mesh = new WorldMesh([], [], [], new Dictionary<Guid, WorldTextureAsset>(), 0)
        {
            StaticCells = [cell],
        };

        var picked = WorldMeshPicker.TryPickSurface(
            mesh,
            new WorldRay(new Vector3(0.5f, 0.5f, 0), Vector3.UnitZ),
            out var pick);

        Assert.True(picked);
        Assert.Equal(0.25f, pick.StCoordinate.X, 4);
        Assert.Equal(0.25f, pick.StCoordinate.Y, 4);
        Assert.Equal(0.375f, pick.UvCoordinate.X, 4);
        Assert.Equal(0.375f, pick.UvCoordinate.Y, 4);
    }

    [Fact]
    public void TryPickSurfaceMapsTheGlobalMaterialSlotToTheTextureEntry()
    {
        var objectId = new Guid("cccccccc-cccc-cccc-cccc-cccccccccccc");
        var mesh = new WorldMesh(
            [
                new WorldVertex(new Vector3(0, 0, 2), Vector3.UnitZ, Vector2.Zero, Vector4.One) { ObjectId = objectId, MaterialSlot = 4 },
                new WorldVertex(new Vector3(2, 0, 2), Vector3.UnitZ, Vector2.UnitX, Vector4.One) { ObjectId = objectId, MaterialSlot = 4 },
                new WorldVertex(new Vector3(0, 2, 2), Vector3.UnitZ, Vector2.UnitY, Vector4.One) { ObjectId = objectId, MaterialSlot = 4 },
            ],
            [0u, 1u, 2u],
            Array.Empty<WorldDrawBatch>(),
            new Dictionary<Guid, WorldTextureAsset>(),
            0)
        {
            // Vertex slot 4 renders texture entry 1 for this object.
            MaterialFaceIndices = [-1, -1, -1, -1, 1],
        };

        var picked = WorldMeshPicker.TryPickSurface(
            mesh,
            new WorldRay(new Vector3(0.5f, 0.5f, 0), Vector3.UnitZ),
            out var pick);

        Assert.True(picked);
        Assert.Equal(objectId, pick.ObjectId);
        Assert.Equal(1, pick.FaceIndex);
    }

    [Fact]
    public void PickSurfaceResolvesPackedCellFaceFromTheTagNotTheMaterialSlot()
    {
        var objectId = new Guid("dddddddd-dddd-dddd-dddd-dddddddddddd");
        WorldVertex[] vertices =
        [
            new(new Vector3(0, 0, 2), Vector3.UnitZ, Vector2.Zero, Vector4.One) { ObjectId = objectId, MaterialSlot = 5 },
            new(new Vector3(2, 0, 2), Vector3.UnitZ, Vector2.UnitX, Vector4.One) { ObjectId = objectId, MaterialSlot = 5 },
            new(new Vector3(0, 2, 2), Vector3.UnitZ, Vector2.UnitY, Vector4.One) { ObjectId = objectId, MaterialSlot = 5 },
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
            new Vector3(0.5f, 0.5f, 2),
            4,
            Reused: false)
        {
            PackedVertices = packed,
            // Face 1 relative to the object's first material slot (5), i.e. cell slot 6.
            PickTags = [(1u << 8) | 1u, (1u << 8) | 1u, (1u << 8) | 1u],
            PickVertexObjects = [new WorldPickVertexObject(objectId, 5)],
            PickTable = new WorldPickTable(
                [new WorldPickObject(objectId, new Vector3(0.5f, 0.5f, 2), 2f, 0, 3)],
                [0u, 1u, 2u],
                hasUntrackedTriangles: false),
        };
        var mesh = new WorldMesh([], [], [], new Dictionary<Guid, WorldTextureAsset>(), 0)
        {
            StaticCells = [cell],
        };

        var picked = WorldMeshPicker.TryPickSurface(
            mesh,
            new WorldRay(new Vector3(0.5f, 0.5f, 0), Vector3.UnitZ),
            out var pick);

        Assert.True(picked);
        Assert.Equal(objectId, pick.ObjectId);
        Assert.Equal(1, pick.FaceIndex);
    }

    [Fact]
    public void TryPickSelectsNearestObjectAndIgnoresTerrain()
    {
        var farId = new Guid("11111111-1111-1111-1111-111111111111");
        var nearId = new Guid("22222222-2222-2222-2222-222222222222");
        var mesh = new WorldMesh(
            [
                CreateVertex(-1, -1, 1, Guid.Empty),
                CreateVertex(1, -1, 1, Guid.Empty),
                CreateVertex(0, 1, 1, Guid.Empty),
                CreateVertex(-1, -1, 4, farId),
                CreateVertex(1, -1, 4, farId),
                CreateVertex(0, 1, 4, farId),
                CreateVertex(-1, -1, 2, nearId),
                CreateVertex(1, -1, 2, nearId),
                CreateVertex(0, 1, 2, nearId),
            ],
            [0, 1, 2, 3, 4, 5, 6, 7, 8],
            Array.Empty<WorldDrawBatch>(),
            new Dictionary<Guid, WorldTextureAsset>(),
            0);

        var picked = WorldMeshPicker.TryPick(mesh, new WorldRay(Vector3.Zero, Vector3.UnitZ), out var selectedId);

        Assert.True(picked);
        Assert.Equal(nearId, selectedId);
    }

    [Fact]
    public void TryPickHudReportsSurfaceAndTextureTransformedCoordinates()
    {
        var objectId = new Guid("77777777-7777-7777-7777-777777777777");
        var st0 = new Vector2(0, 0);
        var st1 = new Vector2(1, 0);
        var st2 = new Vector2(0, 1);
        var mesh = new WorldMesh(
            [
                new WorldVertex(new Vector3(0, 0, 2), Vector3.UnitZ, st0, Vector4.One) { ObjectId = objectId, MaterialSlot = 3 },
                new WorldVertex(new Vector3(2, 0, 2), Vector3.UnitZ, st1, Vector4.One) { ObjectId = objectId, MaterialSlot = 3 },
                new WorldVertex(new Vector3(0, 2, 2), Vector3.UnitZ, st2, Vector4.One) { ObjectId = objectId, MaterialSlot = 3 },
            ],
            [0, 1, 2],
            [
                new WorldDrawBatch(
                    0,
                    3,
                    new WorldSurfaceMaterial
                    {
                        TextureScale = new Vector2(2, 2),
                        TextureOffset = new Vector2(0.1f, 0.2f),
                    },
                    Vector3.Zero,
                    false,
                    Array.Empty<Guid>(),
                    Array.Empty<float>(),
                    Array.Empty<float>()),
            ],
            new Dictionary<Guid, WorldTextureAsset>(),
            0);

        // The ray hits the triangle at (0.5, 0.5), a quarter of both edge directions.
        var picked = WorldMeshPicker.TryPickHud(mesh, new WorldRay(new Vector3(0.5f, 0.5f, 0), Vector3.UnitZ), out var pick);

        Assert.True(picked);
        Assert.Equal(3, pick.FaceIndex);
        // ST is the interpolated surface coordinate, origin bottom-left, without any flip.
        Assert.True(Vector2.Distance(new Vector2(0.25f, 0.25f), pick.StCoordinate) < 0.001f, $"st was {pick.StCoordinate}");
        // UV applies the face's centred legacy texture transform.
        Assert.True(Vector2.Distance(new Vector2(0.1f, 0.2f), pick.UvCoordinate) < 0.001f, $"uv was {pick.UvCoordinate}");
    }

    [Fact]
    public void TryPickHudCanRestrictThePickToAFace()
    {
        var firstId = new Guid("88888888-8888-8888-8888-888888888888");
        var secondId = new Guid("99999999-9999-9999-9999-999999999999");
        var mesh = new WorldMesh(
            [
                new WorldVertex(new Vector3(0, 0, 2), Vector3.UnitZ, Vector2.Zero, Vector4.One) { ObjectId = firstId, MaterialSlot = 2 },
                new WorldVertex(new Vector3(2, 0, 2), Vector3.UnitZ, Vector2.UnitX, Vector4.One) { ObjectId = firstId, MaterialSlot = 2 },
                new WorldVertex(new Vector3(0, 2, 2), Vector3.UnitZ, Vector2.UnitY, Vector4.One) { ObjectId = firstId, MaterialSlot = 2 },
                new WorldVertex(new Vector3(0, 0, 3), Vector3.UnitZ, Vector2.Zero, Vector4.One) { ObjectId = secondId, MaterialSlot = 4 },
                new WorldVertex(new Vector3(2, 0, 3), Vector3.UnitZ, Vector2.UnitX, Vector4.One) { ObjectId = secondId, MaterialSlot = 4 },
                new WorldVertex(new Vector3(0, 2, 3), Vector3.UnitZ, Vector2.UnitY, Vector4.One) { ObjectId = secondId, MaterialSlot = 4 },
            ],
            [0, 1, 2, 3, 4, 5],
            Array.Empty<WorldDrawBatch>(),
            new Dictionary<Guid, WorldTextureAsset>(),
            0);
        var ray = new WorldRay(new Vector3(0.5f, 0.5f, 0), Vector3.UnitZ);

        Assert.True(WorldMeshPicker.TryPickHud(mesh, ray, out var nearest));
        Assert.Equal(2, nearest.FaceIndex);
        Assert.True(WorldMeshPicker.TryPickHud(mesh, ray, out var forced, faceIndex: 4));
        Assert.Equal(4, forced.FaceIndex);
        Assert.Equal(secondId, forced.ObjectId);
        Assert.False(WorldMeshPicker.TryPickHud(mesh, ray, out _, faceIndex: 7));
    }

    [Fact]
    public void TryPickHudCanIgnoreBackFacesLikeTheHudPass()
    {
        var backId = new Guid("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var frontId = new Guid("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var mesh = new WorldMesh(
            [
                // Nearer triangle wound so its normal points away from the ray origin (back face).
                new WorldVertex(new Vector3(0, 0, 2), -Vector3.UnitZ, Vector2.Zero, Vector4.One) { ObjectId = backId, MaterialSlot = 2 },
                new WorldVertex(new Vector3(2, 0, 2), -Vector3.UnitZ, Vector2.UnitX, Vector4.One) { ObjectId = backId, MaterialSlot = 2 },
                new WorldVertex(new Vector3(0, 2, 2), -Vector3.UnitZ, Vector2.UnitY, Vector4.One) { ObjectId = backId, MaterialSlot = 2 },
                // Farther triangle with the reverse winding, which faces the camera.
                new WorldVertex(new Vector3(0, 0, 4), Vector3.UnitZ, Vector2.Zero, Vector4.One) { ObjectId = frontId, MaterialSlot = 4 },
                new WorldVertex(new Vector3(0, 2, 4), Vector3.UnitZ, Vector2.UnitX, Vector4.One) { ObjectId = frontId, MaterialSlot = 4 },
                new WorldVertex(new Vector3(2, 0, 4), Vector3.UnitZ, Vector2.UnitY, Vector4.One) { ObjectId = frontId, MaterialSlot = 4 },
            ],
            [0, 1, 2, 3, 4, 5],
            Array.Empty<WorldDrawBatch>(),
            new Dictionary<Guid, WorldTextureAsset>(),
            0);
        var ray = new WorldRay(new Vector3(0.5f, 0.5f, 0), Vector3.UnitZ);

        Assert.True(WorldMeshPicker.TryPickHud(mesh, ray, out var unculled));
        Assert.Equal(backId, unculled.ObjectId);
        Assert.True(WorldMeshPicker.TryPickHud(mesh, ray, out var culled, cullBackFaces: true));
        Assert.Equal(frontId, culled.ObjectId);
        Assert.Equal(4, culled.FaceIndex);
    }

    [Fact]
    public void TryPickHudPrefersTheSmallerCoincidentSurface()
    {
        var panelId = new Guid("55555555-5555-5555-5555-555555555555");
        var buttonId = new Guid("66666666-6666-6666-6666-666666666666");
        var mesh = new WorldMesh(
            [
                CreateVertex(-10, -10, 2, panelId),
                CreateVertex(10, -10, 2, panelId),
                CreateVertex(10, 10, 2, panelId),
                CreateVertex(-10, -10, 2, panelId),
                CreateVertex(10, 10, 2, panelId),
                CreateVertex(-10, 10, 2, panelId),
                CreateVertex(-1, -1, 2, buttonId),
                CreateVertex(1, -1, 2, buttonId),
                CreateVertex(1, 1, 2, buttonId),
                CreateVertex(-1, -1, 2, buttonId),
                CreateVertex(1, 1, 2, buttonId),
                CreateVertex(-1, 1, 2, buttonId),
            ],
            [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11],
            Array.Empty<WorldDrawBatch>(),
            new Dictionary<Guid, WorldTextureAsset>(),
            0);
        var ray = new WorldRay(Vector3.Zero, Vector3.UnitZ);

        // Flush-mounted HUD buttons share the panel's depth; the normal picker returns the panel
        // because it keeps the first equal-distance hit, while the HUD picker takes the button.
        Assert.True(WorldMeshPicker.TryPick(mesh, ray, out var backgroundPicked));
        Assert.Equal(panelId, backgroundPicked);
        Assert.True(WorldMeshPicker.TryPickHud(mesh, ray, out var buttonPicked));
        Assert.Equal(buttonId, buttonPicked.ObjectId);
        Assert.True(buttonPicked.FaceIndex >= 0);
    }

    [Fact]
    public void TryPickReportsTheNearestHitDistance()
    {
        var staticId = new Guid("33333333-3333-3333-3333-333333333333");
        var avatarId = new Guid("44444444-4444-4444-4444-444444444444");
        var staticMesh = CreateTriangleMesh(4, staticId);
        var avatarMesh = CreateTriangleMesh(2, avatarId);
        var ray = new WorldRay(Vector3.Zero, Vector3.UnitZ);

        var staticHit = WorldMeshPicker.TryPick(staticMesh, ray, out var staticObjectId, out var staticDistance);
        var avatarHit = WorldMeshPicker.TryPick(avatarMesh, ray, out var avatarObjectId, out var avatarDistance);

        Assert.True(staticHit);
        Assert.True(avatarHit);
        Assert.Equal(staticId, staticObjectId);
        Assert.Equal(avatarId, avatarObjectId);
        Assert.True(avatarDistance < staticDistance);
    }

    [Fact]
    public void TryPickSurfaceReportsFaceAndTextureCoordinates()
    {
        var objectId = new Guid("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var mesh = new WorldMesh(
            [
                new WorldVertex(new Vector3(0, 0, 2), Vector3.UnitZ, Vector2.Zero, Vector4.One) { ObjectId = objectId, MaterialSlot = 3 },
                new WorldVertex(new Vector3(2, 0, 2), Vector3.UnitZ, Vector2.UnitX, Vector4.One) { ObjectId = objectId, MaterialSlot = 3 },
                new WorldVertex(new Vector3(0, 2, 2), Vector3.UnitZ, Vector2.UnitY, Vector4.One) { ObjectId = objectId, MaterialSlot = 3 },
            ],
            [0u, 1u, 2u],
            [
                new WorldDrawBatch(
                    0,
                    3,
                    new WorldSurfaceMaterial
                    {
                        TextureScale = new Vector2(2, 2),
                        TextureOffset = new Vector2(0.1f, 0.2f),
                    },
                    Vector3.Zero,
                    false,
                    Array.Empty<Guid>(),
                    Array.Empty<float>(),
                    Array.Empty<float>()),
            ],
            new Dictionary<Guid, WorldTextureAsset>(),
            0);
        var ray = new WorldRay(new Vector3(0.5f, 0.5f, 0), Vector3.UnitZ);

        Assert.True(WorldMeshPicker.TryPickSurface(mesh, ray, out var pick));

        Assert.Equal(objectId, pick.ObjectId);
        Assert.Equal(3, pick.FaceIndex);
        Assert.Equal(2f, pick.Distance, 0.001f);
        Assert.True(Vector2.Distance(new Vector2(0.25f, 0.25f), pick.StCoordinate) < 0.001f, $"st was {pick.StCoordinate}");
        Assert.True(Vector2.Distance(new Vector2(0.1f, 0.2f), pick.UvCoordinate) < 0.001f, $"uv was {pick.UvCoordinate}");
    }

    [Fact]
    public void TryPickSurfaceSkipsObjectsTheFilterRejects()
    {
        // CLICK_ACTION_IGNORE is transparent to picking (llvovolume.cpp:4758-4761): the ray must
        // fall through to the object behind it.
        var nearId = new Guid("12121212-1212-1212-1212-121212121212");
        var farId = new Guid("34343434-3434-3434-3434-343434343434");
        var mesh = new WorldMesh(
            [
                new WorldVertex(new Vector3(0, 0, 2), Vector3.UnitZ, Vector2.Zero, Vector4.One) { ObjectId = nearId },
                new WorldVertex(new Vector3(2, 0, 2), Vector3.UnitZ, Vector2.UnitX, Vector4.One) { ObjectId = nearId },
                new WorldVertex(new Vector3(0, 2, 2), Vector3.UnitZ, Vector2.UnitY, Vector4.One) { ObjectId = nearId },
                new WorldVertex(new Vector3(0, 0, 4), Vector3.UnitZ, Vector2.Zero, Vector4.One) { ObjectId = farId },
                new WorldVertex(new Vector3(2, 0, 4), Vector3.UnitZ, Vector2.UnitX, Vector4.One) { ObjectId = farId },
                new WorldVertex(new Vector3(0, 2, 4), Vector3.UnitZ, Vector2.UnitY, Vector4.One) { ObjectId = farId },
                // Terrain (Guid.Empty) sits behind everything and has no click action.
                new WorldVertex(new Vector3(0, 0, 6), Vector3.UnitZ, Vector2.Zero, Vector4.One),
                new WorldVertex(new Vector3(2, 0, 6), Vector3.UnitZ, Vector2.UnitX, Vector4.One),
                new WorldVertex(new Vector3(0, 2, 6), Vector3.UnitZ, Vector2.UnitY, Vector4.One),
            ],
            [0u, 1u, 2u, 3u, 4u, 5u, 6u, 7u, 8u],
            Array.Empty<WorldDrawBatch>(),
            new Dictionary<Guid, WorldTextureAsset>(),
            0);
        var ray = new WorldRay(new Vector3(0.5f, 0.5f, 0), Vector3.UnitZ);

        Assert.True(WorldMeshPicker.TryPickSurface(mesh, ray, out var unfiltered));
        Assert.Equal(nearId, unfiltered.ObjectId);

        Assert.True(WorldMeshPicker.TryPickSurface(mesh, ray, out var filtered, ignoreObject: id => id == nearId));
        Assert.Equal(farId, filtered.ObjectId);

        Assert.False(WorldMeshPicker.TryPickSurface(mesh, ray, out _, ignoreObject: _ => true));
        // Terrain ids are never passed to the filter, so the terrain behind both objects is found.
        Assert.True(WorldMeshPicker.TryPickSurface(
            mesh,
            ray,
            out var terrain,
            includeTerrain: true,
            ignoreObject: id => id == nearId || id == farId));
        Assert.Equal(Guid.Empty, terrain.ObjectId);
        Assert.Equal(6f, terrain.Distance, 0.001f);
    }

    [Fact]
    public void TryPickSurfaceSkipsFullyTransparentFaces()
    {
        // A face whose texture-entry colour alpha is zero is unpickable unless transparent picking
        // is requested (llvovolume.cpp:4847-4851).
        var invisibleId = new Guid("56565656-5656-5656-5656-565656565656");
        var visibleId = new Guid("78787878-7878-7878-7878-787878787878");
        var mesh = new WorldMesh(
            [
                new WorldVertex(new Vector3(0, 0, 2), Vector3.UnitZ, Vector2.Zero, Vector4.One) { ObjectId = invisibleId, MaterialSlot = 0 },
                new WorldVertex(new Vector3(2, 0, 2), Vector3.UnitZ, Vector2.UnitX, Vector4.One) { ObjectId = invisibleId, MaterialSlot = 0 },
                new WorldVertex(new Vector3(0, 2, 2), Vector3.UnitZ, Vector2.UnitY, Vector4.One) { ObjectId = invisibleId, MaterialSlot = 0 },
                new WorldVertex(new Vector3(0, 0, 4), Vector3.UnitZ, Vector2.Zero, Vector4.One) { ObjectId = visibleId, MaterialSlot = 1 },
                new WorldVertex(new Vector3(2, 0, 4), Vector3.UnitZ, Vector2.UnitX, Vector4.One) { ObjectId = visibleId, MaterialSlot = 1 },
                new WorldVertex(new Vector3(0, 2, 4), Vector3.UnitZ, Vector2.UnitY, Vector4.One) { ObjectId = visibleId, MaterialSlot = 1 },
            ],
            [0u, 1u, 2u, 3u, 4u, 5u],
            [
                new WorldDrawBatch(
                    0,
                    3,
                    new WorldSurfaceMaterial { Color = new Vector4(1, 1, 1, 0) },
                    Vector3.Zero,
                    false,
                    Array.Empty<Guid>(),
                    Array.Empty<float>(),
                    Array.Empty<float>()),
                new WorldDrawBatch(
                    3,
                    3,
                    new WorldSurfaceMaterial { Color = Vector4.One },
                    Vector3.Zero,
                    false,
                    Array.Empty<Guid>(),
                    Array.Empty<float>(),
                    Array.Empty<float>()),
            ],
            new Dictionary<Guid, WorldTextureAsset>(),
            0);
        var ray = new WorldRay(new Vector3(0.5f, 0.5f, 0), Vector3.UnitZ);

        Assert.True(WorldMeshPicker.TryPickSurface(mesh, ray, out var pick));
        Assert.Equal(visibleId, pick.ObjectId);
        Assert.Equal(4f, pick.Distance, 0.001f);
    }

    [Fact]
    public void TryPickSurfaceSamplesTheTexturePickMask()
    {
        // The official pick mask treats texels with alpha <= 32/255 as transparent, sampled with the
        // shader's V flip for legacy textures (llimagegl.cpp:2494-2584, llvovolume.cpp:4882-4885).
        var textureId = new Guid("c9c9c9c9-c9c9-c9c9-c9c9-c9c9c9c9c9c9");
        var nearId = new Guid("dadadada-dada-dada-dada-dadadadadada");
        var farId = new Guid("ecececec-ecec-ecec-ecec-ecececececec");
        // Row 0 (top of the decoded image), column 0 is fully transparent; every other texel is opaque.
        var rgba = new byte[2 * 2 * 4];
        for (var offset = 0; offset < rgba.Length; offset += 4)
        {
            rgba[offset] = 255;
            rgba[offset + 1] = 255;
            rgba[offset + 2] = 255;
            rgba[offset + 3] = 255;
        }

        rgba[3] = 0;
        var textures = new Dictionary<Guid, WorldTextureAsset>
        {
            [textureId] = new WorldTextureAsset(textureId, 2, 2, rgba, HasAlpha: true),
        };

        WorldMesh CreateMesh(bool flipTextureV)
        {
            return new WorldMesh(
                [
                    new WorldVertex(new Vector3(0, 0, 2), Vector3.UnitZ, Vector2.Zero, Vector4.One) { ObjectId = nearId, MaterialSlot = 0 },
                    new WorldVertex(new Vector3(2, 0, 2), Vector3.UnitZ, Vector2.UnitX, Vector4.One) { ObjectId = nearId, MaterialSlot = 0 },
                    new WorldVertex(new Vector3(0, 2, 2), Vector3.UnitZ, Vector2.UnitY, Vector4.One) { ObjectId = nearId, MaterialSlot = 0 },
                    new WorldVertex(new Vector3(0, 0, 4), Vector3.UnitZ, Vector2.Zero, Vector4.One) { ObjectId = farId, MaterialSlot = 1 },
                    new WorldVertex(new Vector3(2, 0, 4), Vector3.UnitZ, Vector2.UnitX, Vector4.One) { ObjectId = farId, MaterialSlot = 1 },
                    new WorldVertex(new Vector3(0, 2, 4), Vector3.UnitZ, Vector2.UnitY, Vector4.One) { ObjectId = farId, MaterialSlot = 1 },
                ],
                [0u, 1u, 2u, 3u, 4u, 5u],
                [
                    new WorldDrawBatch(
                        0,
                        3,
                        new WorldSurfaceMaterial
                        {
                            TextureId = textureId,
                            AlphaMode = WorldAlphaMode.Blend,
                            FlipTextureV = flipTextureV,
                        },
                        Vector3.Zero,
                        false,
                        Array.Empty<Guid>(),
                        Array.Empty<float>(),
                        Array.Empty<float>()),
                    new WorldDrawBatch(
                        3,
                        3,
                        new WorldSurfaceMaterial(),
                        Vector3.Zero,
                        false,
                        Array.Empty<Guid>(),
                        Array.Empty<float>(),
                        Array.Empty<float>()),
                ],
                textures,
                0);
        }

        var ray = new WorldRay(new Vector3(0.5f, 0.5f, 0), Vector3.UnitZ);
        // The hit interpolates to ST (0.25, 0.25): with the legacy V flip that samples row 1 (opaque),
        // without it row 0 column 0 (alpha 0, so the ray falls through).
        Assert.True(WorldMeshPicker.TryPickSurface(CreateMesh(flipTextureV: true), ray, out var flipped));
        Assert.Equal(nearId, flipped.ObjectId);

        Assert.True(WorldMeshPicker.TryPickSurface(CreateMesh(flipTextureV: false), ray, out var unfipped));
        Assert.Equal(farId, unfipped.ObjectId);
    }

    [Fact]
    public void PickTransparentIncludesTexelsTheVisiblePickSkips()
    {
        // Left clicks take both picks: the transparent pick must keep the near surface whose
        // texture alpha is below the pick-mask threshold (lltoolpie.cpp:118-169).
        var textureId = new Guid("f0f0f0f0-f0f0-f0f0-f0f0-f0f0f0f0f0f0");
        var nearId = new Guid("0a0a0a0a-0a0a-0a0a-0a0a-0a0a0a0a0a0a");
        var farId = new Guid("0b0b0b0b-0b0b-0b0b-0b0b-0b0b0b0b0b0b");
        var textures = new Dictionary<Guid, WorldTextureAsset>
        {
            [textureId] = new WorldTextureAsset(textureId, 1, 1, [255, 255, 255, 0], HasAlpha: true),
        };
        var mesh = new WorldMesh(
            [
                new WorldVertex(new Vector3(0, 0, 2), Vector3.UnitZ, Vector2.Zero, Vector4.One) { ObjectId = nearId, MaterialSlot = 0 },
                new WorldVertex(new Vector3(2, 0, 2), Vector3.UnitZ, Vector2.UnitX, Vector4.One) { ObjectId = nearId, MaterialSlot = 0 },
                new WorldVertex(new Vector3(0, 2, 2), Vector3.UnitZ, Vector2.UnitY, Vector4.One) { ObjectId = nearId, MaterialSlot = 0 },
                new WorldVertex(new Vector3(0, 0, 4), Vector3.UnitZ, Vector2.Zero, Vector4.One) { ObjectId = farId, MaterialSlot = 1 },
                new WorldVertex(new Vector3(2, 0, 4), Vector3.UnitZ, Vector2.UnitX, Vector4.One) { ObjectId = farId, MaterialSlot = 1 },
                new WorldVertex(new Vector3(0, 2, 4), Vector3.UnitZ, Vector2.UnitY, Vector4.One) { ObjectId = farId, MaterialSlot = 1 },
            ],
            [0u, 1u, 2u, 3u, 4u, 5u],
            [
                new WorldDrawBatch(
                    0,
                    3,
                    new WorldSurfaceMaterial { TextureId = textureId, AlphaMode = WorldAlphaMode.Blend },
                    Vector3.Zero,
                    false,
                    Array.Empty<Guid>(),
                    Array.Empty<float>(),
                    Array.Empty<float>()),
                new WorldDrawBatch(
                    3,
                    3,
                    new WorldSurfaceMaterial(),
                    Vector3.Zero,
                    false,
                    Array.Empty<Guid>(),
                    Array.Empty<float>(),
                    Array.Empty<float>()),
            ],
            textures,
            0);
        var ray = new WorldRay(new Vector3(0.5f, 0.5f, 0), Vector3.UnitZ);

        Assert.True(WorldMeshPicker.TryPickSurface(mesh, ray, out var visible));
        Assert.Equal(farId, visible.ObjectId);

        Assert.True(WorldMeshPicker.TryPickSurface(mesh, ray, out var transparent, pickTransparent: true));
        Assert.Equal(nearId, transparent.ObjectId);
        Assert.Equal(2f, transparent.Distance, 0.001f);
        // The winner is a see-through texel: the visible pick must be asked separately.
        Assert.True(transparent.Transparent);
        Assert.False(visible.Transparent);

        // Past the transparent face the transparent pick's winner is opaque, so it equals the visible pick.
        var behind = new WorldRay(new Vector3(0.5f, 0.5f, 3f), Vector3.UnitZ);
        Assert.True(WorldMeshPicker.TryPickSurface(mesh, behind, out var behindTransparent, pickTransparent: true));
        Assert.True(WorldMeshPicker.TryPickSurface(mesh, behind, out var behindVisible));
        Assert.False(behindTransparent.Transparent);
        Assert.Equal(behindVisible, behindTransparent);
    }

    [Theory]
    [InlineData(true, false, false, false, true)]   // 1. transparent attachment
    [InlineData(false, true, true, true, true)]     // 2. transparent actionable
    [InlineData(false, false, true, false, false)]  // 3. visible attachment
    [InlineData(false, false, false, true, false)]  // 4. visible actionable
    [InlineData(false, false, false, false, true)]  // 5. default transparent
    public void TransparentPickPriorityMatchesTheToolPie(
        bool transparentIsAttachment,
        bool transparentActionable,
        bool visibleIsAttachment,
        bool visibleActionable,
        bool expectedTransparent)
    {
        Assert.Equal(
            expectedTransparent,
            WorldPickPriority.ChooseTransparentPick(
                transparentIsAttachment,
                transparentActionable,
                visibleIsAttachment,
                visibleActionable));
    }

    [Fact]
    public void TryPickSurfaceReadsStaticCellsAndTheirLocalBatches()
    {
        var objectId = new Guid("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var cell = new WorldStaticCellLayout(
            0,
            0,
            0,
            [
                new WorldVertex(new Vector3(0, 0, 2), Vector3.UnitZ, Vector2.Zero, Vector4.One) { ObjectId = objectId, MaterialSlot = 5 },
                new WorldVertex(new Vector3(2, 0, 2), Vector3.UnitZ, Vector2.UnitX, Vector4.One) { ObjectId = objectId, MaterialSlot = 5 },
                new WorldVertex(new Vector3(0, 2, 2), Vector3.UnitZ, Vector2.UnitY, Vector4.One) { ObjectId = objectId, MaterialSlot = 5 },
            ],
            [0u, 1u, 2u],
            [
                new WorldDrawBatch(
                    0,
                    3,
                    new WorldSurfaceMaterial
                    {
                        TextureScale = new Vector2(2, 2),
                        TextureOffset = new Vector2(0.2f, 0.4f),
                    },
                    Vector3.Zero,
                    false,
                    Array.Empty<Guid>(),
                    Array.Empty<float>(),
                    Array.Empty<float>()),
            ],
            new Vector3(1, 1, 2),
            2,
            Reused: false);
        var mesh = new WorldMesh([], [], [], new Dictionary<Guid, WorldTextureAsset>(), 0)
        {
            StaticCells = [cell],
        };

        Assert.True(WorldMeshPicker.TryPickSurface(
            mesh,
            new WorldRay(new Vector3(0.5f, 0.5f, 0), Vector3.UnitZ),
            out var pick));

        Assert.Equal(objectId, pick.ObjectId);
        Assert.Equal(5, pick.FaceIndex);
        Assert.True(Vector2.Distance(new Vector2(0.25f, 0.25f), pick.StCoordinate) < 0.001f, $"st was {pick.StCoordinate}");
        Assert.True(Vector2.Distance(new Vector2(0.2f, 0.4f), pick.UvCoordinate) < 0.001f, $"uv was {pick.UvCoordinate}");
    }

    [Fact]
    public void TryPickSurfaceOnlyIncludesTerrainWhenRequested()
    {
        var mesh = new WorldMesh(
            [
                new WorldVertex(new Vector3(0, 0, 2), Vector3.UnitZ, Vector2.Zero, Vector4.One),
                new WorldVertex(new Vector3(2, 0, 2), Vector3.UnitZ, Vector2.UnitX, Vector4.One),
                new WorldVertex(new Vector3(0, 2, 2), Vector3.UnitZ, Vector2.UnitY, Vector4.One),
            ],
            [0u, 1u, 2u],
            Array.Empty<WorldDrawBatch>(),
            new Dictionary<Guid, WorldTextureAsset>(),
            0);
        var ray = new WorldRay(new Vector3(0.5f, 0.5f, 0), Vector3.UnitZ);

        Assert.False(WorldMeshPicker.TryPickSurface(mesh, ray, out _));
        Assert.True(WorldMeshPicker.TryPickSurface(mesh, ray, out var terrainPick, includeTerrain: true));
        Assert.Equal(Guid.Empty, terrainPick.ObjectId);
    }

    [Theory]
    [InlineData(0f, 0f, 5f, 2f, true)]
    [InlineData(10f, 0f, 5f, 2f, false)]
    [InlineData(0f, 0f, -5f, 2f, false)]
    [InlineData(0f, 0f, 5f, 0f, true)]
    public void RaySphereCullingIsConservative(float x, float y, float z, float radius, bool expected)
    {
        Assert.Equal(
            expected,
            WorldMeshPicker.RayIntersectsSphere(
                new WorldRay(Vector3.Zero, Vector3.UnitZ),
                new Vector3(x, y, z),
                radius));
    }

    [Fact]
    public void StaticCellPickUsesTheCellBatches()
    {
        var objectId = new Guid("33333333-4444-5555-6666-777777777777");
        var material = new WorldSurfaceMaterial();
        WorldVertex Vertex(float x, float y)
        {
            return new WorldVertex(new Vector3(x, y, 5), Vector3.UnitZ, new Vector2(x, y), Vector4.One)
            {
                ObjectId = objectId,
            };
        }

        WorldStaticCellLayout Cell(int index, Vector3 center, float radius)
        {
            return new WorldStaticCellLayout(
                index,
                index,
                0,
                [Vertex(-1, -1), Vertex(1, -1), Vertex(0, 1)],
                [0u, 1u, 2u],
                [
                    new WorldDrawBatch(
                        0,
                        3,
                        material,
                        center,
                        false,
                        Array.Empty<Guid>(),
                        Array.Empty<float>(),
                        Array.Empty<float>())
                    {
                        BoundingRadius = radius,
                    },
                ],
                center,
                radius,
                false);
        }

        var mesh = new WorldMesh(
            [],
            [],
            [],
            new Dictionary<Guid, WorldTextureAsset>(),
            0)
        {
            StaticCells =
            [
                Cell(0, new Vector3(100, 100, 5), 2),
                Cell(1, new Vector3(0, 0, 5), 2),
            ],
        };

        Assert.True(WorldMeshPicker.TryPickSurface(
            mesh,
            new WorldRay(Vector3.Zero, Vector3.UnitZ),
            out var pick));
        Assert.Equal(objectId, pick.ObjectId);
        Assert.Equal(0, pick.FaceIndex);
    }

    [Fact]
    public void StaticCellPickTableSkipsObjectsOutsideTheirBounds()
    {
        var nearId = new Guid("dddddddd-1111-2222-3333-444444444444");
        var farId = new Guid("dddddddd-5555-6666-7777-888888888888");
        // Both triangles share one merged draw batch; the near triangle is first in the index array.
        // The near object's pick bounds are deliberately away from the ray, so only the table's
        // per-object culling can skip it (a raw batch scan would return the nearer triangle).
        var cell = PickTableCell(
            [
                PickVertex(-1, -1, 2, nearId),
                PickVertex(1, -1, 2, nearId),
                PickVertex(0, 1, 2, nearId),
                PickVertex(-1, -1, 4, farId),
                PickVertex(1, -1, 4, farId),
                PickVertex(0, 1, 4, farId),
            ],
            [0u, 1u, 2u, 3u, 4u, 5u],
            new WorldPickTable(
                [
                    new WorldPickObject(nearId, new Vector3(100, 100, 2), 1, 0, 3),
                    new WorldPickObject(farId, new Vector3(0, 0, 4), 1, 3, 3),
                ],
                [0u, 1u, 2u, 3u, 4u, 5u],
                false));
        var mesh = StaticCellMesh(cell);

        Assert.True(WorldMeshPicker.TryPickSurface(
            mesh,
            new WorldRay(Vector3.Zero, Vector3.UnitZ),
            out var pick));
        Assert.Equal(farId, pick.ObjectId);
    }

    [Fact]
    public void StaticCellPickTableStopsAfterTheNearestHit()
    {
        var nearId = new Guid("eeeeeeee-1111-2222-3333-444444444444");
        var farId = new Guid("eeeeeeee-5555-6666-7777-888888888888");
        // The far object is listed before the near one; candidates are sorted along the ray, so the
        // near hit must be found first and the far triangle never tested.
        var cell = PickTableCell(
            [
                PickVertex(-1, -1, 8, farId),
                PickVertex(1, -1, 8, farId),
                PickVertex(0, 1, 8, farId),
                PickVertex(-1, -1, 2, nearId),
                PickVertex(1, -1, 2, nearId),
                PickVertex(0, 1, 2, nearId),
            ],
            [0u, 1u, 2u, 3u, 4u, 5u],
            new WorldPickTable(
                [
                    new WorldPickObject(farId, new Vector3(0, 0, 8), 1, 0, 3),
                    new WorldPickObject(nearId, new Vector3(0, 0, 2), 1, 3, 3),
                ],
                [0u, 1u, 2u, 3u, 4u, 5u],
                false));
        var mesh = StaticCellMesh(cell);

        Assert.True(WorldMeshPicker.TryPickSurface(
            mesh,
            new WorldRay(Vector3.Zero, Vector3.UnitZ),
            out var pick));
        Assert.Equal(nearId, pick.ObjectId);
        // One triangle of the near object was tested; the far candidate was pruned after the hit.
        Assert.Equal(1, WorldMeshPicker.LastSurfacePickStats.TrianglesTested);
    }

    [Fact]
    public void StaticCellPickTableFallsBackForTerrainTriangles()
    {
        var objectId = new Guid("ffffffff-1111-2222-3333-444444444444");
        // The terrain triangle sits nearer than the tracked object, but it carries no object id, so
        // the table cannot attribute it. With untracked geometry present, an include-terrain pick
        // must scan the batch and report the terrain hit.
        var cell = PickTableCell(
            [
                PickVertex(-1, -1, 2, Guid.Empty),
                PickVertex(1, -1, 2, Guid.Empty),
                PickVertex(0, 1, 2, Guid.Empty),
                PickVertex(-1, -1, 9, objectId),
                PickVertex(1, -1, 9, objectId),
                PickVertex(0, 1, 9, objectId),
            ],
            [0u, 1u, 2u, 3u, 4u, 5u],
            new WorldPickTable(
                [new WorldPickObject(objectId, new Vector3(0, 0, 9), 1, 3, 3)],
                [0u, 1u, 2u, 3u, 4u, 5u],
                true));
        var mesh = StaticCellMesh(cell);
        var ray = new WorldRay(Vector3.Zero, Vector3.UnitZ);

        Assert.True(WorldMeshPicker.TryPickSurface(mesh, ray, out var terrainPick, includeTerrain: true));
        Assert.Equal(Guid.Empty, terrainPick.ObjectId);
        Assert.Equal(2f, terrainPick.Distance, 0.001f);

        // Without terrain the table path is complete and returns the tracked object.
        Assert.True(WorldMeshPicker.TryPickSurface(mesh, ray, out var objectPick));
        Assert.Equal(objectId, objectPick.ObjectId);
    }

    [Fact]
    public void StaticCellPickTableIncludesTerrainEntriesOnlyWhenRequested()
    {
        var objectId = new Guid("abcdabcd-1111-2222-3333-444444444444");
        var cell = PickTableCell(
            [
                PickVertex(-1, -1, 2, Guid.Empty),
                PickVertex(1, -1, 2, Guid.Empty),
                PickVertex(0, 1, 2, Guid.Empty),
                PickVertex(-1, -1, 9, objectId),
                PickVertex(1, -1, 9, objectId),
                PickVertex(0, 1, 9, objectId),
            ],
            [0u, 1u, 2u, 3u, 4u, 5u],
            new WorldPickTable(
                [
                    new WorldPickObject(Guid.Empty, new Vector3(0, 0, 2), 1, 0, 3),
                    new WorldPickObject(objectId, new Vector3(0, 0, 9), 1, 3, 3),
                ],
                [0u, 1u, 2u, 3u, 4u, 5u],
                false));
        var mesh = StaticCellMesh(cell);
        var ray = new WorldRay(Vector3.Zero, Vector3.UnitZ);

        Assert.True(WorldMeshPicker.TryPickSurface(mesh, ray, out var terrainPick, includeTerrain: true));
        Assert.Equal(Guid.Empty, terrainPick.ObjectId);
        Assert.Equal(2f, terrainPick.Distance, 0.001f);
        Assert.True(WorldMeshPicker.TryPickSurface(mesh, ray, out var objectPick));
        Assert.Equal(objectId, objectPick.ObjectId);
        Assert.Equal(9f, objectPick.Distance, 0.001f);
    }

    private static WorldStaticCellLayout PickTableCell(
        WorldVertex[] vertices,
        uint[] indices,
        WorldPickTable pickTable)
    {
        return new WorldStaticCellLayout(
            0,
            0,
            0,
            vertices,
            indices,
            [
                new WorldDrawBatch(
                    0,
                    indices.Length,
                    new WorldSurfaceMaterial(),
                    new Vector3(0, 0, 5),
                    false,
                    Array.Empty<Guid>(),
                    Array.Empty<float>(),
                    Array.Empty<float>()),
            ],
            new Vector3(0, 0, 5),
            10,
            false)
        {
            PickTable = pickTable,
        };
    }

    private static WorldMesh StaticCellMesh(WorldStaticCellLayout cell)
    {
        return new WorldMesh([], [], [], new Dictionary<Guid, WorldTextureAsset>(), 0)
        {
            StaticCells = [cell],
        };
    }

    private static WorldVertex PickVertex(float x, float y, float z, Guid objectId)
    {
        return new WorldVertex(new Vector3(x, y, z), Vector3.UnitZ, new Vector2(x, y), Vector4.One)
        {
            ObjectId = objectId,
        };
    }

    private static WorldMesh CreateTriangleMesh(float z, Guid objectId)
    {
        return new WorldMesh(
            [
                CreateVertex(-1, -1, z, objectId),
                CreateVertex(1, -1, z, objectId),
                CreateVertex(0, 1, z, objectId),
            ],
            [0, 1, 2],
            Array.Empty<WorldDrawBatch>(),
            new Dictionary<Guid, WorldTextureAsset>(),
            0);
    }

    private static WorldVertex CreateVertex(float x, float y, float z, Guid objectId)
    {
        return new WorldVertex(new Vector3(x, y, z), Vector3.UnitZ, Vector2.Zero, Vector4.One)
        {
            ObjectId = objectId,
        };
    }
}
