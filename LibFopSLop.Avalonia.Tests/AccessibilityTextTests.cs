using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AccessibilityTextTests
{
    [Fact]
    public void PermissionDescriptionsAreSpoken()
    {
        var description = ScriptPermissionText.Describe(
            ScriptPermissions.DebitMoney | ScriptPermissions.TriggerAnimation);
        Assert.Equal("Take money from you, Play animations on your avatar", description);
    }

    [Fact]
    public void NoPermissionsIsExplicit()
    {
        Assert.Equal("no permissions", ScriptPermissionText.Describe(ScriptPermissions.None));
    }

    [Fact]
    public void EachPermissionHasALabelAndHelp()
    {
        foreach (var permission in Enum.GetValues<ScriptPermissions>())
        {
            if (permission == ScriptPermissions.None)
            {
                continue;
            }

            Assert.False(string.IsNullOrWhiteSpace(ScriptPermissionText.Label(permission)));
            Assert.False(string.IsNullOrWhiteSpace(ScriptPermissionText.Description(permission)));
        }
    }

    [Fact]
    public void ShortcutHelpCoversEveryMenuAction()
    {
        var shortcuts = ViewerShortcuts.All;
        Assert.Contains(shortcuts, shortcut => shortcut.Keys == "F1");
        Assert.Contains(shortcuts, shortcut => shortcut.Keys == "F8");
        Assert.Contains(shortcuts, shortcut => shortcut.Keys == "Ctrl+Shift+C");
        Assert.All(shortcuts, shortcut => Assert.False(string.IsNullOrWhiteSpace(shortcut.Action)));
    }

    [Fact]
    public void ShortcutHelpFindsAllWordsAndKeepsTheHeadings()
    {
        var found = ViewerShortcuts.Describe("camera ROLL").Split(Environment.NewLine);

        Assert.Equal("CAMERA AND VIEW", found[0]);
        Assert.Equal(2, found.Length);
        Assert.StartsWith("Shift+Q", found[1]);
        Assert.Empty(ViewerShortcuts.Describe("camera nonsense"));
    }
}
