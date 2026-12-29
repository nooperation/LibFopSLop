using System.Numerics;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// Smoothed look-at rotations for one avatar, mirroring LLHeadRotMotion's per-frame lerp state
    /// (the previous torso and head rotations and the clock of the last update).
    /// </summary>
    public sealed class SecondLifeHeadMotionState
    {
        /// <summary>Last smoothed head rotation in avatar-root space (mLastHeadRot).</summary>
        public Quaternion HeadRotation { get; set; } = Quaternion.Identity;

        /// <summary>Last smoothed torso rotation in avatar-root space (mTorsoState).</summary>
        public Quaternion TorsoRotation { get; set; } = Quaternion.Identity;

        /// <summary>Timestamp of the last solve, for the half-life interpolants.</summary>
        public long LastTimestamp { get; set; }
    }

    /// <summary>The torso/neck/head local rotations LLHeadRotMotion would apply for one look-at target.</summary>
    public readonly record struct SecondLifeHeadMotionResult(
        int TorsoIndex,
        int NeckIndex,
        int HeadIndex,
        Quaternion TorsoRotation,
        Quaternion NeckRotation,
        Quaternion HeadRotation);

    /// <summary>
    /// Ports the head half of the official look-at behavior, LLHeadRotMotion (llheadrotmotion.cpp):
    /// build the rotation that turns the head toward the look point, clamp it to the 72-degree
    /// constraint, apply a 35 percent torso share, smooth both with the 0.15 s / 0.27 s half-lives,
    /// and split the remaining rotation evenly between the neck and head after removing the chest's
    /// animated orientation. Eye motion is not modeled.
    /// </summary>
    public static class SecondLifeHeadMotion
    {
        public const float TorsoLag = 0.35f;                     // TORSO_LAG
        public const float NeckLag = 0.5f;                       // NECK_LAG
        public const float HeadLookAtHalfLifeSeconds = 0.15f;    // HEAD_LOOKAT_LAG_HALF_LIFE
        public const float TorsoLookAtHalfLifeSeconds = 0.27f;   // TORSO_LOOKAT_LAG_HALF_LIFE
        public const float HeadRotationConstraintRadians = MathF.PI * 0.5f * 0.8f;
        public const float MinimumHeadLookAtDistance = 0.3f;     // MIN_HEAD_LOOKAT_DISTANCE

        /// <summary>
        /// Solves the head motion for a look direction in avatar-root-local metres (the target minus
        /// the head, rotated into the avatar's frame). A direction shorter than
        /// <see cref="MinimumHeadLookAtDistance"/> follows the pelvis orientation, exactly like the
        /// official no-target branch.
        /// </summary>
        public static bool TrySolve(
            SecondLifeSkeleton skeleton,
            SecondLifeSkeletonPose pose,
            Vector3 lookAtDirectionAvatarLocal,
            float deltaSeconds,
            SecondLifeHeadMotionState state,
            out SecondLifeHeadMotionResult result)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            ArgumentNullException.ThrowIfNull(pose);
            ArgumentNullException.ThrowIfNull(state);
            result = default;

            var torsoIndex = skeleton.IndexOf("mTorso");
            var neckIndex = skeleton.IndexOf("mNeck");
            var headIndex = skeleton.IndexOf("mHead");
            var pelvisIndex = skeleton.IndexOf("mPelvis");
            if (torsoIndex < 0 || neckIndex < 0 || headIndex < 0 || pelvisIndex < 0)
            {
                return false;
            }

            var neckParentIndex = skeleton.Bones[neckIndex].ParentIndex;
            if (neckParentIndex < 0)
            {
                return false;
            }

            var distance = lookAtDirectionAvatarLocal.Length();
            Quaternion targetRotation;
            if (float.IsFinite(distance) == false || distance < MinimumHeadLookAtDistance)
            {
                // No target (or an extremely close one): face along the pelvis, like
                // LLHeadRotMotion::onUpdate's currentRootRotWorld / mPelvisJoint branch.
                targetRotation = Quaternion.CreateFromRotationMatrix(pose.WorldRotations[pelvisIndex]);
            }
            else
            {
                var headLookAt = lookAtDirectionAvatarLocal / distance;
                var rootUp = Vector3.UnitZ;
                var left = Vector3.Cross(rootUp, headLookAt);
                if (left.LengthSquared() < 0.15f)
                {
                    // Looking straight up or down: blend toward the avatar's forward axis so the
                    // basis has a stable left vector (llheadrotmotion.cpp:209-219).
                    var rootAt = Vector3.Normalize(new Vector3(1f, 0f, 0f));
                    headLookAt = Vector3.Normalize(Vector3.Lerp(headLookAt, rootAt, 0.4f));
                    left = Vector3.Cross(rootUp, headLookAt);
                }

                var up = Vector3.Cross(headLookAt, left);
                // Row-vector basis: the head's local +X (forward) maps to headLookAt.
                var basis = new Matrix4x4(
                    headLookAt.X, headLookAt.Y, headLookAt.Z, 0f,
                    left.X, left.Y, left.Z, 0f,
                    up.X, up.Y, up.Z, 0f,
                    0f, 0f, 0f, 1f);
                targetRotation = Quaternion.CreateFromRotationMatrix(basis);
            }

            targetRotation = Constrain(targetRotation, HeadRotationConstraintRadians);
            var headAmount = SecondLifeEditingMotion.SmoothingInterpolant(HeadLookAtHalfLifeSeconds, deltaSeconds);
            var torsoAmount = SecondLifeEditingMotion.SmoothingInterpolant(TorsoLookAtHalfLifeSeconds, deltaSeconds);

            var torsoTarget = Nlerp(Quaternion.Identity, targetRotation, TorsoLag);
            var torsoRotation = Nlerp(state.TorsoRotation, torsoTarget, torsoAmount);
            var headRotation = Nlerp(state.HeadRotation, targetRotation, headAmount);

            // Strip the neck parent's orientation (mChest) so the neck/head split reconstructs the
            // target rotation (llheadrotmotion.cpp:246-252). The torso override moves the chest, so
            // build the chest's world with the new torso rotation instead of the base pose's; the
            // official reads the previous frame's world, which converges to the same value.
            var torsoParentIndex = skeleton.Bones[torsoIndex].ParentIndex;
            var torsoParentWorld = torsoParentIndex >= 0 ? pose.WorldRotations[torsoParentIndex] : Matrix4x4.Identity;
            var torsoWorld = Matrix4x4.CreateFromQuaternion(torsoRotation) * torsoParentWorld;
            var chestWorld = pose.LocalRotations[neckParentIndex] * torsoWorld;
            var neckParentRotation = Quaternion.CreateFromRotationMatrix(chestWorld);
            var stripped = Quaternion.Normalize(headRotation * Quaternion.Inverse(neckParentRotation));
            var neckRotation = Nlerp(Quaternion.Identity, stripped, NeckLag);
            var headRotationLocal = Nlerp(Quaternion.Identity, stripped, 1f - NeckLag);

            state.TorsoRotation = torsoRotation;
            state.HeadRotation = headRotation;
            result = new SecondLifeHeadMotionResult(
                torsoIndex,
                neckIndex,
                headIndex,
                torsoRotation,
                neckRotation,
                headRotationLocal);
            return true;
        }

        /// <summary>LLQuaternion::constrain: clamp the rotation angle, keeping the axis.</summary>
        internal static Quaternion Constrain(Quaternion rotation, float maximumAngleRadians)
        {
            if (float.IsFinite(rotation.LengthSquared()) == false || rotation.LengthSquared() < 1e-12f)
            {
                return Quaternion.Identity;
            }

            if (rotation.W < 0f)
            {
                rotation = Quaternion.Negate(rotation);
            }

            var angle = 2f * MathF.Acos(Math.Clamp(rotation.W, -1f, 1f));
            if (angle <= maximumAngleRadians)
            {
                return rotation;
            }

            var axis = new Vector3(rotation.X, rotation.Y, rotation.Z);
            var length = axis.Length();
            return length < 1e-6f
                ? Quaternion.Identity
                : Quaternion.CreateFromAxisAngle(axis / length, maximumAngleRadians);
        }

        /// <summary>Normalized lerp with the shortest-arc hemisphere correction.</summary>
        internal static Quaternion Nlerp(Quaternion from, Quaternion to, float amount)
        {
            if (Quaternion.Dot(from, to) < 0f)
            {
                to = Quaternion.Negate(to);
            }

            var value = new Quaternion(
                from.X + ((to.X - from.X) * amount),
                from.Y + ((to.Y - from.Y) * amount),
                from.Z + ((to.Z - from.Z) * amount),
                from.W + ((to.W - from.W) * amount));
            var length = value.Length();
            return length < 1e-8f ? Quaternion.Identity : Quaternion.Normalize(value);
        }
    }
}
