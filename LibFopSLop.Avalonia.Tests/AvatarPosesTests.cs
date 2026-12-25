using System.Numerics;
using Avalonia;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AvatarPosesTests
{
    private static SecondLifeSkeleton Skeleton => SecondLifeAvatarGeometryBuilder.Skeleton;

    [Fact]
    public void EveryBoneHasAGroupAndAName()
    {
        var bones = Skeleton.Bones.Take(Skeleton.CollisionVolumeStart).Select(static bone => bone.Name).ToArray();
        Assert.All(bones, static bone => Assert.Contains(PoseJoints.GroupOf(bone), PoseJoints.Groups));
        Assert.Equal(bones.Length, PoseJoints.Groups.Sum(static group => PoseJoints.InGroup(Skeleton, group).Count));
        foreach (var group in PoseJoints.Groups)
        {
            var names = PoseJoints.InGroup(Skeleton, group).Select(PoseJoints.NameOf).ToArray();
            Assert.Equal(names.Length, names.Distinct().Count());
        }
    }

    [Fact]
    public void AHeldAvatarStandsAtItsHipsAndCanBeLowered()
    {
        var hips = Skeleton.IndexOf("mPelvis");
        var hold = new AvatarPoseHold(Skeleton, null);
        Assert.Equal(Vector3.Zero, Skeleton.CreatePose(animation: hold.Sample).WorldPositions[hips]);
        hold.SetHeight(-0.5f);
        Assert.Equal(-0.5f, Skeleton.CreatePose(animation: hold.Sample).WorldPositions[hips].Z);
        Assert.Equal(-0.5f, hold.Copy().Height);
        hold.TurnAll([]);
        Assert.Equal(0f, hold.Height);
    }

    [Fact]
    public void SittingAndKneelingReachTheGround()
    {
        float Lowest(string pose, string joint)
        {
            var hold = new AvatarPoseHold(Skeleton, null);
            var saved = AvatarPoseStore.BuiltIn.Single(entry => entry.Name == pose);
            hold.TurnAll(saved.Joints, saved.Height);
            return Skeleton.CreatePose(animation: hold.Sample).WorldPositions[Skeleton.IndexOf(joint)].Z;
        }

        var ankle = Lowest("Arms held out", "mAnkleLeft");
        Assert.Equal(ankle, Lowest("Sitting", "mAnkleLeft"), 0.03f);
        Assert.Equal(ankle, Lowest("Legs apart", "mAnkleLeft"), 0.03f);
        Assert.Equal(ankle, Lowest("Kneeling", "mKneeLeft"), 0.05f);
    }

    [Theory]
    [InlineData("mShoulderLeft", "Upper arm")]
    [InlineData("mHandIndex1Left", "Index 1")]
    [InlineData("mFaceEyebrowOuterLeft", "Eyebrow outer left")]
    [InlineData("mFaceJaw", "Jaw")]
    [InlineData("mEyeRight", "Eye right")]
    [InlineData("mTail3", "Tail 3")]
    [InlineData("mWing4FanRight", "Wing 4 fan right")]
    [InlineData("mHindLimb2Left", "Leg 2 left")]
    public void JointsHavePlainNames(string joint, string name)
    {
        Assert.Equal(name, PoseJoints.NameOf(joint));
    }

    [Fact]
    public void BothSidesOfABuiltInPoseMirrorEachOther()
    {
        foreach (var pose in AvatarPoseStore.BuiltIn)
        {
            foreach (var (joint, turn) in pose.Joints)
            {
                Assert.True(Skeleton.TryGetBone(joint, out _));
                Assert.Equal(turn, pose.Joints[PoseJoints.OtherSide(joint)!].Mirror());
            }
        }
    }

    [Fact]
    public void ArmsGoWhereTheirPoseSays()
    {
        Vector3 Hand(string pose, string joint)
        {
            var hold = new AvatarPoseHold(Skeleton, null);
            hold.TurnAll(AvatarPoseStore.BuiltIn.Single(entry => entry.Name == pose).Joints);
            var skeleton = Skeleton.CreatePose(animation: hold.Sample);
            return skeleton.WorldPositions[Skeleton.IndexOf(joint)] - skeleton.WorldPositions[Skeleton.IndexOf(joint.Replace("Wrist", "Shoulder"))];
        }

        var held = Hand("Arms held out", "mWristLeft");
        Assert.True(held.Y > 0.3f && MathF.Abs(held.Z) < 0.1f);
        Assert.True(Hand("Arms at the sides", "mWristLeft").Z < -0.3f);
        Assert.True(Hand("Arms at the sides", "mWristRight").Z < -0.3f);
        Assert.True(Hand("Arms up", "mWristRight").Z > 0.3f);
        Assert.True(Hand("Arms forward", "mWristLeft").X > 0.3f);
        Assert.True(Hand("Arms forward", "mWristRight").X > 0.3f);
        Assert.True(Hand("Arms forward", "mWristRight").Y < 0.2f);
    }

    [Fact]
    public void KneesBendBackAndHipsForward()
    {
        var hold = new AvatarPoseHold(Skeleton, null);
        hold.TurnAll(AvatarPoseStore.BuiltIn.Single(static entry => entry.Name == "Sitting").Joints);
        var positions = Skeleton.CreatePose(animation: hold.Sample).WorldPositions;
        var hip = positions[Skeleton.IndexOf("mHipLeft")];
        var knee = positions[Skeleton.IndexOf("mKneeLeft")];
        var ankle = positions[Skeleton.IndexOf("mAnkleLeft")];
        Assert.True(knee.X > hip.X + 0.3f);
        Assert.True(ankle.Z < knee.Z - 0.3f);
    }

    [Fact]
    public void AHoldKeepsWhereItBeganAndLeavesTheAnimationAlone()
    {
        var bones = Skeleton.Bones.Count;
        var elbow = Skeleton.IndexOf("mElbowLeft");
        var start = new SecondLifeAnimationSample(new Quaternion?[bones], new Vector3?[bones]);
        var bent = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1f);
        start.Rotations[elbow] = bent;
        var hold = new AvatarPoseHold(Skeleton, start);
        start.Rotations[elbow] = null;
        Assert.Equal(bent, hold.Sample.Rotations[elbow]);
        var before = hold.Sample;
        hold.Turn("mElbowLeft", new JointTurn(0, 0, 90));
        Assert.NotSame(before, hold.Sample);
        Assert.Equal(bent, before.Rotations[elbow]);
        Assert.Equal(1f + (MathF.PI / 2), 2 * MathF.Acos(hold.Sample.Rotations[elbow]!.Value.W), 3);
        hold.Turn("mElbowLeft", new JointTurn(0, 0, 0));
        hold.Turn("mNothing", new JointTurn(1, 0, 0));
        Assert.Empty(hold.Turns);
        Assert.Equal(bent, hold.Sample.Rotations[elbow]);
    }

    [Fact]
    public void KeptPosesSurviveTheFile()
    {
        var store = new AvatarPoseStore();
        store.Keep("Zebra", new Dictionary<string, JointTurn> { ["mHead"] = new(1, 2, 3) }, 0f);
        store.Keep("ape", new Dictionary<string, JointTurn>(), -0.25f);
        store.Keep("zebra", new Dictionary<string, JointTurn> { ["mNeck"] = new(4, 5, 6) }, 0f);
        var read = AvatarPoseStore.Parse(store.Serialize())!;
        Assert.Equal(["ape", "zebra"], read.Poses.Select(static pose => pose.Name));
        Assert.Equal(new JointTurn(4, 5, 6), Assert.Single(read.Find("ZEBRA")!.Joints).Value);
        Assert.Equal(-0.25f, read.Find("ape")!.Height);
        Assert.Null(AvatarPoseStore.Parse("nonsense"));
        Assert.Empty(AvatarPoseStore.Parse("{\"Poses\":[null,{\"Name\":\"\"}]}")!.Poses);
    }

    [Theory]
    [InlineData("", 1, 6, 0)]
    [InlineData("2d6", 2, 6, 0)]
    [InlineData("d20 + 3", 1, 20, 3)]
    [InlineData("3D8-2", 3, 8, -2)]
    [InlineData("100", 1, 100, 0)]
    public void DiceAreRead(string text, int count, int sides, int add)
    {
        Assert.Equal(new Dice(count, sides, add), Dice.Parse(text));
    }

    [Theory]
    [InlineData("0d6")]
    [InlineData("21d6")]
    [InlineData("2d1")]
    [InlineData("2d1001")]
    [InlineData("two")]
    [InlineData("2d6+")]
    [InlineData("-d6")]
    public void OtherDiceAreNot(string text)
    {
        Assert.Null(Dice.Parse(text));
    }

    [Fact]
    public void WhatFellIsSaid()
    {
        Assert.Equal("/me rolls 2d6+1: 3 + 5 + 1 = 9", new Dice(2, 6, 1).Describe([3, 5]));
        Assert.Equal("/me rolls d20: 17", new Dice(1, 20, 0).Describe([17]));
        Assert.Equal("/me rolls d20-2: 17 - 2 = 15", new Dice(1, 20, -2).Describe([17]));
        Assert.Matches(@"^/me rolls 3d4: [1-4] \+ [1-4] \+ [1-4] = \d+$", new Dice(3, 4, 0).Throw());
    }

    [Theory]
    [InlineData("N", 0f, "north")]
    [InlineData("south-west", 225f, "southwest")]
    [InlineData("-90", 270f, "west")]
    [InlineData("123.5°", 123.5f, "123.5°")]
    [InlineData("359.99", 359.99f, "north")]
    public void CompassDirections(string text, float degrees, string words)
    {
        Assert.Equal(degrees, CompassHeading.Parse(text)!.Value, 2);
        Assert.Equal(words, CompassHeading.Describe(degrees));
        Assert.Null(CompassHeading.Parse("up"));
        Assert.Null(CompassHeading.Parse(string.Empty));
    }

    [Fact]
    public void PictureGuidesFitTheView()
    {
        var view = new Size(900, 600);
        Assert.Equal(4, PictureGuides.LinesOf(PictureGuide.Thirds, view).Count);
        Assert.Equal((new Point(300, 0), new Point(300, 600)), PictureGuides.LinesOf(PictureGuide.Thirds, view)[0]);
        Assert.Empty(PictureGuides.LinesOf(PictureGuide.None, view));
        Assert.Equal(new Rect(150, 0, 600, 600), PictureGuides.FrameOf(PictureGuide.Square, view));
        Assert.Equal(new Rect(0, 150, 400, 500), PictureGuides.FrameOf(PictureGuide.Portrait, new Size(400, 800)));
        Assert.Null(PictureGuides.FrameOf(PictureGuide.Thirds, view));
    }
}
