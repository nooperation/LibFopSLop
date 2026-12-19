using LibFopSLop.Avalonia.ViewModels;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WindowSizePresetsTests
    {
        [Theory]
        [InlineData("1280 x 720", 1280, 720)]
        [InlineData("1920x1080", 1920, 1080)]
        [InlineData(" 800 , 600 ", 800, 600)]
        [InlineData("1000 x 700 (default)", 0, 0)]
        [InlineData("1280", 0, 0)]
        [InlineData("0 x 720", 0, 0)]
        [InlineData("20000 x 720", 0, 0)]
        [InlineData("", 0, 0)]
        public void ParsesTheUpstreamWidthByHeightForm(string text, int width, int height)
        {
            var parsed = WindowSizePresets.TryParse(text, out var parsedWidth, out var parsedHeight);

            Assert.Equal(width != 0, parsed);
            Assert.Equal(width, parsedWidth);
            Assert.Equal(height, parsedHeight);
        }

        [Fact]
        public void TheCurrentSizeIsListedFirstUnlessItIsAPreset()
        {
            var (presetItems, preset) = WindowSizePresets.ForCurrent(1280, 720);
            Assert.Same(WindowSizePresets.Standard, presetItems);
            Assert.Equal("1280 x 720 (16:9 HDTV)", preset.Label);

            var (items, current) = WindowSizePresets.ForCurrent(1366, 705);
            Assert.Equal(WindowSizePresets.Standard.Count + 1, items.Count);
            Assert.Same(current, items[0]);
            Assert.Equal("1366 x 705", current.Label);
            Assert.Equal("1366 x 705", current.Value);
        }
    }
}
