using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

internal static class StaticCellTestHelper
{
    /// <summary>
    /// The packed vertices without their material table codes. A face that has turned see-through keeps the code it had, which
    /// nothing reads, so a cell that was assembled again can differ there from one assembled afresh.
    /// </summary>
    public static byte[] WithoutTableCodes(byte[]? packed)
    {
        var copy = (byte[])packed!.Clone();
        for (var at = WorldVertexPacker.MaterialCodeByteOffset; at < copy.Length; at += WorldVertexPacker.Stride)
        {
            copy.AsSpan(at, sizeof(uint)).Clear();
        }

        return copy;
    }

    /// <summary>
    /// The static cell index of a cell of the agent's own region, given its row-major number in the region's own
    /// 8x8 grid (0 = the south-west cell). The scene's grid also covers one neighbouring region on each side, so
    /// its indices are not these numbers.
    /// </summary>
    public static int RegionCell(int regionCell)
    {
        return WorldScene.StaticCellIndex(new Vector3(
            ((regionCell % 8) + 0.5f) * WorldScene.StaticCellSize,
            ((regionCell / 8) + 0.5f) * WorldScene.StaticCellSize,
            0f));
    }
}
