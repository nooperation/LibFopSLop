using System.Diagnostics;
using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class SecondLifeConstraintSolverTests
    {
        private static readonly SecondLifeAnimationConstraint s_handToBelly = new(
            ChainLength: 2,
            ConstraintType: 0,
            SourceVolume: "L_HAND",
            SourceOffset: Vector3.Zero,
            TargetVolume: "BELLY",
            TargetOffset: Vector3.Zero,
            TargetDirection: Vector3.Zero,
            EaseInStart: 0f,
            EaseInStop: 0.5f,
            EaseOutStart: 100f,
            EaseOutStop: 200f);

        private static readonly HashSet<string> s_armJoints = new(StringComparer.Ordinal)
        {
            "mWristLeft",
            "mElbowLeft",
            "mShoulderLeft",
        };

        [Fact]
        public void InitializeResolvesTheChainAndFixesSegmentLengths()
        {
            var skeleton = SecondLifeSkeleton.LoadDefault();
            var pose = SecondLifeAvatarGeometryBuilder.BuildPoseDefault(
                ReadOnlySpan<byte>.Empty,
                (SecondLifeAnimationSample?)null);
            var animated = s_armJoints;
            var state = new SecondLifeConstraintRuntime();

            Assert.True(SecondLifeConstraintSolver.TryInitialize(skeleton, pose, s_handToBelly, animated, state));
            Assert.True(state.Initialized);
            Assert.Equal(2, state.ChainLength);
            Assert.Equal(
                ["mWristLeft", "mElbowLeft", "mShoulderLeft"],
                state.JointIndexes.Select(index => skeleton.Bones[index].Name));
            Assert.True(state.TotalLength > 0f);
            Assert.True(float.IsFinite(state.TotalLength));

            // The next parent (the collar) is not animated by this motion, so a length-3 chain fails.
            var tooLong = s_handToBelly with { ChainLength = 3 };
            Assert.False(SecondLifeConstraintSolver.TryInitialize(
                skeleton,
                pose,
                tooLong,
                animated,
                new SecondLifeConstraintRuntime()));
        }

        [Fact]
        public void SolverBendsTheChainTowardTheTarget()
        {
            var skeleton = SecondLifeSkeleton.LoadDefault();
            var restPose = SecondLifeAvatarGeometryBuilder.BuildPoseDefault(
                ReadOnlySpan<byte>.Empty,
                (SecondLifeAnimationSample?)null);
            var animated = s_armJoints;
            var state = new SecondLifeConstraintRuntime();
            Assert.True(SecondLifeConstraintSolver.TryInitialize(skeleton, restPose, s_handToBelly, animated, state));

            Assert.True(SecondLifeConstraintChain.TryFindVolume(skeleton, "L_HAND", out var handBone));
            Assert.True(SecondLifeConstraintChain.TryFindVolume(skeleton, "BELLY", out var bellyBone));
            var target = SecondLifeConstraintChain.VolumePosition(restPose, bellyBone, Vector3.Zero);
            var startDistance = Vector3.Distance(
                SecondLifeConstraintChain.VolumePosition(restPose, handBone, Vector3.Zero),
                target);

            var pose = restPose;
            var now = Stopwatch.GetTimestamp();
            IReadOnlyList<(int Index, Quaternion Rotation)>? lastOverrides = null;
            for (var step = 0; step < 30; step++)
            {
                now += Stopwatch.Frequency / 60;
                if (SecondLifeConstraintSolver.TrySolve(
                    skeleton,
                    pose,
                    s_handToBelly,
                    state,
                    timeSeconds: 1f,
                    iterationCount: SecondLifeConstraintSolver.MaximumIterations,
                    groundTarget: null,
                    now,
                    out var overrides) == false)
                {
                    continue;
                }

                lastOverrides = overrides;
                pose = BuildPoseWithOverrides(skeleton, restPose, overrides);
            }

            // The reach weight ramps toward 1 and the chain stays inside its reach, so the hand
            // ends up substantially closer to the belly than the rest pose.
            Assert.NotNull(lastOverrides);
            Assert.True(state.Weight > 0.9f, $"weight was {state.Weight}");
            Assert.Equal(3, lastOverrides!.Count);
            var endDistance = Vector3.Distance(
                SecondLifeConstraintChain.VolumePosition(pose, handBone, Vector3.Zero),
                target);
            Assert.True(
                endDistance < startDistance * 0.75f,
                $"hand distance {endDistance:0.000} did not improve on {startDistance:0.000}");

            // Rotations stay unit-length.
            foreach (var (_, rotation) in lastOverrides)
            {
                Assert.InRange(rotation.Length(), 0.999f, 1.001f);
            }
        }

        [Fact]
        public void SolveRejectsTimesOutsideTheEaseWindow()
        {
            var skeleton = SecondLifeSkeleton.LoadDefault();
            var pose = SecondLifeAvatarGeometryBuilder.BuildPoseDefault(
                ReadOnlySpan<byte>.Empty,
                (SecondLifeAnimationSample?)null);
            var animated = s_armJoints;
            var state = new SecondLifeConstraintRuntime();
            Assert.True(SecondLifeConstraintSolver.TryInitialize(skeleton, pose, s_handToBelly, animated, state));

            var now = Stopwatch.GetTimestamp();
            Assert.False(SecondLifeConstraintSolver.TrySolve(
                skeleton, pose, s_handToBelly, state, -0.1f, 20, null, now, out _));
            Assert.False(SecondLifeConstraintSolver.TrySolve(
                skeleton, pose, s_handToBelly, state, 200.1f, 20, null, now, out _));
            Assert.True(SecondLifeConstraintSolver.TrySolve(
                skeleton, pose, s_handToBelly, state, 1f, 20, null, now, out _));
        }

        [Fact]
        public void ShortestArcMapsOneDirectionOntoAnother()
        {
            var from = Vector3.Normalize(new Vector3(0.2f, -0.5f, 1f));
            var to = Vector3.Normalize(new Vector3(1f, 0.3f, -0.2f));
            var rotated = Vector3.Transform(from, SecondLifeConstraintSolver.ShortestArc(from, to));
            Assert.InRange(Vector3.Distance(rotated, to), 0f, 0.0005f);

            var opposite = Vector3.Transform(Vector3.UnitZ, SecondLifeConstraintSolver.ShortestArc(Vector3.UnitZ, -Vector3.UnitZ));
            Assert.InRange(Vector3.Distance(opposite, -Vector3.UnitZ), 0f, 0.0005f);
        }

        [Fact]
        public void ClampRescaleClampsBothEnds()
        {
            Assert.Equal(-1f, SecondLifeConstraintSolver.ClampRescale(-5f, 0f, 1f, -1f, 1f));
            Assert.Equal(-1f, SecondLifeConstraintSolver.ClampRescale(0f, 0f, 1f, -1f, 1f));
            Assert.Equal(0f, SecondLifeConstraintSolver.ClampRescale(0.5f, 0f, 1f, -1f, 1f), 3);
            Assert.Equal(1f, SecondLifeConstraintSolver.ClampRescale(1f, 0f, 1f, -1f, 1f));
            Assert.Equal(1f, SecondLifeConstraintSolver.ClampRescale(5f, 0f, 1f, -1f, 1f));
        }

        private static SecondLifeSkeletonPose BuildPoseWithOverrides(
            SecondLifeSkeleton skeleton,
            SecondLifeSkeletonPose basePose,
            IReadOnlyList<(int Index, Quaternion Rotation)> overrides)
        {
            var rotations = new Quaternion?[skeleton.Bones.Count];
            var positions = new Vector3?[skeleton.Bones.Count];
            for (var index = 0; index < skeleton.Bones.Count; index++)
            {
                rotations[index] = Quaternion.CreateFromRotationMatrix(basePose.LocalRotations[index]);
                positions[index] = basePose.LocalPositions[index];
            }

            foreach (var (index, rotation) in overrides)
            {
                rotations[index] = rotation;
            }

            return SecondLifeAvatarGeometryBuilder.BuildPoseDefault(
                ReadOnlySpan<byte>.Empty,
                new SecondLifeAnimationSample(rotations, positions));
        }
    }
}
