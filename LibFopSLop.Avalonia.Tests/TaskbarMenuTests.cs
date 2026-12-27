using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class TaskbarMenuTests
{
    [Fact]
    public void OnlyAccountsAClickCanSignInToAreInTheMenu()
    {
        SavedAccount[] saved = [new("First Last", "kept"), new("No Password", null), new("Odd\"Name", "kept"), new("other resident", "kept")];

        Assert.Equal(["First Last", "other resident"], TaskbarMenu.AccountsOf(saved));
    }

    [Fact]
    public void ALongListIsCutShort()
    {
        var saved = Enumerable.Range(0, 30).Select(static number => new SavedAccount($"Account{number} Resident", "kept"));

        Assert.Equal(TaskbarMenu.MostAccounts, TaskbarMenu.AccountsOf(saved).Count);
    }

    [Fact]
    public async Task AnotherViewerIsBroughtToTheFrontOnlyWhileItIsSignedIn()
    {
        if (OperatingSystem.IsWindows() == false)
        {
            return;
        }

        var account = $"Test{Guid.NewGuid():N}";
        Assert.False(SignedInAccount.BringToFront(account));

        var asked = new SemaphoreSlim(0);
        using (new SignedInAccount($"{account} Resident", () => asked.Release()))
        {
            Assert.False(SignedInAccount.BringToFront("Somebody Else"));
            Assert.True(SignedInAccount.BringToFront(account.ToUpperInvariant()));
            Assert.True(await asked.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.True(SignedInAccount.BringToFront(account));
            Assert.True(await asked.WaitAsync(TimeSpan.FromSeconds(10)));
        }

        Assert.False(SignedInAccount.BringToFront(account));
    }

    [Fact]
    public void TheNameOfTheMarkDoesNotTellTheAccount()
    {
        if (OperatingSystem.IsWindows() == false)
        {
            return;
        }

        Assert.DoesNotContain("first", SignedInAccount.NameFor("First Last"), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(SignedInAccount.NameFor("First Last"), SignedInAccount.NameFor("first.last"));
    }
}
