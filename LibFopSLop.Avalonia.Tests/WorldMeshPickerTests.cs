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

    private static WorldVertex CreateVertex(float x, float y, float z, Guid objectId)
    {
        return new WorldVertex(new Vector3(x, y, z), Vector3.UnitZ, Vector2.Zero, Vector4.One)
        {
            ObjectId = objectId,
        };
    }
}
