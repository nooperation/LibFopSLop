using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WindowPresentationTests
{
    [Fact]
    public void BuffersComeInTurnAndAreTheSameAgain()
    {
        var ring = new RetainedSwapChain.BufferRing(2);
        var first = ring.Next;
        ring.Presented();
        var second = ring.Next;
        ring.Presented();

        Assert.False(first.Equals(second));
        Assert.Same(first, ring.Next);
        Assert.True(first.IsValid);
    }

    [Fact]
    public void NothingOldIsReliedOnAfterAFailure()
    {
        var ring = new RetainedSwapChain.BufferRing(2);
        var first = ring.Next;
        ring.Presented();
        var second = ring.Next;

        ring.Invalidate();

        Assert.False(first.IsValid);
        Assert.False(second.IsValid);
        Assert.True(ring.Next.IsValid);
        Assert.False(second.Equals(ring.Next));
    }

    [Fact]
    public void ThePictureThatRestedLongestIsDrawnNext()
    {
        var pictures = new List<LentPictures.Turn> { Create(5, false), Create(3, false), Create(4, true) };

        Assert.Same(pictures[1], LentPictures.Select(pictures, 4));
    }

    [Fact]
    public void AnotherTextureIsMadeWhileTheWindowHasAllOfThem()
    {
        var pictures = new List<LentPictures.Turn> { Create(1, true), Create(2, true) };

        Assert.Null(LentPictures.Select(pictures, 4));
        Assert.Null(LentPictures.Select<LentPictures.Turn>([], 4));
    }

    [Fact]
    public void AWindowFarBehindLosesTheOldestPicture()
    {
        var pictures = new List<LentPictures.Turn> { Create(4, true), Create(2, true), Create(3, true), Create(5, true) };

        Assert.Same(pictures[1], LentPictures.Select(pictures, 4));
    }

    private static LentPictures.Turn Create(long lastDrawn, bool isLent) => new() { LastDrawn = lastDrawn, IsLent = isLent };
}
