using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class SecondLifeEyeMotionTests
    {
        private static readonly Lazy<SecondLifeSkeleton> s_skeleton = new(SecondLifeSkeleton.LoadDefault);

        [Fact]
        public void EyesTurnTowardASideTargetInsideTheAngleLimit()
        {
            var skeleton = s_skeleton.Value;
            var pose = skeleton.CreatePose();
            var state = new SecondLifeEyeMotionState();

            Assert.True(SecondLifeEyeMotion.TrySolve(
                skeleton,
                pose,
                new Vector3(0f, 5f, 0f),
                Quaternion.Identity,
                1f / 30f,
                state,
                out var eyes));

            var headIndex = skeleton.IndexOf("mHead");
            var leftWorld = Quaternion.CreateFromRotationMatrix(
                Matrix4x4.CreateFromQuaternion(eyes.LeftEyeRotation) * pose.WorldRotations[headIndex]);
            var forward = Vector3.Transform(Vector3.UnitX, leftWorld);
            // A 90-degree target is clamped to the 27-degree eye limit (F_PI_BY_TWO * 0.3), plus the
            // 4-degree foveal offset and at most ~4.6 degrees of jitter.
            Assert.True(forward.Y > 0.3f, $"forward was {forward}");
            Assert.True(forward.X > 0f, $"forward was {forward}");
            var angle = MathF.Acos(Math.Clamp(forward.X, -1f, 1f)) * (180f / MathF.PI);
            Assert.True(angle is >= 18f and <= 38f, $"angle={angle} forward={forward}");
        }

        [Fact]
        public void NearTargetsConvergeTheEyesInward()
        {
            var skeleton = s_skeleton.Value;
            var pose = skeleton.CreatePose();
            var state = new SecondLifeEyeMotionState();

            Assert.True(SecondLifeEyeMotion.TrySolve(
                skeleton,
                pose,
                new Vector3(0.1f, 0f, 0f),
                Quaternion.Identity,
                1f / 30f,
                state,
                out var eyes));

            var headIndex = skeleton.IndexOf("mHead");
            var leftWorld = Quaternion.CreateFromRotationMatrix(
                Matrix4x4.CreateFromQuaternion(eyes.LeftEyeRotation) * pose.WorldRotations[headIndex]);
            var rightWorld = Quaternion.CreateFromRotationMatrix(
                Matrix4x4.CreateFromQuaternion(eyes.RightEyeRotation) * pose.WorldRotations[headIndex]);
            var leftForward = Vector3.Transform(Vector3.UnitX, leftWorld);
            var rightForward = Vector3.Transform(Vector3.UnitX, rightWorld);

            // mEyeLeft sits at +Y, so it must rotate toward -Y (and the right eye toward +Y).
            Assert.True(leftForward.Y < -0.05f, $"left forward was {leftForward}");
            Assert.True(rightForward.Y > 0.05f, $"right forward was {rightForward}");
            Assert.True(Quaternion.Dot(eyes.LeftEyeRotation, eyes.RightEyeRotation) < 0.999f);
        }

        [Fact]
        public void JitterIsDeterministicForTheSameSeed()
        {
            var skeleton = s_skeleton.Value;
            var pose = skeleton.CreatePose();
            var first = new SecondLifeEyeMotionState { RandomState = 12345 };
            var second = new SecondLifeEyeMotionState { RandomState = 12345 };

            Assert.True(SecondLifeEyeMotion.TrySolve(
                skeleton, pose, new Vector3(5f, 0f, 0f), Quaternion.Identity, 1f / 30f, first, out var firstEyes));
            Assert.True(SecondLifeEyeMotion.TrySolve(
                skeleton, pose, new Vector3(5f, 0f, 0f), Quaternion.Identity, 1f / 30f, second, out var secondEyes));

            Assert.Equal(firstEyes.LeftEyeRotation, secondEyes.LeftEyeRotation);
            Assert.Equal(firstEyes.RightEyeRotation, secondEyes.RightEyeRotation);
            Assert.Equal(first.JitterYaw, second.JitterYaw);
            Assert.Equal(first.JitterPitch, second.JitterPitch);
        }

        [Fact]
        public void NoTargetLooksStraightAhead()
        {
            var skeleton = s_skeleton.Value;
            var pose = skeleton.CreatePose();
            var state = new SecondLifeEyeMotionState();

            Assert.True(SecondLifeEyeMotion.TrySolve(
                skeleton,
                pose,
                Vector3.Zero,
                Quaternion.Identity,
                1f / 30f,
                state,
                out var eyes));

            var headIndex = skeleton.IndexOf("mHead");
            var leftWorld = Quaternion.CreateFromRotationMatrix(
                Matrix4x4.CreateFromQuaternion(eyes.LeftEyeRotation) * pose.WorldRotations[headIndex]);
            var forward = Vector3.Transform(Vector3.UnitX, leftWorld);
            // Only the small jitter and the 4-degree foveal vergence apply.
            Assert.True(forward.X > 0.95f, $"forward was {forward}");
        }
    }
}
