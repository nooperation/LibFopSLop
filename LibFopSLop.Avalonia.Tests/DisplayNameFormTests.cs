using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class DisplayNameFormTests
{
    [Fact]
    public void MismatchedBoxesAreRejected()
    {
        var check = DisplayNameForm.Check("Boop Beep", "Boop Beeep", "nopbot");
        Assert.Equal(DisplayNameSaveKind.Invalid, check.Kind);
        Assert.Contains("do not match", check.Error);
    }

    [Fact]
    public void UsernameIsAResetAndOtherNamesAreChanges()
    {
        Assert.Equal(DisplayNameSaveKind.Reset, DisplayNameForm.Check("nopbot", "nopbot", "nopbot").Kind);
        Assert.Equal(DisplayNameSaveKind.Change, DisplayNameForm.Check("Boop Beep", "Boop Beep", "nopbot").Kind);
        // The official compare is exact, so a differently-cased username is an ordinary change.
        Assert.Equal(DisplayNameSaveKind.Change, DisplayNameForm.Check("NopBot", "NopBot", "nopbot").Kind);
    }

    [Fact]
    public void LengthCountsCharactersNotBytesOrUtf16Units()
    {
        var thirtyOne = new string('a', 30) + "\U0001F98A";
        Assert.Equal(DisplayNameSaveKind.Change, DisplayNameForm.Check(thirtyOne, thirtyOne, "nopbot").Kind);
        var thirtyTwo = new string('a', 32);
        var check = DisplayNameForm.Check(thirtyTwo, thirtyTwo, "nopbot");
        Assert.Equal(DisplayNameSaveKind.Invalid, check.Kind);
        Assert.Contains("31", check.Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" Boop")]
    [InlineData("Boop\tBeep")]
    public void BlankPaddedOrControlNamesAreRejected(string name)
    {
        Assert.Equal(DisplayNameSaveKind.Invalid, DisplayNameForm.Check(name, name, "nopbot").Kind);
    }

    [Fact]
    public void LockoutHoldsUntilTheNextUpdateTime()
    {
        var now = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
        Assert.False(DisplayNameForm.IsLockedOut(null, now));
        Assert.False(DisplayNameForm.IsLockedOut(now.AddMinutes(-1), now));
        Assert.True(DisplayNameForm.IsLockedOut(now.AddDays(7), now));
        Assert.StartsWith("You cannot change your Display Name until: ", DisplayNameForm.LockoutText(now.AddDays(7)));
    }

    [Fact]
    public void OutcomesUseTheOfficialMessages()
    {
        Assert.StartsWith("Hi Boop Beep!", DisplayNameForm.Describe(new(DisplayNameChangeOutcome.Confirmed), "Boop Beep", null));
        Assert.Contains("try again later", DisplayNameForm.Describe(new(DisplayNameChangeOutcome.Rejected), "x", null));
        Assert.Contains("taken", DisplayNameForm.Describe(new(DisplayNameChangeOutcome.Rejected, 400, "taken"), "x", null));
        Assert.StartsWith("You cannot change", DisplayNameForm.Describe(new(DisplayNameChangeOutcome.Cooldown), "x", DateTimeOffset.UtcNow.AddDays(3)));
    }
}
