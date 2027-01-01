using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ObjectTransformFieldsTests
{
    [Fact]
    public void AWholeTransformGoesThroughTheClipboard()
    {
        var text = ObjectTransformFields.FormatTransform("<1.5, 2, 3>", "<0, 90, -45>", "<0.5, 0.5, 10>");
        Assert.True(ObjectTransformFields.TryParseTransform(text.Replace("\n", "\r\n"), out var position, out var rotation, out var size));
        Assert.Equal((new Vector3(1.5f, 2, 3), new Vector3(0, 90, -45), new Vector3(0.5f, 0.5f, 10)), (position, rotation, size));
        Assert.False(ObjectTransformFields.TryParseTransform("<1, 2, 3>", out _, out _, out _));
        Assert.False(ObjectTransformFields.TryParseTransform("<1, 2, 3> <a, 0, 0> <1, 1, 1>", out _, out _, out _));
        Assert.False(ObjectTransformFields.TryParseTransform(null, out _, out _, out _));
    }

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
    public void LinkedPartsTakeNegativeOffsets()
    {
        Assert.True(ObjectTransformFields.TryParsePosition("-4", "0.5", "-12", out var position, out _, ObjectPositionSpace.Linkset));
        Assert.Equal(new Vector3(-4, 0.5f, -12), position);
        Assert.False(ObjectTransformFields.TryParsePosition("NaN", "0", "0", out _, out _, ObjectPositionSpace.Linkset));
    }

    [Fact]
    public void WornRootsAreKeptWithinReachOfTheirAttachmentPoint()
    {
        Assert.True(ObjectTransformFields.TryParsePosition("-0.1", "0", "0.2", out var near, out _, ObjectPositionSpace.AttachmentPoint));
        Assert.Equal(new Vector3(-0.1f, 0, 0.2f), near);
        Assert.True(ObjectTransformFields.TryParsePosition("0", "-9", "0", out var far, out _, ObjectPositionSpace.AttachmentPoint));
        Assert.Equal(-3.5f, far.Y, 3);
    }

    [Theory]
    [InlineData("<1, -2.5, 3>")]
    [InlineData("1,-2.5,3")]
    [InlineData(" 1 -2.5\t3 ")]
    public void PastedVectorsAreRead(string text)
    {
        Assert.True(ObjectTransformFields.TryParseVector(text, out var value));
        Assert.Equal(new Vector3(1, -2.5f, 3), value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("<1, 2>")]
    [InlineData("<1, 2, 3")]
    [InlineData("<1, 2, 3, 4>")]
    [InlineData("a, b, c")]
    public void OtherClipboardTextIsNotAVector(string? text)
    {
        Assert.False(ObjectTransformFields.TryParseVector(text, out _));
    }

    [Fact]
    public void CopiedVectorsPasteBack()
    {
        var text = ObjectTransformFields.FormatVector("0.01726", " -2", "3");
        Assert.Equal("<0.01726, -2, 3>", text);
        Assert.True(ObjectTransformFields.TryParseVector(text, out var value));
        Assert.Equal(new Vector3(0.01726f, -2, 3), value);
    }

    [Fact]
    public void ARefusalBeginsWithTheNameOfTheField()
    {
        ObjectTransformFields.TryParsePosition("1", "2x", "3", out _, out var text);
        ObjectTransformFields.TryParseRotation("1", "2", " ", out _, out var empty);
        ObjectTransformFields.TryParseScale("1", "2", "65", out _, out var large);
        Assert.Equal("Position Y has to be a number.", text);
        Assert.Equal("Rotation Z is empty.", empty);
        Assert.Equal("Size Z has to be from 0.01 to 64 metres.", large);
    }

    [Fact]
    public void RotationAcceptsAnyFiniteDegreesButNotText()
    {
        Assert.True(ObjectTransformFields.TryParseRotation("-1080", "720", "33.3", out _, out _));
        Assert.False(ObjectTransformFields.TryParseRotation("roll", "0", "0", out _, out var error));
        Assert.NotNull(error);
    }
}
