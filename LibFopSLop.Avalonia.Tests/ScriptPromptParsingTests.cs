using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ScriptPromptParsingTests
{
    [Fact]
    public void DialogButtonLabelsResolveAndCountTheTextBoxMarker()
    {
        var buttons = new[] { SimMessages.ScriptTextBoxMarker, "OK", "Cancel" };

        Assert.True(ScriptPromptParsing.TryResolveDialogButton(buttons, "OK", out var ok));
        Assert.Equal(1, ok);
        Assert.True(ScriptPromptParsing.TryResolveDialogButton(buttons, "Cancel", out var cancel));
        Assert.Equal(2, cancel);
        Assert.False(ScriptPromptParsing.TryResolveDialogButton(buttons, SimMessages.ScriptTextBoxMarker, out _));
        Assert.False(ScriptPromptParsing.TryResolveDialogButton(buttons, "missing", out _));
    }

    [Fact]
    public void DialogButtonIndexRejectsTheMarkerAndOutOfRange()
    {
        var buttons = new[] { SimMessages.ScriptTextBoxMarker, "OK" };

        Assert.True(ScriptPromptParsing.TryResolveDialogButtonIndex(buttons, 1, out var index));
        Assert.Equal(1, index);
        Assert.False(ScriptPromptParsing.TryResolveDialogButtonIndex(buttons, 0, out _));
        Assert.False(ScriptPromptParsing.TryResolveDialogButtonIndex(buttons, 2, out _));
        Assert.False(ScriptPromptParsing.TryResolveDialogButtonIndex(buttons, -1, out _));
    }

    [Fact]
    public void PermissionNamesAcceptEnumNamesAliasesAndGroupWords()
    {
        Assert.True(ScriptPromptParsing.TryParseScriptPermissions(
            ["animation", "Attach", "camera", "Teleport"],
            out var permissions));
        Assert.Equal(
            ScriptPermissions.TriggerAnimation | ScriptPermissions.Attach | ScriptPermissions.ControlCamera | ScriptPermissions.Teleport,
            permissions);

        Assert.True(ScriptPromptParsing.TryParseScriptPermissions(["all"], out var all));
        Assert.Equal(ScriptPromptParsing.AllPermissions, all);
        Assert.True(ScriptPromptParsing.TryParseScriptPermissions(["none"], out var none));
        Assert.Equal(ScriptPermissions.None, none);
        Assert.False(ScriptPromptParsing.TryParseScriptPermissions(["dance"], out _));
    }

    [Fact]
    public void DescribePermissionsListsFlagsInDeclarationOrder()
    {
        Assert.Equal(
            "TriggerAnimation, Attach",
            ScriptPromptParsing.DescribePermissions(ScriptPermissions.TriggerAnimation | ScriptPermissions.Attach));
        Assert.Equal("no permissions", ScriptPromptParsing.DescribePermissions(ScriptPermissions.None));
    }
}
