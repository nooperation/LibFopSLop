using System.Numerics;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>Eyelid and lip morphs are only built for a face the camera can be looking at.</summary>
public sealed class FaceTowardsTests
{
    private static readonly Vector3 Avatar = new(100, 100, 25);

    [Theory]
    // In front, to the side, a little behind the shoulder
    [InlineData(4, 0, true)]
    [InlineData(0, 4, true)]
    [InlineData(-2, 4, true)]
    // Where the camera follows from, and a quarter turn of it
    [InlineData(-4, 0, false)]
    [InlineData(-4, 1.5f, false)]
    [InlineData(-4, -1.5f, false)]
    public void TheCameraBehindTheHeadSeesNoFace(float x, float y, bool expected)
    {
        Assert.Equal(expected, MainViewModel.IsFaceTowards(Avatar, Quaternion.Identity, Avatar + new Vector3(x, y, 1)));
    }

    [Fact]
    public void TheSideFollowsTheWayTheAvatarFaces()
    {
        // Turned to face north: what was behind is now to the side
        var north = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);

        Assert.True(MainViewModel.IsFaceTowards(Avatar, north, Avatar + new Vector3(0, 4, 0)));
        Assert.True(MainViewModel.IsFaceTowards(Avatar, north, Avatar + new Vector3(-4, 0, 0)));
        Assert.False(MainViewModel.IsFaceTowards(Avatar, north, Avatar + new Vector3(0, -4, 0)));
    }

    [Fact]
    public void AHeadTurnedToLookBackCanBeSeenFromBehind()
    {
        var behind = Avatar + new Vector3(-4, 1.5f, 0);

        // Looking over the left shoulder, the way the camera is
        Assert.True(MainViewModel.IsFaceTowards(Avatar, Quaternion.Identity, behind, new Vector3(-1, 3, 0)));
        // Looking over the other shoulder turns the head away from it
        Assert.False(MainViewModel.IsFaceTowards(Avatar, Quaternion.Identity, behind, new Vector3(1, -3, 0)));
    }

    [Fact]
    public void FromAboveAndWithoutARotationNothingIsRuledOut()
    {
        Assert.True(MainViewModel.IsFaceTowards(Avatar, Quaternion.Identity, Avatar + new Vector3(-0.2f, 0, 6)));
        Assert.True(MainViewModel.IsFaceTowards(Avatar, default, Avatar + new Vector3(4, 0, 0)));
        Assert.False(MainViewModel.IsFaceTowards(Avatar, default, Avatar + new Vector3(-4, 0, 0)));
    }
}
