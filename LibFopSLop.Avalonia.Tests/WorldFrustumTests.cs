using System.Numerics;
using LibFopSLop.Avalonia.World;
using Xunit;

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

    [Fact]
    public void SphereTestsMatchThePerPlaneReference()
    {
        var random = new Random(5);
        for (var view = 0; view < 40; view++)
        {
            var eye = new Vector3(random.NextSingle() * 200, random.NextSingle() * 50, random.NextSingle() * 200);
            var target = eye + new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f);
            var viewMatrix = Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(0.3f + random.NextSingle() * 1.5f, 0.5f + random.NextSingle() * 2f, 0.1f, 64f + random.NextSingle() * 400f);
            var viewProjection = viewMatrix * projection;
            var frustum = WorldFrustum.FromViewProjection(viewProjection);
            var reference = ReferencePlanes(viewProjection);
            for (var sample = 0; sample < 400; sample++)
            {
                var center = eye + new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) * 600f;
                var radius = random.Next(5) == 0 ? 0f : random.NextSingle() * 40f;
                Assert.Equal(ReferenceIntersects(reference, center, radius), frustum.IntersectsSphere(center, radius));
            }
        }

        var any = WorldFrustum.FromViewProjection(Matrix4x4.CreatePerspectiveFieldOfView(1f, 1f, 0.1f, 100f));
        Assert.False(any.IntersectsSphere(new Vector3(float.NaN, 0, -5), 1));
        Assert.False(any.IntersectsSphere(new Vector3(0, 0, -5), -1));
        Assert.False(any.IntersectsSphere(new Vector3(0, 0, -5), float.PositiveInfinity));
        Assert.True(any.IntersectsSphere(new Vector3(0, 0, -5), 1));
    }

    [Fact]
    public void DegenerateProjectionPlanesNeverReject()
    {
        // An all-zero matrix makes every plane degenerate; the old per-plane code kept everything visible.
        var frustum = WorldFrustum.FromViewProjection(default);
        Assert.True(frustum.IntersectsSphere(new Vector3(1000, -50, 3), 0));
    }

    private static (Vector3 Normal, float Distance)[] ReferencePlanes(Matrix4x4 m)
    {
        return
        [
            Plane(m.M14 + m.M11, m.M24 + m.M21, m.M34 + m.M31, m.M44 + m.M41),
            Plane(m.M14 - m.M11, m.M24 - m.M21, m.M34 - m.M31, m.M44 - m.M41),
            Plane(m.M14 + m.M12, m.M24 + m.M22, m.M34 + m.M32, m.M44 + m.M42),
            Plane(m.M14 - m.M12, m.M24 - m.M22, m.M34 - m.M32, m.M44 - m.M42),
            Plane(m.M13, m.M23, m.M33, m.M43),
            Plane(m.M14 - m.M13, m.M24 - m.M23, m.M34 - m.M33, m.M44 - m.M43),
        ];

        static (Vector3, float) Plane(float x, float y, float z, float d)
        {
            var normal = new Vector3(x, y, z);
            var length = normal.Length();
            return length < 0.000001f ? (Vector3.Zero, float.PositiveInfinity) : (normal / length, d / length);
        }
    }

    private static bool ReferenceIntersects((Vector3 Normal, float Distance)[] planes, Vector3 center, float radius)
    {
        foreach (var (normal, distance) in planes)
        {
            if (Vector3.Dot(normal, center) + distance < -radius)
            {
                return false;
            }
        }

        return true;
    }
}
