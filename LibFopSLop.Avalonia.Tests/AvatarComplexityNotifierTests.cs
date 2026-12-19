using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class AvatarComplexityNotifierTests
    {
        [Fact]
        public void InitialOutfitIsNotAnnouncedButALaterOutfitChangeIs()
        {
            var notifier = new AvatarComplexityNotifier(0);
            Assert.Null(notifier.UpdateAgent(50000, rezzed: false, cofVersion: null, now: 1));
            Assert.Null(notifier.UpdateAgent(60000, rezzed: true, cofVersion: 7, now: 2));
            Assert.Null(notifier.UpdateAgent(61000, rezzed: true, cofVersion: 7, now: 3));

            var notice = notifier.UpdateAgent(90000, rezzed: true, cofVersion: 8, now: 4);
            Assert.NotNull(notice);
            Assert.Equal("AgentComplexity", notice!.Name);
            Assert.Equal("Your avatar complexity is 90,000.", notice.Text);
            Assert.Null(notifier.UpdateAgent(90000, rezzed: true, cofVersion: 8, now: 5));
        }

        [Fact]
        public void RezStatusDropStartsOutfitNotices()
        {
            var notifier = new AvatarComplexityNotifier(0);
            Assert.Null(notifier.UpdateAgent(50000, true, 3, 1));
            Assert.Null(notifier.UpdateAgent(50000, false, 3, 2));
            Assert.NotNull(notifier.UpdateAgent(52000, true, 3, 3));
        }

        [Fact]
        public void OverLimitWaitsForTheInitialDelayThenNeedsATenPercentChange()
        {
            var notifier = new AvatarComplexityNotifier(0);
            // Ten viewers report (one is us), three render us as too complex: 33%. Held for 70 s after start.
            Assert.Null(notifier.UpdateRegion(10, 3, now: 10, noticeVisible: false, popUpDelaySeconds: 300));
            // Counts are compared with the last shown notice, so the held 33% is announced once the delay passes.
            var notice = notifier.UpdateRegion(10, 3, now: 71, noticeVisible: false, popUpDelaySeconds: 300);
            Assert.NotNull(notice);
            Assert.Equal("AgentComplexityWithVisibility", notice!.Name);
            Assert.EndsWith("You may not be rendered by everyone around you.", notice.Text);
            Assert.Equal(9, notifier.LatestAgentsCount);

            // The pop-up delay (300 s) holds further changes unless the visibility notice is still showing.
            Assert.Null(notifier.UpdateRegion(10, 6, now: 100, noticeVisible: false, popUpDelaySeconds: 300));
            // Back at the counts last shown: nothing to announce.
            Assert.Null(notifier.UpdateRegion(10, 3, now: 100.5, noticeVisible: true, popUpDelaySeconds: 300));
            var visible = notifier.UpdateRegion(10, 8, now: 101, noticeVisible: true, popUpDelaySeconds: 300);
            Assert.NotNull(visible);
            Assert.EndsWith("most of those around you.", visible!.Text);
        }

        [Fact]
        public void DropToZeroOverLimitSaysEveryoneCanSeeYou()
        {
            var notifier = new AvatarComplexityNotifier(-100);
            Assert.NotNull(notifier.UpdateRegion(5, 4, now: 0, noticeVisible: false, popUpDelaySeconds: 0));
            var notice = notifier.UpdateRegion(5, 0, now: 1, noticeVisible: false, popUpDelaySeconds: 0);
            Assert.NotNull(notice);
            Assert.EndsWith("Everyone can see you now.", notice!.Text);
        }

        [Theory]
        [InlineData(100f, "anyone")]
        [InlineData(80f, "most of")]
        [InlineData(50f, "over half")]
        [InlineData(11f, "everyone around")]
        [InlineData(10f, "Everyone can see")]
        public void OverLimitMessagesFollowTheOfficialBands(float pct, string fragment)
        {
            Assert.Contains(fragment, AvatarComplexityNotifier.OverLimitMessage(pct));
        }
    }
}
