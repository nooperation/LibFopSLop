using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AdaptiveDownloadConcurrencyTests
{
    private static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan Slow = TimeSpan.FromMilliseconds(5000);

    [Fact]
    public void QuickCompletionsGrowTheWindow()
    {
        var window = new AdaptiveDownloadConcurrency(initial: 4, minimum: 4, maximum: 8);

        for (var index = 0; index < 12; index++)
        {
            window.Record(Fast, succeeded: true);
        }

        Assert.Equal(7, window.Limit);
    }

    [Fact]
    public void SlowCompletionsShrinkTheWindow()
    {
        var window = new AdaptiveDownloadConcurrency(initial: 8, minimum: 4, maximum: 12);

        var limit = window.Record(Slow, succeeded: true);

        Assert.Equal(7, limit);
        Assert.Equal(7, window.Limit);
    }

    [Fact]
    public void FailuresShrinkByTwoAndClampAtTheMinimum()
    {
        var window = new AdaptiveDownloadConcurrency(initial: 8, minimum: 4, maximum: 12);

        Assert.Equal(6, window.Record(TimeSpan.FromMilliseconds(50), succeeded: false));
        Assert.Equal(4, window.Record(TimeSpan.FromMilliseconds(50), succeeded: false));
        Assert.Equal(4, window.Record(TimeSpan.FromMilliseconds(50), succeeded: false));
    }

    [Fact]
    public async Task GateHoldsExtraCallersUntilAPermitIsReleased()
    {
        var gate = new AdaptiveDownloadGate(new AdaptiveDownloadConcurrency(1, 1, 1));

        Assert.True(gate.AcquireAsync().IsCompleted);

        var queued = gate.AcquireAsync();
        Assert.False(queued.IsCompleted);

        gate.Release(TimeSpan.FromMilliseconds(50), succeeded: true);

        await queued.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, gate.Active);
    }

    [Fact]
    public async Task GateCancelsQueuedWaiters()
    {
        var gate = new AdaptiveDownloadGate(new AdaptiveDownloadConcurrency(1, 1, 1));
        Assert.True(gate.AcquireAsync().IsCompleted);

        using var cancellation = new CancellationTokenSource();
        var queued = gate.AcquireAsync(cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        gate.Release(TimeSpan.FromMilliseconds(50), succeeded: true);
        Assert.Equal(0, gate.Active);
    }
}
