using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia.Controls;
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

        /// <summary>Who speaks to the computer says what stands on a button, and who hears it has to find it with somebody who sees it.</summary>
        [Fact]
        public void TheSpokenNameHasTheWordsThatAreShown()
        {
            string[] labelled = ["Button", "CheckBox", "ToggleButton", "RadioButton", "TabItem", "HyperlinkButton"];
            static string Plain(string text) => string.Join(' ', new string([.. text.ToLowerInvariant().Where(static letter => char.IsLetterOrDigit(letter) || letter == ' ')]).Split(' ', StringSplitOptions.RemoveEmptyEntries));
            var wrong = WindowFiles.All().SelectMany(file => XDocument.Load(file).Descendants()
                .Where(element => labelled.Contains(element.Name.LocalName))
                .Select(static element => (
                    Shown: element.Attribute("Content")?.Value ?? element.Attribute("Header")?.Value ?? string.Empty,
                    Spoken: element.Attribute("AutomationProperties.Name")?.Value))
                // One or two signs, such as + or Aa, are a picture
                .Where(static pair => pair.Spoken is not null && pair.Spoken.StartsWith('{') == false && pair.Shown.StartsWith('{') == false && Plain(pair.Shown).Length > 2)
                .Where(static pair => Plain(pair.Spoken!).Contains(Plain(pair.Shown), StringComparison.Ordinal) == false)
                .Select(pair => $"{Path.GetFileName(file)}: {pair.Shown} | {pair.Spoken}"));
            Assert.Empty(wrong);
        }

        [Theory]
        [InlineData(0, 1, 2)]
        [InlineData(2, 1, 0)]
        [InlineData(0, -1, 2)]
        public void TheNextTabIsOneThatCanBeUsed(int current, int step, int expected)
        {
            Assert.Equal(expected, NextTab.After([true, false, true], current, step));
            Assert.Equal(-1, NextTab.After([true, false], 0, step));
        }

        [Theory]
        [InlineData(5, true, false, true)]
        [InlineData(31, true, false, false)]
        [InlineData(1, false, true, true)]
        [InlineData(3, false, true, false)]
        [InlineData(1, false, false, false)]
        public void OnlyWhoWritesOrWalksIsNotInterrupted(int seconds, bool isInText, bool isInWorld, bool expected)
        {
            Assert.Equal(expected, Interruption.IsInterrupting(TimeSpan.FromSeconds(seconds), isInText, isInWorld));
        }

        /// <summary>Changes of status lines are told through a part of Avalonia that is not public; a new version may have renamed it.</summary>
        [Fact]
        public void StatusLinesCanBeMadeKnownToScreenReaders()
        {
            Assert.True(LiveRegions.IsPossible);
        }

        /// <summary>A text of runs never changes its text, and is not announced.</summary>
        [Fact]
        public void StatusLinesAreNotMadeOfRuns()
        {
            var silent = WindowFiles.All().SelectMany(static file => XDocument.Load(file).Descendants()
                .Where(static element => element.Name.LocalName == "TextBlock" && element.Attribute("AutomationProperties.LiveSetting") is not null
                    && element.Elements().Any(static part => part.Name.LocalName is "Run" or "TextBlock.Inlines"))
                .Select(_ => Path.GetFileName(file)));
            Assert.Empty(silent);
        }

        [Theory]
        [InlineData(0, "Nothing found")]
        [InlineData(1, "1 found")]
        public void AFilterSaysHowMuchItFound(int count, string expected)
        {
            Assert.Equal(expected, SayAside.Found(count));
        }

        /// <summary>Without one Windows and a screen reader call it "Window".</summary>
        [Fact]
        public void EveryWindowHasATitle()
        {
            var untitled = WindowFiles.All()
                .Where(static file => XDocument.Load(file).Root is { } root && root.Name.LocalName == "Window" && root.Attribute("Title") is null)
                .Where(static file => File.ReadAllText(file + ".cs").Contains(" Title = ", StringComparison.Ordinal) == false)
                .Select(Path.GetFileName);
            Assert.Empty(untitled);
        }

        /// <summary>A name made of parts easily says a word twice, which only who listens notices.</summary>
        [Fact]
        public void NoNameSaysAWordTwice()
        {
            string[] spoken = ["Name", "AutomationProperties.Name", "AutomationProperties.HelpText", "Content", "Header", "Text", "Title", "ToolTip.Tip"];
            var wrong = WindowFiles.All().SelectMany(file => XDocument.Load(file).Descendants().Attributes()
                .Where(attribute => spoken.Contains(attribute.Name.LocalName) && attribute.Value.StartsWith('{') == false)
                .Where(static attribute => System.Text.RegularExpressions.Regex.IsMatch(attribute.Value, @"\b(\w+) \1\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                .Select(attribute => $"{Path.GetFileName(file)}: {attribute.Value}"));
            Assert.Empty(wrong);
        }

        [Fact]
        public void TheTextOfAQuestionIsJoinedWithoutGaps()
        {
            Assert.Equal("Delete it? It goes for good.", SpokenQuestion.Join(["Delete it?", null, " ", "It goes for good. "]));
        }

        /// <summary>Tab goes through a grid in the order of the file.</summary>
        [Fact]
        public void GridsAreWrittenInTheOrderTheyAreRead()
        {
            string[] stops = ["Button", "TextBox", "ListBox", "CheckBox", "ComboBox", "Slider", "TabControl", "TreeView", "NumericUpDown", "ToggleButton", "RadioButton"];
            static int Number(XElement element, string name) => int.TryParse(element.Attribute(name)?.Value, out var number) ? number : 0;
            var wrong = WindowFiles.All().SelectMany(file => XDocument.Load(file).Descendants()
                .Where(static element => element.Name.LocalName == "Grid")
                .Select(grid => grid.Elements()
                    .Where(child => child.Name.LocalName.Contains('.') == false && child.DescendantsAndSelf().Any(part => stops.Contains(part.Name.LocalName)))
                    .Select(static child => (Row: Number(child, "Grid.Row"), Column: Number(child, "Grid.Column")))
                    .ToArray())
                .Where(static places => places.SequenceEqual(places.Order()) == false)
                .Select(places => $"{Path.GetFileName(file)}: {string.Join(' ', places)}"));
            // The find bar of the editor: first what to look for, then what to put there, then its buttons
            Assert.DoesNotContain(wrong, static text => text.StartsWith("EditorWindow", StringComparison.Ordinal) == false);
        }

        [Theory]
        [InlineData(new[] { Dock.Top, Dock.Bottom, Dock.Top }, new[] { 0, 2, 1 })]
        [InlineData(new[] { Dock.Bottom, Dock.Bottom, Dock.Left }, new[] { 2, 1, 0 })]
        [InlineData(new[] { Dock.Right, Dock.Left, Dock.Left }, new[] { 1, 2, 0 })]
        [InlineData(new[] { Dock.Top, Dock.Left }, new[] { 0, 1 })]
        [InlineData(new[] { Dock.Bottom }, new[] { 0 })]
        public void TabGoesThroughADockPanelAsItIsRead(Dock[] docks, int[] expected)
        {
            Assert.Equal(expected, DockTabOrder.Order(docks));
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
