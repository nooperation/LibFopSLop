using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Protocol.Http;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class GiftTests
{
    private static AvatarDisplayName Person(string username, string displayName) => new(Guid.NewGuid(), username, displayName, null);

    [Theory]
    [InlineData("jane.doe")]
    [InlineData("Jane Doe")]
    [InlineData(" JANE DOE ")]
    public void AnAccountNameFindsItsOwner(string typed)
    {
        var jane = Person("jane.doe", "Sunny");
        // Somebody else chose her account name to be shown
        Assert.Same(jane, ResidentNameMatch.Find(typed, [Person("mallory", "Jane Doe"), jane]));
    }

    [Theory]
    [InlineData("nopbot")]
    [InlineData("nopbot resident")]
    [InlineData("Nopbot.Resident")]
    public void ANewerAccountHasNoLastName(string typed)
    {
        var bot = Person("nopbot", "nopbot");
        Assert.Same(bot, ResidentNameMatch.Find(typed, [Person("nopbottom", "Nopbottom"), bot]));
    }

    [Fact]
    public void ANameThatFitsNobodyExactlyNamesNobody()
    {
        Assert.Null(ResidentNameMatch.Find("jan", [Person("jane.doe", "Jane")]));
        Assert.Null(ResidentNameMatch.Find("Sunny", [Person("a", "Sunny"), Person("b", "sunny")]));
        Assert.Equal("a", ResidentNameMatch.Find("sunny", [Person("a", "Sunny"), Person("b", "Sunny Day")])!.Username);
    }

    [Fact]
    public void TheQuestionNamesWhatWhomAndWhatIsLost()
    {
        var plain = InventoryViewModel.GiftQuestion(["Chair", "Lamps (folder)"], ["Ann", "Bob", "Cy"], []);
        Assert.StartsWith("Give this to Ann, Bob and Cy?", plain, StringComparison.Ordinal);
        Assert.Contains($"Chair{Environment.NewLine}Lamps (folder)", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("copy", plain, StringComparison.Ordinal);
        Assert.EndsWith("You cannot copy Ring. It leaves your inventory.", InventoryViewModel.GiftQuestion(["Ring"], ["Ann"], ["Ring"]), StringComparison.Ordinal);
        Assert.EndsWith("You cannot copy 1, 2, 3, 4, 5 and 2 more. They leave your inventory.",
            InventoryViewModel.GiftQuestion(["Rings (folder)"], ["Ann"], ["1", "2", "3", "4", "5", "6", "7"]), StringComparison.Ordinal);
    }
}
