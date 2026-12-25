using System.Numerics;
using System.Text;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AnimationFileChangeTests
{
    private static SecondLifeSkeleton Skeleton => SecondLifeAvatarGeometryBuilder.Skeleton;

    private static AvatarPoseHold Pose(params (string Joint, JointTurn Turn)[] turns)
    {
        var hold = new AvatarPoseHold(Skeleton, null);
        hold.TurnAll(turns.Select(static turn => KeyValuePair.Create(turn.Joint, turn.Turn)), 0.25f);
        return hold;
    }

    private static AnimationFile File(params PoseStep[] steps) => AnimationFile.Read(PoseAnimation.Write(Skeleton, steps, goesBack: false, onlyTurned: false));

    [Fact]
    public void AMirroredPoseIsTheOneMadeOnTheOtherSide()
    {
        var turn = new JointTurn(-40, 20, 30);
        var changed = File(new PoseStep(Pose(("mShoulderLeft", turn), ("mHead", new JointTurn(5, 10, 15))), 1, 1)).Change(mirrored: true, 1f);
        var expected = Pose(("mShoulderRight", turn.Mirror()), ("mHead", new JointTurn(-5, 10, -15))).Sample;
        var sample = SecondLifeAnimation.Load(changed.With(changed.Settings)).Sample(Skeleton, 0);
        foreach (var name in new[] { "mShoulderRight", "mShoulderLeft", "mHead" })
        {
            var bone = Skeleton.IndexOf(name);
            var wanted = expected.RotationFor(bone) ?? Quaternion.Identity;
            Assert.True(MathF.Abs(Quaternion.Dot(wanted, sample.RotationFor(bone)!.Value)) > 0.9999f, name);
        }

        Assert.Equal(0.25f, sample.PositionFor(Skeleton.IndexOf("mPelvis"))!.Value.Z, 0.001f);
    }

    [Fact]
    public void MirroringTwiceGivesTheSameFile()
    {
        var file = File(new PoseStep(Pose(("mHipLeft", new JointTurn(1, 2, 3))), 1, 1), new PoseStep(Pose(("mHipRight", new JointTurn(30, 2, 3))), 1, 1));
        Assert.Equal(file.With(file.Settings), file.Change(true, 1f).Change(true, 1f).With(file.Settings));
    }

    [Fact]
    public void SpeedChangesTheLengthAndTheLoop()
    {
        var file = File(new PoseStep(Pose(("mHead", new JointTurn(0, 0, 30))), 1, 1), new PoseStep(Pose(("mHead", new JointTurn(0, 0, -30))), 1, 1));
        Assert.Equal(3f, file.Duration);
        var fast = file.Change(false, 2f);
        Assert.Equal(1.5f, fast.Duration);
        Assert.Equal(file.KeyCount, fast.KeyCount);
        Assert.Equal(1.5f, fast.Settings.LoopOut);
        var head = Skeleton.IndexOf("mHead");
        var before = SecondLifeAnimation.Load(file.With(file.Settings)).Sample(Skeleton, 1.4f).RotationFor(head)!.Value;
        var after = SecondLifeAnimation.Load(fast.With(fast.Settings)).Sample(Skeleton, 0.7f).RotationFor(head)!.Value;
        Assert.True(MathF.Abs(Quaternion.Dot(before, after)) > 0.9999f);
        Assert.Throws<InvalidDataException>(() => file.Change(false, 0.04f));
    }

    /// <summary>Version 0.1 holds seconds, degrees and metres as they are, and the constraints name body parts.</summary>
    [Fact]
    public void OldFilesAndConstraintsChangeToo()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        AnimationFile.WriteHeader(writer, 0, 1, 2f, 1, new AnimationSettings(3, true, 0.5f, 2f, 0.3f, 0.3f, 4, string.Empty));
        AnimationFile.WriteText(writer, "mWristLeft");
        writer.Write(3);
        writer.Write(1);
        foreach (var value in new[] { 1f, 10f, 20f, 30f })
        {
            writer.Write(value);
        }

        writer.Write(1);
        foreach (var value in new[] { 1f, 0.1f, 0.2f, 0.3f })
        {
            writer.Write(value);
        }

        writer.Write(1);
        writer.Write((byte)2);
        writer.Write((byte)0);
        writer.Write(Encoding.ASCII.GetBytes("L_HAND".PadRight(16, '\0')));
        foreach (var value in new[] { 1f, 2f, 3f })
        {
            writer.Write(value);
        }

        writer.Write(Encoding.ASCII.GetBytes("RIGHT_PEC".PadRight(16, '\0')));
        foreach (var value in new[] { 4f, 5f, 6f, 7f, 8f, 9f, 0f, 0.4f, 1.6f, 2f })
        {
            writer.Write(value);
        }

        var changed = AnimationFile.Read(stream.ToArray()).Change(mirrored: true, 2f);
        Assert.Equal(7u, changed.Settings.HandPose);
        Assert.Equal(0.25f, changed.Settings.LoopIn);
        var animation = SecondLifeAnimation.Load(changed.With(changed.Settings));
        var joint = Assert.Single(animation.Joints);
        Assert.Equal("mWristRight", joint.JointName);
        Assert.Equal(0.5f, Assert.Single(joint.RotationKeys).Time);
        Assert.Equal(new Vector3(0.1f, -0.2f, 0.3f), Assert.Single(joint.PositionKeys).Position);
        var constraint = Assert.Single(animation.Constraints);
        Assert.Equal(("R_HAND", "LEFT_PEC"), (constraint.SourceVolume, constraint.TargetVolume));
        Assert.Equal(new Vector3(1, -2, 3), constraint.SourceOffset);
        Assert.Equal(new Vector3(7, -8, 9), constraint.TargetDirection);
        Assert.Equal(1f, constraint.EaseOutStop);
    }

    [Theory]
    [InlineData("mHandThumb1Left", "mHandThumb1Right")]
    [InlineData("RIGHT_HANDLE", "LEFT_HANDLE")]
    [InlineData("mPelvis", "mPelvis")]
    [InlineData("GROUND", "GROUND")]
    public void SidesHaveTwoSpellings(string name, string other) => Assert.Equal(other, AnimationFile.OtherSide(name));
}
