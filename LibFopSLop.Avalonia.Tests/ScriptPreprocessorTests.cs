using LibFopSLop.Avalonia.Scripting;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ScriptPreprocessorTests
{
    private static readonly ScriptPreprocessorOptions s_plain = new()
    {
        ScriptName = "main",
        AgentId = new Guid("11111111-2222-3333-4444-555555555555"),
        AgentName = "Test Resident",
        Now = new DateTimeOffset(2026, 12, 25, 10, 20, 30, TimeSpan.Zero),
        RemoveUnused = false,
    };

    private static ScriptPreprocessorResult Run(string script, params (string Name, string Text)[] includes) =>
        ScriptPreprocessor.Run(script, s_plain, includes.ToDictionary(static include => include.Name, static include => (ScriptInclude?)new ScriptInclude(include.Name, include.Text, Guid.Empty)));

    private static string Expand(string script, params (string Name, string Text)[] includes)
    {
        var result = Run(script, includes);
        Assert.Empty(result.Messages);
        return Squeeze(result.Output);
    }

    private static string Squeeze(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string ErrorOf(string script, params (string Name, string Text)[] includes)
    {
        var result = Run(script, includes);
        Assert.True(result.HasErrors);
        return result.Messages.First(static message => message.IsError).Text;
    }

    [Theory]
    [InlineData("#define A 5\nx = A;", "x = 5;")]
    [InlineData("#define A B\n#define B 7\nx = A;", "x = 7;")]
    [InlineData("#define A A + 1\nx = A;", "x = A + 1;")]
    [InlineData("#define A 1\n#undef A\nx = A;", "x = A;")]
    [InlineData("#define TWICE(x) ((x) * 2)\ny = TWICE(a + 1);", "y = ((a + 1) * 2);")]
    [InlineData("#define TWICE(x) x x\ny = TWICE;", "y = TWICE;")]
    [InlineData("#define F(a, b) b a\nF([1, 2], G(3, 4));", "G(3, 4) [1, 2];")]
    [InlineData("#define NOTHING() 9\nx = NOTHING();", "x = 9;")]
    [InlineData("#define SAY(...) llOwnerSay(llList2CSV([__VA_ARGS__]))\nSAY(1, \"two\");", "llOwnerSay(llList2CSV([1, \"two\"]));")]
    [InlineData("#define SAY(a, ...) f(a, ##__VA_ARGS__)\nSAY(1); SAY(1, 2, 3);", "f(1); f(1, 2, 3);")]
    [InlineData("#define NAME(x) #x\ns = NAME(a  \"b\");", "s = \"a \\\"b\\\"\";")]
    [InlineData("#define JOIN(a, b) a##b\nJOIN(ll, Say)(0, JOIN(x, 1));", "llSay(0, x1);")]
    [InlineData("#define JOIN(a, b) a ## b\nq = JOIN(, 3);", "q = 3;")]
    [InlineData("#define LONG 1 + \\\n  2\nx = LONG;", "x = 1 + 2;")]
    [InlineData("#define A 1\ns = \"A\"; // A\n/* A */", "s = \"A\";")]
    [InlineData("#define NEG -1\nx = 3-NEG;", "x = 3- -1;")]
    [InlineData("#define F(x) x\nF\n(4);", "4;")]
    public void Macros_expand_as_in_C(string script, string expected)
    {
        Assert.Equal(expected, Expand(script));
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("0", false)]
    [InlineData("TRUE", true)]
    [InlineData("MISSING", false)]
    [InlineData("LEVEL > 2 && LEVEL < 0x10", true)]
    [InlineData("defined(LEVEL) && !defined MISSING", true)]
    [InlineData("1 + 2 * 3 == 7", true)]
    [InlineData("(1 << 4) % 3 == 1", true)]
    [InlineData("defined(MISSING) && 1 / MISSING", false)]
    [InlineData("LEVEL ? 0 : 1", false)]
    [InlineData("-1 < 0", true)]
    public void Conditions_are_worked_out(string condition, bool holds)
    {
        Assert.Equal(holds ? "yes" : "no", Expand($"#define LEVEL 3\n#if {condition}\nyes\n#else\nno\n#endif"));
    }

    [Fact]
    public void Only_the_first_branch_that_holds_counts()
    {
        const string Script = "#ifdef A\na\n#elif 1\n#ifndef B\nb\n#else\nc\n#endif\n#elif 1\nd\n#else\ne\n#endif";
        Assert.Equal("b", Expand(Script));
        Assert.Equal("a", Expand("#define A\n" + Script));
        Assert.Equal("c", Expand("#define B\n" + Script));
    }

    [Fact]
    public void Text_left_out_by_a_condition_may_hold_anything_known_or_not()
    {
        Assert.Equal("x", Expand("#if 0\n#include \"nowhere\"\n#error no\n#whatever\n#endif\nx"));
    }

    [Theory]
    [InlineData("#if 1\nx", "This condition has no #endif.")]
    [InlineData("#endif", "#endif without an #if before it.")]
    [InlineData("#if 1\n#else\n#else\n#endif", "#else after #else.")]
    [InlineData("#error Not this way", "Not this way")]
    [InlineData("#frob", "#frob is not something the preprocessor knows.")]
    [InlineData("#define F(a, b) a\nF(1);", "F takes 2 arguments, and this call has 1.")]
    [InlineData("#define F(a) a\nF(1;", "The call of F has no closing bracket.")]
    [InlineData("#if \"a\"\n#endif", "This condition cannot be worked out: \"\"a\"\" is not a whole number.")]
    [InlineData("#define A\ns = \"abc;", "This text is never closed with a quotation mark.")]
    public void Mistakes_are_named(string script, string expected)
    {
        Assert.Equal(expected, ErrorOf(script));
    }

    [Fact]
    public void Predefined_names()
    {
        Assert.Equal(
            "2 \"main\" \"11111111-2222-3333-4444-555555555555\" \"Test Resident\" 1798194030 0 1 \"Dec 25 2026\"",
            Expand("#define X\n\n__LINE__ __FILE__ __AGENTID__ __AGENTNAME__ __UNIXTIME__ __COUNTER__ __COUNTER__ __DATE__"));
        Assert.Equal("((integer)(\"5\"))", Expand("integer(\"5\")"));
    }

    [Fact]
    public void Includes_are_asked_for_then_used()
    {
        const string Script = "#include \"lib\"\nx = VALUE;";
        Assert.Equal(["lib"], ScriptPreprocessor.Run(Script, s_plain).MissingIncludes);
        Assert.Equal("integer inside; x = 4;", Expand(Script, ("lib", "#define VALUE 4\ninteger inside;")));
        Assert.Equal("x = 4;", Expand("#include <lib>\nx = VALUE;", ("lib", "#define VALUE 4")));
        Assert.Equal("a; b;", Expand("#include \"lib\"\n#include \"lib\"\nb;", ("lib", "#pragma once\na;")));
        Assert.Equal("\"main\" \"lib\" 1 \"main\"", Expand("__FILE__\n#include \"lib\"\n__FILE__", ("lib", "\n__FILE__ __LINE__")));
        Assert.Contains("was not found", Assert.Single(ScriptPreprocessor.Run(Script, s_plain, new Dictionary<string, ScriptInclude?> { ["lib"] = null }).Messages).Text);
    }

    [Fact]
    public void A_file_that_includes_itself_ends_with_an_error()
    {
        Assert.Contains("includes itself", string.Join('\n', Run("#include \"a\"", ("a", "x\n#include \"a\"")).Messages.Select(static message => message.Text)));
    }

    [Fact]
    public void Macros_that_explode_end_with_an_error()
    {
        var script = new System.Text.StringBuilder("#define A0 x x x x\n");
        for (var level = 1; level < 20; level++)
        {
            script.Append($"#define A{level} A{level - 1} A{level - 1} A{level - 1} A{level - 1}\n");
        }

        Assert.Contains("far too large", ErrorOf(script.Append("A19").ToString()));
    }

    [Fact]
    public void An_ordinary_script_is_left_alone()
    {
        const string Script = """
            // A comment stays
            integer unused = 3;
            list items = [1, 2];
            integer switch(integer value) { return value; }
            string words = "two
            lines";
            default { touch_start(integer count) { if (switch(1) == 1) { items = [<1,2,3>, "#define"]; return; } } }
            """;
        var result = ScriptPreprocessor.Run(Script, s_plain with { RemoveUnused = true });
        Assert.False(result.Changed);
        Assert.Empty(result.Messages);
    }

    [Fact]
    public void A_script_can_ask_to_be_left_alone()
    {
        var result = Run("//fspreprocessor off\n#define A 1\nA");
        Assert.False(result.Changed);
        Assert.Contains("#define A 1", result.Output);
    }

    [Fact]
    public void Lists_with_brackets()
    {
        Assert.Equal("x = llList2Integer(a,0);", Expand("x = (integer)a[0];"));
        Assert.Equal("x = llList2String(a,llList2Integer(b,i + 1));", Expand("x = (string)a[(integer)b[i + 1]];"));
        Assert.Equal("x = llList2Key(a,-1);", Expand("x = (key)(a[-1]);"));
        Assert.Equal("x = llList2List(a,2,2); y = llList2List(a,2, 5);", Expand("x = (list)a[2]; y = (list)a[2, 5];"));
        var set = Expand("default { state_entry() { a[i] = f(1, 2) + 3; } }");
        Assert.EndsWith("{ a = lazy_list_set(a,i, [f(1, 2) + 3]); } }", set);
        Assert.StartsWith("list lazy_list_set(list items, integer index, list value)", set);
        Assert.Equal(2, Expand("list lazy_list_set(list L, integer i, list v) { return L; } default { state_entry() { a[i] = 1; } }").Split("lazy_list_set").Length - 1);
        Assert.Contains("(integer)a[0]", ErrorOf("x = (integer)b[0]; y = a[1];"));
    }

    [Fact]
    public void Switch_becomes_jumps()
    {
        var output = Expand("""
            default { state_entry() {
                switch (x)
                {
                    case 1:
                    case 2: { a(); break; }
                    case "three" { b(); }
                    default: c();
                }
            } }
            """);
        Assert.Contains(
            "{ if ((x) == (1)) jump _switch1_case1; if ((x) == (2)) jump _switch1_case2; if ((x) == (\"three\")) jump _switch1_case3; jump _switch1_default; "
            + "@_switch1_case1; @_switch1_case2; { a(); jump _switch1_end; } @_switch1_case3; { b(); } @_switch1_default; c(); @_switch1_end; }",
            output);
    }

    [Fact]
    public void Switches_nest_and_do_without_default()
    {
        var output = Expand("f() { switch (x) { case 1: switch (y) { case 2: break; } break; } }");
        Assert.Contains("jump _switch1_end; @_switch1_case1; jump _switch1_end; @_switch1_end; } jump _switch2_end;", output);
        Assert.EndsWith("@_switch2_end; } }", output);
        Assert.Contains("once for every case", Assert.Single(Run("f() { switch (next()) { case 1: a(); break; case 2: b(); } }").Messages).Text);
        Assert.Contains("cannot jump", ErrorOf("f() { switch (x) { { case 1: a(); } } }"));
    }

    [Fact]
    public void Unused_functions_and_variables_are_left_out()
    {
        var result = ScriptPreprocessor.Run("""
            #define X 1
            integer used = X;
            integer lost = 2;
            helper() { llOwnerSay((string)used); }
            string other() { return (string)lost; }
            vector size() { helper(); return <1, 1, 1>; }
            default { state_entry() { helper(); } }
            """, s_plain with { RemoveUnused = true });
        Assert.Equal(["lost", "other()", "size()"], result.LeftOut);
        Assert.True(result.HasState);
        Assert.False(Run("#define A 1\nf() { }").HasState);
        Assert.Equal("integer used = 1; helper() { llOwnerSay((string)used); } default { state_entry() { helper(); } }", Squeeze(result.Output));
    }

    [Fact]
    public void Places_lead_back_to_the_source()
    {
        const string Script = "#include \"lib\"\n#define BAD oops oops\n\ndefault\n{\n    a = b + BAD;\n}";
        var result = Run(Script, ("lib", "\n\nfirst();\n  second();"));
        ScriptSourcePlace Find(string text)
        {
            var at = ScriptEditorText.LineColumnOf(result.Output, result.Output.IndexOf(text, StringComparison.Ordinal));
            return result.PlaceOf(at.Line, at.Column)!.Value;
        }

        Assert.Equal(new ScriptSourcePlace("lib", 3, 2, 0, 0), Find("second"));
        Assert.Equal(new ScriptSourcePlace("lib", 3, 5, 0, 0), Find("ond();"));
        Assert.Equal(new ScriptSourcePlace(string.Empty, 5, 8, 5, 8), Find("b +"));
        Assert.Equal(new ScriptSourcePlace(string.Empty, 5, 12, 5, 12), Find("oops;"));
    }

    [Fact]
    public void Compiler_messages_name_the_line_the_author_wrote()
    {
        const string Source = "#define A 1\n\n\ndefault { state_entry() { integer x = A; bad } }";
        var result = Run(Source);
        var upload = ScriptSourceEnvelope.Wrap(Source, result.Output, true, s_plain.Now, out var first);
        var prepared = new PreparedScript(upload, result, first);
        var at = ScriptEditorText.LineColumnOf(upload, upload.LastIndexOf("bad", StringComparison.Ordinal));
        var row = prepared.ToErrorRow($"({at.Line}, {at.Column}) : ERROR : Syntax error");
        Assert.Equal((3, Source.Split('\n')[3].IndexOf("bad", StringComparison.Ordinal)), (row.Line, row.Column));
        Assert.Equal($"(3, {row.Column}) : ERROR : Syntax error", row.Text);
        Assert.Equal("Something else", prepared.ToErrorRow("Something else").Text);
    }

    [Theory]
    [InlineData("default { } // a /* b */ c")]
    [InlineData("/**/ //|* |/ /| */ **//")]
    [InlineData("")]
    [InlineData("x /")]
    [InlineData("x *")]
    [InlineData("//end_unprocessed_text\n*/\n//end_unprocessed_text")]
    public void The_stored_form_gives_the_source_back(string source)
    {
        var stored = ScriptSourceEnvelope.Wrap(source, "default { }", true, s_plain.Now, out var first);
        Assert.Equal((source, true), ScriptSourceEnvelope.Unwrap(stored));
        Assert.Equal((source, true), ScriptSourceEnvelope.Unwrap(stored.Replace("\n", "\r\n")));
        Assert.Equal("default { }", stored.Split('\n')[first]);
        Assert.Equal(("plain", false), ScriptSourceEnvelope.Unwrap("plain"));
    }

    [Fact]
    public void The_compact_form_means_the_same()
    {
        const string Script = "#define A 1\ninteger x = 1;\nreturn x - -1;\nfloat f = 1. ;";
        Assert.Equal("integer x=1;return x- -1;float f=1.;\n", ScriptPreprocessor.Run(Script, s_plain with { Compact = true }).Output);
    }

    [Fact]
    public void Files_come_only_from_the_folder()
    {
        var root = Directory.CreateTempSubdirectory("lfs-include").FullName;
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "scripts", "deep")).Parent!.FullName;
            File.WriteAllText(Path.Combine(folder, "deep", "a.lsl"), "x");
            File.WriteAllText(Path.Combine(root, "secret.txt"), "x");
            Assert.Equal(Path.Combine(folder, "deep", "a.lsl"), ScriptIncludeFolder.PathOf(folder, "deep/a.lsl"));
            Assert.Null(ScriptIncludeFolder.PathOf(folder, "../secret.txt"));
            Assert.Null(ScriptIncludeFolder.PathOf(folder, Path.Combine(root, "secret.txt")));
            Assert.Null(ScriptIncludeFolder.PathOf(folder, "missing.lsl"));
            Assert.Null(ScriptIncludeFolder.PathOf(string.Empty, "a.lsl"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void The_editor_knows_macros_and_directives()
    {
        const string Script = "  #define BIG 5\n#define ADD(a, b) a + b\nx = \"#define NO\";";
        var symbols = ScriptCodeAssist.CollectSymbols(Script, ScriptCodeMask.Build(Script, false), false);
        Assert.Equal("BIG", Assert.Single(symbols.Variables).Name);
        Assert.Equal(["a", "b"], Assert.Single(symbols.Functions).Parameters.Select(static parameter => parameter.Name));
        var spans = new List<SyntaxSpan>();
        ScriptSyntaxHighlighter.Tokenize(Script, ScriptKeywords.DefaultLsl, spans);
        Assert.Contains(new SyntaxSpan(2, 7, SyntaxColor.ControlFlow), spans);
    }
}
