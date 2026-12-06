using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldFrustumTests
{
    [Fact]
    public void IdentityViewProjectionRejectsSpheresOutsideClipBounds()
    {
        var frustum = WorldFrustum.FromViewProjection(Matrix4x4.Identity);

        Assert.True(frustum.IntersectsSphere(new Vector3(0, 0, 0.5f), 0.1f));
        Assert.False(frustum.IntersectsSphere(new Vector3(2, 0, 0.5f), 0.1f));
        Assert.False(frustum.IntersectsSphere(new Vector3(0, 0, 1.2f), 0.1f));
        Assert.True(frustum.IntersectsSphere(new Vector3(1.05f, 0, 0.5f), 0.1f));
    }

    [Fact]
    public void PerspectiveViewProjectionKeepsCenterAndRejectsOffAxisSpheres()
    {
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2f, 1, 1, 10);
        var frustum = WorldFrustum.FromViewProjection(projection);

        Assert.True(frustum.IntersectsSphere(new Vector3(0, 0, -2), 0.1f));
        Assert.False(frustum.IntersectsSphere(new Vector3(5, 0, -2), 0.1f));
    }
}
