using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ArithmeticTests
{
    [Theory]
    [InlineData("2+3*4", "14")]
    [InlineData("(2 + 3) * 4", "20")]
    [InlineData("0.1+0.2", "0.3")]
    [InlineData("-2^2", "-4")]
    [InlineData("2^3^2", "512")]
    [InlineData("10 % 4", "2")]
    [InlineData("sqrt(16) + abs(-1)", "5")]
    [InlineData("round(cos(60) * 100)", "50")]
    [InlineData("7 - 2 - 1", "4")]
    public void CalculatesInTheUsualOrder(string text, string expected)
    {
        Assert.Equal(expected, Arithmetic.Format(Arithmetic.Evaluate(text)!.Value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("2+")]
    [InlineData("1/0")]
    [InlineData("(1")]
    [InlineData("1 2")]
    [InlineData("hat(1)")]
    [InlineData("1.2.3")]
    public void AnythingElseHasNoValue(string text)
    {
        Assert.Null(Arithmetic.Evaluate(text));
    }

    [Fact]
    public void ALongRowOfBracketsIsRefusedInsteadOfOverflowing()
    {
        Assert.Null(Arithmetic.Evaluate(new string('(', 100_000)));
        Assert.Null(Arithmetic.Evaluate(new string('-', 100_000)));
    }
}
