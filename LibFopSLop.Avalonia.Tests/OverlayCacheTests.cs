using Avalonia.Controls;
using Avalonia.Layout;

namespace LibFopSLop.Avalonia.Tests
{
    public class OverlayCacheTests
    {
        [Fact]
        public void SmallControlsOverTheWorldKeepAPicture()
        {
            Assert.True(MainWindow.IsCacheableOverlay(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
            }));
        }

        [Fact]
        public void ACoverOverTheWholeViewDoesNot()
        {
            Assert.False(MainWindow.IsCacheableOverlay(new Border()));
            Assert.False(MainWindow.IsCacheableOverlay(new Border { HorizontalAlignment = HorizontalAlignment.Left }));
        }

        [Fact]
        public void TipsThatFollowThePointerAndFadingChatLinesDoNot()
        {
            Assert.False(MainWindow.IsCacheableOverlay(new Canvas
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            }));
            Assert.False(MainWindow.IsCacheableOverlay(new ItemsControl
            {
                Name = "WorldChatLineView",
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
            }));
        }
    }
}
