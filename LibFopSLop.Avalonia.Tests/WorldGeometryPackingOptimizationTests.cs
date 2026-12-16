using System.Numerics;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldGeometryPackingOptimizationTests
{
    [Fact]
    public void SingleStorePackerMatchesBytewiseReferenceIncludingPadAndEdgeValues()
    {
        var random = new Random(11);
        var specials = new[] { 0f, -0f, 1f, -1f, 0.5f, 65504f, 70000f, -70000f, 1e-8f, float.NaN, float.PositiveInfinity, 2f, -2f };
        var vertices = new List<WorldVertex>();
        for (var index = 0; index < 400; index++)
        {
            float Pick() => random.Next(4) == 0 ? specials[random.Next(specials.Length)] : (random.NextSingle() * 4) - 2;
            vertices.Add(new WorldVertex(
                new Vector3(Pick(), Pick(), Pick()),
                new Vector3(Pick(), Pick(), Pick()),
                new Vector2(Pick(), Pick()),
                random.Next(3) == 0 ? Vector4.One : new Vector4(Pick(), Pick(), Pick(), Pick()))
            {
                TextureCoordinate1 = new Vector2(Pick(), Pick()),
                TextureCoordinate2 = random.Next(2) == 0 ? Vector2.Zero : new Vector2(Pick(), Pick()),
                TextureCoordinate3 = new Vector2(Pick(), Pick()),
            });
        }

        // Garbage-filled buffers prove the fast path writes every byte (including the 4-byte pad).
        var fast = new byte[(vertices.Count * WorldVertexPacker.Stride) + 3];
        var reference = new byte[fast.Length];
        Array.Fill(fast, (byte)0xCD);
        Array.Fill(reference, (byte)0x5A);
        for (var index = 0; index < vertices.Count; index++)
        {
            var vertex = vertices[index];
            WorldVertexPacker.Write(fast, 3 + (index * WorldVertexPacker.Stride), in vertex);
            WorldVertexPacker.WriteBytewise(reference, 3 + (index * WorldVertexPacker.Stride), in vertex);
        }

        Assert.Equal(reference.AsSpan(3).ToArray(), fast.AsSpan(3).ToArray());
    }

    [Fact]
    public void PackerRejectsAnOutOfRangeSlot()
    {
        var buffer = new byte[WorldVertexPacker.Stride + 4];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WorldVertexPacker.Write(buffer, 8, new WorldVertex(Vector3.One, Vector3.UnitZ, Vector2.Zero, Vector4.One)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(33)]
    [InlineData(1000)]
    public void OffsetIndicesMatchesScalarAddition(int length)
    {
        var random = new Random(length);
        var source = new uint[length];
        for (var index = 0; index < length; index++)
        {
            source[index] = (uint)random.Next();
        }

        var list = new List<uint> { 42, 43 };
        WorldVolumeMeshBuilder.AppendOffsetIndices(list, source, 1234);
        var span = new uint[length + 5];
        WorldVolumeMeshBuilder.OffsetIndices(source, span.AsSpan(5), 99);

        Assert.Equal(length + 2, list.Count);
        Assert.Equal(42u, list[0]);
        Assert.Equal(43u, list[1]);
        for (var index = 0; index < length; index++)
        {
            Assert.Equal(source[index] + 1234, list[index + 2]);
            Assert.Equal(source[index] + 99, span[index + 5]);
        }
    }
}
