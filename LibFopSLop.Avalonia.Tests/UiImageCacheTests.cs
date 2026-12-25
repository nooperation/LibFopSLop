using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class UiImageCacheTests
{
    private static UiImageCache<string, byte[]> CreateCache(int maximumCount, long maximumBytes)
    {
        return new UiImageCache<string, byte[]>(maximumCount, maximumBytes, value => value.LongLength);
    }

    [Fact]
    public async Task ConcurrentRequestsShareOneFactoryRunAndInstance()
    {
        var cache = CreateCache(8, 1024);
        var calls = 0;
        var release = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<byte[]?> Factory(string key)
        {
            Interlocked.Increment(ref calls);
            return release.Task;
        }

        var first = cache.GetOrAdd("a", Factory);
        var second = cache.GetOrAdd("a", Factory);
        release.SetResult(new byte[4]);

        var firstValue = await first;
        var secondValue = await second;
        var thirdValue = await cache.GetOrAdd("a", Factory);

        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.NotNull(firstValue);
        Assert.Same(firstValue, secondValue);
        Assert.Same(firstValue, thirdValue);
        Assert.Equal(4L, cache.RetainedBytes);
    }

    [Fact]
    public async Task CountCapEvictsTheLeastRecentlyUsedEntry()
    {
        var cache = CreateCache(2, 1024);
        var calls = new Dictionary<string, int>();
        Task<byte[]?> Factory(string key)
        {
            lock (calls)
            {
                calls[key] = calls.GetValueOrDefault(key) + 1;
            }

            return Task.FromResult<byte[]?>(new byte[1]);
        }

        var a = await cache.GetOrAdd("a", Factory);
        await cache.GetOrAdd("b", Factory);
        Assert.Same(a, await cache.GetOrAdd("a", Factory));
        await cache.GetOrAdd("c", Factory);

        Assert.Equal(2, cache.Count);
        Assert.Same(a, await cache.GetOrAdd("a", Factory));
        await cache.GetOrAdd("b", Factory);

        Assert.Equal(1, calls["a"]);
        Assert.Equal(2, calls["b"]);
        Assert.Equal(1, calls["c"]);
    }

    [Fact]
    public async Task ByteCapEvictsOldestCompletedEntries()
    {
        var cache = CreateCache(16, 10);

        await cache.GetOrAdd("x", _ => Task.FromResult<byte[]?>(new byte[6]));
        Assert.Equal(6L, cache.RetainedBytes);

        await cache.GetOrAdd("y", _ => Task.FromResult<byte[]?>(new byte[6]));

        Assert.Equal(1, cache.Count);
        Assert.Equal(6L, cache.RetainedBytes);
    }

    [Fact]
    public async Task InFlightEntriesAreNeverEvicted()
    {
        var cache = CreateCache(1, 1024);
        var pendingCalls = 0;
        var pending = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<byte[]?> PendingFactory(string key)
        {
            Interlocked.Increment(ref pendingCalls);
            return pending.Task;
        }

        var pendingTask = cache.GetOrAdd("pending", PendingFactory);
        await cache.GetOrAdd("done", _ => Task.FromResult<byte[]?>(new byte[2]));

        // Over the count cap, but the only evictable entry is the completed one.
        Assert.Equal(1, cache.Count);
        Assert.False(pendingTask.IsCompleted);

        pending.SetResult(new byte[3]);
        var value = await pendingTask;
        Assert.Same(value, await cache.GetOrAdd("pending", PendingFactory));
        Assert.Equal(1, Volatile.Read(ref pendingCalls));
    }

    [Fact]
    public async Task FaultedResultsAreForgottenSoTheNextRequestRetries()
    {
        var cache = CreateCache(4, 1024);
        var calls = 0;
        Task<byte[]?> Factory(string key)
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                throw new InvalidOperationException("transient");
            }

            return Task.FromResult<byte[]?>(new byte[1]);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetOrAdd("a", Factory));
        Assert.Equal(0, cache.Count);

        var value = await cache.GetOrAdd("a", Factory);
        Assert.NotNull(value);
        Assert.Equal(2, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task NullResultsAreCached()
    {
        var cache = CreateCache(4, 1024);
        var calls = 0;
        Task<byte[]?> Factory(string key)
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult<byte[]?>(null);
        }

        Assert.Null(await cache.GetOrAdd("missing", Factory));
        Assert.Null(await cache.GetOrAdd("missing", Factory));
        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.Equal(0L, cache.RetainedBytes);
    }

    [Fact]
    public async Task DecodeGateLimitsConcurrentWork()
    {
        var gate = new UiImageDecodeGate(2);
        var running = 0;
        var peak = 0;

        var jobs = Enumerable.Range(0, 8).Select(index => gate.RunAsync(() =>
        {
            var now = Interlocked.Increment(ref running);
            var observed = Volatile.Read(ref peak);
            while (now > observed && Interlocked.CompareExchange(ref peak, now, observed) != observed)
            {
                observed = Volatile.Read(ref peak);
            }

            Thread.Sleep(25);
            Interlocked.Decrement(ref running);
            return index;
        })).ToArray();

        var results = await Task.WhenAll(jobs);

        Assert.Equal(Enumerable.Range(0, 8), results);
        Assert.InRange(Volatile.Read(ref peak), 1, 2);
        Assert.Equal(0, gate.Active);
    }

    [Fact]
    public async Task AMissingValueIsAskedForAgainAfterTheRetryDelay()
    {
        var time = new ManualTime();
        var cache = new UiImageCache<string, byte[]>(8, 1024, value => value.LongLength, time: time);
        var calls = 0;
        Task<byte[]?> Factory(string key)
        {
            calls++;
            return Task.FromResult<byte[]?>(calls == 1 ? null : new byte[3]);
        }

        Assert.Null(await cache.GetOrAdd("a", Factory));
        Assert.Null(await cache.GetOrAdd("a", Factory));
        Assert.Equal(1, calls);

        time.Now += UiImageCache<string, byte[]>.FailureRetryDelay;
        Assert.NotNull(await cache.GetOrAdd("a", Factory));
        time.Now += TimeSpan.FromHours(1);
        Assert.NotNull(await cache.GetOrAdd("a", Factory));
        Assert.Equal(2, calls);
        Assert.Equal(3L, cache.RetainedBytes);
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
