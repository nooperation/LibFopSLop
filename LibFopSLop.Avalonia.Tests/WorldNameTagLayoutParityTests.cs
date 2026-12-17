using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>Hover text / name tag layout rules checked against llhudtext.cpp and llhudnametag.cpp.</summary>
public sealed class WorldNameTagLayoutParityTests
{
    private static readonly Matrix4x4 s_viewProjection =
        Matrix4x4.CreateLookAt(Vector3.Zero, new Vector3(0, 0, -10), Vector3.UnitY)
        * Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, 1f, 0.1f, 500f);

    [Fact]
    public void TextIsPushedTowardTheCameraByTheObjectRadius()
    {
        var anchor = new Vector3(3, 0, -20);
        Assert.True(WorldAvatarNameTagLayout.TryPushTowardCamera(anchor, Vector3.Zero, s_viewProjection, 2f, out var pushed));
        Assert.InRange(MathF.Abs(anchor.Length() - pushed.Length() - 2f), 0f, 0.0001f);
        // Along the view ray: the screen position does not change.
        Assert.InRange(Vector3.Distance(Vector3.Normalize(anchor), Vector3.Normalize(pushed)), 0f, 0.0001f);
    }

    [Fact]
    public void TextCloseToTheCameraStopsJustPastTheNearPlane()
    {
        var anchor = new Vector3(0, 0, -1);
        Assert.True(WorldAvatarNameTagLayout.TryPushTowardCamera(anchor, Vector3.Zero, s_viewProjection, 2f, out var pushed));
        // near + 0.1 along the view axis (llhudtext.cpp:376-379).
        Assert.InRange(-pushed.Z, 0.1999f, 0.2001f);
        Assert.False(WorldAvatarNameTagLayout.TryPushTowardCamera(new Vector3(0, 0, 5), Vector3.Zero, s_viewProjection, 0.5f, out _));
    }

    [Fact]
    public void OffsetsKeepTagsInsideTheViewport()
    {
        var offset = WorldAvatarNameTagLayout.ClampOffset(new Vector4(-30, -10, 100, 40), Vector2.Zero, 800, 600);
        Assert.Equal(new Vector2(30, 10), offset);
        offset = WorldAvatarNameTagLayout.ClampOffset(new Vector4(750, 580, 100, 40), Vector2.Zero, 800, 600);
        Assert.Equal(new Vector2(-50, -20), offset);
        Assert.Equal(Vector2.Zero, WorldAvatarNameTagLayout.ClampOffset(new Vector4(10, 10, 100, 40), Vector2.Zero, 800, 600));
    }

    [Fact]
    public void OverlappingTagsArePushedApart()
    {
        Vector4[] rects = [new(300, 300, 120, 40), new(330, 310, 120, 40)];
        var targets = new Vector2[2];
        WorldAvatarNameTagLayout.ResolveOverlapTargets(rects, targets, 800, 600);
        var first = rects[0] + new Vector4(targets[0], 0, 0);
        var second = rects[1] + new Vector4(targets[1], 0, 0);
        var overlapX = MathF.Min(first.X + first.Z, second.X + second.Z) - MathF.Max(first.X, second.X);
        var overlapY = MathF.Min(first.Y + first.W, second.Y + second.W) - MathF.Max(first.Y, second.Y);
        var initialArea = 90f * 30f;
        Assert.True(MathF.Max(overlapX, 0) * MathF.Max(overlapY, 0) < initialArea * 0.5f);
        // Equal masses: the two tags move in opposite directions.
        Assert.True(targets[0].X < 0 && targets[1].X > 0);

        // Separate tags stay where they are.
        Vector4[] apart = [new(10, 10, 100, 40), new(400, 400, 100, 40)];
        var still = new Vector2[2];
        WorldAvatarNameTagLayout.ResolveOverlapTargets(apart, still, 800, 600);
        Assert.Equal(Vector2.Zero, still[0]);
        Assert.Equal(Vector2.Zero, still[1]);
    }

    [Fact]
    public void OffsetDampingUsesTheOfficialHalfLife()
    {
        // 1 - 2^(-dt / 0.2): half way after 0.2 s.
        Assert.InRange(WorldAvatarNameTagLayout.DampingInterpolant(0.2f), 0.4999f, 0.5001f);
        Assert.Equal(0f, WorldAvatarNameTagLayout.DampingInterpolant(0f));
    }

    [Fact]
    public void EdgeWaterSurroundsTheHoleBoxWithEightQuads()
    {
        var vertices = new List<WorldVertex>();
        var indices = new List<uint>();
        WorldMeshBuilder.AddEdgeWater(vertices, indices, -256, -256, 512, 512, 256, 20, 0);
        Assert.Equal(8 * 4, vertices.Count);
        Assert.Equal(16 * 3, indices.Count);
        var positions = vertices.Select(vertex => SecondLifeCoordinates.ToSecondLifePosition(vertex.Position)).ToArray();
        // 512 - range (256) + 2048 m past each side of the box (llworld.cpp:1007-1037).
        Assert.Equal(-256 - 2304, positions.Min(position => position.X), 3);
        Assert.Equal(512 + 2304, positions.Max(position => position.Y), 3);
        Assert.All(positions, position => Assert.Equal(20f, position.Z, 3));
        // Nothing inside the box itself.
        for (var quad = 0; quad < 8; quad++)
        {
            var corners = positions.Skip(quad * 4).Take(4).ToArray();
            var center = new Vector2(corners.Average(c => c.X), corners.Average(c => c.Y));
            Assert.False(center.X > -256 && center.X < 512 && center.Y > -256 && center.Y < 512);
        }
    }
}
