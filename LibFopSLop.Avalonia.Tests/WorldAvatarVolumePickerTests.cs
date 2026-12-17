using System.Numerics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>Avatar picking through collision volumes (LLVOAvatar::lineSegmentIntersect, ray_sphere).</summary>
public sealed class WorldAvatarVolumePickerTests
{
    [Fact]
    public void UnitSphereReturnsTheEntryPointOrTheExitPointFromInside()
    {
        Assert.True(WorldAvatarVolumePicker.TryIntersectUnitSphere(new Vector3(-3, 0, 0), Vector3.UnitX, out var entry));
        Assert.Equal(2f, entry, 5);

        // ray_sphere: a ray starting inside intersects as it leaves the sphere.
        Assert.True(WorldAvatarVolumePicker.TryIntersectUnitSphere(new Vector3(0.5f, 0, 0), Vector3.UnitX, out var exit));
        Assert.Equal(0.5f, exit, 5);

        Assert.False(WorldAvatarVolumePicker.TryIntersectUnitSphere(new Vector3(3, 0, 0), Vector3.UnitX, out _));
        Assert.False(WorldAvatarVolumePicker.TryIntersectUnitSphere(new Vector3(-3, 1.5f, 0), Vector3.UnitX, out _));
    }

    [Fact]
    public void VolumesAreScaledPosedAndPlacedByTheRoot()
    {
        // One ellipsoid volume (0.5 x 0.2 x 0.3 m half-axes) 1 m above the avatar origin, avatar root at (100, 50, 20).
        var pose = new[]
        {
            Matrix4x4.Identity,
            Matrix4x4.CreateScale(0.5f, 0.2f, 0.3f) * Matrix4x4.CreateTranslation(0, 0, 1),
        };
        var root = Matrix4x4.CreateTranslation(100, 50, 20);

        // A ray along Second Life +Y through the volume centre (100, 50, 21) enters at y = 49.8.
        var origin = new Vector3(100, 40, 21);
        var ray = new WorldRay(SecondLifeCoordinates.ToRenderPosition(origin), SecondLifeCoordinates.ToRenderPosition(Vector3.UnitY));
        Assert.True(WorldAvatarVolumePicker.TryIntersect(pose, 1, root, ray, float.PositiveInfinity, out var distance));
        Assert.Equal(9.8f, distance, 4);

        // The segment ends before the volume, and the non-volume bone at index 0 is never tested.
        Assert.False(WorldAvatarVolumePicker.TryIntersect(pose, 1, root, ray, 9.5f, out _));
        var missRay = new WorldRay(SecondLifeCoordinates.ToRenderPosition(new Vector3(100, 40, 20)), ray.Direction);
        Assert.False(WorldAvatarVolumePicker.TryIntersect(pose, 1, root, missRay, float.PositiveInfinity, out _));

        // Rotating the root about Z by 90 degrees turns the 0.5 m axis onto the ray: entry at y = 49.5.
        var rotated = Matrix4x4.CreateRotationZ(MathF.PI / 2) * root;
        Assert.True(WorldAvatarVolumePicker.TryIntersect(pose, 1, rotated, ray, float.PositiveInfinity, out var rotatedDistance));
        Assert.Equal(9.5f, rotatedDistance, 4);
    }

    [Fact]
    public void TheNearestVolumeWins()
    {
        var pose = new[]
        {
            Matrix4x4.CreateScale(0.1f) * Matrix4x4.CreateTranslation(0, 2, 0),
            Matrix4x4.CreateScale(0.1f) * Matrix4x4.CreateTranslation(0, 1, 0),
        };
        var ray = new WorldRay(SecondLifeCoordinates.ToRenderPosition(Vector3.Zero), SecondLifeCoordinates.ToRenderPosition(Vector3.UnitY));
        Assert.True(WorldAvatarVolumePicker.TryIntersect(pose, 0, Matrix4x4.Identity, ray, float.PositiveInfinity, out var distance));
        Assert.Equal(0.9f, distance, 4);
    }

    [Fact]
    public void TheDefaultSkeletonPoseHitsAVolumeThroughTheTorso()
    {
        var skeleton = SecondLifeSkeleton.LoadDefault();
        Assert.True(skeleton.CollisionVolumeStart > 0);
        Assert.True(skeleton.Bones.Count > skeleton.CollisionVolumeStart);
        Assert.Equal("PELVIS", skeleton.Bones[skeleton.CollisionVolumeStart].Name);

        var pose = skeleton.CreatePose();
        var chest = pose.WorldPositions[skeleton.IndexOf("CHEST")];
        var root = Matrix4x4.CreateTranslation(128, 128, 30);
        var start = new Vector3(128 - 5, 128, 30) + chest;
        var ray = new WorldRay(SecondLifeCoordinates.ToRenderPosition(start), SecondLifeCoordinates.ToRenderPosition(Vector3.UnitX));
        Assert.True(WorldAvatarVolumePicker.TryIntersect(pose.WorldMatrices, skeleton.CollisionVolumeStart, root, ray, float.PositiveInfinity, out var distance));
        Assert.InRange(distance, 4.6f, 5f);

        // Well above the head nothing is hit.
        var above = new WorldRay(SecondLifeCoordinates.ToRenderPosition(start + new Vector3(0, 0, 3)), ray.Direction);
        Assert.False(WorldAvatarVolumePicker.TryIntersect(pose.WorldMatrices, skeleton.CollisionVolumeStart, root, above, float.PositiveInfinity, out _));
    }

    [Theory]
    [InlineData(false, 5.05f, 5f, true)]
    [InlineData(true, 5.05f, 5f, false)]
    [InlineData(true, 5.2f, 5f, true)]
    [InlineData(true, float.PositiveInfinity, 5f, true)]
    public void AttachmentsCloseBehindTheAvatarHitKeepThePick(bool attachment, float previous, float avatar, bool overrides)
    {
        Assert.Equal(overrides, WorldAvatarVolumePicker.AvatarOverridesAttachment(attachment, previous, avatar));
    }
}
