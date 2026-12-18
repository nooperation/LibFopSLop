using System.Numerics;
using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests;

public sealed class GlowCoverageTests
{
    private static Matrix4x4 Camera()
    {
        // Row-vector view projection as the viewport builds it: eye at the origin looking down -Z.
        var view = Matrix4x4.CreateLookAt(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, 1f, 0.1f, 512f);
        return view * projection;
    }

    [Theory]
    [InlineData(0, 0, 0b1u)]
    [InlineData(0, 31, uint.MaxValue)]
    [InlineData(3, 5, 0b111000u)]
    [InlineData(31, 31, 0x80000000u)]
    public void RowMasksCoverInclusiveColumnRanges(int x0, int x1, uint expected)
    {
        Assert.Equal(expected, WorldViewport.GridRowMask(x0, x1));
    }

    [Fact]
    public void BoxesProjectToTheirScreenCellsAndOffscreenBoxesMiss()
    {
        var camera = Camera();
        // A small box straight ahead lands in the middle cells.
        Assert.True(WorldViewport.ProjectBoxToGrid(camera, new Vector3(-0.1f, -0.1f, -10.1f), new Vector3(0.1f, 0.1f, -9.9f), 32, out var x0, out var y0, out var x1, out var y1));
        Assert.InRange(x0, 14, 16);
        Assert.InRange(x1, 15, 17);
        Assert.InRange(y0, 14, 16);
        Assert.InRange(y1, 15, 17);

        // Far to the right of the frustum: no cells.
        Assert.False(WorldViewport.ProjectBoxToGrid(camera, new Vector3(50f, -1f, -11f), new Vector3(52f, 1f, -9f), 32, out _, out _, out _, out _));

        // A box around the eye (corners behind the near plane) conservatively covers the whole grid.
        Assert.True(WorldViewport.ProjectBoxToGrid(camera, new Vector3(-1f), new Vector3(1f), 32, out x0, out y0, out x1, out y1));
        Assert.Equal((0, 0, 31, 31), (x0, y0, x1, y1));

        // Entirely behind the camera: no cells.
        Assert.False(WorldViewport.ProjectBoxToGrid(camera, new Vector3(-1f, -1f, 5f), new Vector3(1f, 1f, 7f), 32, out _, out _, out _, out _));

        // A box to the right that crosses the near plane covers only the right side, not the whole screen.
        Assert.True(WorldViewport.ProjectBoxToGrid(camera, new Vector3(0.5f, -0.2f, -3f), new Vector3(1.5f, 0.2f, 1f), 32, out x0, out y0, out x1, out y1));
        Assert.True(x0 >= 16, $"x0 = {x0}");
        Assert.Equal(31, x1);
    }
}
