using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

internal static class StaticCellTestHelper
{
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
