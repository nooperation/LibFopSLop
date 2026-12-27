using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AssetRetriesTests
{
    private static readonly AssetRetryKey s_shape = new(AssetRetryKind.Shape, Guid.NewGuid(), Guid.NewGuid());
    private readonly StepClock _clock = new();

    [Fact]
    public void AFailedAssetIsAskedForAgainWithGrowingPausesAndNeverGivenUp()
    {
        var retries = new AssetRetries(_clock);
        retries.Failed(s_shape);
        foreach (var seconds in new[] { 20, 40, 60, 600, 600 })
        {
            _clock.Advance(seconds - 1);
            Assert.Empty(retries.TakeDue(10));
            _clock.Advance(1);
            Assert.Equal([s_shape], retries.TakeDue(10));
            Assert.Empty(retries.TakeDue(10));
            retries.Failed(s_shape);
        }

        retries.Arrived(s_shape);
        _clock.Advance(6000);
        Assert.Empty(retries.TakeDue(10));
        Assert.Equal((0, 5L, 1L), (retries.Count, retries.Issued, retries.Recovered));
    }

    [Fact]
    public void SeveralReportsOfOneFailureCountOnce()
    {
        var retries = new AssetRetries(_clock);
        retries.Failed(s_shape);
        _clock.Advance(10);
        retries.Failed(s_shape);
        retries.Failed(s_shape);
        _clock.Advance(10);
        Assert.Single(retries.TakeDue(10));
    }

    [Fact]
    public void AfterTheNetworkIsBackEverythingIsDueAndThePausesAreShortAgain()
    {
        var retries = new AssetRetries(_clock);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            retries.Failed(s_shape);
            _clock.Advance(601);
            retries.TakeDue(10);
        }

        retries.Failed(s_shape);
        Assert.Empty(retries.TakeDue(10));
        retries.StartOver();
        Assert.Single(retries.TakeDue(10));
        retries.Failed(s_shape);
        _clock.Advance(20);
        Assert.Single(retries.TakeDue(10));
    }

    [Fact]
    public void ALotIsTakenInPartsAndANewSceneKeepsOnlyTheOwnOutfit()
    {
        var retries = new AssetRetries(_clock);
        var outfit = new AssetRetryKey(AssetRetryKind.SelfWearables, Guid.NewGuid(), Guid.Empty);
        retries.Failed(outfit);
        for (var index = 0; index < 50; index++)
        {
            retries.Failed(s_shape with { Owner = Guid.NewGuid() });
        }

        _clock.Advance(20);
        Assert.Equal([30, 21, 0], new[] { retries.TakeDue(30).Count, retries.TakeDue(30).Count, retries.TakeDue(30).Count });
        retries.ClearScene();
        Assert.Equal(1, retries.Count);
    }

    private sealed class StepClock : TimeProvider
    {
        private long _now = 1;

        public override long TimestampFrequency => 1000;

        public override long GetTimestamp() => _now;

        public void Advance(double seconds) => _now += (long)(seconds * 1000);
    }
}
