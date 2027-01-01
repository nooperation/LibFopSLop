using System.Text.RegularExpressions;
using Avalonia.Media;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ReadableColorsTests
    {
        public static TheoryData<string> Themes => ["Light", "Dark", "HighContrast", "Custom"];

        private static ViewerColorPalette Palette(string theme) => theme switch
        {
            "Light" => ViewerColorPalette.CreateLight(),
            "Dark" => ViewerColorPalette.CreateDark(),
            "HighContrast" => ViewerColorPalette.CreateHighContrast(),
            _ => ViewerColorPalette.CreateCustom(),
        };

        [Fact]
        public void TheContrastIsTheOneOfWcag()
        {
            Assert.Equal(21, ReadableColors.Contrast(Colors.White, Colors.Black), 3);
            Assert.Equal(1, ReadableColors.Contrast(Colors.Red, Colors.Red), 3);
            Assert.Equal(4.48, ReadableColors.Contrast(Color.Parse("#777777"), Colors.White), 2);
            Assert.Equal(Color.Parse("#808080"), ReadableColors.Over(Color.Parse("#80FFFFFF"), Colors.Black));
        }

        [Fact]
        public void WhatCanBeReadStaysAsItIs()
        {
            Assert.Equal(Colors.Navy, ReadableColors.Readable(Colors.Navy, Colors.White));
            Assert.Equal(Colors.Black, ReadableColors.On(Colors.Yellow));
            Assert.Equal(Colors.White, ReadableColors.On(Colors.Navy));
            var selection = Color.Parse("#EEEEEE");
            Assert.Equal(selection, ReadableColors.Behind(selection, Colors.White, [Colors.Black]));
        }

        [Fact]
        public void ASeeThroughColourCountsAsItLooks()
        {
            var faint = Color.Parse("#33000080");
            Assert.Equal(ReadableColors.Over(faint, Colors.White), ReadableColors.Behind(faint, Colors.White, [Colors.Black]));
            Assert.True(ReadableColors.Contrast(ReadableColors.Readable(faint, Colors.White), Colors.White) >= ReadableColors.ForText);
        }

        [Fact]
        public void ASelectionDoesNotVanishForATextThatCannotBeReadAnyway()
        {
            var selection = Color.Parse("#CCDDEE");
            Assert.Equal(selection, ReadableColors.Behind(selection, Colors.White, [Colors.Black, Color.Parse("#DDDDDD")]));
        }

        [Fact]
        public void NoWindowPutsWhiteOnAColourOfTheTheme()
        {
            var background = new Regex("""Background="\{DynamicResource Viewer(Accent|SuccessForeground)\}"(?:(?!Background=|Foreground=).)*?Foreground="(?!\{)""", RegexOptions.Singleline);
            Assert.Empty(WindowFiles.All().Where(file => background.IsMatch(File.ReadAllText(file))).Select(Path.GetFileName));
        }

        [Theory]
        [InlineData("#3D7DD8")]
        [InlineData("#C0611F")]
        [InlineData("#B08A00")]
        public void WhiteLettersCanBeReadOnATile(string color)
        {
            var tile = Assert.IsAssignableFrom<ISolidColorBrush>(ReadableColors.Tile(color));
            Assert.True(ReadableColors.Contrast(Colors.White, tile.Color) >= ReadableColors.ForText);
        }

        [Theory]
        [MemberData(nameof(Themes))]
        public void TextCanBeReadOnEverySurfaceOfTheTheme(string theme)
        {
            var palette = Palette(theme);
            var surfaces = new[] { palette.WindowBackground, palette.PanelBackground, palette.CardBackground, palette.ChatBackground, palette.MenuBackground, palette.ControlBackground, palette.ControlHoverBackground, palette.DangerBackground, ViewerThemeManager.SelectionOf(palette), ViewerThemeManager.UnderTexts(palette.UnreadBackground, palette) };
            foreach (var text in new[] { palette.Foreground, palette.MutedForeground, palette.Accent, palette.ErrorForeground })
            {
                Assert.All(surfaces, surface => AssertReadable(text, surface));
            }

            AssertReadable(palette.WarningForeground, palette.PanelBackground);
            AssertReadable(palette.SuccessForeground, palette.PanelBackground);
        }

        [Theory]
        [MemberData(nameof(Themes))]
        public void WhatIsOnAColourCanBeReadToo(string theme)
        {
            var palette = Palette(theme);
            AssertReadable(ViewerThemeManager.On(palette.Accent), palette.Accent);
            AssertReadable(ViewerThemeManager.On(palette.SuccessForeground), palette.SuccessForeground);
            AssertReadable(ViewerThemeManager.ReadableIn(palette.ChatLinkQuery, null, palette), palette.ChatBackground);
            AssertReadable(ViewerThemeManager.ReadableIn(palette.ChatMention, palette.ChatSelfMentionBackground, palette), Behind(palette.ChatSelfMentionBackground));
            AssertReadable(ViewerThemeManager.ReadableIn(palette.ChatMessageText, palette.ChatAlertBackground, palette), Behind(palette.ChatAlertBackground));
            Assert.True(ReadableColors.Contrast(Color.Parse(ViewerThemeManager.EdgeOf(palette)!), Color.Parse(palette.ControlBackground!)) >= ReadableColors.ForEdges);

            string Behind(string? color) => PaletteColor.Format(ReadableColors.Over(Color.Parse(color!), Color.Parse(palette.ChatBackground!)));
        }

        private static void AssertReadable(string? text, string? background)
        {
            var contrast = ReadableColors.Contrast(Color.Parse(text!), Color.Parse(background!));
            Assert.True(contrast >= ReadableColors.ForText, $"{text} on {background}: {contrast:0.00}");
        }
    }
}
