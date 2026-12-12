using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class HandPoseMorphTests
{
    // Hands_* morph param ids from avatar_lad.xml: relaxed/point/fist, per-side variants, typing,
    // salute, peace and palm.
    private static readonly int[] HandPoseParameterIds =
        [101, 102, 103, 666, 667, 668, 669, 670, 671, 672, 766, 791, 792];

    [Fact]
    public void HandPoseSelectsOneMorphAndClearsTheRest()
    {
        var weights = MainViewModel.MergeHandPoseWeights(null, 11); // HAND_POSE_TYPING

        Assert.Equal(1f, weights[672]); // Hands_Typing
        foreach (var parameterId in HandPoseParameterIds)
        {
            if (parameterId != 672)
            {
                Assert.Equal(0f, weights[parameterId]);
            }
        }
    }

    [Fact]
    public void SpreadClearsEveryHandPoseAndKeepsPhysicsWeights()
    {
        var physics = new Dictionary<int, float>
        {
            [1200] = 2.5f, // a physics-driven morph
            [101] = 1f, // the appearance packet's relaxed weight must be overridden
        };

        var weights = MainViewModel.MergeHandPoseWeights(physics, handPose: 0);

        Assert.Equal(2.5f, weights[1200]);
        foreach (var parameterId in HandPoseParameterIds)
        {
            Assert.Equal(0f, weights[parameterId]);
        }
    }

    [Fact]
    public void OutOfRangeHandPoseBehavesLikeSpread()
    {
        var weights = MainViewModel.MergeHandPoseWeights(null, 99);

        foreach (var parameterId in HandPoseParameterIds)
        {
            Assert.Equal(0f, weights[parameterId]);
        }
    }

    [Fact]
    public void BlendInterpolatesBetweenHandPoses()
    {
        // Relaxed (Hands_Relaxed 101) to typing (Hands_Typing 672).
        var start = MainViewModel.BlendHandPoseWeights(1, 11, 0f);
        Assert.Equal(1f, start[101]);
        Assert.Equal(0f, start[672]);

        var middle = MainViewModel.BlendHandPoseWeights(1, 11, 0.5f);
        Assert.Equal(0.5f, middle[101], 4);
        Assert.Equal(0.5f, middle[672], 4);

        var end = MainViewModel.BlendHandPoseWeights(1, 11, 1f);
        Assert.Equal(0f, end[101]);
        Assert.Equal(1f, end[672]);
    }

    [Fact]
    public void BlendClampsProgressToThePoseRange()
    {
        var beyond = MainViewModel.BlendHandPoseWeights(1, 11, 2f);
        Assert.Equal(1f, beyond[672]);

        var before = MainViewModel.BlendHandPoseWeights(1, 11, -1f);
        Assert.Equal(1f, before[101]);
    }

    [Fact]
    public void BlinkMorphWeightsFollowLLHeadRotMotionTiming()
    {
        var start = MainViewModel.BlinkMorphWeights(0f);
        Assert.Equal(0f, start.Left);
        Assert.Equal(0f, start.Right);

        // Close phase: left eye leads; right eye starts 5 ms later (both over 15 ms).
        var closing = MainViewModel.BlinkMorphWeights(0.01f);
        Assert.InRange(closing.Left, 0.6f, 0.7f);
        Assert.InRange(closing.Right, 0.3f, 0.4f);

        // Both closed during the 30 ms hold.
        var closed = MainViewModel.BlinkMorphWeights(0.025f);
        Assert.Equal(1f, closed.Left);
        Assert.Equal(1f, closed.Right);

        // Opening after the hold.
        var opening = MainViewModel.BlinkMorphWeights(0.055f);
        Assert.InRange(opening.Left, 0.6f, 0.7f);
        Assert.Equal(1f, opening.Right, 4);

        var done = MainViewModel.BlinkMorphWeights(0.08f);
        Assert.Equal(0f, done.Left);
        Assert.Equal(0f, done.Right);
    }
}
