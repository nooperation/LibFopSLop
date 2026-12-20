using LibFopSLop.Avalonia.Scripting;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ScriptBeginnerHelpTests
{
    private static readonly ScriptKeywords Lsl = ScriptKeywords.DefaultLsl;

    private static ScriptQuickFix? Fix(string text, string marker, string message, int shift = 0)
    {
        var mask = ScriptCodeMask.Build(text, false);
        var offset = text.IndexOf(marker, StringComparison.Ordinal) + shift;
        return ScriptErrorHelp.SuggestFix(text, offset, message, mask, Lsl, ScriptCodeAssist.CollectSymbols(text, mask, false));
    }

    [Fact]
    public void CompilerMessagesGetPlainExplanations()
    {
        var row = ScriptEditorText.ToErrorRow("(4, 21) : ERROR : Name not defined within scope");
        Assert.True(row.HasHelp);
        Assert.Contains("case-sensitive", row.Help, StringComparison.Ordinal);
        Assert.Contains("';' is missing", ScriptErrorHelp.Explain("(5, 8) : ERROR : Syntax error"), StringComparison.Ordinal);
        Assert.False(ScriptEditorText.ToErrorRow("(1, 1) : something new").HasHelp);
    }

    [Fact]
    public void UnknownNamesSuggestTheClosestKnownName()
    {
        const string text = "default\n{\n    state_entry()\n    {\n        llsay(0, \"hi\");\n    }\n}\n";
        var fix = Fix(text, "(0,", "(4, 13) : ERROR : Name not defined within scope")!;
        Assert.Equal("Change 'llsay' to 'llSay'", fix.Label);
        Assert.Contains("llSay(0, \"hi\");", fix.Edit.ApplyTo(text), StringComparison.Ordinal);

        const string typo = "integer counter;\ndefault\n{\n    touch_start(integer n)\n    {\n        countr++;\n    }\n}\n";
        Assert.Equal("Change 'countr' to 'counter'", Fix(typo, "++", "Name not defined within scope")!.Label);

        Assert.Equal("llOwnerSay", ScriptErrorHelp.ClosestName("llOwnerSya", Lsl, null));
        Assert.Null(ScriptErrorHelp.ClosestName("completelyDifferentThing", Lsl, null));
    }

    [Fact]
    public void SyntaxErrorAfterALineWithoutSemicolonSuggestsOne()
    {
        const string text = "default\n{\n    state_entry()\n    {\n        llSay(0, \"a\")\n        llSay(0, \"b\");\n    }\n}\n";
        var fix = Fix(text, "llSay(0, \"b\")", "(5, 8) : ERROR : Syntax error")!;
        Assert.Equal("Add the missing ';' at the end of line 4", fix.Label);
        Assert.Contains("llSay(0, \"a\");\n", fix.Edit.ApplyTo(text), StringComparison.Ordinal);

        // Not after headers that continue on the next line.
        const string header = "default\n{\n    touch_start(integer n)\n    {\n        if (n > 1)\n            llSay(0, x y);\n    }\n}\n";
        Assert.Null(Fix(header, "llSay", "Syntax error"));
        const string handler = "default\n{\n    state_entry()\n    {\n    }\n}\n";
        Assert.Null(Fix(handler, "    {\n    }", "Syntax error", 4));
    }

    [Fact]
    public void EditDistanceCountsSwapsOnce()
    {
        Assert.Equal(1, ScriptErrorHelp.EditDistance("llsya", "llsay"));
        Assert.Equal(2, ScriptErrorHelp.EditDistance("abc", "a"));
        Assert.Equal(0, ScriptErrorHelp.EditDistance("same", "same"));
    }

    [Fact]
    public void HelpUrlsFollowTheOfficialRules()
    {
        Assert.Equal("https://wiki.secondlife.com/wiki/llSay", ScriptErrorHelp.HelpUrl("llSay", false));
        Assert.Equal("https://wiki.secondlife.com/wiki/LSL_Portal", ScriptErrorHelp.HelpUrl("", false));
        Assert.Equal("https://wiki.secondlife.com/wiki/llGetOwner", ScriptErrorHelp.HelpUrl("ll.GetOwner", true));
        Assert.Equal("https://luau.org/library", ScriptErrorHelp.HelpUrl("math.floor", true));
        Assert.Equal("https://wiki.secondlife.com/wiki/Lua_Alpha", ScriptErrorHelp.HelpUrl("local", true));
    }

    [Fact]
    public void SnippetsExpandWithTheLineIndentation()
    {
        const string text = "default\n{\n    state_entry()\n    {\n        if\n    }\n}\n";
        var caret = text.IndexOf("if\n", StringComparison.Ordinal) + 2;
        var mask = ScriptCodeMask.Build(text, false);
        var snippet = ScriptSnippets.Find(text, caret, false, ScriptCodeAssist.ScopeAt(text, caret, mask), mask)!;
        var edit = ScriptSnippets.Expand(text, caret - 2, caret, snippet);
        var result = edit.ApplyTo(text);
        Assert.Contains("        if ()\n        {\n            \n        }\n", result, StringComparison.Ordinal);
        Assert.Equal('(', result[edit.Caret - 1]);

        // "default" only expands at the top level, "if" only inside code, and never mid-line.
        Assert.Null(ScriptSnippets.Find("x = if", 6, false, ScriptScope.Code, ScriptCodeMask.Build("x = if", false)));
        Assert.Null(ScriptSnippets.Find("default", 7, false, ScriptScope.Code, ScriptCodeMask.Build("default", false)));
        Assert.NotNull(ScriptSnippets.Find("default", 7, false, ScriptScope.Global, ScriptCodeMask.Build("default", false)));
        Assert.Equal("for i = 1, 10 do\n    \nend", ScriptSnippets.Insert("", 0, 0, "for i = 1, $0 do\n    \nend").Text.Replace("1, ", "1, 10"));
    }

    [Fact]
    public void EveryTemplateIsBalanced()
    {
        foreach (var template in ScriptSnippets.Templates.Where(template => template.Luau == false))
        {
            Assert.Empty(ScriptCodeAssist.FindBracketProblems(template.Body, ScriptCodeMask.Build(template.Body, false)));
            Assert.Equal(template.Body, ScriptFormatter.Format(template.Body, false));
        }
    }

    [Fact]
    public void FormatReindentsLslByBracesAndBracelessBodies()
    {
        const string messy = "integer x;\ndefault {\nstate_entry()   \n{\nif (x)\nllSay(0, \"a\");\nelse\n{\n  llSay(0, \"b\");\n        }\n/* keep\n   this */\n}\n}\n";
        const string tidy = "integer x;\ndefault {\n    state_entry()\n    {\n        if (x)\n            llSay(0, \"a\");\n        else\n        {\n            llSay(0, \"b\");\n        }\n        /* keep\n   this */\n    }\n}\n";
        Assert.Equal(tidy, ScriptFormatter.Format(messy, false));
        Assert.Equal(tidy, ScriptFormatter.Format(tidy, false));
        Assert.Equal("if (a) b();\nc();", ScriptFormatter.Format("if (a) b();\n  c();", false));
    }

    [Fact]
    public void FormatReindentsLuauBlocks()
    {
        const string messy = "local function f(x)\nif x then\nreturn 1\nelseif x == 2 then\nreturn 2\nelse\nfor i = 1, 3 do\nprint(i)\nend\nend\nend\nfoo(function()\nbar()\nend)\n";
        const string tidy = "local function f(x)\n    if x then\n        return 1\n    elseif x == 2 then\n        return 2\n    else\n        for i = 1, 3 do\n            print(i)\n        end\n    end\nend\nfoo(function()\n    bar()\nend)\n";
        Assert.Equal(tidy, ScriptFormatter.Format(messy, true));
    }

    [Fact]
    public void DraftsRoundTripPerItemAndObject()
    {
        var directory = Path.Combine(Path.GetTempPath(), "libfopslop-drafts-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LibFopSLop.Avalonia.Services.ScriptDraftStore(directory);
            var item = Guid.NewGuid();
            var obj = Guid.NewGuid();
            Assert.Null(store.Read(item, Guid.Empty));
            Assert.True(store.Write(item, Guid.Empty, "personal ✓"));
            Assert.True(store.Write(item, obj, "in object"));
            Assert.Equal("personal ✓", store.Read(item, Guid.Empty)!.Value.Text);
            Assert.Equal("in object", store.Read(item, obj)!.Value.Text);
            store.Delete(item, Guid.Empty);
            Assert.Null(store.Read(item, Guid.Empty));
            Assert.NotNull(store.Read(item, obj));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void FormatKeepsTheCaretOnItsCode()
    {
        const string text = "default\n{\nstate_entry()\n{\nllSay(0, \"a\");\n}\n}";
        var caret = text.IndexOf("Say", StringComparison.Ordinal);
        var edit = ScriptFormatter.FormatEdit(text, caret, false);
        Assert.Equal("Say", edit.ApplyTo(text).Substring(edit.Caret, 3));
    }
}
