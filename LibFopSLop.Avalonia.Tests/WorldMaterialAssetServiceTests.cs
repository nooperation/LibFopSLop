using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldMaterialAssetServiceTests
{
    private const ulong Here = 1;
    private const ulong Next = 2;
    private static readonly IReadOnlyDictionary<Guid, LegacyMaterial> s_nothing = new Dictionary<Guid, LegacyMaterial>();
    private readonly object _session = new();
    private readonly List<(ulong Region, int? Count)> _requests = [];
    private readonly HurriedClock _clock = new();

    [Fact]
    public async Task ARegionIsAskedForEverythingOnceAndThenForTheRestInGroups()
    {
        var known = Guid.NewGuid();
        var later = Guid.NewGuid();
        var rest = Enumerable.Range(0, 120).Select(static _ => Guid.NewGuid()).ToArray();
        var service = new WorldMaterialAssetService(_clock);
        WorldMaterialAssetService.Fetch fetch = (region, ids, _) => Answer(region, ids, ids ?? [known, later]);

        var answers = await Task.WhenAll(rest.Append(known).Select(id => service.GetAsync(_session, fetch, Here, id, CancellationToken.None)));

        Assert.All(answers, Assert.NotNull);
        Assert.Equal([(Here, null), (Here, 50), (Here, 50), (Here, 20)], _requests);
        Assert.True(service.TryGetCompleted(later, out var material));
        Assert.NotNull(material);
    }

    [Fact]
    public async Task WhatOneRegionDoesNotKnowIsAskedOfTheNext()
    {
        var id = Guid.NewGuid();
        var service = new WorldMaterialAssetService(_clock);
        WorldMaterialAssetService.Fetch fetch = (region, ids, _) => Answer(region, ids, region == Next ? ids ?? [] : []);

        Assert.Null(await service.GetAsync(_session, fetch, Here, id, CancellationToken.None));
        Assert.Null(await service.GetAsync(_session, fetch, Here, id, CancellationToken.None));
        Assert.Equal(2, _requests.Count);
        Assert.NotNull(await service.GetAsync(_session, fetch, Next, id, CancellationToken.None));
    }

    [Fact]
    public async Task ABusyRegionIsAskedAgainAndAfterFourTriesALaterRequestStartsAnew()
    {
        var id = Guid.NewGuid();
        var refusals = 2;
        var service = new WorldMaterialAssetService(_clock);
        WorldMaterialAssetService.Fetch fetch = (region, ids, _) => refusals-- > 0
            ? throw new HttpRequestException("503")
            : Answer(region, ids, ids ?? [id]);

        Assert.NotNull(await service.GetAsync(_session, fetch, Here, id, CancellationToken.None));

        var other = Guid.NewGuid();
        refusals = 4;
        Assert.Null(await service.GetAsync(_session, fetch, Here, other, CancellationToken.None));
        _clock.Skip(WorldMaterialAssetService.FailedDelay);
        Assert.NotNull(await service.GetAsync(_session, fetch, Here, other, CancellationToken.None));
    }

    private Task<IReadOnlyDictionary<Guid, LegacyMaterial>> Answer(ulong region, IReadOnlyList<Guid>? asked, IReadOnlyList<Guid> found)
    {
        _requests.Add((region, asked?.Count));
        return Task.FromResult(found.Count == 0 ? s_nothing : found.ToDictionary(static id => id, static _ => LegacyMaterial.Default));
    }

    /// <summary>Waits end at once, so nothing here takes real time.</summary>
    private sealed class HurriedClock : TimeProvider
    {
        private long _skipped;

        public override long GetTimestamp() => base.GetTimestamp() + Interlocked.Read(ref _skipped);

        public void Skip(TimeSpan time) => Interlocked.Add(ref _skipped, (long)(time.TotalSeconds * TimestampFrequency));

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            // The request timeout (45 s) must not run out at once
            return base.CreateTimer(callback, state, dueTime > TimeSpan.FromSeconds(30) ? dueTime : TimeSpan.FromMilliseconds(20), period);
        }
    }
}
