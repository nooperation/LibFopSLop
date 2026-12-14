using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class SecondLifeHeadMotionTests
    {
        private static readonly Lazy<SecondLifeSkeleton> s_skeleton = new(SecondLifeSkeleton.LoadDefault);

        [Fact]
        public void ConstrainClampsTheAngleAndKeepsTheAxis()
        {
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 2f);
            var constrained = SecondLifeHeadMotion.Constrain(rotation, MathF.PI / 2f);

            var angle = 2f * MathF.Acos(Math.Clamp(constrained.W, -1f, 1f));
            Assert.Equal(MathF.PI / 2f, angle, 3);
            var axis = Vector3.Normalize(new Vector3(constrained.X, constrained.Y, constrained.Z));
            Assert.True(Vector3.Distance(axis, Vector3.UnitZ) < 0.001f, $"axis was {axis}");
        }

        [Fact]
        public void HeadTurnsTowardASideTargetAndStaysInsideTheConstraint()
        {
            var skeleton = s_skeleton.Value;
            var pose = skeleton.CreatePose();
            var state = new SecondLifeHeadMotionState();
            var torsoIndex = skeleton.IndexOf("mTorso");
            var neckIndex = skeleton.IndexOf("mNeck");
            var headIndex = skeleton.IndexOf("mHead");

            // Five metres to the avatar's left (+Y is left in the SL avatar frame).
            var direction = new Vector3(0f, 5f, 0f);
            var solved = default(SecondLifeHeadMotionResult);
            for (var step = 0; step < 30; step++)
            {
                Assert.True(SecondLifeHeadMotion.TrySolve(skeleton, pose, direction, 1f / 30f, state, out solved));
            }

            Assert.Equal(torsoIndex, solved.TorsoIndex);
            Assert.Equal(neckIndex, solved.NeckIndex);
            Assert.Equal(headIndex, solved.HeadIndex);

            var posed = ApplyOverrides(skeleton, pose, solved);
            var forward = Vector3.Transform(Vector3.UnitX, Quaternion.CreateFromRotationMatrix(posed.WorldRotations[headIndex]));
            // The 90-degree target is clamped to 72 degrees, so the head points at 72 degrees yaw:
            // (cos 72, sin 72, 0) ~= (0.309, 0.951, 0).
            Assert.True(Vector3.Dot(forward, Vector3.UnitY) > 0.85f, $"forward was {forward}");

            var headYaw = 2f * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.CreateFromRotationMatrix(posed.WorldRotations[headIndex]).W), 0f, 1f)) * (180f / MathF.PI);
            Assert.InRange(headYaw, 0f, 75f);
        }

        [Fact]
        public void ZeroDirectionFacesThePelvisAndRestSolvesToIdentity()
        {
            var skeleton = s_skeleton.Value;
            var pose = skeleton.CreatePose();
            var state = new SecondLifeHeadMotionState();

            Assert.True(SecondLifeHeadMotion.TrySolve(skeleton, pose, Vector3.Zero, 1f, state, out var solved));

            // A rest pelvis has an identity rotation, so every applied rotation is identity.
            Assert.True(Quaternion.Dot(solved.TorsoRotation, Quaternion.Identity) > 0.999f);
            Assert.True(Quaternion.Dot(solved.NeckRotation, Quaternion.Identity) > 0.999f);
            Assert.True(Quaternion.Dot(solved.HeadRotation, Quaternion.Identity) > 0.999f);
            Assert.True(Quaternion.Dot(state.TorsoRotation, Quaternion.Identity) > 0.999f);
        }

        [Fact]
        public void LookingStraightUpKeepsAFiniteStableBasis()
        {
            var skeleton = s_skeleton.Value;
            var pose = skeleton.CreatePose();
            var state = new SecondLifeHeadMotionState();

            Assert.True(SecondLifeHeadMotion.TrySolve(
                skeleton,
                pose,
                new Vector3(0f, 0f, 5f),
                1f / 30f,
                state,
                out var solved));

            var rotation = solved.HeadRotation;
            Assert.True(float.IsFinite(rotation.X) && float.IsFinite(rotation.Y)
                && float.IsFinite(rotation.Z) && float.IsFinite(rotation.W));
            Assert.True(MathF.Abs(rotation.Length() - 1f) < 0.001f);
        }

        private static SecondLifeSkeletonPose ApplyOverrides(
            SecondLifeSkeleton skeleton,
            SecondLifeSkeletonPose pose,
            SecondLifeHeadMotionResult solved)
        {
            var rotations = new Matrix4x4[skeleton.Bones.Count];
            Array.Copy(pose.LocalRotations, rotations, rotations.Length);
            rotations[solved.TorsoIndex] = Matrix4x4.CreateFromQuaternion(solved.TorsoRotation);
            rotations[solved.NeckIndex] = Matrix4x4.CreateFromQuaternion(solved.NeckRotation);
            rotations[solved.HeadIndex] = Matrix4x4.CreateFromQuaternion(solved.HeadRotation);
            return skeleton.CreatePose(rotationOverrides: rotations);
        }
    }
}
