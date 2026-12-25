using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class PlanarAlignTests
{
    private static readonly TexturePlacement Placement = new(0.75f, 1.25f, 0.2f, -0.3f, 0.6f);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(90, 0)]
    [InlineData(180, 0)]
    [InlineData(37, 0)]
    [InlineData(0, 90)]
    public void TheTextureGoesOnOverPartsBesideEachOther(float turned, float together)
    {
        // Two boxes whose tops are in one plane; the second one is turned about the way both look first
        var all = Quaternion.CreateFromAxisAngle(Vector3.UnitX, float.DegreesToRadians(together));
        var one = Box(new Vector3(2, 1, 0.5f), all, new Vector3(100, 100, 25));
        var other = Box(
            new Vector3(1, 3, 0.5f),
            Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, float.DegreesToRadians(turned)), all),
            new Vector3(100, 100, 25) + Vector3.Transform(new Vector3(1.7f, 0.4f, 0), all));
        var (from, to) = (Top(one, all), Top(other, all));

        Assert.True(PlanarAlign.LookTheSameWay(from, to));
        var next = PlanarAlign.Continue(from, Placement, to);

        Assert.InRange(next.OffsetS, -1f, 1f);
        Assert.InRange(next.OffsetT, -1f, 1f);
        Assert.Equal((Placement.ScaleS, Placement.ScaleT), (next.ScaleS, next.ScaleT));
        foreach (var local in new[] { Vector3.Zero, new Vector3(0.9f, 0.1f, 0.25f), new Vector3(1.4f, -0.8f, 0.25f) })
        {
            var point = one.Position + Vector3.Transform(local, all);
            var apart = Shown(one, all, Placement, point) - Shown(other, other.Rotation, next, point);
            // Whole repeats do not show
            Assert.InRange(MathF.Abs(apart.X - MathF.Round(apart.X)), 0, 0.002f);
            Assert.InRange(MathF.Abs(apart.Y - MathF.Round(apart.Y)), 0, 0.002f);
        }
    }

    [Fact]
    public void OnlyFlatFacesCount_AndOppositeSidesLookElsewhere()
    {
        var box = PlanarAlign.FindFlatFaces(Box(Vector3.One, Quaternion.Identity, Vector3.Zero), Matrix4x4.Identity);
        Assert.Equal(6, box.Count);
        foreach (var face in box.Values)
        {
            Assert.Equal(1, box.Values.Count(other => PlanarAlign.LookTheSameWay(face, other)));
        }

        var cylinder = Box(Vector3.One, Quaternion.Identity, Vector3.Zero) with { Parameters = new WorldPrimitiveParameters { ProfileCurve = 0 } };
        Assert.Equal(2, PlanarAlign.FindFlatFaces(cylinder, Matrix4x4.Identity).Count);
    }

    private static WorldSceneObject Box(Vector3 scale, Quaternion rotation, Vector3 position) =>
        new(Guid.NewGuid(), 1, 0, position, rotation, scale, WorldPrimitiveShape.Box, Vector4.One) { Parameters = new WorldPrimitiveParameters() };

    private static PlanarFace Top(WorldSceneObject part, Quaternion all)
    {
        var transform = Matrix4x4.CreateScale(part.Scale) * Matrix4x4.CreateFromQuaternion(part.Rotation) * Matrix4x4.CreateTranslation(part.Position);
        return PlanarAlign.FindFlatFaces(part, transform).Values.Single(face => Vector3.Dot(face.Normal, Vector3.Transform(Vector3.UnitZ, all)) > 0.99f);
    }

    /// <summary>planarProjection for a face looking up its part's Z, then xform (llface.cpp:83-115, 728-753).</summary>
    private static Vector2 Shown(WorldSceneObject part, Quaternion rotation, TexturePlacement placement, Vector3 point)
    {
        var local = Vector3.Transform(point - part.Position, Quaternion.Conjugate(rotation));
        var binormal = new Vector3(1, 0, 0);
        var tangent = Vector3.Cross(binormal, Vector3.UnitZ);
        var s = 1f + ((Vector3.Dot(binormal, local) * 2) - 0.5f) - 0.5f;
        var t = -((Vector3.Dot(tangent, local) * 2) - 0.5f) - 0.5f;
        var (sin, cos) = MathF.SinCos(placement.Rotation);
        return new Vector2(
            (((s * cos) + (t * sin)) * placement.ScaleS) + placement.OffsetS + 0.5f,
            (((-s * sin) + (t * cos)) * placement.ScaleT) + placement.OffsetT + 0.5f);
    }
}
