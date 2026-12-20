using LibFopSLop.Avalonia.Scripting;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ScriptCodeAssistTests
{
    /// <summary>Applies an edit and returns the text with '|' at the caret (or [..] around a selection).</summary>
    private static string Show(string text, ScriptTextEdit edit)
    {
        var result = edit.ApplyTo(text);
        if (edit.HasSelection)
        {
            var low = Math.Min(edit.SelectionStart, edit.SelectionEnd);
            var high = Math.Max(edit.SelectionStart, edit.SelectionEnd);
            return result.Insert(high, "]").Insert(low, "[");
        }

        return result.Insert(edit.Caret, "|");
    }

    /// <summary>Text with '|' at the caret, or [..] for a selection, split into the text and range.</summary>
    private static (string Text, int Start, int End) Parse(string marked)
    {
        var open = marked.IndexOf('[');
        if (open >= 0)
        {
            var close = marked.IndexOf(']');
            return (marked.Remove(close, 1).Remove(open, 1), open, close - 1);
        }

        var caret = marked.IndexOf('|');
        return (marked.Remove(caret, 1), caret, caret);
    }

    private static string Enter(string marked, ScriptLanguage language = ScriptLanguage.Lsl)
    {
        var (text, start, end) = Parse(marked);
        return Show(text, ScriptCodeAssist.Enter(text, start, end, language));
    }

    private static string? Type(string marked, char c, ScriptLanguage language = ScriptLanguage.Lsl)
    {
        var (text, start, end) = Parse(marked);
        var edit = ScriptCodeAssist.TypeChar(text, start, end, c, language, ScriptCodeMask.Build(text, language == ScriptLanguage.Luau));
        return edit is { } change ? Show(text, change) : null;
    }

    [Theory]
    [InlineData("    x = 1;|", "    x = 1;\n    |")]
    [InlineData("default\n{|", "default\n{\n    |\n}")]
    [InlineData("    {|}", "    {\n        |\n    }")]
    [InlineData("    llSay(|)", "    llSay(\n        |\n    )")]
    [InlineData("    if (a)|", "    if (a)\n        |")]
    [InlineData("    if (a)\n        b();|", "    if (a)\n        b();\n    |")]
    [InlineData("    else|", "    else\n        |")]
    [InlineData("    x = 1;   |", "    x = 1;\n    |")]
    [InlineData("    x|    y", "    x\n    |y")]
    [InlineData("    // a {|", "    // a {\n    |")]
    [InlineData("    s = \"{\";|", "    s = \"{\";\n    |")]
    public void EnterKeepsAndAdjustsIndentation(string before, string after)
    {
        Assert.Equal(after, Enter(before));
    }

    [Fact]
    public void EnterAfterABraceInsideABalancedBlockDoesNotAddAnotherCloser()
    {
        Assert.Equal("default\n{\n    |\n}", Enter("default\n{|\n}"));
    }

    [Theory]
    [InlineData("if a then|", "if a then\n    |\nend")]
    [InlineData("local function f(x)|", "local function f(x)\n    |\nend")]
    [InlineData("for i = 1, 3 do|", "for i = 1, 3 do\n    |\nend")]
    [InlineData("if a then|end", "if a then\n    |\nend")]
    [InlineData("    x = 1|", "    x = 1\n    |")]
    public void LuauEnterOpensBlocks(string before, string after)
    {
        Assert.Equal(after, Enter(before, ScriptLanguage.Luau));
    }

    [Fact]
    public void LuauEnterDoesNotCloseABlockThatIsAlreadyClosed()
    {
        Assert.Equal("if a then\n    |\nend", Enter("if a then|\nend", ScriptLanguage.Luau));
    }

    [Fact]
    public void PlainTextEnterOnlyKeepsIndentation()
    {
        Assert.Equal("  a {\n  |", Enter("  a {|", ScriptLanguage.Plain));
    }

    [Theory]
    [InlineData("x = |", '(', "x = (|)")]
    [InlineData("x = |", '[', "x = [|]")]
    [InlineData("x = |", '"', "x = \"|\"")]
    [InlineData("f(|)", ')', "f()|")]
    [InlineData("s = \"ab|\"", '"', "s = \"ab\"|")]
    [InlineData("x = [a]", '(', "x = ([a])")]
    public void TypingPairsBracketsAndQuotes(string before, char c, string after)
    {
        Assert.Equal(after, Type(before, c));
    }

    [Fact]
    public void TypingAnOpenerAroundASelectionWrapsIt()
    {
        Assert.Equal("x = ([a + b])", Type("x = [a + b]", '('));
    }

    [Theory]
    [InlineData("x = |abc", '(')]
    [InlineData("// note |", '(')]
    [InlineData("s = \"a |\"", '(')]
    [InlineData("don|", '\'')]
    public void TypingStaysPlainWhereAPairWouldGetInTheWay(string before, char c)
    {
        Assert.Null(Type(before, c, c == '\'' ? ScriptLanguage.Luau : ScriptLanguage.Lsl));
    }

    [Fact]
    public void ClosingBraceOnAnEmptyLineDedentsToItsOpener()
    {
        Assert.Equal("default\n{\n    x();\n}|", Type("default\n{\n    x();\n        |", '}'));
    }

    [Fact]
    public void LuauEndDedentsWhenTyped()
    {
        Assert.Equal("if a then\n    b()\nend|", Type("if a then\n    b()\n    en|", 'd', ScriptLanguage.Luau));
        Assert.Null(Type("if a then\n    b()\nen|", 'd', ScriptLanguage.Luau));
    }

    [Theory]
    [InlineData("x = (|)", "x = |")]
    [InlineData("x = \"|\"", "x = |")]
    [InlineData("        |", "    |")]
    [InlineData("      |", "    |")]
    public void BackspaceRemovesPairsAndIndentSteps(string before, string after)
    {
        var (text, start, end) = Parse(before);
        var edit = ScriptCodeAssist.Backspace(text, start, end, ScriptLanguage.Lsl);
        Assert.NotNull(edit);
        Assert.Equal(after, Show(text, edit!.Value));
    }

    [Fact]
    public void BackspaceInsideCodeIsLeftToTheTextBox()
    {
        Assert.Null(ScriptCodeAssist.Backspace("    ab", 6, 6, ScriptLanguage.Lsl));
    }

    [Fact]
    public void TabInsertsSpacesToTheNextStop()
    {
        Assert.Equal("ab  |", Show("ab", ScriptCodeAssist.Tab("ab", 2, 2, outdent: false)));
    }

    [Fact]
    public void TabAndShiftTabIndentAndOutdentSelectedLines()
    {
        var text = "a();\nb();\nc();";
        var indented = ScriptCodeAssist.Tab(text, 0, 9, outdent: false);
        Assert.Equal("    a();\n    b();\nc();", indented.ApplyTo(text));
        Assert.True(indented.HasSelection);

        var back = ScriptCodeAssist.IndentLines("    a();\n      b();", 0, 17, outdent: true);
        Assert.Equal("a();\n  b();", back.ApplyTo("    a();\n      b();"));
    }

    [Fact]
    public void ToggleCommentAddsAndRemovesAtTheShallowestIndent()
    {
        var text = "    a();\n        b();";
        var commented = ScriptCodeAssist.ToggleComment(text, 0, text.Length, ScriptLanguage.Lsl);
        var result = commented.ApplyTo(text);
        Assert.Equal("    // a();\n    //     b();", result);
        Assert.Equal(text, ScriptCodeAssist.ToggleComment(result, 0, result.Length, ScriptLanguage.Lsl).ApplyTo(result));
        Assert.Equal("-- x = 1", ScriptCodeAssist.ToggleComment("x = 1", 0, 0, ScriptLanguage.Luau).ApplyTo("x = 1"));
    }

    [Fact]
    public void LineCommandsDuplicateMoveAndDelete()
    {
        var text = "one\ntwo\nthree";
        Assert.Equal("one\ntwo\ntwo\nthree", ScriptCodeAssist.DuplicateLines(text, 5, 5).ApplyTo(text));
        Assert.Equal("two\none\nthree", ScriptCodeAssist.MoveLines(text, 5, 5, up: true)!.Value.ApplyTo(text));
        Assert.Equal("one\nthree\ntwo", ScriptCodeAssist.MoveLines(text, 5, 5, up: false)!.Value.ApplyTo(text));
        Assert.Null(ScriptCodeAssist.MoveLines(text, 1, 1, up: true));
        Assert.Null(ScriptCodeAssist.MoveLines(text, 10, 10, up: false));
        Assert.Equal("one\nthree", ScriptCodeAssist.DeleteLines(text, 5, 5).ApplyTo(text));
        Assert.Equal("one\ntwo", ScriptCodeAssist.DeleteLines(text, 10, 10).ApplyTo(text));
    }

    [Fact]
    public void MovingALineKeepsTheCaretOnIt()
    {
        var text = "one\ntwo";
        var edit = ScriptCodeAssist.MoveLines(text, 5, 5, up: true)!.Value;
        Assert.Equal("t|wo\none", Show(text, edit));
    }

    [Fact]
    public void SmartHomeTogglesBetweenCodeAndColumnZero()
    {
        var text = "x\n    abc";
        Assert.Equal(6, ScriptCodeAssist.SmartHome(text, 8));
        Assert.Equal(2, ScriptCodeAssist.SmartHome(text, 6));
    }

    [Fact]
    public void BracketsMatchOutsideStringsAndComments()
    {
        var text = "f(\"(\", g(1)) // )";
        var mask = ScriptCodeMask.Build(text, false);
        Assert.Equal((1, 11), ScriptCodeAssist.MatchBracket(text, 2, mask));
        Assert.Equal((1, 11), ScriptCodeAssist.MatchBracket(text, 12, mask));
        Assert.Equal((8, 10), ScriptCodeAssist.MatchBracket(text, 9, mask));
        Assert.Null(ScriptCodeAssist.MatchBracket(text, 3, mask));
    }

    [Fact]
    public void CallContextNamesTheFunctionAndArgument()
    {
        var text = "llSetText(\"a,b\", llList2Vector(x, 1), ";
        var mask = ScriptCodeMask.Build(text, false);
        var contexts = ScriptCodeAssist.CallContexts(text, text.Length, mask, luau: false);
        Assert.Single(contexts);
        Assert.Equal("llSetText", contexts[0].Name);
        Assert.Equal(2, contexts[0].ArgumentIndex);

        var inner = ScriptCodeAssist.CallContexts(text, text.IndexOf("1)", StringComparison.Ordinal), mask, luau: false);
        Assert.Equal("llList2Vector", inner[0].Name);
        Assert.Equal(1, inner[0].ArgumentIndex);
        Assert.Equal("llSetText", inner[1].Name);
    }

    [Fact]
    public void VectorLiteralCommasAreNotArguments()
    {
        var text = "llSetText(\"x\", <1, 1";
        var contexts = ScriptCodeAssist.CallContexts(text, text.Length, ScriptCodeMask.Build(text, false), luau: false);
        Assert.Equal(1, contexts[0].ArgumentIndex);

        var after = "llSetText(\"x\", <1, 1, 1>, ";
        Assert.Equal(2, ScriptCodeAssist.CallContexts(after, after.Length, ScriptCodeMask.Build(after, false), luau: false)[0].ArgumentIndex);

        // A comparison is not a vector.
        var comparison = "f(a < b, ";
        Assert.Equal(1, ScriptCodeAssist.CallContexts(comparison, comparison.Length, ScriptCodeMask.Build(comparison, false), luau: false)[0].ArgumentIndex);
    }

    [Fact]
    public void ControlKeywordsAreNotCalls()
    {
        var text = "if (llAbs(";
        var contexts = ScriptCodeAssist.CallContexts(text, text.Length, ScriptCodeMask.Build(text, false), luau: false);
        Assert.Single(contexts);
        Assert.Equal("llAbs", contexts[0].Name);
        Assert.Empty(ScriptCodeAssist.CallContexts("if (", 4, ScriptCodeMask.Build("if (", false), luau: false));
    }

    [Fact]
    public void LuauCallsKeepTheirNamespace()
    {
        var text = "ll.Say(0, ";
        var contexts = ScriptCodeAssist.CallContexts(text, text.Length, ScriptCodeMask.Build(text, true), luau: true);
        Assert.Equal("ll.Say", contexts[0].Name);
        Assert.Equal(1, contexts[0].ArgumentIndex);
    }

    private const string Sample = """
        integer gCount;
        string label(integer n, string prefix)
        {
            if (n > 0) { n--; }
            return prefix + (string)n;
        }

        default
        {
            touch_start(integer total)
            {
                gCount++;
                state other;
            }
        }

        state other
        {
            state_entry() { }
        }
        """;

    [Fact]
    public void LslSymbolsCollectFunctionsVariablesStatesAndOutline()
    {
        var mask = ScriptCodeMask.Build(Sample, false);
        var symbols = ScriptCodeAssist.CollectSymbols(Sample, mask, luau: false);
        var label = Assert.Single(symbols.Functions);
        Assert.Equal("label", label.Name);
        Assert.Equal("string", label.ReturnType);
        Assert.Equal(["n", "prefix"], label.Parameters.Select(parameter => parameter.Name));
        Assert.Contains(symbols.Variables, variable => variable.Name == "gCount" && variable.Type == "integer");
        Assert.Contains(symbols.Variables, variable => variable.Name == "total");
        Assert.Equal(["other"], symbols.States);
        Assert.Equal(["label()", "default", "touch_start", "state other", "state_entry"], symbols.Outline.Select(entry => entry.Label.Trim()));
    }

    [Fact]
    public void LslScopeTellsStatesFromCode()
    {
        var mask = ScriptCodeMask.Build(Sample, false);
        Assert.Equal(ScriptScope.Global, ScriptCodeAssist.ScopeAt(Sample, 0, mask));
        Assert.Equal(ScriptScope.State, ScriptCodeAssist.ScopeAt(Sample, Sample.IndexOf("touch_start", StringComparison.Ordinal), mask));
        Assert.Equal(ScriptScope.Code, ScriptCodeAssist.ScopeAt(Sample, Sample.IndexOf("gCount++", StringComparison.Ordinal), mask));
        Assert.Equal(ScriptScope.Code, ScriptCodeAssist.ScopeAt(Sample, Sample.IndexOf("return", StringComparison.Ordinal), mask));
    }

    [Fact]
    public void LuauSymbolsCollectFunctionsAndLocals()
    {
        const string text = "local count: number = 0\nlocal function greet(name: string, ...)\n    for i, v in pairs(t) do end\nend\nhandler = function(a) end";
        var symbols = ScriptCodeAssist.CollectSymbols(text, ScriptCodeMask.Build(text, true), luau: true);
        Assert.Equal(["greet", "handler"], symbols.Functions.Select(function => function.Name));
        Assert.Equal(["name", "..."], symbols.Functions[0].Parameters.Select(parameter => parameter.Name));
        Assert.Equal("string", symbols.Functions[0].Parameters[0].Type);
        Assert.Contains(symbols.Variables, variable => variable.Name == "count" && variable.Type == "number");
        Assert.Contains(symbols.Variables, variable => variable.Name == "v");
    }

    [Fact]
    public void KeywordsCarryStructuredParameters()
    {
        var say = ScriptKeywords.DefaultLsl.Find("llSay");
        Assert.NotNull(say);
        Assert.Equal(ScriptKeywordKind.Function, say!.Kind);
        Assert.Equal(2, say.Parameters.Count);
        Assert.Equal("integer", say.Parameters[0].Type);
        Assert.False(string.IsNullOrEmpty(say.Description));
        Assert.StartsWith("void llSay(integer ", say.Signature, StringComparison.Ordinal);

        var touch = ScriptKeywords.DefaultLsl.Find("touch_start");
        Assert.Equal(ScriptKeywordKind.Event, touch!.Kind);
        Assert.Single(touch.Parameters);
    }

    [Fact]
    public void CompletionRanksPrefixMatchesAndFiltersByScope()
    {
        var keywords = ScriptKeywords.DefaultLsl;
        var mask = ScriptCodeMask.Build(Sample, false);
        var symbols = ScriptCodeAssist.CollectSymbols(Sample, mask, luau: false);
        var code = ScriptCodeAssist.Complete("llSa", keywords, symbols, ScriptLanguage.Lsl, ScriptScope.Code, afterState: false);
        Assert.Contains(code, item => item.Name == "llSay");
        Assert.All(code, item => Assert.StartsWith("llSa", item.Name, StringComparison.OrdinalIgnoreCase));

        var events = ScriptCodeAssist.Complete("touch", keywords, symbols, ScriptLanguage.Lsl, ScriptScope.State, afterState: false);
        Assert.All(events, item => Assert.Equal(ScriptCompletionKind.Event, item.Kind));
        Assert.Contains(events, item => item.Name == "touch_start");

        var own = ScriptCodeAssist.Complete("lab", keywords, symbols, ScriptLanguage.Lsl, ScriptScope.Code, afterState: false);
        Assert.Equal(ScriptCompletionKind.UserFunction, own[0].Kind);

        var states = ScriptCodeAssist.Complete("o", keywords, symbols, ScriptLanguage.Lsl, ScriptScope.Code, afterState: true);
        Assert.Equal(["other"], states.Select(item => item.Name));
    }

    [Fact]
    public void LuauCompletionFindsNamespacedFunctions()
    {
        var items = ScriptCodeAssist.Complete("ll.Sa", ScriptKeywords.DefaultLua, new ScriptDocumentSymbols(), ScriptLanguage.Luau, ScriptScope.Code, afterState: false);
        Assert.Contains(items, item => item.Name == "ll.Say");
    }

    [Fact]
    public void AcceptingAFunctionAddsParenthesesAndAnEventBecomesAHandler()
    {
        var say = new ScriptCompletionItem("llSay", ScriptCompletionKind.Function, string.Empty, string.Empty, [new ScriptParameter("channel", "integer", string.Empty)]);
        Assert.Equal("llSay(|)", Show("llS", ScriptCodeAssist.AcceptCompletion("llS", 0, 3, say, ScriptLanguage.Lsl, ScriptScope.Code)));

        var reset = new ScriptCompletionItem("llResetScript", ScriptCompletionKind.Function, string.Empty, string.Empty, []);
        Assert.Equal("llResetScript()|", Show("llRes", ScriptCodeAssist.AcceptCompletion("llRes", 0, 5, reset, ScriptLanguage.Lsl, ScriptScope.Code)));
        Assert.Equal("llSay|(", Show("llS(", ScriptCodeAssist.AcceptCompletion("llS(", 0, 3, say, ScriptLanguage.Lsl, ScriptScope.Code)));

        var touch = new ScriptCompletionItem("touch_start", ScriptCompletionKind.Event, string.Empty, string.Empty, [new ScriptParameter("total_number", "integer", string.Empty)]);
        Assert.Equal(
            "    touch_start(integer total_number)\n    {\n        |\n    }",
            Show("    tou", ScriptCodeAssist.AcceptCompletion("    tou", 4, 7, touch, ScriptLanguage.Lsl, ScriptScope.State)));
    }

    [Fact]
    public void SignaturesResolveKeywordAndScriptFunctions()
    {
        var mask = ScriptCodeMask.Build(Sample, false);
        var symbols = ScriptCodeAssist.CollectSymbols(Sample, mask, luau: false);
        Assert.Equal(2, ScriptCodeAssist.ResolveSignature("llSay", ScriptKeywords.DefaultLsl, symbols)!.Parameters.Count);
        Assert.Equal("label", ScriptCodeAssist.ResolveSignature("label", ScriptKeywords.DefaultLsl, symbols)!.Name);
        Assert.Null(ScriptCodeAssist.ResolveSignature("nothing", ScriptKeywords.DefaultLsl, symbols));
        Assert.StartsWith("integer gCount", ScriptCodeAssist.DescribeWord("gCount", ScriptKeywords.DefaultLsl, symbols), StringComparison.Ordinal);
    }

    [Fact]
    public void DiffFindsTheChangedRange()
    {
        Assert.Equal((4, 4, 6), ScriptCodeAssist.Diff("abc\ndef", "abc\nXXdef"));
        Assert.Equal((1, 3, 1), ScriptCodeAssist.Diff("abcd", "ad"));
        Assert.Equal((3, 3, 3), ScriptCodeAssist.Diff("abc", "abc"));
    }

    [Fact]
    public void RangesMoveWithEditsAndVanishWhenTouched()
    {
        // "llSay(0, missing);" with a squiggle on "missing" (offset 9, length 7).
        var inserted = ScriptCodeAssist.Diff("llSay(0, missing);", "x\nllSay(0, missing);");
        Assert.Equal((11, 7), ScriptCodeAssist.ShiftRange(9, 7, inserted));

        var after = ScriptCodeAssist.Diff("llSay(0, missing);", "llSay(0, missing); // ok");
        Assert.Equal((9, 7), ScriptCodeAssist.ShiftRange(9, 7, after));

        var fixedWord = ScriptCodeAssist.Diff("llSay(0, missing);", "llSay(0, found);");
        Assert.Null(ScriptCodeAssist.ShiftRange(9, 7, fixedWord));
    }

    [Fact]
    public void CompilerAnchorsClearWhenTheirLineIsEdited()
    {
        // The compiler points at ")" after "missing"; fixing the word on that line clears it.
        const string text = "a();\n    llSay(0, missing);\nb();";
        var anchor = text.IndexOf(");\nb", StringComparison.Ordinal);
        var fixedText = text.Replace("missing", "1", StringComparison.Ordinal);
        Assert.Null(ScriptCodeAssist.ShiftAnchor(text, anchor, 1, ScriptCodeAssist.Diff(text, fixedText)));

        // Lines added above (Enter at the end of the previous line) only move it.
        var pushed = text.Insert(4, "\n");
        Assert.Equal((anchor + 1, 1), ScriptCodeAssist.ShiftAnchor(text, anchor, 1, ScriptCodeAssist.Diff(text, pushed)));

        // Edits on other lines leave it alone.
        var other = text + "\nc();";
        Assert.Equal((anchor, 1), ScriptCodeAssist.ShiftAnchor(text, anchor, 1, ScriptCodeAssist.Diff(text, other)));
    }

    [Theory]
    [InlineData("f(a);", new int[0])]
    [InlineData("f(a;", new[] { 1 })]
    [InlineData("f(a));", new[] { 4 })]
    [InlineData("{ f(a }", new[] { 3 })]
    [InlineData("f(a]", new[] { 1, 3 })]
    [InlineData("s = \"(\"; // )", new int[0])]
    public void BracketProblemsAreFound(string text, int[] expected)
    {
        Assert.Equal(expected, ScriptCodeAssist.FindBracketProblems(text, ScriptCodeMask.Build(text, false)));
    }

    [Fact]
    public void RenameReplacesEveryCodeUseAsOneEdit()
    {
        const string text = "integer count;\nf() { count++; llSay(0, \"count\"); // count\n t.count = count; }";
        var at = text.IndexOf("count++", StringComparison.Ordinal);
        var edit = ScriptCodeAssist.Rename(text, at, at + 5, "total", ScriptCodeMask.Build(text, false))!.Value;
        var result = edit.ApplyTo(text);
        Assert.Equal("integer total;\nf() { total++; llSay(0, \"count\"); // count\n t.count = total; }", result);
        Assert.Equal(result.IndexOf("total++", StringComparison.Ordinal) + 5, edit.Caret);
        Assert.Null(ScriptCodeAssist.Rename(text, at, at + 5, "2bad", ScriptCodeMask.Build(text, false)));
    }

    [Fact]
    public void PastedBlocksTakeTheIndentationWhereTheyLand()
    {
        const string text = "default\n{\n    state_entry()\n    {\n        \n    }\n}";
        var caret = text.IndexOf("        \n", StringComparison.Ordinal) + 8;
        const string paste = "if (a)\n{\n    b();\n}";
        var edit = ScriptCodeAssist.PasteEdit(text, caret, caret, paste)!.Value;
        Assert.Contains("        if (a)\n        {\n            b();\n        }\n    }", edit.ApplyTo(text), StringComparison.Ordinal);

        // Whole lines pasted with the caret at column 0 of a code line go in above it, at its indentation.
        const string code = "{\n    x();\n}";
        var lineStart = code.IndexOf("    x", StringComparison.Ordinal);
        var lines = ScriptCodeAssist.PasteEdit(code, lineStart, lineStart, "a();\n  b();\n")!.Value;
        Assert.Equal("{\n    a();\n      b();\n    x();\n}", lines.ApplyTo(code));

        Assert.Null(ScriptCodeAssist.PasteEdit(code, 0, 0, "one line"));
    }

    [Fact]
    public void MaskKnowsLiteralsAndOpenLineComments()
    {
        const string text = "a = \"x\"; // c";
        var mask = ScriptCodeMask.Build(text, false);
        Assert.False(mask.IsInLiteral(3));
        Assert.True(mask.IsInLiteral(5));
        Assert.False(mask.IsInLiteral(7));
        Assert.True(mask.IsInLiteral(text.Length));
        Assert.True(mask.IsCode(0));
        Assert.False(mask.IsCode(4));
    }
}
