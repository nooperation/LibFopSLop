using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class TitleRowPanelTests
    {
        [Theory]
        [InlineData(100, 200, 500, 294.0)]
        [InlineData(900, 200, 600, 394.0)]
        [InlineData(300, 350, 450, null)]
        [InlineData(180, 135, 300, null)]
        [InlineData(60, 350, 450, 94.0)]
        [InlineData(300, 0, 450, 450.0)]
        public void ButtonsGoBelowWhenTheyHideTheTitle(double title, double buttons, double available, double? expected)
        {
            Assert.Equal(expected, TitleRowPanel.TitleBeside(title, buttons, available));
        }
    }
}
