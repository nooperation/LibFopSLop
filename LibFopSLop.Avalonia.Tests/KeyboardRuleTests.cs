using System.Text.RegularExpressions;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    /// <summary>What the mouse can do in a window, the keyboard can do too.</summary>
    public sealed partial class KeyboardRuleTests
    {
        [GeneratedRegex(@"<ListBox\b[^>]*\bDoubleTapped=[^>]*>")]
        private static partial Regex OpenedByDoubleClick();

        [GeneratedRegex(@"e\.Source as [\w.:]+\)\?\.FindAncestorOfType<(ListBoxItem|TreeViewItem)>\(\)")]
        private static partial Regex RowAroundSource();

        [GeneratedRegex(@"<Button\b[^>]*Content=""Close""[^>]*>")]
        private static partial Regex CloseButton();

        [GeneratedRegex(@"<(TextBox|NumericUpDown|AutoCompleteBox)\b")]
        private static partial Regex Typing();

        [Fact]
        public void EnterOpensWhatADoubleClickOpens()
        {
            var lists = WindowFiles.All().SelectMany(static file => OpenedByDoubleClick().Matches(File.ReadAllText(file)).Select(match => (File: Path.GetFileName(file), Text: match.Value))).ToArray();
            Assert.InRange(lists.Length, 25, 200);
            // A KeyDown handler is no help: the row takes Enter before it. The folder panel gets its keys on the way down
            Assert.Empty(lists.Where(static list => list.Text.Contains("EnterOpensRow.On", StringComparison.Ordinal) == false
                && list.File != "InventoryFolderPanel.axaml"));
        }

        [Fact]
        public void EnterWhileTypingDoesNotCloseAWindow()
        {
            Assert.Empty(WindowFiles.All().Where(static file =>
            {
                var text = File.ReadAllText(file);
                return Typing().IsMatch(text) && CloseButton().Matches(text).Any(static match => match.Value.Contains("IsDefault", StringComparison.Ordinal));
            }).Select(Path.GetFileName));
        }

        [Fact]
        public void AKeyboardMenuIsForTheRowItself()
        {
            // With the keyboard the source is the row, and without includeSelf a tree gives the folder around it
            var files = WindowFiles.AllCode().ToArray();
            Assert.InRange(files.Length, 100, 1000);
            Assert.Empty(files.Where(static file => RowAroundSource().IsMatch(File.ReadAllText(file))).Select(Path.GetFileName));
        }

        [Theory]
        [InlineData(0x000000u, "black")]
        [InlineData(0xFFFFFFu, "white")]
        [InlineData(0x808080u, "grey")]
        [InlineData(0x202020u, "dark grey")]
        [InlineData(0xFF0000u, "red")]
        [InlineData(0x800000u, "dark red")]
        [InlineData(0xFF8000u, "orange")]
        [InlineData(0x8B4513u, "brown")]
        [InlineData(0xFFFF00u, "yellow")]
        [InlineData(0x00FF00u, "green")]
        [InlineData(0x0000FFu, "blue")]
        [InlineData(0xADD8E6u, "light turquoise")]
        [InlineData(0xFF00FFu, "pink")]
        public void AColourHasAName(uint rgb, string expected)
        {
            Assert.Equal(expected, ColorWords.Of(rgb));
        }
    }
}
