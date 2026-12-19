using System.Diagnostics;
using System.Text;
using LibFopSLop.Avalonia.Scripting;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ScriptSyntaxHighlighterTests
{
    private static List<(string Text, SyntaxColor Color)> Colour(string script, ScriptKeywords keywords)
    {
        var spans = new List<SyntaxSpan>();
        ScriptSyntaxHighlighter.Tokenize(script, keywords, spans);
        for (var index = 1; index < spans.Count; index++)
        {
            Assert.True(spans[index].Start >= spans[index - 1].End, "spans must be sorted and must not overlap");
        }

        return spans.Select(span => (script.Substring(span.Start, span.Length), span.Color)).ToList();
    }

    [Fact]
    public void TheBundledKeywordFilesLoadWithTheOfficialGroups()
    {
        var lsl = ScriptKeywords.DefaultLsl;
        Assert.False(lsl.IsLuau);
        Assert.True(lsl.Count > 1500);
        Assert.Equal(ScriptKeywordKind.Function, lsl.Find("llSay")!.Kind);
        Assert.StartsWith("void llSay(integer channel, string msg);\nEnergy: 10.0", lsl.Find("llSay")!.Tooltip);
        Assert.Equal(SyntaxColor.Event, lsl.Find("touch_start")!.Color);
        Assert.Equal(SyntaxColor.DataType, lsl.Find("integer")!.Color);
        Assert.Equal(SyntaxColor.Constant, lsl.Find("PUBLIC_CHANNEL")!.Color);
        Assert.StartsWith("Type: integer, Value: 0", lsl.Find("PUBLIC_CHANNEL")!.Tooltip);
        Assert.Equal(SyntaxColor.ControlFlow, lsl.Find("if")!.Color);
        // "\n" in the file becomes a line break (LLKeywords::addToken).
        Assert.Contains('\n', lsl.Find("do")!.Tooltip);
        Assert.DoesNotContain("\\n", lsl.Find("do")!.Tooltip);

        // Functions first in the Insert list, each group in sorted order.
        var insert = lsl.InsertList;
        var firstOther = insert.ToList().FindIndex(name => lsl.Find(name)!.Kind != ScriptKeywordKind.Function);
        Assert.True(firstOther > 400);
        Assert.All(insert.Take(firstOther), name => Assert.Equal(ScriptKeywordKind.Function, lsl.Find(name)!.Kind));
        Assert.True(string.CompareOrdinal(insert[0], insert[1]) < 0);

        var lua = ScriptKeywords.DefaultLua;
        Assert.True(lua.IsLuau);
        Assert.NotNull(lua.Find("ll.Say"));
        Assert.NotNull(lua.Find("ll"));
    }

    [Fact]
    public void DeprecatedKeywordsUseTheDeprecatedColour()
    {
        var deprecated = ScriptKeywords.DefaultLsl.InsertList
            .Select(name => ScriptKeywords.DefaultLsl.Find(name)!)
            .FirstOrDefault(keyword => keyword.Color == SyntaxColor.Deprecated);
        Assert.NotNull(deprecated);
    }

    [Fact]
    public void LslStringsCommentsAndWordsAreColouredAsTheOfficialPass()
    {
        const string script = "default\n{\n    state_entry() // starts\n    {\n        llSay(0, \"a \\\"quoted\\\" word\"); /* block\n comment */ integer x = PUBLIC_CHANNEL;\n        myllSay(); x.llSay;\n    }\n}\n";
        var spans = Colour(script, ScriptKeywords.DefaultLsl);

        Assert.Contains(("default", SyntaxColor.Constant), spans); // the definitions list "default" under constants
        Assert.Contains(("state_entry", SyntaxColor.Event), spans);
        Assert.Contains(("// starts", SyntaxColor.Comment), spans);
        Assert.Contains(("llSay", SyntaxColor.Function), spans);
        Assert.Contains(("\"a \\\"quoted\\\" word\"", SyntaxColor.StringLiteral), spans);
        Assert.Contains(("/* block\n comment */", SyntaxColor.Comment), spans);
        Assert.Contains(("integer", SyntaxColor.DataType), spans);
        Assert.Contains(("PUBLIC_CHANNEL", SyntaxColor.Constant), spans);
        // A keyword inside a longer word, or after a dot, is not a keyword.
        Assert.Equal(1, spans.Count(span => span.Text == "llSay"));
    }

    [Fact]
    public void UnterminatedStringsAndCommentsRunToTheEnd()
    {
        var spans = Colour("llSay(0, \"open\nstill", ScriptKeywords.DefaultLsl);
        Assert.Equal(("\"open\nstill", SyntaxColor.StringLiteral), spans[^1]);
        spans = Colour("x /* open\nmore", ScriptKeywords.DefaultLsl);
        Assert.Equal(("/* open\nmore", SyntaxColor.Comment), spans[^1]);
    }

    [Fact]
    public void SluaCommentsStringsAndNamespacesFollowTheLuauRules()
    {
        const string script = "-- line\n--[==[ long\n]] still ]==] local s = 'a' .. `b` .. [[raw\n]]\nll.Say(0, s)\nll.NotAFunction()\n--[x not long";
        var spans = Colour(script, ScriptKeywords.DefaultLua);

        Assert.Contains(("-- line", SyntaxColor.Comment), spans);
        Assert.Contains(("--[==[ long\n]] still ]==]", SyntaxColor.Comment), spans);
        Assert.Contains(("'a'", SyntaxColor.StringLiteral), spans);
        Assert.Contains(("`b`", SyntaxColor.StringLiteral), spans);
        Assert.Contains(("[[raw\n]]", SyntaxColor.StringLiteral), spans);
        Assert.Contains(("ll.Say", ScriptKeywords.DefaultLua.Find("ll.Say")!.Color), spans);
        // An unknown member colours only the known namespace prefix.
        Assert.Contains(("ll", ScriptKeywords.DefaultLua.Find("ll")!.Color), spans);
        Assert.DoesNotContain(spans, span => span.Text.Contains("NotAFunction"));
        Assert.Equal(("--[x not long", SyntaxColor.Comment), spans[^1]);
    }

    [Fact]
    public void KeywordHelpFindsTheWordAtTheCursor()
    {
        const string text = "    llSay(0, \"hi\");";
        Assert.Equal("llSay", ScriptSyntaxHighlighter.KeywordAt(text, 6, ScriptKeywords.DefaultLsl)!.Name);
        Assert.Equal("llSay", ScriptSyntaxHighlighter.KeywordAt(text, 9, ScriptKeywords.DefaultLsl)!.Name);
        Assert.Null(ScriptSyntaxHighlighter.KeywordAt(text, 2, ScriptKeywords.DefaultLsl));
        Assert.Equal("ll.Say", ScriptSyntaxHighlighter.KeywordAt("ll.Say(0, s)", 4, ScriptKeywords.DefaultLua)!.Name);
    }

    [Fact]
    public void AFullSizeScriptTokenizesQuickly()
    {
        var builder = new StringBuilder();
        while (builder.Length < 64 * 1024)
        {
            builder.Append("    llSay(PUBLIC_CHANNEL, \"value \" + (string)llGetPos()); // say it\n    integer i = 0; /* note */\n");
        }

        var script = builder.ToString();
        var spans = new List<SyntaxSpan>();
        ScriptSyntaxHighlighter.Tokenize(script, ScriptKeywords.DefaultLsl, spans);
        var watch = Stopwatch.StartNew();
        for (var pass = 0; pass < 20; pass++)
        {
            ScriptSyntaxHighlighter.Tokenize(script, ScriptKeywords.DefaultLsl, spans);
        }

        // ~1 ms per 64 KB pass on a laptop; the bound only catches accidental quadratic behaviour.
        Assert.True(watch.Elapsed.TotalMilliseconds / 20 < 25, $"{watch.Elapsed.TotalMilliseconds / 20:0.00} ms per pass");
        Assert.True(spans.Count > 5000);
    }
}
