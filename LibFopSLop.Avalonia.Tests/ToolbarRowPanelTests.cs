using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ToolbarRowPanelTests
    {
        // region (stretch, min 100), chips (drop 3), balance, mail, music (drop 2), voice, sound (drop 1)
        private static readonly double[] Desired = [300, 200, 80, 60, 250, 300, 180];
        private static readonly int[] Priorities = [0, 3, 0, 0, 2, 0, 1];

        private static (bool[] Shown, double[] Widths) Fit(double available, double[]? desired = null)
        {
            desired ??= Desired;
            var shown = new bool[desired.Length];
            var widths = new double[desired.Length];
            ToolbarRowPanel.Fit(desired, Priorities, 0, 100, 10, available, shown, widths);
            return (shown, widths);
        }

        [Fact]
        public void EverythingShowsAtFullWidthWhenItFits()
        {
            var (shown, widths) = Fit(1500);
            Assert.All(shown, Assert.True);
            Assert.Equal(Desired, widths);
        }

        [Fact]
        public void TheStretchChildShrinksBeforeAnythingDrops()
        {
            // 1370 + 60 spacing = 1430 at full width; 1330 leaves the region 200.
            var (shown, widths) = Fit(1330);
            Assert.All(shown, Assert.True);
            Assert.Equal(200, widths[0]);
        }

        [Fact]
        public void ChildrenDropInPriorityOrderAndTheRegionTakesWhatIsLeft()
        {
            // Region at its minimum: 1170 + 60 = 1230. At 1100 the chips (priority 3) go and the region regrows.
            var (shown, widths) = Fit(1100);
            Assert.False(shown[1]);
            Assert.True(shown[4] && shown[6]);
            Assert.Equal(1100 - (80 + 60 + 250 + 300 + 180) - (5 * 10), widths[0]);
            Assert.Equal(0, widths[1]);

            (shown, _) = Fit(800);
            Assert.False(shown[1] || shown[4]);
            Assert.True(shown[6]);

            (shown, widths) = Fit(500);
            Assert.False(shown[1] || shown[4] || shown[6]);
            Assert.True(shown[0] && shown[2] && shown[3] && shown[5]);
            Assert.Equal(100, widths[0]); // nothing more can drop: the row clips with the region at its minimum
        }

        [Fact]
        public void CollapsedChildrenTakeNoSpacing()
        {
            var desired = (double[])Desired.Clone();
            desired[5] = 0; // voice hidden
            var (shown, widths) = Fit(1120, desired);
            Assert.False(shown[5]);
            Assert.All(new[] { 1, 4, 6 }, index => Assert.True(shown[index]));
            Assert.Equal(1120 - (200 + 80 + 60 + 250 + 180) - (5 * 10), widths[0]);
        }
    }
}
