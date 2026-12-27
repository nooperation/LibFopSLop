using System.Runtime.CompilerServices;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldHelperThreadsTests
{
    [Fact]
    public void BatchesReuseParkedHelpers()
    {
        // Warm the set: concurrent tests may hold helpers, so only require that sequential batches stop creating.
        for (var round = 0; round < 3; round++)
        {
            WorldHelperThreads.Start(3, () => { }).Wait();
        }

        var created = WorldHelperThreads.Created;
        var runs = 0;
        for (var round = 0; round < 50; round++)
        {
            WorldHelperThreads.Start(3, () => Interlocked.Increment(ref runs)).Wait();
        }

        Assert.Equal(150, runs);
        Assert.True(WorldHelperThreads.Created - created <= 3, $"created {WorldHelperThreads.Created - created} new helpers");
    }

    [Fact]
    public void AnIdleHelperKeepsNothingOfItsLastWork()
    {
        var scene = Work();
        Assert.True(SpinWait.SpinUntil(
            () =>
            {
                GC.Collect();
                return scene.IsAlive == false;
            },
            TimeSpan.FromSeconds(10)));

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference Work()
        {
            var scene = new byte[100_000];
            WorldHelperThreads.Start(3, () => GC.KeepAlive(scene)).Wait();
            return new WeakReference(scene);
        }
    }

    [Fact]
    public void ConcurrentBatchesEachGetTheirHelpers()
    {
        using var release = new ManualResetEventSlim();
        var started = 0;
        var first = WorldHelperThreads.Start(2, () => { Interlocked.Increment(ref started); release.Wait(); });
        var second = WorldHelperThreads.Start(2, () => { Interlocked.Increment(ref started); release.Wait(); });
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref started) == 4, TimeSpan.FromSeconds(10)));
        release.Set();
        first.Wait();
        second.Wait();
    }

    [Fact]
    public void AnEmptyBatchCompletesImmediately()
    {
        WorldHelperThreads.Start(0, () => throw new InvalidOperationException()).Wait();
    }
}
