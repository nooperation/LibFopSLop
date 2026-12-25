using System.Numerics;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Models;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ColorVisionTests
{
    public static TheoryData<ColorVisionMode> Modes => [.. Enum.GetValues<ColorVisionMode>().Where(static mode => mode != ColorVisionMode.None)];

    [Theory]
    [MemberData(nameof(Modes))]
    public void GreysStayAsTheyAre(ColorVisionMode mode)
    {
        foreach (var level in new[] { 0f, 0.2f, 1f })
        {
            var result = ColorVision.Apply(ColorVision.Matrix(mode, 1f)!.Value, new Vector3(level));
            Assert.True(Vector3.Distance(result, new Vector3(level)) < 0.001f, $"{mode}: {result}");
        }
    }

    /// <summary>Two colours that such an eye takes for nearly the same are further apart for it with the help.</summary>
    [Theory]
    [InlineData(ColorVisionMode.HelpRed, ColorVisionMode.ShowWithoutRed, 0.5f, 0.1f, 0.05f, 0.11f, 0.165f, 0.05f)]
    [InlineData(ColorVisionMode.HelpGreen, ColorVisionMode.ShowWithoutGreen, 0.5f, 0.1f, 0.05f, 0.2f, 0.225f, 0.05f)]
    [InlineData(ColorVisionMode.HelpBlue, ColorVisionMode.ShowWithoutBlue, 0.2f, 0.3f, 0.6f, 0.13f, 0.38f, 0.2f)]
    public void TheHelpTakesColoursApart(ColorVisionMode help, ColorVisionMode seen, float r1, float g1, float b1, float r2, float g2, float b2)
    {
        var eye = ColorVision.Matrix(seen, 1f)!.Value;
        var matrix = ColorVision.Matrix(help, 1f)!.Value;
        var first = new Vector3(r1, g1, b1);
        var second = new Vector3(r2, g2, b2);
        var before = Vector3.Distance(ColorVision.Apply(eye, first), ColorVision.Apply(eye, second));
        var after = Vector3.Distance(ColorVision.Apply(eye, ColorVision.Apply(matrix, first)), ColorVision.Apply(eye, ColorVision.Apply(matrix, second)));
        Assert.True(after > before * 1.3f, $"{before} -> {after}");
    }

    [Fact]
    public void NothingToDoIsNoMatrix()
    {
        Assert.Null(ColorVision.Matrix(ColorVisionMode.None, 1f));
        Assert.Null(ColorVision.Matrix(ColorVisionMode.HelpRed, 0f));
        var half = ColorVision.Matrix(ColorVisionMode.ShowWithoutRed, 0.5f)!.Value;
        Assert.Equal((1 + 0.152286f) / 2, half.Red.X, 0.0001f);
    }

    [Fact]
    public void TheCoordinatesGoUnderTheName()
    {
        Assert.Equal("Dore\n[997, 1002]", MapTileView.LabelWithCoordinates(new MapLabel(997, 1002, "Dore")));
    }
}
