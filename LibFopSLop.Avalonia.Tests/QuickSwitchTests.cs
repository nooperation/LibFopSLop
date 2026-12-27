using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class QuickSwitchTests
    {
        [Fact]
        public void Score_RanksWholeNamePrefixWordInsideInitialsThenGaps()
        {
            var ranked = new[]
            {
                QuickMatch.Score("mute", "Mute"),
                QuickMatch.Score("mute", "Mute list"),
                QuickMatch.Score("list", "Mute list"),
                QuickMatch.Score("ute", "Mute list"),
                QuickMatch.Score("ml", "Mute list"),
                QuickMatch.Score("mls", "Mute list"),
                QuickMatch.Score("zz", "Mute list"),
            };

            Assert.Equal(ranked.OrderByDescending(score => score), ranked);
            Assert.Equal(0, ranked[^1]);
            Assert.Equal(ranked.Length, ranked.Distinct().Count());
        }

        [Fact]
        public void Score_FindsALaterWordStart()
        {
            // "in" is inside "Bing" first and starts "inn" later
            Assert.True(QuickMatch.Score("in", "Bing inn") > QuickMatch.Score("in", "Bing bong"));
        }

        [Fact]
        public void MoreIsLookedForFromTwoLettersOn_AndComesAfterWhatIsListed()
        {
            var asked = new List<string>();
            var model = new QuickSwitchViewModel(
                [new QuickSwitchEntry("Hats and more", "Group chat", () => { })],
                typed =>
                {
                    asked.Add(typed);
                    return [new QuickSwitchEntry("Hat", "Object, show in inventory", () => { }, -250)];
                });

            model.Query = "h";
            Assert.Equal(["Hats and more"], model.Results.Select(entry => entry.Name));
            model.Query = "hat ";
            Assert.Equal(["Hats and more", "Hat"], model.Results.Select(entry => entry.Name));
            Assert.Equal(["hat"], asked);
        }

        [Fact]
        public void AnotherNameFinds_AndSaysSo_ButARealNameComesFirst()
        {
            var model = new QuickSwitchViewModel(
            [
                new QuickSwitchEntry("Do Not Disturb", "Avatar menu", () => { }, OtherNames: CommandWords.For("Do Not Disturb")),
                new QuickSwitchEntry("Busy Bee", "Friend", () => { }),
            ]);

            model.Query = "busy";
            Assert.Equal(["Busy Bee, Friend", "Do Not Disturb, busy · Avatar menu"], model.Results.Select(entry => entry.AccessibleName));
            model.Query = "disturb";
            Assert.Equal(["Do Not Disturb, Avatar menu"], model.Results.Select(entry => entry.AccessibleName));
            model.Query = "usy"; // only the start of a word counts in another name
            Assert.Equal(["Busy Bee"], model.Results.Select(entry => entry.Name));
        }

        [Fact]
        public void TheSearchElsewhereStandsLast_FromTwoLettersOn()
        {
            var many = Enumerable.Range(0, 20).Select(number => new QuickSwitchEntry($"Hat {number}", "Friend", () => { })).ToList();
            var model = new QuickSwitchViewModel(many, lookElsewhere: typed => new QuickSwitchEntry($"Look for {typed}", "Settings", () => { }));

            Assert.Empty(model.Results);
            model.Query = "h";
            Assert.DoesNotContain(model.Results, entry => entry.Kind == "Settings");
            model.Query = "ha";
            Assert.Equal(12, model.Results.Count);
            Assert.Equal("Look for ha", model.Results[^1].Name);
            model.Query = "zzz";
            Assert.Equal("Look for zzz", model.Selected?.Name);
        }

        [Fact]
        public void EveryOtherNameBelongsToACommandOfTheMenu()
        {
            var headers = System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(FindMainWindow()), "(?:<MenuItem[^>]*? Header|AutomationProperties.Name)=\"([^\"]*)\"")
                .Select(match => match.Groups[1].Value.Replace("_", string.Empty, StringComparison.Ordinal).TrimEnd('…'))
                .ToHashSet(StringComparer.Ordinal);
            Assert.All(CommandWords.ByCommand.Keys, command => Assert.Contains(command, headers));
        }

        private static string FindMainWindow()
        {
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                var path = Path.Combine(directory.FullName, "LibFopSLop.Avalonia", "MainWindow.axaml");
                if (File.Exists(path))
                {
                    return path;
                }
            }

            throw new FileNotFoundException("MainWindow.axaml");
        }

        [Fact]
        public void EmptyQuery_ListsBoostedEntriesOnly_AndSelectionWraps()
        {
            var opened = string.Empty;
            var model = new QuickSwitchViewModel(
            [
                new QuickSwitchEntry("Exit", "File menu", () => opened = "exit"),
                new QuickSwitchEntry("Nearby", "Open conversation", () => opened = "nearby", 50),
                new QuickSwitchEntry("Some Friend", "2 unread", () => opened = "friend", 100),
            ]);

            Assert.Equal(["Some Friend", "Nearby"], model.Results.Select(entry => entry.Name));
            model.MoveSelection(-1);
            Assert.Equal("Nearby", model.Selected?.Name);

            model.Query = "ex";
            model.Selected?.Open();
            Assert.Equal("exit", opened);

            model.Query = "nothing at all";
            Assert.Null(model.Selected);
            model.MoveSelection(1);
        }
    }
}
