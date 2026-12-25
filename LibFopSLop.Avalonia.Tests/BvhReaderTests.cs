using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.Tests;

public sealed class BvhReaderTests
{
    private static readonly SecondLifeSkeleton s_skeleton = SecondLifeSkeleton.LoadDefault();

    private static string Bvh(string root, string child, string frameTime, params string[] frames) => $$"""
        HIERARCHY
        ROOT {{root}}
        {
            OFFSET 0.0 0.0 0.0
            CHANNELS 6 Xposition Yposition Zposition Xrotation Zrotation Yrotation
            JOINT {{child}}
            {
                OFFSET 0.0 3.4 0.0
                CHANNELS 3 Xrotation Zrotation Yrotation
                End Site
                {
                    OFFSET 0.0 3.1 0.0
                }
            }
        }
        MOTION
        Frames: {{frames.Length}}
        Frame Time: {{frameTime}}
        {{string.Join('\n', frames)}}
        """;

    private static SecondLifeAnimation Load(string text) => SecondLifeAnimation.Load(BvhReader.Read(text, s_skeleton).Animation);

    [Fact]
    public void TheFirstFrameIsTheReferenceAndTheLastOnlyEndsTheOneBefore()
    {
        var animation = Load(Bvh("hip", "abdomen", "0.5", "0 40 0 0 0 0 0 0 0", "0 40 0 0 0 0 0 0 0", "0 40 0 0 0 0 0 0 45", "0 40 0 0 0 0 0 0 90"));
        Assert.Equal(1f, animation.Duration);
        Assert.Equal(2, animation.BasePriority);
        Assert.False(animation.Loop);

        // The hip never moves
        var joint = Assert.Single(animation.Joints);
        Assert.Equal("mTorso", joint.JointName);
        Assert.Equal([0f, 1f], [joint.RotationKeys[0].Time, joint.RotationKeys[^1].Time]);
    }

    /// <summary>A turn about the file's upright Y axis is one about the avatar's upright Z axis.</summary>
    [Theory]
    [InlineData("0 0 90", 0, 0, 1)]
    [InlineData("90 0 0", 0, 1, 0)]
    [InlineData("0 90 0", 1, 0, 0)]
    public void AxesAreTurnedToTheAvatars(string rotation, float x, float y, float z)
    {
        var animation = Load(Bvh("hip", "abdomen", "0.5", "0 0 0 0 0 0 0 0 0", $"0 0 0 0 0 0 {rotation}", $"0 0 0 0 0 0 {rotation}"));
        var key = Assert.Single(animation.Joints).RotationKeys[0].Rotation;
        var expected = Quaternion.CreateFromAxisAngle(new Vector3(x, y, z), MathF.PI / 2);
        Assert.Equal(1f, MathF.Abs(Quaternion.Dot(expected, key)), 3);
    }

    [Fact]
    public void ThePelvisMovesInMetresFromWhereItBegan()
    {
        var animation = Load(Bvh("hip", "abdomen", "0.5", "10 40 0 0 0 0 0 0 0", "10 80 0 0 0 0 0 0 0", "10 80 0 0 0 0 0 0 0"));
        var pelvis = Assert.Single(animation.Joints);
        Assert.Equal("mPelvis", pelvis.JointName);
        var position = pelvis.PositionKeys[0].Position;
        Assert.Equal(0, position.X, 3);
        Assert.Equal(0, position.Y, 3);
        Assert.Equal(40 * 0.0254f, position.Z, 3);
    }

    [Fact]
    public void KeysOnAStraightLineAreLeftOut()
    {
        var frames = Enumerable.Range(0, 30).Select(static frame => $"0 0 0 0 0 0 0 0 {Math.Max(frame - 1, 0)}").ToArray();
        var animation = Load(Bvh("hip", "abdomen", "0.1", frames));
        Assert.InRange(Assert.Single(animation.Joints).RotationKeys.Count, 2, 6);
    }

    [Fact]
    public void UnknownJointsAreNamedAndLeftOut()
    {
        var result = BvhReader.Read(Bvh("mPelvis", "Tail_07", "0.5", "0 0 0 0 0 0 0 0 0", "0 9 0 0 0 0 0 0 50", "0 9 0 0 0 0 0 0 50"), s_skeleton);
        Assert.Equal(["Tail_07"], result.SkippedJoints);
        Assert.Equal("mPelvis", Assert.Single(SecondLifeAnimation.Load(result.Animation).Joints).JointName);
    }

    [Theory]
    [InlineData("nonsense", "HIERARCHY")]
    [InlineData("HIERARCHY\nROOT Hips\n{\nOFFSET 0 0 0\nCHANNELS 3 Xrotation Yrotation Zrotation", "\"hip\"")]
    [InlineData("HIERARCHY\nROOT hip\n{\nOFFSET 0 0 0\nCHANNELS 3 Xrotation Yrotation", "channels")]
    [InlineData("HIERARCHY\nROOT hip\n{", "too early")]
    public void ErrorsSayWhatIsWrong(string text, string part) =>
        Assert.Contains(part, Assert.Throws<BvhException>(() => BvhReader.Read(text, s_skeleton)).Message);

    [Fact]
    public void FaultyNumbersAndLengthsAreRefused()
    {
        Assert.Contains("\"x\"", Assert.Throws<BvhException>(() => Load(Bvh("hip", "abdomen", "0.5", "0 0 0 0 0 0 0 0 x"))).Message);
        Assert.Contains("numbers", Assert.Throws<BvhException>(() => Load(Bvh("hip", "abdomen", "0.5", "0 0 0"))).Message);
        Assert.Contains("61 seconds", Assert.Throws<BvhException>(() => Load(Bvh("hip", "abdomen", "61", "0 0 0 0 0 0 0 0 0", "0 0 0 0 0 0 0 0 9"))).Message);
        Assert.Contains("Nothing", Assert.Throws<BvhException>(() => Load(Bvh("hip", "abdomen", "1", "0 0 0 0 0 0 0 0 0", "0 0 0 0 0 0 0 0 0"))).Message);
    }

    [Fact]
    public void SettingsAreWrittenWithoutTouchingTheKeys()
    {
        var data = BvhReader.Read(Bvh("hip", "abdomen", "0.5", "0 40 0 0 0 0 0 0 0", "0 40 0 0 0 0 0 0 9", "0 40 0 0 0 0 0 0 45", "0 40 0 0 0 0 0 0 90"), s_skeleton).Animation;
        var file = AnimationFile.Read(data);
        Assert.Equal(data, file.With(file.Settings));

        var before = SecondLifeAnimation.Load(data);
        var changed = SecondLifeAnimation.Load(file.With(new AnimationSettings(4, true, 0.25f, 9, 0.7f, 0.8f, 3, "express_smile")));
        Assert.Equal(4, changed.BasePriority);
        Assert.Equal(4, changed.Joints[0].Priority);
        Assert.True(changed.Loop);
        Assert.Equal(0.25f, changed.LoopInPoint);
        Assert.Equal(1f, changed.LoopOutPoint);
        Assert.Equal(0.7f, changed.EaseInDuration);
        Assert.Equal(3u, changed.HandPose);
        Assert.Equal(318, changed.ExpressionParameter);
        Assert.Equal(before.Joints[0].RotationKeys, changed.Joints[0].RotationKeys);
    }

    [Fact]
    public void WithoutALoopTheEasesShareTheLength()
    {
        var fitted = new AnimationSettings(9, false, 3, 2, 1, 3, 0, string.Empty).Fit(2);
        Assert.Equal(new AnimationSettings(4, false, 2, 2, 0.5f, 1.5f, 0, string.Empty), fitted);
    }

    [Fact]
    public void EveryFaceOfTheListIsOne()
    {
        Assert.All(AnimationFile.Emotes.Skip(1), static emote => Assert.NotNull(SecondLifeExpression.ParameterOf(emote.Name)));
        Assert.Null(SecondLifeExpression.ParameterOf("Closed_Mouth"));
        Assert.Null(SecondLifeExpression.ParameterOf(string.Empty));
    }

    [Theory]
    [InlineData("a.PNG", 2, 0)]
    [InlineData("a.jpg", 3, 3)]
    [InlineData("a.ogg", 0, 1)]
    [InlineData("a.WAV", 0, 1)]
    [InlineData("a.anim", 0, 2)]
    [InlineData("a.dat", 1, 1)]
    public void TheEndingChoosesTheUploadType(string file, int chosen, int expected) =>
        Assert.Equal(expected, LibFopSLop.Avalonia.ViewModels.UploadViewModel.KindOf(file, chosen));

    [Fact]
    public void AFaceFadesInStaysAndFadesOut()
    {
        Assert.Equal(0, SecondLifeExpression.Weight(0));
        Assert.Equal(0.5f, SecondLifeExpression.Weight(0.15f), 3);
        Assert.Equal(1, SecondLifeExpression.Weight(1));
        Assert.Equal(0.5f, SecondLifeExpression.Weight(2.1f), 3);
        Assert.Equal(0, SecondLifeExpression.Weight(2.8f), 3);
    }

    [Fact]
    public void AFaceMovesTheHeadAndNothingElse()
    {
        static Vector3[] Build(Dictionary<int, float>? weights) =>
            SecondLifeAvatarGeometryBuilder.BuildDefault([], new SecondLifeAvatarGeometryOptions { IncludeHead = true, BindPose = true }, weightOverrides: weights).Positions.ToArray();

        var plain = Build(null);
        Assert.All(AnimationFile.Emotes.Skip(1), emote =>
        {
            var face = Build(new() { [SecondLifeExpression.ParameterOf(emote.Name)!.Value] = 1, [SecondLifeExpression.ClosedMouthParameter] = 0 });
            Assert.Equal(plain.Length, face.Length);
            var moved = Enumerable.Range(0, plain.Length).Count(index => Vector3.Distance(plain[index], face[index]) > 0.001f);
            Assert.InRange(moved, 5, plain.Length / 2);
        });
    }
}
