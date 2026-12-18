using System.Numerics;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ScriptDebugTests
{
    [Fact]
    public void TheOfficialIconDecodes()
    {
        var asset = WorldScriptErrorIcon.Asset;
        Assert.NotNull(asset);
        Assert.True(asset!.Width > 0 && asset.Height > 0);
        Assert.Equal(asset.Width * asset.Height * 4, asset.Rgba.Length);
    }

    [Fact]
    public void BounceStartsAtZeroOvershootsAndEndsAtOne()
    {
        Assert.Equal(0f, WorldScriptErrorIcon.Bounce(0f), 4);
        Assert.Equal(1f, WorldScriptErrorIcon.Bounce(1f), 4);
        Assert.True(WorldScriptErrorIcon.ScaleFactor(0.28f) > 1.1f, "llhudicon's bounce overshoots mid-animation");
        Assert.Equal(1f, WorldScriptErrorIcon.ScaleFactor(0.5f));
        Assert.Equal(0f, WorldScriptErrorIcon.ScaleFactor(0f), 4);
    }

    [Theory]
    [InlineData(10f, 1f, 1f)]
    [InlineData(22.5f, 1f, 0.5f)]
    [InlineData(31f, 1f, 0f)]
    [InlineData(5f, 14.5f, 0.5f)]
    [InlineData(5f, 15.5f, 0f)]
    public void AlphaFadesWithDistanceAndAtTheEndOfLife(float distance, float age, float expected)
    {
        Assert.Equal(expected, WorldScriptErrorIcon.Alpha(distance, age), 3);
    }

    [Fact]
    public void AnchorSitsAboveTheBoxAlongCameraUpThenTowardTheCamera()
    {
        // A 1 x 1 x 2 box at the origin, camera level on +X: half the 2 m extent along up, times 1.2, then 1.1 radii
        // toward the camera.
        var scale = new Vector3(1, 1, 2);
        var radius = scale.Length() * 0.5f;
        var anchor = WorldScriptErrorIcon.Anchor(Vector3.Zero, Quaternion.Identity, scale, radius, Vector3.UnitZ, new Vector3(100, 0, 1.2f));
        Assert.Equal(1.2f, anchor.Z, 3);
        Assert.Equal(radius * 1.1f, anchor.X, 3);

        // Rotated 90 degrees about X, the box's 2 m axis lies along Y, so the up extent is the 1 m side.
        var lying = WorldScriptErrorIcon.Anchor(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2), scale, 0f, Vector3.UnitZ, new Vector3(100, 0, 0));
        Assert.Equal(0.6f, lying.Z, 3);
    }

    [Fact]
    public void CameraUpIsOrthogonalToTheViewDirection()
    {
        var up = WorldScriptErrorIcon.CameraUpAxis(new Vector3(0, 0, 10), new Vector3(10, 0, 0), Vector3.UnitZ);
        Assert.Equal(0f, Vector3.Dot(up, Vector3.Normalize(new Vector3(10, 0, -10))), 4);
        Assert.True(up.Z > 0.7f);
    }

    [Fact]
    public void MessagesGoToAllAndToOneTabPerObject()
    {
        var log = new ScriptDebugViewModel();
        var objectId = Guid.NewGuid();
        log.Add(objectId, "Door", "Door(10, 20, 30)", "Script run-time error");
        var tab = log.Add(objectId, "Door", "Door(11, 20, 30)", "/me broke");

        Assert.Equal(2, log.Sources.Count);
        Assert.Equal("Door(11, 20, 30)", tab.Label);
        Assert.Equal("Script run-time error\nDoor broke", tab.Text);
        Assert.Equal("Script run-time error\nDoor broke", log.All.Text);

        log.Select(objectId);
        Assert.Same(tab, log.SelectedSource);
        log.Select(Guid.NewGuid());
        Assert.Same(log.All, log.SelectedSource);
    }

    [Fact]
    public void ATabKeepsOnlyTheNewestLines()
    {
        var log = new ScriptDebugViewModel();
        var objectId = Guid.NewGuid();
        for (var index = 0; index < ScriptDebugSource.MaximumLines + 20; index++)
        {
            log.Add(objectId, "Loop", "Loop", "line " + index);
        }

        var tab = log.Find(objectId)!;
        Assert.Equal(ScriptDebugSource.MaximumLines, tab.LineCount);
        Assert.StartsWith("line 20\n", tab.Text, StringComparison.Ordinal);
    }
}
