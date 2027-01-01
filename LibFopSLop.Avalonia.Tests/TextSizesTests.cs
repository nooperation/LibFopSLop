using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Layout;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed partial class TextSizesTests
    {
        [GeneratedRegex(@"FontSize=""[\d.]+""|Property=""FontSize"" Value=""[\d.]+""")]
        private static partial Regex FixedSize();

        [GeneratedRegex(@"\{DynamicResource Text(?<size>\d+)\}")]
        private static partial Regex NamedSize();

        [GeneratedRegex(@"<TextBlock\b[^>]*>")]
        private static partial Regex Text();

        [Theory]
        [InlineData(100, 1)]
        [InlineData(150, 1.5)]
        [InlineData(225, 2.25)]
        [InlineData(20, 1)]
        [InlineData(900, 1)]
        [InlineData("150", 1)]
        [InlineData(null, 1)]
        public void WindowsSaysItInPercent(object? percent, double size) => Assert.Equal(size, TextSizes.FromPercent(percent));

        [Fact]
        public void EverySizeIsAResource()
        {
            var resources = new ResourceDictionary();
            TextSizes.Fill(resources, 1.5);

            Assert.Equal(18d, resources["Text12"]);
            Assert.Equal(60d, resources["Text40"]);
            Assert.Equal(21d, resources["ControlContentThemeFontSize"]);
            Assert.All(TextSizes.All, size => Assert.True(resources.ContainsKey($"Text{size}")));
        }

        [Fact]
        public void TheSizeIsTheOneOfWindowsUntilOneIsChosen()
        {
            var settings = new ViewerSettings();
            Assert.Equal(TextSizes.OfWindows, settings.EffectiveUiScale);

            settings.UiScale = 1.5;
            Assert.Equal(1.5, settings.EffectiveUiScale);

            settings.UiScale = 9;
            Assert.Equal(2.5, settings.EffectiveUiScale);
        }

        /// <summary>A number would stay small for somebody who needs large text. Only the letter in a round picture of fixed size may have one.</summary>
        [Fact]
        public void NoWindowHasATextSizeOfItsOwn()
        {
            var wrong = new List<string>();
            foreach (var file in WindowFiles.All())
            {
                var content = File.ReadAllText(file);
                var withoutInitials = Text().Replace(content, static text => text.Value.Contains("{Binding Initial}", StringComparison.Ordinal) ? "" : text.Value);
                wrong.AddRange(FixedSize().Matches(withoutInitials).Select(match => $"{Path.GetFileName(file)}: {match.Value}"));
                wrong.AddRange(NamedSize().Matches(content)
                    .Where(static match => TextSizes.All.Contains(int.Parse(match.Groups["size"].Value)) == false)
                    .Select(match => $"{Path.GetFileName(file)}: {match.Value} does not exist"));
            }

            Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
        }

        [Fact]
        public void WhatHasAFixedSizeGrowsWithTheTextAndBack()
        {
            var grid = new Grid { Width = 300, ColumnDefinitions = new ColumnDefinitions("Auto,170,*"), RowDefinitions = new RowDefinitions("28") };

            RoomForText.Fit(grid, 2);
            Assert.Equal(600, grid.Width);
            Assert.Equal(["Auto", "340", "1*"], grid.ColumnDefinitions.Select(static column => column.Width.ToString()));
            Assert.Equal(56, grid.RowDefinitions[0].Height.Value);

            RoomForText.Fit(grid, 1.5);
            Assert.Equal(450, grid.Width);

            RoomForText.Fit(grid, 1);
            Assert.Equal(300, grid.Width);
            Assert.Equal(170, grid.ColumnDefinitions[1].Width.Value);
        }

        [Fact]
        public void PicturesAndMovedColumnsKeepTheirs()
        {
            var swatch = new Border { Width = 16, Height = 16 };
            RoomForText.Fit(swatch, 2);
            Assert.Equal(16, swatch.Width);

            var split = new Grid { ColumnDefinitions = new ColumnDefinitions("200,5,*"), Children = { new GridSplitter() } };
            RoomForText.Fit(split, 2);
            Assert.Equal(200, split.ColumnDefinitions[0].Width.Value);

            var unset = new Button();
            RoomForText.Fit(unset, 2);
            Assert.False(unset.IsSet(Layoutable.WidthProperty));
        }

        [Theory]
        [InlineData(270, 1, 1180, 270)]
        [InlineData(270, 1.25, 1920, 337.5)]
        [InlineData(270, 2, 1180, 354)]
        [InlineData(270, 2, 760, 270)]
        public void TheSidePanelsGrowButLeaveTheMiddleItsRoom(double usual, double text, double window, double expected) =>
            Assert.Equal(expected, MainWindow.UsualWidth(usual, text, window), 3);
    }
}
