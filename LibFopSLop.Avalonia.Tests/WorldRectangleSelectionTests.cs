using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldRectangleSelectionTests
{
    private static readonly Matrix4x4 ViewProjection = BuildViewProjection();

    [Theory]
    [InlineData(0, 0, 4, 4, false)]
    [InlineData(0, 0, 5, 0, true)]
    [InlineData(0, 0, 0, 5, true)]
    [InlineData(0, 0, -5, 1, true)]
    [InlineData(0, 0, -1, -4, false)]
    public void OutsideSlopUsesTheOfficialFivePixelRadius(float x, float y, float dx, float dy, bool expected)
    {
        Assert.Equal(
            expected,
            WorldRectangleSelection.OutsideSlop(new Vector2(x, y), new Vector2(x + dx, y + dy)));
    }

    [Fact]
    public void AUnitBoxAtTheViewCentreIntersectsACentralRectangle()
    {
        Assert.True(WorldRectangleSelection.IntersectsBox(
            Matrix4x4.Identity,
            ViewProjection,
            800,
            800,
            new Vector2(380, 380),
            new Vector2(420, 420)));
    }

    [Fact]
    public void ARectangleInsideTheProjectedBoxStillIntersectsIt()
    {
        // Select By Surrounding off (any-vertex mode): an object that surrounds the rectangle is selected too.
        Assert.True(WorldRectangleSelection.IntersectsBox(
            Matrix4x4.Identity,
            ViewProjection,
            800,
            800,
            new Vector2(398, 398),
            new Vector2(402, 402)));
    }

    [Fact]
    public void AnOffCentreRectangleDoesNotIntersectTheBox()
    {
        Assert.False(WorldRectangleSelection.IntersectsBox(
            Matrix4x4.Identity,
            ViewProjection,
            800,
            800,
            new Vector2(0, 0),
            new Vector2(100, 100)));
    }

    [Fact]
    public void ABoxBehindTheCameraIsNotSelected()
    {
        Assert.False(WorldRectangleSelection.IntersectsBox(
            Matrix4x4.CreateTranslation(0, 0, 40),
            ViewProjection,
            800,
            800,
            new Vector2(0, 0),
            new Vector2(800, 800)));
    }

    [Fact]
    public void ABoxBeyondTheRectangleEdgeDoesNotIntersect()
    {
        // A unit box 4.5 m right of the view centre projects around x=556; a rectangle ending at
        // x=500 must not reach it even though both share the same vertical band.
        Assert.False(WorldRectangleSelection.IntersectsBox(
            Matrix4x4.CreateTranslation(4.5f, 0, 0),
            ViewProjection,
            800,
            800,
            new Vector2(300, 300),
            new Vector2(500, 500)));
    }

    [Fact]
    public void SurroundModeNeedsEveryCornerInsideTheRectangle()
    {
        // RectangleSelectInclusive on is areVertsVisible(all_verts): a rectangle inside the box, or one that cuts it,
        // no longer takes it; one around the whole projected box does.
        Assert.False(WorldRectangleSelection.IntersectsBox(
            Matrix4x4.Identity, ViewProjection, 800, 800, new Vector2(398, 398), new Vector2(402, 402), requireAllCorners: true));
        Assert.False(WorldRectangleSelection.IntersectsBox(
            Matrix4x4.Identity, ViewProjection, 800, 800, new Vector2(300, 300), new Vector2(400, 500), requireAllCorners: true));
        Assert.True(WorldRectangleSelection.IntersectsBox(
            Matrix4x4.Identity, ViewProjection, 800, 800, new Vector2(300, 300), new Vector2(500, 500), requireAllCorners: true));
    }

    [Fact]
    public void SurroundModeRefusesABoxThatReachesBehindTheCamera()
    {
        // A box straddling the eye has corners with no screen position, so it can never be wholly surrounded.
        Assert.False(WorldRectangleSelection.IntersectsBox(
            Matrix4x4.CreateScale(4f, 4f, 50f), ViewProjection, 800, 800, new Vector2(0, 0), new Vector2(800, 800), requireAllCorners: true));
    }

    private static Matrix4x4 BuildViewProjection()
    {
        var view = Matrix4x4.CreateLookAt(new Vector3(0, 0, 20), Vector3.Zero, Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(
            MathF.PI / 3f,
            1f,
            0.1f,
            100f);
        return view * projection;
    }
}
