using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldAttachmentFrameTests
{
    [Fact]
    public void PointFrameRemovesTheRootsOwnOffsetAndRotation()
    {
        var pointRotation = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(0.4f, -0.3f, 1.1f));
        var point = new WorldRigidPose(new Vector3(120, 80, 23), pointRotation);
        var localPosition = new Vector3(0.1f, -0.25f, 0.4f);
        var localRotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f));
        // Same row-vector composition as WorldAttachmentTransforms.Compose: local, then the point frame.
        var posed = Matrix4x4.CreateFromQuaternion(localRotation)
            * Matrix4x4.CreateTranslation(localPosition)
            * Matrix4x4.CreateFromQuaternion(pointRotation)
            * Matrix4x4.CreateTranslation(point.Position);

        Assert.True(WorldAttachmentTransforms.TryGetPointFrame(posed, localPosition, localRotation, out var frame));

        Assert.True(Vector3.Distance(point.Position, frame.Position) < 1e-4f);
        Assert.True(MathF.Abs(Quaternion.Dot(pointRotation, frame.Rotation)) > 0.99999f);
    }

    [Fact]
    public void OffsetsClampToTheMaximumAttachmentDistance()
    {
        Assert.Equal(new Vector3(1, 2, 0.5f), WorldAttachmentTransforms.ClampOffset(new Vector3(1, 2, 0.5f)));

        var clamped = WorldAttachmentTransforms.ClampOffset(new Vector3(0, 6, 8));
        Assert.Equal(3.5f, clamped.Length(), 4);
        Assert.Equal(0f, clamped.X, 4);
        Assert.Equal(2.1f, clamped.Y, 4);
        Assert.Equal(2.8f, clamped.Z, 4);
    }
}
