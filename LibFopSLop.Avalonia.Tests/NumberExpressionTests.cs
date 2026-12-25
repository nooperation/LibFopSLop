using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class NumberExpressionTests
{
    private static readonly Dictionary<string, float> s_names = new() { ["PX"] = 128, ["SX"] = 0.5f, ["RZ"] = 90 };

    [Theory]
    [InlineData("1+2*3", 7)]
    [InlineData("(1+2)*3", 9)]
    [InlineData("=10/4", 2.5)]
    [InlineData(" 7 % 4 - 1 ", 2)]
    [InlineData("2^3^2", 64)]
    [InlineData("-2^2", 4)]
    [InlineData("2^-1", 0.5)]
    [InlineData("3*-2", -6)]
    [InlineData("1e2+.5", 100.5)]
    [InlineData("px+0.25", 128.25)]
    [InlineData("SX/4", 0.125)]
    [InlineData("sin(RZ)", 1)]
    [InlineData("cos(60)", 0.5)]
    [InlineData("atan(1)", 45)]
    [InlineData("atan2(1, 1)", 0.7853982)]
    [InlineData("max(1, min(5, 3))", 3)]
    [InlineData("flr(2.7)+ceil(2.1)+abs(-1)", 6)]
    [InlineData("sqrt(16)*PI/pi", 4)]
    [InlineData("GRAVITY", -9.8)]
    public void WorksOutWhatTheOfficialFieldsTake(string text, double expected)
    {
        Assert.True(NumberExpression.TryEvaluate(text, s_names, out var value));
        Assert.Equal(expected, value, 4);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1+")]
    [InlineData("--1")]
    [InlineData("(1")]
    [InlineData("1)")]
    [InlineData("1 2")]
    [InlineData("1,5")]
    [InlineData("nosuch")]
    [InlineData("nosuch(1)")]
    [InlineData("min(1)")]
    [InlineData("sqrt(-1)")]
    [InlineData("1/0")]
    [InlineData("0/0")]
    [InlineData(".")]
    public void RefusesTheRest(string text)
    {
        Assert.False(NumberExpression.TryEvaluate(text, s_names, out _));
    }

    [Fact]
    public void DeepBracketsAreRefusedRatherThanFollowed()
    {
        Assert.False(NumberExpression.TryEvaluate(new string('(', 200) + "1", null, out _));
        Assert.False(NumberExpression.TryEvaluate(new string('(', 100) + "1" + new string(')', 100), null, out _));
        Assert.True(NumberExpression.TryEvaluate(new string('(', 20) + "1" + new string(')', 20), null, out var one));
        Assert.Equal(1, one);
    }

    [Fact]
    public void PackedFaceValuesSurviveBeingShownAndSentBack()
    {
        for (var packed = -32767; packed <= 32767; packed += 7)
        {
            var offset = float.Parse(SurfaceFields.Offset((short)packed).ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);
            var degrees = float.Parse(SurfaceFields.RotationDegrees((short)packed).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(packed, SurfaceFields.PackOffset(offset));
            Assert.Equal(packed, SurfaceFields.PackRotation(degrees));
        }

        for (var packed = 0; packed <= 255; packed++)
        {
            var glow = MathF.Round(SurfaceFields.Glow((byte)packed), 3);
            var transparency = MathF.Round(SurfaceFields.TransparencyPercent((byte)packed), 1);
            Assert.Equal(packed, SurfaceFields.PackGlow(glow));
            Assert.Equal(packed, SurfaceFields.PackTransparency(transparency));
        }
    }

    [Fact]
    public void FaceValuesAreInOfficialUnits()
    {
        Assert.Equal(8192, SurfaceFields.PackRotation(90));
        Assert.Equal(0, SurfaceFields.PackRotation(360));
        Assert.Equal(32767, SurfaceFields.PackOffset(1));
        Assert.Equal(0, SurfaceFields.PackTransparency(100));
        Assert.Equal(255, SurfaceFields.PackTransparency(0));
        Assert.Equal((1f, 3f), SurfaceFields.FaceSize(1, new Vector3(1, 2, 3)));
        Assert.Equal((2f, 3f), SurfaceFields.FaceSize(4, new Vector3(1, 2, 3)));
        Assert.Equal((1f, 2f), SurfaceFields.FaceSize(5, new Vector3(1, 2, 3)));
        Assert.Equal(2, SurfaceFields.RepeatsPerMeter(0, new Vector3(2, 1, 1), 4, 1));
    }
}
