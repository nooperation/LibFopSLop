using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ObjectShapeParameterConversionTests
{
    [Fact]
    public void CutValuesUseTheInvertedEndPacking()
    {
        var shape = new ObjectShapeParameters { PathBegin = 17_500, PathEnd = 12_500 };

        Assert.Equal(0.35f, ObjectShapeParameterConversion.CutBegin(shape), 5);
        Assert.Equal(0.75f, ObjectShapeParameterConversion.CutEnd(shape), 5);
        Assert.Equal(17_500, ObjectShapeParameterConversion.WireCutBegin(0.35f));
        Assert.Equal(12_500, ObjectShapeParameterConversion.WireCutEnd(0.75f));
    }

    [Fact]
    public void SliceValuesUseTheInvertedEndPacking()
    {
        var shape = new ObjectShapeParameters { ProfileBegin = 5_000, ProfileEnd = 40_000 };

        Assert.Equal(0.1f, ObjectShapeParameterConversion.SliceBegin(shape), 5);
        Assert.Equal(0.2f, ObjectShapeParameterConversion.SliceEnd(shape), 5);
        Assert.Equal(5_000, ObjectShapeParameterConversion.WireSliceBegin(0.1f));
        Assert.Equal(40_000, ObjectShapeParameterConversion.WireSliceEnd(0.2f));
    }

    [Fact]
    public void HollowAndHoleSizeRoundTrip()
    {
        var shape = new ObjectShapeParameters
        {
            ProfileHollow = 25_000,
            PathScaleX = 150,
            PathScaleY = 50,
        };

        Assert.Equal(0.5f, ObjectShapeParameterConversion.Hollow(shape), 5);
        Assert.Equal(0.5f, ObjectShapeParameterConversion.HoleSizeX(shape), 5);
        Assert.Equal(1.5f, ObjectShapeParameterConversion.HoleSizeY(shape), 5);
        Assert.Equal(25_000, ObjectShapeParameterConversion.WireHollow(0.5f));
        Assert.Equal(150, ObjectShapeParameterConversion.WireHoleSizeX(0.5f));
        Assert.Equal(50, ObjectShapeParameterConversion.WireHoleSizeY(1.5f));
    }

    [Fact]
    public void TopSizeKindsInvertTheDisplayedScale()
    {
        var shape = new ObjectShapeParameters { PathScaleX = 180, PathScaleY = 120 };

        Assert.True(ObjectShapeParameterConversion.ScaleIsTopSize(PrimitiveKind.Cube));
        Assert.True(ObjectShapeParameterConversion.ScaleIsTopSize(PrimitiveKind.Cylinder));
        Assert.True(ObjectShapeParameterConversion.ScaleIsTopSize(PrimitiveKind.Prism));
        Assert.False(ObjectShapeParameterConversion.ScaleIsTopSize(PrimitiveKind.Torus));

        Assert.Equal(0.8f, ObjectShapeParameterConversion.DisplayScaleX(shape, PrimitiveKind.Cube), 4);
        Assert.Equal(0.2f, ObjectShapeParameterConversion.DisplayScaleX(shape, PrimitiveKind.Torus), 4);
        Assert.Equal((byte)180, ObjectShapeParameterConversion.WireDisplayScaleX(0.8f, PrimitiveKind.Cube));
        Assert.Equal((byte)180, ObjectShapeParameterConversion.WireDisplayScaleX(0.2f, PrimitiveKind.Torus));
        Assert.Equal((byte)180, ObjectShapeParameterConversion.WireDisplayScaleY(0.8f, PrimitiveKind.Prism));
    }

    [Fact]
    public void ShearsAreSignedBytesHoldingHundredths()
    {
        var shape = new ObjectShapeParameters
        {
            PathShearX = unchecked((byte)(sbyte)-30),
            PathShearY = 25,
        };

        Assert.Equal(-0.3f, ObjectShapeParameterConversion.ShearX(shape), 4);
        Assert.Equal(0.25f, ObjectShapeParameterConversion.ShearY(shape), 4);
        Assert.Equal(unchecked((byte)(sbyte)-30), ObjectShapeParameterConversion.WireShearX(-0.3f));
        Assert.Equal((byte)25, ObjectShapeParameterConversion.WireShearY(0.25f));
    }

    [Fact]
    public void TwistIsAFractionOfThePathMaximumAndShownInDegrees()
    {
        var line = new ObjectShapeParameters { PathCurve = 0x10, PathTwistBegin = -45, PathTwist = 90 };

        Assert.Equal(180f, ObjectShapeParameterConversion.TwistMaxDegrees(line));
        Assert.Equal(-81f, ObjectShapeParameterConversion.TwistBeginDegrees(line), 4);
        Assert.Equal(162f, ObjectShapeParameterConversion.TwistDegrees(line), 4);
        Assert.Equal((sbyte)-45, ObjectShapeParameterConversion.WireTwistBegin(-81f, 180f));
        Assert.Equal((sbyte)90, ObjectShapeParameterConversion.WireTwist(162f, 180f));

        var circle = new ObjectShapeParameters { PathCurve = 0x20, PathTwist = 90 };
        Assert.Equal(360f, ObjectShapeParameterConversion.TwistMaxDegrees(circle));
        Assert.Equal(324f, ObjectShapeParameterConversion.TwistDegrees(circle), 4);
        Assert.Equal((sbyte)90, ObjectShapeParameterConversion.WireTwist(324f, 360f));

        var flexible = line with { PathCurve = 0x80 };
        Assert.Equal(180f, ObjectShapeParameterConversion.TwistMaxDegrees(flexible));
    }

    [Fact]
    public void TaperSkewAndRadiusUseHundredths()
    {
        var shape = new ObjectShapeParameters
        {
            PathTaperX = 50,
            PathTaperY = (sbyte)-100,
            PathSkew = (sbyte)-50,
            PathRadiusOffset = 75,
        };

        Assert.Equal(0.5f, ObjectShapeParameterConversion.TaperX(shape), 4);
        Assert.Equal(-1f, ObjectShapeParameterConversion.TaperY(shape), 4);
        Assert.Equal(-0.5f, ObjectShapeParameterConversion.Skew(shape), 4);
        Assert.Equal(0.75f, ObjectShapeParameterConversion.RadiusOffset(shape), 4);
        Assert.Equal((sbyte)50, ObjectShapeParameterConversion.WireTaperX(0.5f));
        Assert.Equal((sbyte)-100, ObjectShapeParameterConversion.WireTaperY(-1f));
        Assert.Equal((sbyte)-50, ObjectShapeParameterConversion.WireSkew(-0.5f));
        Assert.Equal((sbyte)75, ObjectShapeParameterConversion.WireRadiusOffset(0.75f));
    }

    [Fact]
    public void RevolutionsStartAtOneAndStepByFifteenThousandths()
    {
        var shape = new ObjectShapeParameters { PathRevolutions = 20 };

        Assert.Equal(1.3f, ObjectShapeParameterConversion.Revolutions(shape), 4);
        Assert.Equal((byte)20, ObjectShapeParameterConversion.WireRevolutions(1.3f));
        Assert.Equal((byte)0, ObjectShapeParameterConversion.WireRevolutions(1f));
    }

    [Fact]
    public void HoleShapeLivesInTheProfileCurveHighNibble()
    {
        var shape = new ObjectShapeParameters { ProfileCurve = 0x11 };

        Assert.Equal(1, ObjectShapeParameterConversion.HoleShape(shape));

        var square = ObjectShapeParameterConversion.WithHoleShape(shape, 2);
        Assert.Equal(0x21, square.ProfileCurve);
        Assert.Equal(1, square.ProfileCurve & 0x0F);
        Assert.Equal(2, ObjectShapeParameterConversion.HoleShape(square));
    }
}
