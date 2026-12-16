using System.Diagnostics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldTextureRetryTests
{
    private static WorldTextureAsset Texture(Guid id) => new(id, 1, 1, [255, 255, 255, 255], false);

    [Fact]
    public async Task FailedDownloadIsNotCachedAndRetriesAfterTheBackoff()
    {
        long now = 1_000;
        var service = new WorldTextureAssetService { Clock = () => now };
        var id = Guid.NewGuid();
        var calls = 0;
        var fail = true;
        Task<WorldTextureAsset?> Download(int _)
        {
            calls++;
            return Task.FromResult(fail ? null : Texture(id));
        }

        Assert.Null(await service.GetForTestAsync(id, bake: false, Download));
        // The completion bookkeeping runs as a continuation of the download task.
        await WaitUntilAsync(() => service.FailedEntryCount == 1);
        Assert.Equal(1, calls);
        Assert.Equal(1, service.FailedDownloads);

        // Inside the 5 s backoff the id answers null without another download.
        Assert.Null(await service.GetForTestAsync(id, bake: false, Download));
        Assert.Equal(1, calls);
        Assert.Equal(1, service.SuppressedRetries);

        now += (long)(5.1 * Stopwatch.Frequency);
        fail = false;
        var texture = await service.GetForTestAsync(id, bake: false, Download);
        Assert.NotNull(texture);
        Assert.Equal(2, calls);
        Assert.Equal(1, service.RetriedDownloads);
        Assert.Equal(0, service.FailedEntryCount);
    }

    [Fact]
    public void BackoffFollowsFiveFifteenSixtySeconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), WorldTextureAssetService.RetryDelay(1));
        Assert.Equal(TimeSpan.FromSeconds(15), WorldTextureAssetService.RetryDelay(2));
        Assert.Equal(TimeSpan.FromSeconds(60), WorldTextureAssetService.RetryDelay(3));
        Assert.Equal(TimeSpan.FromSeconds(60), WorldTextureAssetService.RetryDelay(9));
    }

    [Fact]
    public async Task DemandSweepRetriesADemandedTextureAndPublishesIt()
    {
        long now = 1_000;
        var service = new WorldTextureAssetService { Clock = () => now };
        var published = new List<WorldTextureAsset>();
        service.TextureUpgraded += published.Add;
        var id = Guid.NewGuid();
        var fail = true;
        Task<WorldTextureAsset?> Download(int _) => Task.FromResult(fail ? null : Texture(id));

        Assert.Null(await service.GetForTestAsync(id, bake: false, Download));
        await WaitUntilAsync(() => service.FailedEntryCount == 1);
        fail = false;

        // Not due yet: nothing restarts.
        service.UpdateDemand(new Dictionary<Guid, int> { [id] = 1 });
        Assert.Empty(published);

        now += 6 * Stopwatch.Frequency;
        service.UpdateDemand(new Dictionary<Guid, int>());
        Assert.Empty(published);

        service.UpdateDemand(new Dictionary<Guid, int> { [id] = 1 });
        await WaitUntilAsync(() => published.Count > 0);
        Assert.Equal(id, Assert.Single(published).Id);
    }

    [Fact]
    public async Task BakesRetryOnTheSweepWithoutDemand()
    {
        long now = 1_000;
        var service = new WorldTextureAssetService { Clock = () => now };
        var published = new List<WorldTextureAsset>();
        service.TextureUpgraded += published.Add;
        var id = Guid.NewGuid();
        var fail = true;
        Task<WorldTextureAsset?> Download(int _) => Task.FromResult(fail ? null : Texture(id));

        Assert.Null(await service.GetForTestAsync(id, bake: true, Download));
        await WaitUntilAsync(() => service.FailedEntryCount == 1);
        fail = false;
        now += 6 * Stopwatch.Frequency;
        service.UpdateDemand(new Dictionary<Guid, int>());
        await WaitUntilAsync(() => published.Count > 0);
        Assert.Equal(id, Assert.Single(published).Id);
    }

    [Fact]
    public async Task BakesAndWorldTexturesWithTheSameIdAreCachedSeparately()
    {
        var service = new WorldTextureAssetService();
        var id = Guid.NewGuid();
        var world = Texture(id) with { HasAlpha = true };
        var bake = Texture(id);
        var worldCalls = 0;
        var bakeCalls = 0;

        var first = await service.GetForTestAsync(id, bake: false, _ => { worldCalls++; return Task.FromResult<WorldTextureAsset?>(world); });
        var second = await service.GetForTestAsync(id, bake: true, _ => { bakeCalls++; return Task.FromResult<WorldTextureAsset?>(bake); });
        var again = await service.GetForTestAsync(id, bake: false, _ => { worldCalls++; return Task.FromResult<WorldTextureAsset?>(null); });

        Assert.True(first!.HasAlpha);
        Assert.False(second!.HasAlpha);
        Assert.True(again!.HasAlpha);
        Assert.Equal(1, worldCalls);
        Assert.Equal(1, bakeCalls);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = Stopwatch.GetTimestamp() + (5 * Stopwatch.Frequency);
        while (condition() == false)
        {
            Assert.True(Stopwatch.GetTimestamp() < deadline, "Timed out waiting for the retry.");
            await Task.Delay(10);
        }
    }
}
