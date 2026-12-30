using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SavedAccountTests
{
    [Theory]
    [InlineData("First Last", "first.last", true)]
    [InlineData("someone", "Someone Resident", true)]
    [InlineData("someone", "someone.resident", true)]
    [InlineData("First Last", "First Lasts", false)]
    [InlineData("someone", "someoneresident", false)]
    public void SpellingsOfOneAccountAreTheSame(string first, string second, bool same)
    {
        Assert.Equal(same, SavedAccount.IsSame(first, second));
    }

    [Fact]
    public void ChoosingAnAccountFillsInItsNameAndPassword()
    {
        var settings = new ViewerSettings { AccountName = "First Last" };
        settings.SavedAccounts.Add(new SavedAccount("First Last", null));
        settings.SavedAccounts.Add(new SavedAccount("Other Person", CredentialProtector.Protect("made up")));
        var login = new LoginViewModel(settings);

        Assert.Equal((0, "First Last", string.Empty), (login.SavedAccountIndex, login.AccountName, login.Password));
        login.SavedAccountIndex = 1;
        Assert.Equal("Other Person", login.AccountName);
        Assert.Equal(CredentialProtector.IsAvailable ? "made up" : string.Empty, login.Password);
        login.SavedAccountIndex = 0;
        Assert.Equal(("First Last", string.Empty, false), (login.AccountName, login.Password, login.RememberPassword));
    }

    [Fact]
    public void TypingAPasswordAgainStartsWithoutTheKeptOne()
    {
        var settings = new ViewerSettings { AccountName = "First Last" };
        settings.SavedAccounts.Add(new SavedAccount("First Last", null));
        settings.SavedAccounts.Add(new SavedAccount("Other Person", CredentialProtector.Protect("made up")));
        var login = new LoginViewModel(settings) { SavedAccountIndex = 1 };

        Assert.False(login.HasPasswordOf("First Last"));
        Assert.Equal(CredentialProtector.IsAvailable, login.HasPasswordOf("other.person"));
        login.BeginTyping("Other Person");

        Assert.Equal(("Other Person", string.Empty, 1), (login.AccountName, login.Password, login.SavedAccountIndex));
    }

    [Theory]
    [InlineData("key", true)]
    [InlineData("presence", false)]
    public async Task OnlyARefusedPasswordIsToldApart(string reason, bool expected)
    {
        var login = new LoginViewModel(new ViewerSettings()) { AccountName = "First Last", Password = "made up" };
        login.IsOpenElsewhere = static _ => false;
        login.ConnectRequested = _ => throw new GridException(GridErrorCode.LoginRejected) { LoginReason = reason, ServerMessage = "No." };

        login.ConnectCommand.Execute(null);
        await Task.Yield();

        Assert.Equal((true, expected), (login.HasError, login.IsWrongPassword));
        login.Password = "another";
        Assert.False(login.IsWrongPassword);
    }

    [Fact]
    public void ForgettingAnAccountEmptiesTheForm()
    {
        var settings = new ViewerSettings { AccountName = "First Last" };
        settings.SavedAccounts.Add(new SavedAccount("First Last", null));
        settings.SavedAccounts.Add(new SavedAccount("Other Person", null));
        var login = new LoginViewModel(settings);
        login.ForgetAccountRequested = name => settings.SavedAccounts.RemoveAll(account => account.Name == name);

        login.ForgetSavedAccount();

        Assert.Equal(["Other Person"], login.SavedAccounts);
        Assert.Equal((string.Empty, -1), (login.AccountName, login.SavedAccountIndex));
    }
}
