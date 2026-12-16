using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class StaticAssemblyReleaseScheduleTests
{
    [Fact]
    public void NothingIsReleasedUntilASecondBuildIsActiveAndUploaded()
    {
        var schedule = new StaticAssemblyReleaseSchedule();
        Assert.Equal(-1, schedule.UploadsDrained());

        schedule.Activate(1);
        Assert.Equal(-1, schedule.UploadsDrained());

        schedule.Activate(2);
        Assert.Equal(1, schedule.UploadsDrained());
        Assert.Equal(1, schedule.ReleasedSequence);
        Assert.Equal(1, schedule.Releases);
    }

    [Fact]
    public void ReleaseWaitsForTheActiveBuildsUploadsToDrain()
    {
        var schedule = new StaticAssemblyReleaseSchedule();
        schedule.Activate(1);
        schedule.Activate(2);
        Assert.False(schedule.ActiveUploaded);

        // Frames with uploads outstanding never call UploadsDrained; the next activation still only
        // exposes the build it replaced.
        schedule.Activate(3);
        Assert.Equal(2, schedule.UploadsDrained());
        Assert.True(schedule.ActiveUploaded);
    }

    [Fact]
    public void ReleaseIsReportedOncePerActivation()
    {
        var schedule = new StaticAssemblyReleaseSchedule();
        schedule.Activate(4);
        schedule.Activate(5);
        Assert.Equal(4, schedule.UploadsDrained());
        Assert.Equal(-1, schedule.UploadsDrained());
        Assert.Equal(-1, schedule.UploadsDrained());

        schedule.Activate(6);
        Assert.Equal(5, schedule.UploadsDrained());
        Assert.Equal(2, schedule.Releases);
    }

    [Fact]
    public void SupersededBuildsAreSkippedAndReleasedOnlyByALaterActivation()
    {
        var schedule = new StaticAssemblyReleaseSchedule();
        schedule.Activate(10);
        // Builds 11 and 12 were prepared but replaced before upload; 13 is the next active build.
        schedule.Activate(13);
        // Only arrays retired up to 10 (read by meshes older than 10) may be reused; 11-13 retirements
        // were read by mesh 10, which was active until just now.
        Assert.Equal(10, schedule.UploadsDrained());

        schedule.Activate(14);
        Assert.Equal(13, schedule.UploadsDrained());
    }

    [Fact]
    public void OutOfOrderOrUnknownActivationDropsHistory()
    {
        var schedule = new StaticAssemblyReleaseSchedule();
        schedule.Activate(7);
        schedule.Activate(8);
        schedule.Activate(8);
        Assert.Equal(-1, schedule.UploadsDrained());
        Assert.Equal(8, schedule.ActiveSequence);
        Assert.Equal(-1, schedule.PreviousSequence);

        schedule.Activate(-1);
        Assert.Equal(-1, schedule.ActiveSequence);
        Assert.Equal(-1, schedule.UploadsDrained());

        schedule.Activate(9);
        Assert.Equal(-1, schedule.UploadsDrained());
        schedule.Activate(10);
        Assert.Equal(9, schedule.UploadsDrained());
    }

    [Fact]
    public void ResetForgetsActivationsButNeverReReleasesAnOlderSequence()
    {
        var schedule = new StaticAssemblyReleaseSchedule();
        schedule.Activate(1);
        schedule.Activate(2);
        Assert.Equal(1, schedule.UploadsDrained());

        schedule.Reset();
        Assert.Equal(-1, schedule.UploadsDrained());
        schedule.Activate(1);
        schedule.Activate(2);
        Assert.Equal(-1, schedule.UploadsDrained());
        schedule.Activate(3);
        Assert.Equal(2, schedule.UploadsDrained());
    }

    [Fact]
    public void PoolRentsOnlyArraysRetiredBeforeThePreviouslyActiveBuild()
    {
        var pool = new StaticCellBufferPool();
        var schedule = new StaticAssemblyReleaseSchedule();
        var length = StaticCellBufferPool.MinimumPooledBytes + 16;

        // Build 1 is active. Build 2 replaces a cell whose arrays mesh 1 still draws/picks.
        schedule.Activate(1);
        Assert.Equal(-1, schedule.UploadsDrained());
        var retiredByBuild2 = new byte[length];
        pool.Retire(2, retiredByBuild2);
        schedule.Activate(2);
        var release = schedule.UploadsDrained();
        Assert.Equal(1, release);
        pool.Release(release);
        // Mesh 1 was active a moment ago, so its arrays must stay unavailable.
        Assert.Null(pool.RentBytes(length));

        // Build 3 activates and drains: mesh 1 is now two activations old.
        var retiredByBuild3 = new byte[length];
        pool.Retire(3, retiredByBuild3);
        schedule.Activate(3);
        pool.Release(schedule.UploadsDrained());
        Assert.Same(retiredByBuild2, pool.RentBytes(length));
        Assert.Null(pool.RentBytes(length));
        Assert.True(pool.Contains(retiredByBuild3));
    }
}
