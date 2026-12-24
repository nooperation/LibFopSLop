using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class LookupRetryTests
    {
        private static readonly Guid Id = Guid.Parse("0e346d8b-4433-4d66-a6b0-fd37083abc4c");

        [Fact]
        public void AnIdIsAskedForOnceUntilItFails()
        {
            var retry = new LookupRetry();

            Assert.True(retry.TryBegin(Id, TimeSpan.Zero));
            Assert.False(retry.TryBegin(Id, TimeSpan.FromHours(1)));

            var delay = retry.Fail(Id, TimeSpan.FromHours(1));
            Assert.NotNull(delay);
            Assert.False(retry.TryBegin(Id, TimeSpan.FromHours(1)));
            Assert.True(retry.TryBegin(Id, TimeSpan.FromHours(1) + delay.Value));
            Assert.False(retry.TryBegin(Id, TimeSpan.FromHours(2)));
        }

        [Fact]
        public void AnIdWithoutANameStopsRedrawingTheLabels()
        {
            var retry = new LookupRetry();
            var now = TimeSpan.Zero;
            var redraws = 0;
            for (var attempt = 0; attempt < 10; attempt++)
            {
                Assert.True(retry.TryBegin(Id, now));
                redraws += retry.Fail(Id, now) is null ? 0 : 1;
                Assert.False(retry.TryBegin(Id, now + TimeSpan.FromSeconds(1)));
                now += TimeSpan.FromMinutes(10);
            }

            Assert.Equal(3, redraws);
        }

        [Fact]
        public void ClearForgetsEverything()
        {
            var retry = new LookupRetry();
            retry.TryBegin(Id, TimeSpan.Zero);
            retry.Clear();

            Assert.True(retry.TryBegin(Id, TimeSpan.Zero));
        }
    }
}
