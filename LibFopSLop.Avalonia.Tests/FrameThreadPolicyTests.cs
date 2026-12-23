using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class FrameThreadPolicyTests
{
    [Theory]
    [InlineData(1, null, true)]
    [InlineData(2, null, true)]
    [InlineData(3, null, false)]
    [InlineData(8, null, false)]
    [InlineData(8, "low", true)]
    [InlineData(8, " Low ", true)]
    [InlineData(2, "default", false)]
    [InlineData(2, "nonsense", true)]
    [InlineData(4, "nonsense", false)]
    public void OneOrTwoProcessorsSelectTheLowFramePriorities(int processors, string? overrideValue, bool expected)
    {
        Assert.Equal(expected, FrameThreadPolicy.SelectFewProcessors(processors, overrideValue));
    }

    [Fact]
    public void FewProcessorsRunFrameThreadsBelowNormalAndWorkersBelowThem()
    {
        Assert.Equal(ThreadPriority.BelowNormal, FrameThreadPolicy.UiPriority(true));
        Assert.Equal(ThreadPriority.BelowNormal, FrameThreadPolicy.RenderPriority(true));
        Assert.Equal(ThreadPriority.BelowNormal, FrameThreadPolicy.FrameFeedPriority(true));
        Assert.Equal(ThreadPriority.Lowest, FrameThreadPolicy.WorkerPriority(true));
        Assert.True(FrameThreadPolicy.WorkerPriority(true) < FrameThreadPolicy.UiPriority(true));
    }

    [Fact]
    public void MoreProcessorsKeepTheRenderThreadAheadOfBackgroundWork()
    {
        Assert.Equal(UiThreadPriority.Default, FrameThreadPolicy.UiPriority(false));
        Assert.Equal(ThreadPriority.AboveNormal, FrameThreadPolicy.UiPriority(false));
        Assert.Equal(ThreadPriority.Normal, FrameThreadPolicy.RenderPriority(false));
        Assert.Equal(ThreadPriority.Normal, FrameThreadPolicy.FrameFeedPriority(false));
        Assert.Equal(ThreadPriority.Normal, FrameThreadPolicy.WorkerPriority(false));
    }

    [Theory]
    [InlineData("lowest", ThreadPriority.Lowest)]
    [InlineData("belowNormal", ThreadPriority.BelowNormal)]
    [InlineData("below", ThreadPriority.BelowNormal)]
    [InlineData("normal", ThreadPriority.Normal)]
    [InlineData("aboveNormal", ThreadPriority.AboveNormal)]
    [InlineData("highest", ThreadPriority.Highest)]
    public void UiPriorityNamesParse(string name, ThreadPriority expected)
    {
        Assert.Equal(expected, UiThreadPriority.Parse(name));
    }

    [Theory]
    [InlineData(null, true, "lowlatency")]
    [InlineData("", true, "lowlatency")]
    [InlineData(null, false, "default")]
    [InlineData("default", true, "default")]
    [InlineData("LowLatency", false, "lowlatency")]
    [InlineData(" redirection ", true, "redirection")]
    [InlineData("swapchain", false, "swapchain")]
    [InlineData("nonsense", false, "default")]
    [InlineData("nonsense", true, "lowlatency")]
    public void CompositionFollowsTheOverrideThenTheProcessorCount(string? overrideValue, bool fewProcessors, string expected)
    {
        Assert.Equal(expected, FrameThreadPolicy.SelectComposition(overrideValue, fewProcessors));
    }

    [Theory]
    [InlineData(null, "lowlatency")]
    [InlineData("nonsense", "lowlatency")]
    [InlineData("default", "default")]
    [InlineData("dcomp", "dcomp")]
    public void SavedLiteModeTakesTheSwapChainUnlessOverridden(string? overrideValue, string expected)
    {
        // A GPU-bound frame over one refresh takes two through the system compositor path; the swap chain lets
        // frames queue, so a weak graphics adapter runs at its own rate.
        Assert.Equal(expected, FrameThreadPolicy.SelectComposition(overrideValue, fewProcessors: false, liteMode: true));
        Assert.Equal(expected, FrameThreadPolicy.SelectComposition(overrideValue, fewProcessors: true, liteMode: true));
    }

    [Theory]
    [InlineData("lowest", ThreadPriority.Lowest)]
    [InlineData(" BelowNormal ", ThreadPriority.BelowNormal)]
    [InlineData("below", ThreadPriority.BelowNormal)]
    [InlineData("above", ThreadPriority.AboveNormal)]
    [InlineData("normal", ThreadPriority.Normal)]
    [InlineData("realtime", ThreadPriority.Normal)]
    [InlineData(null, ThreadPriority.Normal)]
    public void SyntheticLoadPriorityNamesAreParsed(string? value, ThreadPriority expected)
    {
        Assert.Equal(expected, CpuStress.ParsePriority(value));
    }

    [Fact]
    public void UnknownUiPriorityNamesAreRejected()
    {
        Assert.Null(UiThreadPriority.Parse("realtime"));
        Assert.Null(UiThreadPriority.Parse(null));
    }
}
