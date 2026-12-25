using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class PreferenceSearchTests
{
    private static readonly PreferenceEntry[] s_entries =
    [
        new("Use a 24-hour clock", "Appearance", "Transcript"),
        new("Theme", "Appearance", "follow system, light, dark"),
        new("Another theme at night", "Appearance", "By the clock of this computer."),
        new("Play sounds", "Sound", "Volume"),
    ];

    [Fact]
    public void NamesComeBeforeExplanations()
    {
        Assert.Equal(["Theme", "Another theme at night"], PreferenceSearch.Find(s_entries, "THEME").Select(static entry => entry.Label));
        Assert.Equal(["Use a 24-hour clock", "Another theme at night"], PreferenceSearch.Find(s_entries, "clock").Select(static entry => entry.Label));
    }

    [Fact]
    public void EveryWordHasToBeSomewhere()
    {
        Assert.Equal(["Play sounds"], PreferenceSearch.Find(s_entries, " volume  sound ").Select(static entry => entry.Label));
        Assert.Empty(PreferenceSearch.Find(s_entries, "volume theme"));
        Assert.Empty(PreferenceSearch.Find(s_entries, "  "));
    }

    [Fact]
    public void TheThemeFollowsTheClockOverMidnight()
    {
        var settings = new ViewerSettings { Theme = ViewerTheme.Light, NightTheme = ViewerTheme.HighContrast, NightFromMinutes = 20 * 60, NightToMinutes = 7 * 60 };
        Assert.Equal(ViewerTheme.Light, settings.ThemeAt(new TimeOnly(23, 0)));

        settings.ThemeByClock = true;
        Assert.Equal(ViewerTheme.Light, settings.ThemeAt(new TimeOnly(19, 59)));
        Assert.Equal(ViewerTheme.HighContrast, settings.ThemeAt(new TimeOnly(20, 0)));
        Assert.Equal(ViewerTheme.HighContrast, settings.ThemeAt(new TimeOnly(6, 59)));
        Assert.Equal(ViewerTheme.Light, settings.ThemeAt(new TimeOnly(7, 0)));
    }

    [Fact]
    public void TwoPicturesOfOneSecondAreTwoFiles()
    {
        var folder = Path.Combine(Path.GetTempPath(), "fopslop-snapshots-" + Guid.NewGuid().ToString("N"));
        try
        {
            var now = new DateTime(2026, 12, 25, 13, 5, 9);
            Assert.Equal("Snapshot_2026-12-25_13-05-09.jpg", Path.GetFileName(SnapshotFiles.Write(folder, [1], SnapshotFormat.Jpeg, now)));
            var second = SnapshotFiles.Write(folder, [2, 3], SnapshotFormat.Jpeg, now);
            Assert.Equal("Snapshot_2026-12-25_13-05-09_2.jpg", Path.GetFileName(second));
            Assert.Equal([2, 3], File.ReadAllBytes(second));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void MenusNameKeysLikeTheRestOfTheViewer()
    {
        Assert.Equal("Ctrl+`", LibFopSLop.Avalonia.Input.MenuKeyText.Of(global::Avalonia.Input.KeyGesture.Parse("Ctrl+OemTilde")));
        Assert.Equal("Ctrl+Shift+S", LibFopSLop.Avalonia.Input.MenuKeyText.Of(global::Avalonia.Input.KeyGesture.Parse("Ctrl+Shift+S")));
        Assert.Equal(string.Empty, LibFopSLop.Avalonia.Input.MenuKeyText.Of(null));
    }
}
