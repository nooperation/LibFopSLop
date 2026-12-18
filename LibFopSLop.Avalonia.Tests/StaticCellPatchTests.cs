using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class StaticCellPatchTests
{
    private static readonly int Stride = WorldVertexPacker.Stride;

    [Fact]
    public void IdenticalBuffersHaveNoDirtyRanges()
    {
        var vertices = 3000;
        var previous = Filled(vertices);
        var current = (byte[])previous.Clone();

        var ranges = WorldMeshBuilder.DiffPackedVertexBlocks(previous, current, vertices);

        Assert.NotNull(ranges);
        Assert.Empty(ranges);
    }

    [Fact]
    public void ChangedBytesProduceCoalescedBlockRanges()
    {
        var block = WorldMeshBuilder.DirtyVertexBlock;
        var vertices = (block * 8) + 100;
        var previous = Filled(vertices);
        var current = (byte[])previous.Clone();
        // Blocks 2 and 3 (adjacent, one run) and the partial tail block.
        current[((block * 2) + 5) * Stride] ^= 1;
        current[((block * 3) + 7) * Stride + 15] ^= 1;
        current[((block * 8) + 99) * Stride] ^= 1;

        var ranges = WorldMeshBuilder.DiffPackedVertexBlocks(previous, current, vertices);

        Assert.Equal([block * 2, block * 2, block * 8, 100], ranges);
    }

    [Fact]
    public void MostlyChangedBuffersAreWrittenWhole()
    {
        var vertices = WorldMeshBuilder.DirtyVertexBlock * 4;
        var previous = Filled(vertices);
        var current = new byte[previous.Length];

        Assert.Null(WorldMeshBuilder.DiffPackedVertexBlocks(previous, current, vertices));
    }

    private static byte[] Filled(int vertices)
    {
        var bytes = new byte[vertices * Stride];
        for (var index = 0; index < bytes.Length; index++)
        {
            bytes[index] = (byte)(index * 31);
        }

        return bytes;
    }
}
