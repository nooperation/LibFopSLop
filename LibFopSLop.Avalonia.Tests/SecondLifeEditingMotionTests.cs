using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SecondLifeEditingMotionTests
{
    private const float HandLength = 0.15f;

    [Fact]
    public void SolvesTheLeftArmOntoAReachableTarget()
    {
        var skeleton = SecondLifeAvatarGeometryBuilder.Skeleton;
        var basePose = skeleton.CreatePose();
        var shoulderIndex = skeleton.IndexOf(SecondLifeEditingMotion.ShoulderJoint);
        var elbowIndex = skeleton.IndexOf(SecondLifeEditingMotion.ElbowJoint);
        var wristIndex = skeleton.IndexOf(SecondLifeEditingMotion.WristJoint);
        Assert.True(shoulderIndex >= 0 && elbowIndex >= 0 && wristIndex >= 0);

        var shoulder = basePose.WorldPositions[shoulderIndex];
        var elbow = basePose.WorldPositions[elbowIndex];
        var wrist = basePose.WorldPositions[wristIndex];
        var hand = wrist + Vector3.Normalize(wrist - elbow) * HandLength;
        var reach = Vector3.Distance(shoulder, hand);
        var target = shoulder + Vector3.Normalize(new Vector3(0.25f, 1f, 0.1f)) * (reach * 0.8f);

        Assert.True(SecondLifeEditingMotion.TrySolvePointAt(skeleton, basePose, target, out var solved));

        var rotations = new Quaternion?[skeleton.Bones.Count];
        rotations[solved.ShoulderIndex] = solved.ShoulderRotation;
        rotations[solved.ElbowIndex] = solved.ElbowRotation;
        rotations[solved.WristIndex] = solved.WristRotation;
        var solvedPose = skeleton.CreatePose(
            animation: new SecondLifeAnimationSample(rotations, new Vector3?[skeleton.Bones.Count]));
        var solvedWrist = solvedPose.WorldPositions[wristIndex];
        var solvedElbow = solvedPose.WorldPositions[elbowIndex];
        var solvedHand = solvedWrist + Vector3.Normalize(solvedWrist - solvedElbow) * HandLength;

        // The two-bone solve puts the hand on the target (within the chain's numerical tolerance).
        Assert.InRange(Vector3.Distance(solvedHand, target), 0f, 0.03f);
        // The wrist was reset to its rest orientation, as LLEditingMotion does.
        Assert.Equal(Quaternion.Identity, solved.WristRotation);
    }

    [Fact]
    public void TargetsBehindTheAvatarAreReflectedUpAndAside()
    {
        var skeleton = SecondLifeAvatarGeometryBuilder.Skeleton;
        var basePose = skeleton.CreatePose();
        var shoulderIndex = skeleton.IndexOf(SecondLifeEditingMotion.ShoulderJoint);
        var elbowIndex = skeleton.IndexOf(SecondLifeEditingMotion.ElbowJoint);
        var wristIndex = skeleton.IndexOf(SecondLifeEditingMotion.WristJoint);
        var shoulder = basePose.WorldPositions[shoulderIndex];
        var elbow = basePose.WorldPositions[elbowIndex];
        var wrist = basePose.WorldPositions[wristIndex];
        var reach = Vector3.Distance(shoulder, wrist + Vector3.Normalize(wrist - elbow) * HandLength);

        // The avatar faces +Y in the local pose, so a target at -Y is behind the edit plane.
        var target = shoulder + new Vector3(0f, -reach * 0.7f, 0f);
        Assert.True(SecondLifeEditingMotion.TrySolvePointAt(skeleton, basePose, target, out var solved));

        var rotations = new Quaternion?[skeleton.Bones.Count];
        rotations[solved.ShoulderIndex] = solved.ShoulderRotation;
        rotations[solved.ElbowIndex] = solved.ElbowRotation;
        rotations[solved.WristIndex] = solved.WristRotation;
        var solvedPose = skeleton.CreatePose(
            animation: new SecondLifeAnimationSample(rotations, new Vector3?[skeleton.Bones.Count]));
        var solvedWrist = solvedPose.WorldPositions[wristIndex];
        var solvedElbow = solvedPose.WorldPositions[elbowIndex];
        var solvedHand = solvedWrist + Vector3.Normalize(solvedWrist - solvedElbow) * HandLength;
        var direction = Vector3.Normalize(solvedHand - solvedPose.WorldPositions[shoulderIndex]);

        // LLEditingMotion reflects the direction across the edit plane and lifts it, so the arm points
        // up and to the avatar's left instead of bending through the torso.
        Assert.True(direction.Z > 0.5f);
        Assert.True(direction.X < -0.1f);
    }

    [Fact]
    public void OutOfReachTargetsStillProduceAFinitePose()
    {
        var skeleton = SecondLifeAvatarGeometryBuilder.Skeleton;
        var basePose = skeleton.CreatePose();
        var shoulderIndex = skeleton.IndexOf(SecondLifeEditingMotion.ShoulderJoint);
        var shoulder = basePose.WorldPositions[shoulderIndex];

        Assert.True(SecondLifeEditingMotion.TrySolvePointAt(
            skeleton,
            basePose,
            shoulder + new Vector3(5f, 5f, 5f),
            out var solved));

        Assert.True(float.IsFinite(solved.ShoulderRotation.X)
            && float.IsFinite(solved.ElbowRotation.X)
            && float.IsFinite(solved.ShoulderRotation.W));
    }

    [Fact]
    public void TargetLagInterpolantMatchesTheOfficialHalfLife()
    {
        // 1 - 2^(-dt/halfLife), the LLSmoothInterpolation formula LLEditingMotion uses.
        Assert.Equal(0.5f, SecondLifeEditingMotion.SmoothingInterpolant(0.1f, 0.1f), 4);
        Assert.Equal(0.75f, SecondLifeEditingMotion.SmoothingInterpolant(0.1f, 0.2f), 4);
        Assert.Equal(0f, SecondLifeEditingMotion.SmoothingInterpolant(0.1f, 0f));
        Assert.Equal(1f, SecondLifeEditingMotion.SmoothingInterpolant(0f, 0.1f));
    }

    [Fact]
    public void EaseOutCubicStepRunsFromZeroToOne()
    {
        Assert.Equal(0f, SecondLifeEditingMotion.CubicStep(0f));
        Assert.Equal(0.5f, SecondLifeEditingMotion.CubicStep(0.5f), 4);
        Assert.Equal(1f, SecondLifeEditingMotion.CubicStep(1f));
        Assert.Equal(1f, SecondLifeEditingMotion.CubicStep(2f));
    }

    [Fact]
    public void FromToRotationMapsTheSourceDirectionOntoTheTarget()
    {
        var from = Vector3.Normalize(new Vector3(0.3f, -0.4f, 0.5f));
        var to = Vector3.Normalize(new Vector3(-0.6f, 0.2f, 0.1f));

        var rotation = SecondLifeEditingMotion.FromToRotation(from, to);
        var mapped = Vector3.Transform(from, rotation);

        Assert.Equal(to.X, mapped.X, 4);
        Assert.Equal(to.Y, mapped.Y, 4);
        Assert.Equal(to.Z, mapped.Z, 4);
    }
}
