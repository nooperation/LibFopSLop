using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class DiskCacheTrimScheduleTests
{
    private static readonly DateTime Start = new(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void TheFirstWriteListsTheDirectoryAndLaterOnesWaitForTheRoomToFill()
    {
        var schedule = new DiskCacheTrimSchedule();

        Assert.True(schedule.ShouldScan(1_000, Start));
        // The listing found 600 of 1,000 bytes used: 400 may be written before the next one is needed.
        schedule.Scanned(600, 1_000);

        Assert.False(schedule.ShouldScan(100, Start.AddMinutes(2)));
        Assert.False(schedule.ShouldScan(299, Start.AddMinutes(4)));
        Assert.True(schedule.ShouldScan(1, Start.AddMinutes(6)));
        Assert.Equal(2, schedule.Scans);
    }

    [Fact]
    public void AFullCacheIsNotListedMoreThanOnceAMinute()
    {
        var schedule = new DiskCacheTrimSchedule();
        Assert.True(schedule.ShouldScan(10, Start));
        schedule.Scanned(1_000, 1_000);

        Assert.False(schedule.ShouldScan(10, Start.AddSeconds(30)));
        Assert.True(schedule.ShouldScan(10, Start.AddSeconds(61)));
    }

    [Fact]
    public void ALongQuietStretchStillListsForADirectoryAnotherProcessWrites()
    {
        var schedule = new DiskCacheTrimSchedule();
        Assert.True(schedule.ShouldScan(0, Start));
        schedule.Scanned(0, 1_000_000);

        Assert.False(schedule.ShouldScan(1, Start.AddMinutes(29)));
        Assert.True(schedule.ShouldScan(1, Start.AddMinutes(31)));
    }

    [Fact]
    public void WritesBetweenAListingAndItsReportCountAgainstTheRoom()
    {
        var schedule = new DiskCacheTrimSchedule();
        Assert.True(schedule.ShouldScan(0, Start));
        // Written while the directory was being listed: not in the listing's total.
        Assert.False(schedule.ShouldScan(300, Start.AddSeconds(1)));
        schedule.Scanned(600, 1_000);

        Assert.True(schedule.ShouldScan(100, Start.AddMinutes(2)));
    }

    [Fact]
    public void ATrimCutsATwentiethUnderTheLimit()
    {
        Assert.Equal(950, DiskCacheTrimSchedule.TrimTarget(1_000));
    }

    [Fact]
    public void OnlyOldTemporaryFilesAreDeleted()
    {
        var directory = Directory.CreateTempSubdirectory("fopslop-trim-");
        try
        {
            var old = Path.Combine(directory.FullName, "a.rgba.1.tmp");
            var recent = Path.Combine(directory.FullName, "b.rgba.2.tmp");
            var entry = Path.Combine(directory.FullName, "c.rgba");
            foreach (var path in new[] { old, recent, entry })
            {
                File.WriteAllBytes(path, new byte[10]);
            }

            var now = DateTime.UtcNow;
            File.SetLastWriteTimeUtc(old, now - TimeSpan.FromDays(2));
            File.SetLastWriteTimeUtc(entry, now - TimeSpan.FromDays(2));

            Assert.Equal(10, DiskCacheTrimSchedule.DeleteAbandonedTemporaryFiles(directory.FullName, now));
            Assert.False(File.Exists(old));
            Assert.True(File.Exists(recent));
            Assert.True(File.Exists(entry));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
