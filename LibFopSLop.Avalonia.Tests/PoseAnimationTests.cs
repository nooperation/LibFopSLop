using System.Numerics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class PoseAnimationTests
{
    private static SecondLifeSkeleton Skeleton => SecondLifeAvatarGeometryBuilder.Skeleton;

    private static AvatarPoseHold Pose(string name)
    {
        var hold = new AvatarPoseHold(Skeleton, null);
        var saved = AvatarPoseStore.BuiltIn.Single(pose => pose.Name == name);
        hold.TurnAll(saved.Joints, saved.Height);
        return hold;
    }

    private static void AssertPosed(AvatarPoseHold expected, SecondLifeAnimation animation, float time)
    {
        var sample = animation.Sample(Skeleton, time);
        foreach (var joint in animation.Joints)
        {
            var bone = Skeleton.IndexOf(joint.JointName);
            var wanted = expected.Sample.RotationFor(bone) ?? Quaternion.CreateFromRotationMatrix(Skeleton.Bones[bone].RestRotation);
            Assert.True(MathF.Abs(Quaternion.Dot(wanted, sample.RotationFor(bone)!.Value)) > 0.9999f, joint.JointName);
        }
    }

    [Fact]
    public void OnePoseStaysForever()
    {
        var pose = Pose("Sitting");
        var data = PoseAnimation.Write(Skeleton, [new PoseStep(pose, 1, 0)], goesBack: false, onlyTurned: false);
        var animation = SecondLifeAnimation.Load(data);
        Assert.True(animation.Loop);
        Assert.All(animation.Joints, static joint => Assert.Single(joint.RotationKeys));
        Assert.All(animation.Joints, static joint => Assert.Equal(joint.JointName == "mPelvis" ? 1 : 0, joint.PositionKeys.Count));
        // The arms and legs that stay straight have to be told so too
        Assert.Contains(animation.Joints, static joint => joint.JointName == "mAnkleLeft");
        Assert.DoesNotContain(animation.Joints, static joint => joint.JointName.StartsWith("mHand", StringComparison.Ordinal));
        AssertPosed(pose, animation, 0);
        Assert.Equal(AnimationFile.HighestPriority, AnimationFile.Read(data).Settings.Priority);
    }

    [Fact]
    public void PosesFollowEachOther()
    {
        var up = Pose("Arms up");
        var sit = Pose("Sitting");
        PoseStep[] steps = [new(up, 2, 1), new(sit, 1, 0.5f)];
        Assert.Equal(2.5f, PoseAnimation.DurationOf(steps, goesBack: false));
        Assert.Equal(4.5f, PoseAnimation.DurationOf(steps, goesBack: true));

        var once = SecondLifeAnimation.Load(PoseAnimation.Write(Skeleton, steps, goesBack: false, onlyTurned: false));
        Assert.False(once.Loop);
        AssertPosed(up, once, 0);
        AssertPosed(up, once, 0.99f);
        AssertPosed(sit, once, 2.01f);

        var round = SecondLifeAnimation.Load(PoseAnimation.Write(Skeleton, steps, goesBack: true, onlyTurned: false));
        Assert.True(round.Loop);
        AssertPosed(sit, round, 2.4f);
        AssertPosed(up, round, 4.5f);
        Assert.All(round.Joints, static joint => Assert.Equal(joint.RotationKeys.Select(static key => key.Time).Order().Distinct(), joint.RotationKeys.Select(static key => key.Time)));
    }

    [Fact]
    public void OnlyTurnedJointsLeaveTheRestAlone()
    {
        var pose = new AvatarPoseHold(Skeleton, null);
        pose.Turn("mHead", new JointTurn(0, 0, 30));
        var animation = SecondLifeAnimation.Load(PoseAnimation.Write(Skeleton, [new PoseStep(pose, 1, 1)], goesBack: false, onlyTurned: true));
        Assert.Equal("mHead", Assert.Single(animation.Joints).JointName);
        Assert.Throws<InvalidDataException>(() => PoseAnimation.Write(Skeleton, [new PoseStep(new AvatarPoseHold(Skeleton, null), 1, 1)], goesBack: false, onlyTurned: true));
    }

    [Fact]
    public void WhereAHeldAvatarWasIsKept()
    {
        var positions = new Vector3?[Skeleton.Bones.Count];
        var pelvis = Skeleton.IndexOf("mPelvis");
        positions[pelvis] = new Vector3(0, 0, 0.6f);
        var held = new AvatarPoseHold(Skeleton, new SecondLifeAnimationSample([], positions));
        var animation = SecondLifeAnimation.Load(PoseAnimation.Write(Skeleton, [new PoseStep(held, 1, 1), new PoseStep(Pose("Arms up"), 1, 1)], goesBack: false, onlyTurned: false));
        Assert.Equal(0.6f, animation.Sample(Skeleton, 0).PositionFor(pelvis)!.Value.Z, 0.001f);
        Assert.Equal(Skeleton.Bones[pelvis].Position.Z, animation.Sample(Skeleton, 3).PositionFor(pelvis)!.Value.Z, 0.001f);
    }

    [Fact]
    public void TheHeightGoesAlongWithoutHoldingTheHipsStill()
    {
        var pose = new AvatarPoseHold(Skeleton, null);
        pose.SetHeight(-0.4f);
        var hips = Assert.Single(SecondLifeAnimation.Load(PoseAnimation.Write(Skeleton, [new PoseStep(pose, 1, 1)], goesBack: false, onlyTurned: true)).Joints);
        Assert.Equal("mPelvis", hips.JointName);
        Assert.Empty(hips.RotationKeys);
        Assert.Equal(-0.4f, Assert.Single(hips.PositionKeys).Position.Z, 0.001f);
    }

    [Fact]
    public void LongAnimationsStaySmallAndHaveAnEnd()
    {
        var up = Pose("Arms up");
        var sit = Pose("Sitting");
        var steps = Enumerable.Range(0, 10).Select(index => new PoseStep(index % 2 == 0 ? up : sit, 5, 1)).ToArray();
        Assert.InRange(PoseAnimation.Write(Skeleton, steps, goesBack: false, onlyTurned: false).Length, 1000, 50_000);
        Assert.Throws<InvalidDataException>(() => PoseAnimation.Write(Skeleton, [.. steps, .. steps], goesBack: false, onlyTurned: false));
    }

    [Fact]
    public void ACopyDoesNotFollowTheHeldAvatar()
    {
        var pose = Pose("Arms up");
        var copy = pose.Copy();
        pose.Turn("mHead", new JointTurn(0, 0, 30));
        Assert.True(copy.TurnOf("mHead").IsNone);
        copy.Turn("mNeck", new JointTurn(0, 0, 30));
        Assert.True(pose.TurnOf("mNeck").IsNone);
    }
}
