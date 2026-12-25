using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ScriptEditorTextTests
{
    [Theory]
    [InlineData("(3, 12) : ERROR : Syntax error", 3, 12)]
    [InlineData(" (0,0) : ERROR : Name not defined within scope", 0, 0)]
    public void CompilerMessagesNameTheirPosition(string message, int line, int column)
    {
        var row = ScriptEditorText.ToErrorRow(message);

        Assert.True(row.HasPosition);
        Assert.Equal(line, row.Line);
        Assert.Equal(column, row.Column);
    }

    [Fact]
    public void TheExperienceOfTheScriptIsAlwaysAmongTheChoices()
    {
        Guid mine = Guid.NewGuid(), other = Guid.NewGuid(), foreign = Guid.NewGuid();
        Assert.Equal([mine, other], EditorViewModel.ExperienceChoices([mine, Guid.Empty, other], null));
        Assert.Equal([other, mine], EditorViewModel.ExperienceChoices([mine, other], other));
        Assert.Equal([foreign], EditorViewModel.ExperienceChoices([], foreign));
    }

    [Fact]
    public void FindPreviousSearchesBackwardsAndWraps()
    {
        const string text = "ab ab ab";
        Assert.Equal(3, ScriptEditorText.FindPrevious(text, "ab", 6, 6, 2, caseInsensitive: false));
        Assert.Equal(0, ScriptEditorText.FindPrevious(text, "ab", 3, 3, 2, caseInsensitive: false));
        Assert.Equal(6, ScriptEditorText.FindPrevious(text, "ab", 0, 0, 2, caseInsensitive: false));
        Assert.Equal(3, ScriptEditorText.FindPrevious(text, "AB", 5, 5, 0, caseInsensitive: true));
    }

    [Fact]
    public void MessagesWithoutAPositionStayInTheListWithoutOne()
    {
        var row = ScriptEditorText.ToErrorRow("Compile failed\u0007\n");

        Assert.False(row.HasPosition);
        Assert.Equal("Compile failed", row.Text);
    }

    [Fact]
    public void LinesAndColumnsAreZeroBasedAndClampLikeSetCursor()
    {
        const string text = "default\r\n{\n    state_entry() {}\n}";

        Assert.Equal(0, ScriptEditorText.OffsetOf(text, 0, 0));
        Assert.Equal(text.IndexOf('{'), ScriptEditorText.OffsetOf(text, 1, 0));
        Assert.Equal(text.IndexOf("state", StringComparison.Ordinal), ScriptEditorText.OffsetOf(text, 2, 4));
        // A column past the line's end stops before its line break; a line past the end lands on the last line.
        Assert.Equal(7, ScriptEditorText.OffsetOf(text, 0, 99));
        Assert.Equal(text.Length - 1, ScriptEditorText.OffsetOf(text, 50, 0));

        Assert.Equal((2, 4), ScriptEditorText.LineColumnOf(text, text.IndexOf("state", StringComparison.Ordinal)));
        Assert.Equal((0, 0), ScriptEditorText.LineColumnOf(text, -5));
    }

    [Fact]
    public void SearchMovesPastASelectedMatchAndWraps()
    {
        const string text = "llSay(0, x); llSay(0, y); LLSAY";

        var first = ScriptEditorText.FindNext(text, "llSay", 0, -1, 0, caseInsensitive: false);
        var second = ScriptEditorText.FindNext(text, "llSay", first, first, 5, caseInsensitive: false);
        var wrapped = ScriptEditorText.FindNext(text, "llSay", second, second, 5, caseInsensitive: false);
        var insensitive = ScriptEditorText.FindNext(text, "llSay", second, second, 5, caseInsensitive: true);

        Assert.Equal(0, first);
        Assert.Equal(13, second);
        Assert.Equal(0, wrapped);
        Assert.Equal(26, insensitive);
        Assert.Equal(-1, ScriptEditorText.FindNext(text, "llOwnerSay", 0, -1, 0, false));
        Assert.Equal(-1, ScriptEditorText.FindNext(text, string.Empty, 0, -1, 0, false));
    }

    [Fact]
    public void ReplaceChangesOnlyASelectedMatchThenSelectsTheNext()
    {
        const string text = "a = 1; a = 2;";

        // Nothing selected: Replace only finds the first match.
        var (unchanged, replacedNothing, firstMatch) = ScriptEditorText.ReplaceNext(text, "a", "b", 0, 0, false);
        Assert.False(replacedNothing);
        Assert.Equal(text, unchanged);
        Assert.Equal(0, firstMatch);

        var (once, replaced, next) = ScriptEditorText.ReplaceNext(text, "a", "bb", firstMatch, 1, false);
        Assert.True(replaced);
        Assert.Equal("bb = 1; a = 2;", once);
        Assert.Equal(8, next);
    }

    [Fact]
    public void ReplaceAllNeverRescansInsertedText()
    {
        var (text, count) = ScriptEditorText.ReplaceAll("x x X", "x", "xx", caseInsensitive: true);

        Assert.Equal("xx xx xx", text);
        Assert.Equal(3, count);
        Assert.Equal(("same", 0), ScriptEditorText.ReplaceAll("same", "q", "r", false));
    }

    [Fact]
    public void LoadedFilesKeepTheirTextWithUnixLineEndings()
    {
        Assert.Equal("a\nb\n", ScriptEditorText.NormalizeLoadedScript("a\r\nb\r\n"));
        Assert.Equal("a\nb", ScriptEditorText.NormalizeLoadedScript("a\rb"));
    }

    [Theory]
    [InlineData(null, "mono", 2)]
    [InlineData("mono", "mono", 2)]
    [InlineData("lsl2", "lsl2", 2)]
    [InlineData("lsl-luau", "lsl-luau", 3)]
    [InlineData("luau", "luau", 3)]
    public void TheItemRuntimePicksTheCompileTarget(string? runtime, string expected, int offered)
    {
        var targets = EditorViewModel.BuildCompileTargets(runtime);

        Assert.Equal(offered, targets.Count);
        Assert.Equal(expected, EditorViewModel.PickCompileTarget(targets, runtime).Value);
        Assert.Equal("LSL on Mono (recommended)", targets[0].Label);
    }
}
