using System.Diagnostics;
using System.Numerics;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// Persistent state for one animation joint constraint, the analogue of JointConstraint in
    /// llkeyframemotion.h: the resolved chain, the segment lengths, the pelvis-space position history
    /// used by the intermediate-joint smoothing, and the reach/ease weight.
    /// </summary>
    public sealed class SecondLifeConstraintRuntime
    {
        /// <summary>MAX_CHAIN_LENGTH (llkeyframemotion.h:50).</summary>
        public const int MaximumChainLength = 4;

        public bool Initialized { get; set; }

        public int ChainLength { get; set; }

        /// <summary>stateIndices[0..chainLength]: the source volume's parent up to the chain root.</summary>
        public int[] JointIndexes { get; set; } = [];

        public int SourceVolumeBone { get; set; } = -1;

        public int TargetVolumeBone { get; set; } = -1;

        public bool TargetIsGround { get; set; }

        /// <summary>Previous intermediate-joint positions in pelvis space.</summary>
        public Vector3[] Positions { get; } = new Vector3[MaximumChainLength + 1];

        public float[] JointLengths { get; } = new float[MaximumChainLength];

        public float[] JointLengthFractions { get; } = new float[MaximumChainLength];

        public float TotalLength { get; set; }

        public float Weight { get; set; }

        public float FixupDistanceRms { get; set; }

        public bool Active { get; set; }

        public long LastSolveTimestamp { get; set; }

        /// <summary>
        /// The list <see cref="SecondLifeConstraintSolver.TrySolve"/> hands back; refilled by each successful solve on
        /// this state (failed solves leave it untouched), so a per-tick solve does not allocate.
        /// </summary>
        internal List<(int Index, Quaternion Rotation)> OverrideBuffer { get; } = new(MaximumChainLength + 1);
    }

    /// <summary>A ground target in the avatar-root-relative pose frame, position and surface normal.</summary>
    public readonly record struct SecondLifeGroundTarget(Vector3 Position, Vector3 Normal);

    /// <summary>
    /// Ports LLKeyframeMotion's constraint solver (llkeyframemotion.cpp:826-1210): keyframe joint
    /// lengths and the source/target volume positions, the verlet chain relaxation, the shortest-arc
    /// rotation fixup from the chain root down to the volume, and the ease-in/out weight windows.
    /// Ground targets need a caller-supplied sampler; body targets read the target collision volume
    /// from the same pose.
    /// </summary>
    public static class SecondLifeConstraintSolver
    {
        public const float JointLengthK = 0.7f;              // llkeyframemotion.cpp:54
        public const int MaximumIterations = 20;             // MAX_ITERATIONS
        public const int MinimumIterations = 1;              // MIN_ITERATIONS
        private const int MinimumIterationCount = 2;         // MIN_ITERATION_COUNT
        public const float MinimumAccelerationSquared = 0.0005f * 0.0005f;

        /// <summary>
        /// Resolves the chain and derives the segment lengths from the pose, mirroring
        /// initializeConstraint (llkeyframemotion.cpp:826-865).
        /// </summary>
        public static bool TryInitialize(
            SecondLifeSkeleton skeleton,
            SecondLifeSkeletonPose pose,
            SecondLifeAnimationConstraint constraint,
            IReadOnlyCollection<string> animatedJointNames,
            SecondLifeConstraintRuntime state)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            ArgumentNullException.ThrowIfNull(pose);
            ArgumentNullException.ThrowIfNull(constraint);
            ArgumentNullException.ThrowIfNull(animatedJointNames);
            ArgumentNullException.ThrowIfNull(state);

            state.Initialized = false;
            state.Active = false;
            state.Weight = 0f;
            state.FixupDistanceRms = 0f;
            Array.Clear(state.Positions);
            var chainLength = constraint.ChainLength;
            if (chainLength < 1 || chainLength > SecondLifeConstraintRuntime.MaximumChainLength)
            {
                return false;
            }

            if (SecondLifeConstraintChain.TryResolve(skeleton, constraint.SourceVolume, chainLength, animatedJointNames, out var chain) == false
                || chain is null
                || chain.BoneIndexes.Count != chainLength + 1)
            {
                return false;
            }

            if (SecondLifeConstraintChain.TryFindVolume(skeleton, constraint.SourceVolume, out var sourceBone) == false)
            {
                return false;
            }

            var targetBone = -1;
            if (constraint.IsGroundTarget == false
                && SecondLifeConstraintChain.TryFindVolume(skeleton, constraint.TargetVolume, out targetBone) == false)
            {
                return false;
            }

            var sourcePos = SecondLifeConstraintChain.VolumePosition(pose, sourceBone, constraint.SourceOffset);
            var jointPositions = new Vector3[chainLength + 1];
            for (var index = 0; index <= chainLength; index++)
            {
                jointPositions[index] = pose.WorldPositions[chain.BoneIndexes[index]];
            }

            var total = 0f;
            state.JointLengths[0] = Vector3.Distance(jointPositions[1], sourcePos);
            total += state.JointLengths[0];
            for (var joint = 1; joint < chainLength; joint++)
            {
                state.JointLengths[joint] = Vector3.Distance(jointPositions[joint], jointPositions[joint + 1]);
                total += state.JointLengths[joint];
            }

            var safeTotal = MathF.Max(total, 0.0001f);
            for (var joint = 1; joint < chainLength; joint++)
            {
                state.JointLengthFractions[joint] = state.JointLengths[joint] / safeTotal;
            }

            state.TotalLength = total + Vector3.Distance(sourcePos, jointPositions[0]);
            state.ChainLength = chainLength;
            state.JointIndexes = chain.BoneIndexes.ToArray();
            state.SourceVolumeBone = sourceBone;
            state.TargetVolumeBone = targetBone;
            state.TargetIsGround = constraint.IsGroundTarget;
            state.Initialized = true;
            return true;
        }

        /// <summary>
        /// Applies one constraint for the animation-local time. Returns the chain joints' new local
        /// rotations (including the volume parent's world-orientation restore) for one pose rebuild.
        /// </summary>
        public static bool TrySolve(
            SecondLifeSkeleton skeleton,
            SecondLifeSkeletonPose pose,
            SecondLifeAnimationConstraint constraint,
            SecondLifeConstraintRuntime state,
            float timeSeconds,
            int iterationCount,
            SecondLifeGroundTarget? groundTarget,
            long now,
            out List<(int Index, Quaternion Rotation)> overrides)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            ArgumentNullException.ThrowIfNull(pose);
            ArgumentNullException.ThrowIfNull(constraint);
            ArgumentNullException.ThrowIfNull(state);
            // Valid until the next successful solve on this state; callers consume it immediately.
            overrides = state.OverrideBuffer;
            if (state.Initialized == false)
            {
                return false;
            }

            if (timeSeconds < constraint.EaseInStart)
            {
                return false;
            }

            if (timeSeconds > constraint.EaseOutStop)
            {
                state.Active = false;
                return false;
            }

            if (state.Active == false || timeSeconds < constraint.EaseInStop)
            {
                state.Active = true;
            }

            var chainLength = state.ChainLength;
            var indexes = state.JointIndexes;
            var sourcePos = SecondLifeConstraintChain.VolumePosition(pose, state.SourceVolumeBone, constraint.SourceOffset);
            Vector3 targetPos;
            if (state.TargetIsGround == true)
            {
                if (groundTarget is not { } ground)
                {
                    return false;
                }

                targetPos = ground.Position;
            }
            else
            {
                targetPos = SecondLifeConstraintChain.VolumePosition(pose, state.TargetVolumeBone, constraint.TargetOffset);
            }

            if (constraint.ConstraintType == 1)
            {
                // CONSTRAINT_TYPE_PLANE: keep the target on the plane through the source position.
                Vector3 normal;
                if (state.TargetIsGround == true)
                {
                    normal = groundTarget!.Value.Normal;
                }
                else
                {
                    normal = targetPos - pose.WorldPositions[state.TargetVolumeBone];
                    if (normal.LengthSquared() < 0.00000001f)
                    {
                        normal = -constraint.SourceOffset;
                        var sourceRotation = Quaternion.CreateFromRotationMatrix(pose.WorldRotations[state.SourceVolumeBone]);
                        normal = Vector3.Transform(normal, sourceRotation);
                    }
                }

                normal = NormalizeOrDefault(normal, Vector3.UnitZ);
                targetPos = sourcePos + (normal * Vector3.Dot(targetPos - sourcePos, normal));
            }

            var rootIndex = indexes[chainLength];
            var rootPos = pose.WorldPositions[rootIndex];
            var pelvisIndex = skeleton.IndexOf("mPelvis");
            var pelvisPos = pelvisIndex >= 0 ? pose.WorldPositions[pelvisIndex] : Vector3.Zero;
            var pelvisRotation = pelvisIndex >= 0
                ? Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(pose.WorldRotations[pelvisIndex]))
                : Quaternion.Identity;

            // The reach check changes the constraint weight slowly (0.1/0.3 lerp per solve), and the
            // ease windows scale it on top of that (llkeyframemotion.cpp:1038-1050).
            var reachable = Vector3.DistanceSquared(rootPos, targetPos) * 0.95f <= state.TotalLength * state.TotalLength;
            state.Weight += ((reachable == true ? 1f : 0f) - state.Weight) * (reachable == true ? 0.3f : 0.1f);
            var easeIn = ClampRescale(timeSeconds, constraint.EaseInStart, constraint.EaseInStop, 0f, 1f);
            var easeOut = constraint.EaseOutStop == 0f
                ? 1f
                : ClampRescale(timeSeconds, constraint.EaseOutStart, constraint.EaseOutStop, 1f, 0f);
            var weight = state.Weight * MathF.Min(easeIn, easeOut);
            if (weight <= 0.0001f)
            {
                return false;
            }

            var deltaSeconds = state.LastSolveTimestamp == 0
                ? 1f / 30f
                : (float)Stopwatch.GetElapsedTime(state.LastSolveTimestamp, now).TotalSeconds;
            state.LastSolveTimestamp = now;
            deltaSeconds = Math.Clamp(deltaSeconds, 0.001f, 0.25f);

            // Chains are at most MaximumChainLength (checked at initialization), so the solve scratch lives on
            // the stack instead of four small arrays per constraint per tick.
            Span<Vector3> positions = stackalloc Vector3[SecondLifeConstraintRuntime.MaximumChainLength + 1];
            positions = positions[..(chainLength + 1)];
            Span<Vector3> velocities = stackalloc Vector3[SecondLifeConstraintRuntime.MaximumChainLength];
            velocities = velocities[..chainLength];
            velocities.Clear();
            var sourceToTarget = targetPos - sourcePos;
            positions[0] = Vector3.Lerp(sourcePos, targetPos, weight);
            positions[chainLength] = rootPos;
            for (var joint = 1; joint < chainLength; joint++)
            {
                // The kinematic position follows the animated pose plus a share of the target offset;
                // the smoothed position eases from the stored pelvis-space history.
                var kinematic = pose.WorldPositions[indexes[joint]] + (sourceToTarget * state.JointLengthFractions[joint]);
                var stored = Vector3.Transform(state.Positions[joint], pelvisRotation) + pelvisPos;
                var timeConstant = 1f / ClampRescale(state.FixupDistanceRms, 0f, 0.5f, 0.2f, 8f);
                var interpolant = Math.Clamp(1f - MathF.Pow(2f, -deltaSeconds / timeConstant), 0f, 1f);
                positions[joint] = Vector3.Lerp(stored, kinematic, interpolant);
            }

            var iterations = Math.Clamp(iterationCount, MinimumIterations, MaximumIterations);
            for (var iteration = 0; iteration < iterations; iteration++)
            {
                var finished = 0;
                for (var joint = 1; joint < chainLength; joint++)
                {
                    var acceleration = (positions[joint - 1] - positions[joint])
                        * (Vector3.Distance(positions[joint], positions[joint - 1]) - state.JointLengths[joint - 1])
                        * JointLengthK;
                    acceleration += (positions[joint + 1] - positions[joint])
                        * (Vector3.Distance(positions[joint + 1], positions[joint]) - state.JointLengths[joint])
                        * JointLengthK;
                    if (acceleration.LengthSquared() < MinimumAccelerationSquared)
                    {
                        finished++;
                    }

                    velocities[joint - 1] *= 0.7f;
                    positions[joint] += velocities[joint - 1] + (acceleration * 0.5f);
                    velocities[joint - 1] += acceleration;
                }

                if (iteration >= MinimumIterationCount && finished == chainLength - 1)
                {
                    break;
                }
            }

            // Rotation fixup from the chain root down to the volume, using the parent world rotation
            // updated by the previous (higher) iteration.
            Span<Quaternion> worldRotations = stackalloc Quaternion[SecondLifeConstraintRuntime.MaximumChainLength + 1];
            worldRotations = worldRotations[..(chainLength + 1)];
            Span<Vector3> worldPositions = stackalloc Vector3[SecondLifeConstraintRuntime.MaximumChainLength + 1];
            worldPositions = worldPositions[..(chainLength + 1)];
            for (var joint = 0; joint <= chainLength; joint++)
            {
                worldRotations[joint] = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(pose.WorldRotations[indexes[joint]]));
                worldPositions[joint] = pose.WorldPositions[indexes[joint]];
            }

            var rootParentIndex = skeleton.Bones[rootIndex].ParentIndex;
            var rootParentRotation = rootParentIndex >= 0
                ? Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(pose.WorldRotations[rootParentIndex]))
                : Quaternion.Identity;
            var oldVolumeParentWorld = worldRotations[0];

            overrides.Clear();
            for (var joint = chainLength; joint > 0; joint--)
            {
                var currentIndex = indexes[joint];
                var currentWorld = worldRotations[joint];
                var parentWorld = joint == chainLength ? rootParentRotation : worldRotations[joint + 1];
                if (joint < chainLength)
                {
                    var parentScale = pose.LocalScales[indexes[joint + 1]];
                    var localOffset = new Vector3(
                        pose.LocalPositions[currentIndex].X * parentScale.X,
                        pose.LocalPositions[currentIndex].Y * parentScale.Y,
                        pose.LocalPositions[currentIndex].Z * parentScale.Z);
                    worldPositions[joint] = worldPositions[joint + 1] + Vector3.Transform(localOffset, worldRotations[joint + 1]);
                }

                Vector3 currentAt;
                if (joint == 1)
                {
                    var volumeParent = indexes[0];
                    var volumeParentWorldRotation = Quaternion.Normalize(
                        Quaternion.CreateFromRotationMatrix(pose.LocalRotations[volumeParent]) * worldRotations[1]);
                    var volumeParentScale = pose.LocalScales[indexes[1]];
                    var volumeParentLocal = new Vector3(
                        pose.LocalPositions[volumeParent].X * volumeParentScale.X,
                        pose.LocalPositions[volumeParent].Y * volumeParentScale.Y,
                        pose.LocalPositions[volumeParent].Z * volumeParentScale.Z);
                    var volumeParentWorldPosition = worldPositions[1] + Vector3.Transform(volumeParentLocal, worldRotations[1]);
                    var volumeWorldRotation = Quaternion.Normalize(
                        Quaternion.CreateFromRotationMatrix(pose.LocalRotations[state.SourceVolumeBone]) * volumeParentWorldRotation);
                    var volumeScale = pose.LocalScales[state.SourceVolumeBone];
                    var volumeOffset = new Vector3(
                        constraint.SourceOffset.X * volumeScale.X,
                        constraint.SourceOffset.Y * volumeScale.Y,
                        constraint.SourceOffset.Z * volumeScale.Z);
                    var volumePosition = volumeParentWorldPosition + Vector3.Transform(volumeOffset, volumeWorldRotation);
                    currentAt = volumePosition - worldPositions[1];
                }
                else
                {
                    currentAt = Vector3.Transform(pose.LocalPositions[indexes[joint - 1]], currentWorld);
                }

                var targetAt = positions[joint - 1] - positions[joint];
                var fixup = ShortestArc(currentAt, targetAt);
                // The official writes cur_rot * fixup_rot (row vectors: apply cur, then fixup).
                // System.Numerics Quaternion.Multiply(x, y) applies y first, so the arguments flip.
                var targetWorld = ComposeRow(currentWorld, fixup);
                var targetLocal = ComposeRow(targetWorld, Quaternion.Inverse(parentWorld));
                if (weight < 0.9999f)
                {
                    var animatedLocal = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(pose.LocalRotations[currentIndex]));
                    targetLocal = SecondLifeHeadMotion.Nlerp(animatedLocal, targetLocal, weight);
                }

                overrides.Add((currentIndex, targetLocal));
                worldRotations[joint] = ComposeRow(targetLocal, parentWorld);
            }

            // The volume's parent keeps the world orientation it had before the chain moved.
            var volumeParentRotation = ComposeRow(oldVolumeParentWorld, Quaternion.Inverse(worldRotations[1]));
            if (weight < 0.9999f)
            {
                var animatedLocal = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(pose.LocalRotations[indexes[0]]));
                volumeParentRotation = SecondLifeHeadMotion.Nlerp(animatedLocal, volumeParentRotation, weight);
            }

            overrides.Add((indexes[0], volumeParentRotation));

            // Save the simulated chain in pelvis space and update the smoothing distance.
            state.FixupDistanceRms = 0f;
            var deltaForRms = MathF.Max(0.02f, deltaSeconds);
            for (var joint = 1; joint < chainLength; joint++)
            {
                var newPosition = Vector3.Transform(positions[joint] - pelvisPos, Quaternion.Inverse(pelvisRotation));
                state.FixupDistanceRms += Vector3.DistanceSquared(newPosition, state.Positions[joint]) / deltaForRms;
                state.Positions[joint] = newPosition;
            }

            state.FixupDistanceRms *= 1f / (MathF.Max(state.TotalLength, 0.001f) * Math.Max(1, chainLength - 1));
            state.FixupDistanceRms = MathF.Sqrt(MathF.Max(0f, state.FixupDistanceRms));
            return true;
        }

        /// <summary>LLQuaternion::shortestArc: the rotation that turns <paramref name="from"/> onto <paramref name="to"/>.</summary>
        internal static Quaternion ShortestArc(Vector3 from, Vector3 to)
        {
            from = NormalizeOrDefault(from, Vector3.UnitX);
            to = NormalizeOrDefault(to, Vector3.UnitX);
            var dot = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
            if (dot > 0.99999f)
            {
                return Quaternion.Identity;
            }

            if (dot < -0.99999f)
            {
                var axis = Vector3.Cross(from, MathF.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY);
                return Quaternion.CreateFromAxisAngle(NormalizeOrDefault(axis, Vector3.UnitY), MathF.PI);
            }

            var cross = Vector3.Cross(from, to);
            return Quaternion.Normalize(new Quaternion(cross, 1f + dot));
        }

        private static Vector3 NormalizeOrDefault(Vector3 value, Vector3 fallback)
        {
            var length = value.Length();
            return length > 0.000001f && float.IsFinite(length) ? value / length : fallback;
        }

        /// <summary>
        /// Row-vector quaternion composition, matching LLQuaternion's <c>operator*</c>: the result
        /// applies <paramref name="first"/> and then <paramref name="second"/>. System.Numerics'
        /// <see cref="Quaternion.Multiply"/> takes its operands in the opposite order.
        /// </summary>
        internal static Quaternion ComposeRow(Quaternion first, Quaternion second)
        {
            return Quaternion.Normalize(Quaternion.Multiply(second, first));
        }

        /// <summary>LL clamp_rescale: clamp into the input window, then map linearly to the output window.</summary>
        internal static float ClampRescale(float value, float minIn, float maxIn, float minOut, float maxOut)
        {
            if (MathF.Abs(maxIn - minIn) < 0.000001f)
            {
                return value >= maxIn ? maxOut : minOut;
            }

            var fraction = Math.Clamp((value - minIn) / (maxIn - minIn), 0f, 1f);
            return minOut + ((maxOut - minOut) * fraction);
        }
    }
}
