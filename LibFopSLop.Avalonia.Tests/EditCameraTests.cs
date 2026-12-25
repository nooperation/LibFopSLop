using System.Numerics;
using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests;

public sealed class EditCameraTests
{
    [Fact]
    public void ComesNearerAndRisesOnTheSameSide()
    {
        var focus = new Vector3(100f, 100f, 25f);
        var eye = WorldViewport.EditCameraEye(new Vector3(94f, 100f, 25f), focus);

        Assert.Equal(6f * 0.666f, Vector3.Distance(eye, focus), 3);
        Assert.Equal(6f * 0.666f * 0.5f, eye.Z - focus.Z, 3);
        Assert.True(eye.X < focus.X);
        Assert.Equal(focus.Y, eye.Y, 3);
    }

    [Fact]
    public void NeverGoesOverTheTopOrIntoTheObject()
    {
        var focus = new Vector3(100f, 100f, 25f);
        var above = WorldViewport.EditCameraEye(focus + new Vector3(0.1f, 0f, 10f), focus);
        Assert.True(above.X > focus.X);
        Assert.InRange((above.Z - focus.Z) / Vector3.Distance(above, focus), 0.99f, 0.9999f);

        var inside = WorldViewport.EditCameraEye(focus, focus);
        Assert.Equal(0.5f, Vector3.Distance(inside, focus), 3);
    }
}
