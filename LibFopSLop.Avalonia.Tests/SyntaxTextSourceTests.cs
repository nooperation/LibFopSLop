using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Scripting;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SyntaxTextSourceTests
{
    private static List<string> Runs(string text, params SyntaxSpan[] spans)
    {
        var plain = new GenericTextRunProperties(Typeface.Default);
        var coloured = new GenericTextRunProperties(Typeface.Default, 20);
        var source = new SyntaxTextSource(text, spans, plain, _ => coloured);
        var runs = new List<string>();
        var index = 0;
        while (source.GetTextRun(index) is { } run)
        {
            runs.Add((ReferenceEquals(run.Properties, coloured) ? "*" : string.Empty) + run.Text);
            index += run.Length;
        }

        Assert.Equal(text.Length, index);
        return runs;
    }

    [Fact]
    public void RunsAreTheColouredAndThePlainPieces()
    {
        Assert.Equal(["*int", " a = ", "*12", ";"], Runs("int a = 12;", new SyntaxSpan(0, 3, SyntaxColor.DataType), new SyntaxSpan(8, 2, SyntaxColor.Constant)));
        Assert.Empty(Runs(string.Empty));
        Assert.Equal(["plain"], Runs("plain"));
    }

    [Fact]
    public void RunsEndWithTheLineAndKeepItsBreakWhole()
    {
        Assert.Equal(["*/* a\n", "*b */", "\n", "\n", "c"], Runs("/* a\nb */\n\nc", new SyntaxSpan(0, 9, SyntaxColor.Constant)));
        Assert.Equal(["*// a\r\n", "b"], Runs("// a\r\nb", new SyntaxSpan(0, 5, SyntaxColor.Constant)));
    }

    [Fact]
    public void AMarkStaysWithItsLetter()
    {
        Assert.Equal(["*\"a\"\u0301", " b"], Runs("\"a\"\u0301 b", new SyntaxSpan(0, 3, SyntaxColor.Constant)));
        Assert.Equal(["*x\U0001F600", "y"], Runs("x\U0001F600y", new SyntaxSpan(0, 2, SyntaxColor.Constant)));
    }

    [Theory]
    [InlineData("a\nb\nc", "a\nbx\nc", 2)]
    [InlineData("a\nb", "ab", 0)]
    [InlineData("a\n", "a\nx", 2)]
    [InlineData("a\nb", "a\nb", 2)]
    [InlineData("", "a", 0)]
    public void TheFirstChangedLineIsTheOneWithTheFirstOtherCharacter(string before, string after, int expected)
    {
        Assert.Equal(expected, SyntaxTextSource.FirstChangedLine(before, [], after, []));
    }

    [Fact]
    public void AnotherColourFurtherUpCountsAsAChange()
    {
        SyntaxSpan[] before = [new(0, 1, SyntaxColor.DataType), new(2, 4, SyntaxColor.Constant)];
        SyntaxSpan[] after = [new(0, 1, SyntaxColor.DataType), new(2, 5, SyntaxColor.Constant)];
        Assert.Equal(2, SyntaxTextSource.FirstChangedLine("a\nbb\nc", before, "a\nbb\ncc", after));
        Assert.Equal(0, SyntaxTextSource.FirstChangedLine("a\nbb\nc", [], "a\nbb\ncc", after));
    }
}
