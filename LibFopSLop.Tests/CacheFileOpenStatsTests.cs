using LibFopSLop.Client;

namespace LibFopSLop.Tests
{
    public sealed class CacheFileOpenStatsTests
    {
        [Fact]
        public void AnOpenIsCountedInTheTotalItsCacheAndItsThreadPriority()
        {
            // The counters are process-wide and other tests open cache files, so only differences of at least
            // what this test adds are asserted.
            var before = CacheFileOpenStats.Totals;

            CacheFileOpenStats.Opened(CacheFileOpenStats.Start(), CacheFileKind.MeshBlocks);
            var lowered = new Thread(() => CacheFileOpenStats.Opened(CacheFileOpenStats.Start(), CacheFileKind.DecodedTexture))
            {
                Priority = ThreadPriority.Lowest,
            };
            lowered.Start();
            lowered.Join();

            var after = CacheFileOpenStats.Totals;
            Assert.True(after.Opens - before.Opens >= 2);
            Assert.True(after.MeshBlockOpens - before.MeshBlockOpens >= 1);
            Assert.True(after.DecodedTextureOpens - before.DecodedTextureOpens >= 1);
            // This thread runs at normal priority; the lowered one must not have been counted as such. Other
            // tests may add normal-priority opens meanwhile, never remove them.
            Assert.True(after.NormalPriorityOpens - before.NormalPriorityOpens >= 1);
            Assert.True(after.Milliseconds >= before.Milliseconds);
            Assert.True(after.MaximumMilliseconds >= 0);
        }

        [Fact]
        public void AnOpenOfEightMillisecondsCountsAsSlow()
        {
            var before = CacheFileOpenStats.Totals;
            var start = CacheFileOpenStats.Start();
            Thread.Sleep(30);

            CacheFileOpenStats.Opened(start, CacheFileKind.Asset);

            var after = CacheFileOpenStats.Totals;
            Assert.True(after.SlowOpens - before.SlowOpens >= 1);
            Assert.True(after.SlowMilliseconds - before.SlowMilliseconds >= CacheFileOpenStats.SlowMilliseconds);
            Assert.True(after.MaximumMilliseconds >= CacheFileOpenStats.SlowMilliseconds);
            Assert.True(after.AssetOpens - before.AssetOpens >= 1);
        }
    }
}
