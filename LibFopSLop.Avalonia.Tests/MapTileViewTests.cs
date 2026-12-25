using Avalonia;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Models;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class MapTileViewTests
{
    [Theory]
    [InlineData(0, 120, 84.4)]
    // Facing west puts the north on the right
    [InlineData(Math.PI / 2, 145.6, 110)]
    [InlineData(Math.PI, 120, 135.6)]
    public void AnAvatarIsFoundWhereTheTurnedMapShowsIt(double rotation, double x, double y)
    {
        var north = new MapDot(1000.5, 1000.6, "North");
        var view = new MapTileView
        {
            Width = 240,
            Height = 220,
            Zoom = 1,
            CenterRegionX = 1000.5,
            CenterRegionY = 1000.5,
            Dots = [new MapDot(1000.5, 1000.5, "Middle"), north],
            Rotation = rotation,
        };
        view.Measure(new Size(240, 220));
        view.Arrange(new Rect(0, 0, 240, 220));

        Assert.Same(north, view.FindDot(new Point(x, y)));
        Assert.Null(view.FindDot(new Point(20, 20)));
    }
}
