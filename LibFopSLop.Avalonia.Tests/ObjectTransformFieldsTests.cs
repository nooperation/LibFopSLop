using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ObjectTransformFieldsTests
{
    [Fact]
    public void ValidFieldsParseInvariantly()
    {
        Assert.True(ObjectTransformFields.TryParsePosition("12.5", "0", "4096", out var position, out var positionError));
        Assert.Null(positionError);
        Assert.Equal(new Vector3(12.5f, 0, 4096), position);

        Assert.True(ObjectTransformFields.TryParseRotation("-90", "45.25", "180", out var rotation, out var rotationError));
        Assert.Null(rotationError);
        Assert.Equal(new Vector3(-90, 45.25f, 180), rotation);

        Assert.True(ObjectTransformFields.TryParseScale("0.01", "64", "1.5", out var scale, out var scaleError));
        Assert.Null(scaleError);
        Assert.Equal(new Vector3(0.01f, 64, 1.5f), scale);
    }

    [Theory]
    [InlineData("-1", "0", "0")]
    [InlineData("256.1", "0", "0")]
    [InlineData("0", "0", "4097")]
    [InlineData("NaN", "0", "0")]
    [InlineData("", "0", "0")]
    public void PositionRejectsOutOfRangeOrInvalidValues(string x, string y, string z)
    {
        Assert.False(ObjectTransformFields.TryParsePosition(x, y, z, out _, out var error));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("0", "0", "0")]
    [InlineData("0.009", "1", "1")]
    [InlineData("1", "65", "1")]
    [InlineData("inf", "1", "1")]
    public void ScaleRejectsOutOfRangeOrInvalidValues(string x, string y, string z)
    {
        Assert.False(ObjectTransformFields.TryParseScale(x, y, z, out _, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void RotationAcceptsAnyFiniteDegreesButNotText()
    {
        Assert.True(ObjectTransformFields.TryParseRotation("-1080", "720", "33.3", out _, out _));
        Assert.False(ObjectTransformFields.TryParseRotation("roll", "0", "0", out _, out var error));
        Assert.NotNull(error);
    }
}
