using Avalonia;
using LibFopSLop.Avalonia.Input;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class FingerZoomTests
{
    [Fact]
    public void FitsAndIsInTheMiddle()
    {
        var zoom = Square();
        Assert.Equal(new Rect(0, 200, 400, 400), zoom.Place);

        zoom.Move(new Vector(50, 50));
        zoom.ZoomAround(new Point(10, 10), 0.5);
        Assert.Equal(new Rect(0, 200, 400, 400), zoom.Place);
        Assert.False(zoom.IsCloser);
    }

    [Fact]
    public void WhatIsUnderTheFingersStaysThere()
    {
        var zoom = Square();
        zoom.ZoomAround(new Point(200, 400), 4);
        var before = Within(zoom, new Point(120, 300));
        zoom.ZoomAround(new Point(120, 300), 1.5);
        var after = Within(zoom, new Point(120, 300));

        Assert.Equal(before.X, after.X, 6);
        Assert.Equal(before.Y, after.Y, 6);
    }

    [Fact]
    public void AnEdgeIsNotPulledIntoTheView()
    {
        var zoom = Square();
        zoom.ZoomAround(new Point(200, 400), 2);
        zoom.Move(new Vector(5000, 5000));
        Assert.Equal(new Rect(0, 0, 800, 800), zoom.Place);
        zoom.Move(new Vector(-5000, 0));
        Assert.Equal(-400, zoom.Place.X);
    }

    [Fact]
    public void ADoubleTapGoesCloserAndBack()
    {
        var zoom = Square();
        zoom.Toggle(new Point(100, 300));
        Assert.Equal(1000, zoom.Place.Width);
        zoom.Toggle(new Point(300, 700));
        Assert.Equal(new Rect(0, 200, 400, 400), zoom.Place);
    }

    [Fact]
    public void MoreDetailOrATurnedScreenKeepsThePlace()
    {
        var zoom = Square();
        zoom.ZoomAround(new Point(100, 300), 3);
        var place = zoom.Place;
        zoom.SetSizes(new Size(400, 800), new Size(2048, 2048));
        Assert.Equal(place, zoom.Place);

        zoom.SetSizes(new Size(800, 400), new Size(2048, 2048));
        Assert.Equal(1200, zoom.Place.Width);
        Assert.True(zoom.Place.X <= 0 && zoom.Place.Right >= 800 && zoom.Place.Y <= 0 && zoom.Place.Bottom >= 400);
    }

    private static FingerZoom Square()
    {
        var zoom = new FingerZoom();
        zoom.SetSizes(new Size(400, 800), new Size(1024, 1024));
        return zoom;
    }

    private static Point Within(FingerZoom zoom, Point point) => new((point.X - zoom.Place.X) / zoom.Place.Width, (point.Y - zoom.Place.Y) / zoom.Place.Height);
}
