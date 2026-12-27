using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class LoginShortcutTests
{
    [Fact]
    public void ASavedAccountSignsInAtOnce()
    {
        if (CredentialProtector.Protect("made up") is not { } secret)
        {
            return;
        }

        var settings = new ViewerSettings { StartLocation = "home" };
        settings.SavedAccounts.Add(new SavedAccount("Other One", CredentialProtector.Protect("other")));
        settings.SavedAccounts.Add(new SavedAccount("first resident", secret));
        var login = new LoginViewModel(settings);
        LoginRequest? request = null;
        login.ConnectRequested = asked =>
        {
            request = asked;
            return Task.CompletedTask;
        };

        login.SignInTo("First", "Ahern/1/2/3");

        Assert.Equal(new LoginRequest("first resident", "made up", "Ahern/1/2/3"), request);
        Assert.Equal(1, login.SavedAccountIndex);
        Assert.Equal("first resident", login.ShortcutAccount);
        Assert.Equal("home", settings.StartLocation);
    }

    [Fact]
    public void AnAccountOpenInAnotherWindowIsSignedInToOnlyAfterAWarning()
    {
        var requests = new List<string>();
        var login = new LoginViewModel(new ViewerSettings())
        {
            AccountName = "First Last",
            Password = "made up",
            IsOpenElsewhere = static account => SavedAccount.IsSame(account, "first.last"),
            ConnectRequested = request =>
            {
                requests.Add(request.AccountName);
                return Task.CompletedTask;
            },
        };

        login.ConnectCommand.Execute(null);
        Assert.Empty(requests);
        Assert.True(login.HasError);

        // Another account in between: the answer was not about this one
        login.AccountName = "Other One";
        login.ConnectCommand.Execute(null);
        login.AccountName = "First Last";
        login.ConnectCommand.Execute(null);
        Assert.Equal(["Other One"], requests);

        login.ConnectCommand.Execute(null);
        Assert.Equal(["Other One", "First Last"], requests);
    }

    [Fact]
    public void AnAccountWithoutPasswordWaitsForOne()
    {
        var settings = new ViewerSettings();
        settings.SavedAccounts.Add(new SavedAccount("First Last", null));
        var login = new LoginViewModel(settings) { ConnectRequested = _ => throw new InvalidOperationException() };

        login.SignInTo("first.last", null);

        Assert.Equal("First Last", login.AccountName);
        Assert.True(login.HasError);
        Assert.Null(login.ShortcutAccount);
        Assert.False(login.CanMakeShortcut);
    }
}
