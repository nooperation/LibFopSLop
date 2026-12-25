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
