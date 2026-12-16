using System.Numerics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldAvatarParityTests
{
    [Theory]
    // Official RenderVolumeLODFactor 1.0 with a ~2.2 m avatar diagonal: LOD 3 to ~10 m, 2 to ~39 m,
    // 1 to ~78 m, then 0 (parity-todo G18).
    [InlineData(1f, 3)]
    [InlineData(8f, 3)]
    [InlineData(20f, 2)]
    [InlineData(35f, 2)]
    [InlineData(60f, 1)]
    [InlineData(120f, 0)]
    public void RiggedAttachmentLodFollowsTheOfficialCurve(float distance, int expected)
    {
        var diagonal = WorldAvatarLodSelector.EstimateAvatarExtentDiagonal(WorldAvatarLodSelector.DefaultAvatarHeight);
        Assert.Equal(expected, WorldAvatarLodSelector.SelectRiggedAttachmentLod(distance, diagonal, 1f));
    }

    [Fact]
    public void HigherLodFactorKeepsDetailFarther()
    {
        var diagonal = WorldAvatarLodSelector.EstimateAvatarExtentDiagonal(WorldAvatarLodSelector.DefaultAvatarHeight);
        Assert.True(
            WorldAvatarLodSelector.SelectRiggedAttachmentLod(45f, diagonal, 2f)
                > WorldAvatarLodSelector.SelectRiggedAttachmentLod(45f, diagonal, 0.5f));
    }

    [Fact]
    public void InvisibleBakeIsDefinedButDefaultIdsAreNot()
    {
        Assert.True(SecondLifeAvatarTextureIds.IsBakeDefined(SecondLifeAvatarTextureIds.Invisible));
        Assert.True(SecondLifeAvatarTextureIds.IsBakeDefined(Guid.NewGuid()));
        Assert.False(SecondLifeAvatarTextureIds.IsBakeDefined(SecondLifeAvatarTextureIds.DefaultAvatar));
        Assert.False(SecondLifeAvatarTextureIds.IsBakeDefined(SecondLifeAvatarTextureIds.ImageDefault));
        Assert.True(SecondLifeAvatarTextureIds.IsBakeDefined(Guid.Empty));
    }

    [Fact]
    public void RuthTimerMatchesTheOfficialIntervals()
    {
        Assert.Equal(60, MainViewModel.RuthTimerSeconds(hasVisualParameters: false));
        Assert.Equal(120, MainViewModel.RuthTimerSeconds(hasVisualParameters: true));
    }

    [Fact]
    public void RestPoseIsTheDefaultSkeletonPose()
    {
        var rest = SecondLifeAvatarGeometryBuilder.RestPose;
        var fresh = SecondLifeAvatarGeometryBuilder.CreateDefaultPose();
        Assert.Same(rest, SecondLifeAvatarGeometryBuilder.RestPose);
        Assert.Equal(fresh.WorldMatrices.Length, rest.WorldMatrices.Length);
        var pelvis = SecondLifeAvatarGeometryBuilder.Skeleton.IndexOf("mPelvis");
        Assert.Equal(fresh.WorldMatrices[pelvis], rest.WorldMatrices[pelvis]);
        // The rest pose is not identity: an unposed rigged mesh must not be left in bind space.
        Assert.NotEqual(Matrix4x4.Identity, rest.WorldMatrices[pelvis]);
    }
}
