using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class PictureZoomTests
{
    [Fact]
    public void ThePictureFitsByItsTighterSide()
    {
        Assert.Equal(0.5, PictureZoom.Fit(800, 512, 1024, 1024));
        Assert.Equal(4, PictureZoom.Fit(400, 256, 64, 64));
        Assert.Equal(1, PictureZoom.Fit(0, 0, 64, 64));
        Assert.Equal(PictureZoom.Smallest, PictureZoom.Fit(1, 1, 8192, 8192));
    }

    [Fact]
    public void OtherProportionsKeepTheLongerSide()
    {
        Assert.Null(PictureZoom.RatioOf(0));
        Assert.Null(PictureZoom.RatioOf(-1));
        Assert.Null(PictureZoom.RatioOf(PictureZoom.Proportions.Count));
        var wide = PictureZoom.RatioOf(Array.IndexOf([.. PictureZoom.Proportions], "16:9"));
        Assert.Equal((512, 288), PictureZoom.NaturalSize(512, 256, wide));
        var tall = PictureZoom.RatioOf(1);
        Assert.Equal((256, 512), PictureZoom.NaturalSize(512, 512, tall));
        Assert.Equal((512, 256), PictureZoom.NaturalSize(512, 256, null));
        for (var index = 1; index < PictureZoom.Proportions.Count; index++)
        {
            Assert.InRange(PictureZoom.RatioOf(index) ?? 0, 0.5, 2);
        }
    }

    [Fact]
    public void StepsGoOnFromAnyZoomAndStopAtTheEnds()
    {
        Assert.Equal(1, PictureZoom.Step(0.8, isLarger: true));
        Assert.Equal(0.75, PictureZoom.Step(0.8, isLarger: false));
        Assert.Equal(1.5, PictureZoom.Step(1, isLarger: true));
        Assert.Equal(0.75, PictureZoom.Step(1, isLarger: false));
        Assert.Equal(PictureZoom.Largest, PictureZoom.Step(PictureZoom.Largest, isLarger: true));
        Assert.Equal(PictureZoom.Smallest, PictureZoom.Step(PictureZoom.Smallest, isLarger: false));
    }

    [Fact]
    public void ThePointUnderThePointerStays()
    {
        // 300 of 1000 is under the pointer; of 2000 that is 600
        var offset = PictureZoom.OffsetAfter(200, 100, 400, 1000, 2000);
        Assert.Equal(500, offset);
        Assert.Equal(200, PictureZoom.OffsetAfter(offset, 100, 400, 2000, 1000));
        Assert.Equal(0, PictureZoom.OffsetAfter(offset, 100, 400, 2000, 300));
        Assert.Equal(600, PictureZoom.OffsetAfter(600, 399, 400, 1000, 1000));
    }

    [Fact]
    public void ASmallPictureGrowsFromItsMiddle()
    {
        Assert.Equal(50, PictureZoom.OffsetAfter(0, 200, 400, 300, 500));
        // Beside the picture: its edge
        Assert.Equal(0, PictureZoom.OffsetAfter(0, 10, 400, 300, 500));
        Assert.Equal(100, PictureZoom.OffsetAfter(0, 390, 400, 300, 500));
    }
}
