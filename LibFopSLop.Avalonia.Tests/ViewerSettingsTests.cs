using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ViewerSettingsTests
{
    [Fact]
    public void ScaleIsClamped()
    {
        Assert.Equal(1.0, new ViewerSettings().EffectiveUiScale);
        Assert.Equal(2.5, new ViewerSettings { UiScale = 9 }.EffectiveUiScale);
        Assert.Equal(0.8, new ViewerSettings { UiScale = 0.1 }.EffectiveUiScale);
    }

    [Fact]
    public void ChatLogDirectoryFallsBackToTheAccountFolder()
    {
        var settings = new ViewerSettings { PathAccountName = "Test User" };
        Assert.EndsWith(
            Path.Combine("viewer", "test.user", "logs"),
            settings.ResolvedChatLogDirectory,
            StringComparison.OrdinalIgnoreCase);
        settings.ChatLogDirectory = @"C:\custom\logs";
        Assert.Equal(@"C:\custom\logs", settings.ResolvedChatLogDirectory);
    }

    [Fact]
    public void AccountFolderUsesFirstDotLastUnderViewer()
    {
        Assert.Equal("first.last", ViewerPaths.AccountFolderName("First Last"));
        Assert.Equal("first.last", ViewerPaths.AccountFolderName("  FIRST   LAST  "));
        Assert.EndsWith(Path.Combine("LibFopSLop", "viewer", "first.last"), ViewerPaths.AccountDirectory("First Last"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DefaultsAreAccessible()
    {
        var settings = new ViewerSettings();
        Assert.True(settings.AnnounceChat);
        Assert.True(settings.AnnounceInstantMessages);
        Assert.True(settings.AnnounceSystemMessages);
        Assert.True(settings.ShowTimestamps);
        Assert.True(settings.AutoScrollTranscript);
        Assert.False(settings.AnnounceOnlyWhenUnfocused);
    }

    [Fact]
    public void PasswordProtectionIsUnavailableOffWindowsAndNeverStoresPlaintext()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Null(CredentialProtector.Protect("secret"));
            return;
        }

        var protectedValue = CredentialProtector.Protect("secret");
        Assert.NotNull(protectedValue);
        Assert.DoesNotContain("secret", protectedValue, StringComparison.Ordinal);
        Assert.Equal("secret", CredentialProtector.Unprotect(protectedValue));
    }
}
