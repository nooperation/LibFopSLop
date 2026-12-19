using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class HudComplexityNotifierTests
    {
        private static readonly HudComplexityLimits Limits = new(MaxRenderCost: 0);

        private static HudComplexityFigures Hud(Guid id, int objects = 10, int textures = 5, int large = 0, long memory = 1_000_000)
            => new(id, 1000, objects, 500, textures, large, memory);

        [Fact]
        public void WarningPriorityFollowsTheOfficialOrder()
        {
            var none = default(HudComplexityFigures);
            Assert.Equal(HudComplexityWarning.Memory, HudComplexityNotifier.WarningType(Hud(Guid.Empty, 2000, 300, 9, 40_000_000), none, Limits));
            Assert.Equal(HudComplexityWarning.Heavy, HudComplexityNotifier.WarningType(Hud(Guid.Empty, 2000, 300, 9), none, Limits));
            Assert.Equal(HudComplexityWarning.Cramped, HudComplexityNotifier.WarningType(Hud(Guid.Empty, 2000, 300), none, Limits));
            Assert.Equal(HudComplexityWarning.Textures, HudComplexityNotifier.WarningType(Hud(Guid.Empty, 2000), none, Limits));
            Assert.Equal(HudComplexityWarning.None, HudComplexityNotifier.WarningType(Hud(Guid.Empty), none, Limits));
            // The cost rule only applies with a non-zero RenderAvatarMaxComplexity.
            Assert.Equal(HudComplexityWarning.Cost, HudComplexityNotifier.WarningType(Hud(Guid.Empty), none, new HudComplexityLimits(1200)));
            // Nothing new relative to what was already reported.
            var reported = Hud(Guid.Empty, 2000);
            Assert.Equal(HudComplexityWarning.None, HudComplexityNotifier.WarningType(reported, reported, Limits));
        }

        [Fact]
        public void TheWorstHudIsReportedOnceThenTheDelayHoldsOthers()
        {
            var notifier = new HudComplexityNotifier();
            var big = Guid.NewGuid();
            var huds = new List<HudComplexityFigures> { Hud(Guid.NewGuid()), Hud(big, objects: 1500) };
            var notice = notifier.Update(huds, Limits, now: 0, noticeVisible: false, popUpDelaySeconds: 300);
            Assert.NotNull(notice);
            Assert.Equal((HudComplexityWarning.Textures, big, 1), (notice!.Level, notice.ObjectId, notice.ListIndex));
            Assert.Equal(1510, notifier.Latest.ObjectsCount);

            // Same object and level: not repeated even while the notice is visible.
            Assert.Null(notifier.Update(huds, Limits, 1, noticeVisible: true, popUpDelaySeconds: 300));
            // A heavier warning on another HUD waits for the 300 s delay once the notice is gone...
            var heavy = Guid.NewGuid();
            huds.Add(Hud(heavy, large: 8));
            Assert.Null(notifier.Update(huds, Limits, 30, noticeVisible: false, popUpDelaySeconds: 300));
            // ...and is shown after it.
            var later = notifier.Update(huds, Limits, 301, noticeVisible: false, popUpDelaySeconds: 300);
            Assert.NotNull(later);
            Assert.Equal(HudComplexityWarning.Heavy, later!.Level);
        }

        [Fact]
        public void TotalsWarnWhenNoSingleHudDoes()
        {
            var notifier = new HudComplexityNotifier();
            var huds = Enumerable.Range(0, 3).Select(_ => Hud(Guid.NewGuid(), textures: 80)).ToList();
            var notice = notifier.Update(huds, Limits, 0, false, 300);
            Assert.NotNull(notice);
            Assert.Equal((HudComplexityWarning.Cramped, Guid.Empty, -1), (notice!.Level, notice.ObjectId, notice.ListIndex));
            Assert.Equal("Your HUD contains too many objects, it is likely to negatively affect your performance.",
                HudComplexityNotifier.NoticeText(notice.Level, "Your HUD"));
        }
    }
}
