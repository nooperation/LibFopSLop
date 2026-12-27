using System.Reflection;
using System.Text.Json;
using Avalonia.Media;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ViewerSettingsTests
{
    [Fact]
    public void ATestWithoutItsFileDoesNotReadTheUsualSettings()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var former = Path.Combine(directory.FullName, "former.json");
            var usual = Path.Combine(directory.FullName, "usual.json");
            var test = Path.Combine(directory.FullName, "test.json");
            File.WriteAllText(former, "{}");
            Assert.Null(ViewerSettings.FindFile(test, usual, former));
            Assert.Equal(former, ViewerSettings.FindFile(usual, usual, former));
            File.WriteAllText(usual, "{}");
            Assert.Null(ViewerSettings.FindFile(test, usual, former));
            Assert.Equal(usual, ViewerSettings.FindFile(usual, usual, former));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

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
        Assert.Equal(3000, settings.NetworkBandwidthKbps);
    }

    [Fact]
    public void EnvironmentTimeDefaultsToEstateClockAndRoundTrips()
    {
        Assert.Equal(0, new ViewerSettings().WorldEnvironmentTime);

        var settings = new ViewerSettings { WorldEnvironmentTime = 3 };
        var json = JsonSerializer.Serialize(settings);
        Assert.Contains("\"WorldEnvironmentTime\":3", json, StringComparison.Ordinal);
        Assert.Equal(3, JsonSerializer.Deserialize<ViewerSettings>(json)!.WorldEnvironmentTime);
    }

    [Fact]
    public void AvatarImpostorsDefaultOnAndRespectAnOlderSettingsFile()
    {
        Assert.True(new ViewerSettings().WorldAvatarImpostors);
        // A settings file written before the preference existed must keep the new default.
        Assert.True(JsonSerializer.Deserialize<ViewerSettings>("{}")!.WorldAvatarImpostors);

        var json = JsonSerializer.Serialize(new ViewerSettings { WorldAvatarImpostors = false });
        Assert.False(JsonSerializer.Deserialize<ViewerSettings>(json)!.WorldAvatarImpostors);
    }

    [Fact]
    public void TonemapIsOnByDefaultAndRoundTrips()
    {
        // RenderHDREnabled defaults to on (updated from the old off default).
        Assert.True(new ViewerSettings().WorldTonemap);
        Assert.True(JsonSerializer.Deserialize<ViewerSettings>("{}")!.WorldTonemap);

        var json = JsonSerializer.Serialize(
            new ViewerSettings { WorldTonemap = false },
            ViewerSettings.SerializerOptions);
        Assert.Contains("\"worldTonemap\": false", json, StringComparison.Ordinal);
        Assert.False(JsonSerializer.Deserialize<ViewerSettings>(json, ViewerSettings.SerializerOptions)!.WorldTonemap);
    }

    [Fact]
    public void RenderDefaultsMigrationTurnsHdrOnOnceForOlderFiles()
    {
        // A file saved before the render-defaults revision stored the old WorldTonemap default.
        var old = JsonSerializer.Deserialize<ViewerSettings>("{\"worldTonemap\": false}", ViewerSettings.SerializerOptions)!;
        Assert.Null(old.RenderDefaultsRevision);
        ViewerSettings.MigrateRenderDefaults(old);
        Assert.True(old.WorldTonemap);
        Assert.Equal(ViewerSettings.CurrentRenderDefaultsRevision, old.RenderDefaultsRevision);

        // Once migrated, an explicit opt-out survives later loads.
        var current = JsonSerializer.Deserialize<ViewerSettings>(
            "{\"worldTonemap\": false, \"renderDefaultsRevision\": 1}",
            ViewerSettings.SerializerOptions)!;
        ViewerSettings.MigrateRenderDefaults(current);
        Assert.False(current.WorldTonemap);
    }

    [Fact]
    public void ChatLoggingDefaultsOnAndMigratesOnceForOlderFiles()
    {
        Assert.True(new ViewerSettings().LogChat);

        // Revision 1 files stored the old off default: turned on once.
        var old = JsonSerializer.Deserialize<ViewerSettings>(
            "{\"logChat\": false, \"renderDefaultsRevision\": 1}",
            ViewerSettings.SerializerOptions)!;
        ViewerSettings.MigrateRenderDefaults(old);
        Assert.True(old.LogChat);

        // After revision 2 an explicit opt-out is kept.
        var current = JsonSerializer.Deserialize<ViewerSettings>(
            "{\"logChat\": false, \"renderDefaultsRevision\": 2}",
            ViewerSettings.SerializerOptions)!;
        ViewerSettings.MigrateRenderDefaults(current);
        Assert.False(current.LogChat);
    }

    [Fact]
    public void CasSharpnessIsOffByDefaultAndRoundTrips()
    {
        Assert.Equal(0.0, new ViewerSettings().WorldCasSharpness);
        Assert.Equal(0.0, JsonSerializer.Deserialize<ViewerSettings>("{}")!.WorldCasSharpness);

        var json = JsonSerializer.Serialize(
            new ViewerSettings { WorldCasSharpness = 0.4 },
            ViewerSettings.SerializerOptions);
        Assert.Contains("\"worldCasSharpness\": 0.4", json, StringComparison.Ordinal);
        Assert.Equal(
            0.4,
            JsonSerializer.Deserialize<ViewerSettings>(json, ViewerSettings.SerializerOptions)!.WorldCasSharpness);
    }

    [Fact]
    public void SettingsStorageIsCamelCaseAndAcceptsEitherSpelling()
    {
        var json = JsonSerializer.Serialize(
            new ViewerSettings { WorldDynamicRenderResolution = true },
            ViewerSettings.SerializerOptions);
        Assert.Contains("\"worldDynamicRenderResolution\": true", json, StringComparison.Ordinal);

        // The viewer writes camelCase, but an agent-written test settings file may use either form.
        Assert.True(JsonSerializer.Deserialize<ViewerSettings>(
            "{\"worldDynamicRenderResolution\":true}",
            ViewerSettings.SerializerOptions)!.WorldDynamicRenderResolution);
        Assert.True(JsonSerializer.Deserialize<ViewerSettings>(
            "{\"WorldDynamicRenderResolution\":true}",
            ViewerSettings.SerializerOptions)!.WorldDynamicRenderResolution);
    }

    [Fact]
    public void EachThemeHasItsOwnCompletePalette()
    {
        var settings = new ViewerSettings();
        Assert.False(settings.LightColors.IsDark);
        Assert.True(settings.DarkColors.IsDark);
        Assert.True(settings.HighContrastColors.IsDark);
        Assert.True(settings.CustomColors.IsDark);
        Assert.NotEqual(settings.LightColors.ChatMessageText, settings.DarkColors.ChatMessageText);
        Assert.NotEqual(settings.LightColors.WindowBackground, settings.DarkColors.WindowBackground);
    }

    [Fact]
    public void PaletteFillPopulatesEveryColor()
    {
        var defaults = ViewerColorPalette.CreateDark();
        var filled = ViewerColorPalette.Fill(new ViewerColorPalette(), defaults);
        var colorProperties = typeof(ViewerColorPalette)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.PropertyType == typeof(string));
        foreach (var property in colorProperties)
        {
            Assert.Equal(property.GetValue(defaults), property.GetValue(filled));
        }
    }

    [Fact]
    public void PaletteFillRepairsMissingAndInvalidColors()
    {
        var defaults = ViewerColorPalette.CreateDark();
        var palette = new ViewerColorPalette
        {
            WindowBackground = null,
            Foreground = "not-a-color",
            ChatSenderWhisper = "#123456",
        };

        var filled = ViewerColorPalette.Fill(palette, defaults);
        Assert.Equal(defaults.WindowBackground, filled.WindowBackground);
        Assert.Equal(defaults.Foreground, filled.Foreground);
        Assert.Equal("#123456", filled.ChatSenderWhisper);
    }

    [Fact]
    public void PaletteColorFormatsAndNormalizesHex()
    {
        Assert.Equal("#112233", PaletteColor.Format(Color.Parse("#112233")));
        Assert.Equal("#80112233", PaletteColor.Format(Color.Parse("#80112233")));
        Assert.Equal("#112233", PaletteColor.Normalize(" #112233 ", "#000000"));
        Assert.Equal("#000000", PaletteColor.Normalize("not-a-color", "#000000"));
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

    [Fact]
    public void AnUnreadableSettingsFileIsKeptAside()
    {
        var directory = Directory.CreateTempSubdirectory("fopslop-settings-");
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            File.WriteAllText(path, "{ \"Theme\": \"NoSuchTheme\" }");

            var moved = ViewerSettings.MoveAside(path, new DateTime(2026, 12, 24, 1, 2, 3));

            Assert.Equal(path + ".bad-20261224-010203", moved);
            Assert.False(File.Exists(path));
            Assert.Contains("NoSuchTheme", File.ReadAllText(moved!));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
