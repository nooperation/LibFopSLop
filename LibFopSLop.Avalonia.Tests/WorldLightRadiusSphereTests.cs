using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldLightRadiusSphereTests
{
    [Fact]
    public void BuildsAUnitSphereWithInterleavedNormalsAndValidIndices()
    {
        const int stacks = 6;
        const int slices = 8;
        var sphere = WorldLightRadiusSphere.Build(stacks, slices);

        Assert.Equal((stacks + 1) * slices, sphere.VertexCount);
        Assert.Equal(stacks * slices * 6, sphere.Indices.Length);
        Assert.All(sphere.Indices, index => Assert.InRange(index, 0u, (uint)(sphere.VertexCount - 1)));

        for (var vertex = 0; vertex < sphere.VertexCount; vertex++)
        {
            var offset = vertex * 6;
            var position = new Vector3(
                sphere.Vertices[offset],
                sphere.Vertices[offset + 1],
                sphere.Vertices[offset + 2]);
            var normal = new Vector3(
                sphere.Vertices[offset + 3],
                sphere.Vertices[offset + 4],
                sphere.Vertices[offset + 5]);
            Assert.Equal(1f, position.Length(), 3);
            Assert.Equal(position, normal);
        }
    }

    [Fact]
    public void RejectsDegenerateTessellations()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WorldLightRadiusSphere.Build(stacks: 1, slices: 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorldLightRadiusSphere.Build(stacks: 4, slices: 2));
    }
}
