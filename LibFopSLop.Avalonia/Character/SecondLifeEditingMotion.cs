using System.Numerics;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// The local joint rotations LLEditingMotion would apply for one point-at target: the left shoulder
    /// and elbow aim the arm, and the wrist is reset to its rest orientation (LLEditingMotion::onUpdate
    /// sets the wrist state to LLQuaternion::DEFAULT).
    /// </summary>
    public readonly record struct SecondLifePointAtPose(
        int ShoulderIndex,
        int ElbowIndex,
        int WristIndex,
        Quaternion ShoulderRotation,
        Quaternion ElbowRotation,
        Quaternion WristRotation);

    /// <summary>
    /// Port of the pose half of LLEditingMotion (llcharacter/lleditingmotion.cpp): a two-bone IK solve of
    /// the left shoulder -> elbow -> wrist chain toward the point-at target, plus its edit-plane
    /// reflection for targets behind the avatar. The receiver starts this motion whenever an
    /// LL_HUD_EFFECT_POINTAT row targets an object (llhudeffectpointat.cpp), which is how other viewers
    /// show a resident pointing at their selection. The solver returns replacement local rotations for
    /// the three arm joints; feed them into the avatar's animation sample and re-pose.
    /// </summary>
    public static class SecondLifeEditingMotion
    {
        public const string ShoulderJoint = "mShoulderLeft";
        public const string ElbowJoint = "mElbowLeft";
        public const string WristJoint = "mWristLeft";
        public const string TorsoJoint = "mTorso";

        /// <summary>LLEditingMotion's mWristOffset (0, 0.2, 0) and the hand's rough length along the forearm.</summary>
        private const float WristToHandLength = 0.15f;

        /// <summary>The official pole vector (-1, 1, 0) in the shoulder parent's frame.</summary>
        private static readonly Vector3 PoleVector = new(-1f, 1f, 0f);

        /// <summary>The editing plane normal before the torso rotation: (1/sqrt(2), 1/sqrt(2), 0).</summary>
        private static readonly Vector3 EditPlaneNormal = new(0.70710678f, 0.70710678f, 0f);

        /// <summary>
        /// Solves the arm rotations for <paramref name="targetLocal"/>, a point in the avatar's local
        /// frame (the space of <see cref="SecondLifeSkeletonPose.WorldPositions"/>, before the avatar's
        /// scene transform). Returns false when the skeleton lacks the left arm chain or the target is
        /// unusable.
        /// </summary>
        public static bool TrySolvePointAt(
            SecondLifeSkeleton skeleton,
            SecondLifeSkeletonPose pose,
            Vector3 targetLocal,
            out SecondLifePointAtPose result)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            ArgumentNullException.ThrowIfNull(pose);
            result = default;

            var shoulderIndex = skeleton.IndexOf(ShoulderJoint);
            var elbowIndex = skeleton.IndexOf(ElbowJoint);
            var wristIndex = skeleton.IndexOf(WristJoint);
            if (shoulderIndex < 0 || elbowIndex < 0 || wristIndex < 0)
            {
                return false;
            }

            var shoulderParent = skeleton.Bones[shoulderIndex].ParentIndex;
            if (shoulderParent < 0)
            {
                return false;
            }

            var a = pose.WorldPositions[shoulderIndex];
            var b = pose.WorldPositions[elbowIndex];
            // The official chain's end joint sits mWristOffset beyond the wrist, so the hand reaches the
            // point instead of stopping at the wrist.
            var bc = pose.WorldPositions[wristIndex] - b;
            var bcLength = bc.Length();
            if (bcLength < 0.0001f)
            {
                return false;
            }

            var c = pose.WorldPositions[wristIndex] + bc / bcLength * WristToHandLength;
            var ab = b - a;
            var l1 = ab.Length();
            var l2 = (c - b).Length();
            if (l1 < 0.0001f || l2 < 0.0001f)
            {
                return false;
            }

            var toTarget = targetLocal - a;
            var distance = toTarget.Length();
            if (float.IsFinite(distance) == false || distance < 0.0001f)
            {
                return false;
            }

            var direction = toTarget / distance;

            // LLEditingMotion::onUpdate: a target behind the avatar's edit plane is reflected across it
            // and lifted by up to five metres, so the arm does not try to bend through the torso.
            var torsoIndex = skeleton.IndexOf(TorsoJoint);
            if (torsoIndex >= 0)
            {
                var normal = Rotate(EditPlaneNormal, pose.WorldRotations[torsoIndex]);
                if (normal.LengthSquared() > 0.0001f)
                {
                    normal = Vector3.Normalize(normal);
                    var dot = Vector3.Dot(normal, direction);
                    if (dot < 0f)
                    {
                        direction += normal * (dot * 2f);
                        direction.Z += Math.Clamp(-dot * 5f, 0f, 5f);
                        if (direction.LengthSquared() < 0.0000001f)
                        {
                            return false;
                        }

                        direction = Vector3.Normalize(direction);
                    }
                }
            }

            // Keep the target inside the chain's reach; the wrist lands on the ray at the clamped distance.
            distance = Math.Clamp(distance, Math.Abs(l1 - l2) + 0.001f, l1 + l2 - 0.001f);
            var goal = a + direction * distance;

            // Law of cosines: the angle between A->B and A->G that puts the wrist on the goal.
            var cosAlpha = (l1 * l1 + distance * distance - l2 * l2) / (2f * l1 * distance);
            var alpha = MathF.Acos(Math.Clamp(cosAlpha, -1f, 1f));

            // The pole vector picks which side the elbow bends toward. LLJointSolverRP3 rotates it by the
            // shoulder's parent world matrix; the perpendicular component of that direction defines the
            // bend plane.
            var pole = Rotate(PoleVector, pose.WorldRotations[shoulderParent]);
            var perpendicular = pole - direction * Vector3.Dot(pole, direction);
            if (perpendicular.LengthSquared() < 0.000001f)
            {
                perpendicular = Vector3.Cross(direction, Vector3.UnitZ);
                if (perpendicular.LengthSquared() < 0.000001f)
                {
                    perpendicular = Vector3.Cross(direction, Vector3.UnitY);
                }
            }

            perpendicular = Vector3.Normalize(perpendicular);
            var elbowDirection = direction * MathF.Cos(alpha) + perpendicular * MathF.Sin(alpha);
            var elbowPosition = a + elbowDirection * l1;
            var forearm = goal - elbowPosition;
            if (forearm.LengthSquared() < 0.0000001f)
            {
                return false;
            }

            forearm = Vector3.Normalize(forearm);

            // Rotate the shoulder so its elbow points along the solved direction, then the elbow so the
            // hand reaches the goal. The rotations are right-multiplied in CreatePose's row-vector
            // convention: world' = world * rotation.
            var abDirection = Vector3.Normalize(ab);
            var rotateShoulder = FromToRotation(abDirection, elbowDirection);
            var shoulderWorld = pose.WorldRotations[shoulderIndex] * Matrix4x4.CreateFromQuaternion(rotateShoulder);
            var rotatedForearm = Vector3.Transform(Vector3.Normalize(bc), rotateShoulder);
            var rotateElbow = FromToRotation(rotatedForearm, forearm);
            var elbowWorld = pose.WorldRotations[elbowIndex]
                * Matrix4x4.CreateFromQuaternion(rotateShoulder)
                * Matrix4x4.CreateFromQuaternion(rotateElbow);

            var shoulderLocal = shoulderWorld * Matrix4x4.Transpose(pose.WorldRotations[shoulderParent]);
            var elbowLocal = elbowWorld * Matrix4x4.Transpose(shoulderWorld);
            var shoulderRotation = ToQuaternion(shoulderLocal);
            var elbowRotation = ToQuaternion(elbowLocal);
            if (shoulderRotation is null || elbowRotation is null)
            {
                return false;
            }

            result = new SecondLifePointAtPose(
                shoulderIndex,
                elbowIndex,
                wristIndex,
                shoulderRotation.Value,
                elbowRotation.Value,
                Quaternion.Identity);
            return true;
        }

        /// <summary>
        /// LLSmoothInterpolation::getInterpolant (llcommon/llcriticaldamp.cpp): the fraction of the
        /// distance to move toward the goal in <paramref name="deltaSeconds"/>, given the half-life
        /// LLEditingMotion uses for its target (TARGET_LAG_HALF_LIFE, 0.1 s).
        /// </summary>
        public static float SmoothingInterpolant(float halfLifeSeconds, float deltaSeconds)
        {
            if (halfLifeSeconds <= 0f)
            {
                return 1f;
            }

            if (float.IsFinite(deltaSeconds) == false || deltaSeconds <= 0f)
            {
                return 0f;
            }

            return Math.Clamp(1f - MathF.Pow(2f, -deltaSeconds / halfLifeSeconds), 0f, 1f);
        }

        /// <summary>
        /// LLMotionController's cubic step curve, used for LLEditingMotion's 0.5 s ease-out when the
        /// point-at hint disappears (EDITING_EASEOUT_DURATION).
        /// </summary>
        public static float CubicStep(float value)
        {
            value = Math.Clamp(value, 0f, 1f);
            return value * value * (3f - 2f * value);
        }

        private static Vector3 Rotate(Vector3 vector, Matrix4x4 rotation)
        {
            return Vector3.Transform(vector, rotation);
        }

        private static Quaternion? ToQuaternion(Matrix4x4 rotation)
        {
            var quaternion = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(rotation));
            return float.IsFinite(quaternion.X)
                && float.IsFinite(quaternion.Y)
                && float.IsFinite(quaternion.Z)
                && float.IsFinite(quaternion.W)
                ? quaternion
                : null;
        }

        /// <summary>The shortest rotation that maps <paramref name="from"/> onto <paramref name="to"/>.</summary>
        public static Quaternion FromToRotation(Vector3 from, Vector3 to)
        {
            if (from.LengthSquared() < 0.0000001f || to.LengthSquared() < 0.0000001f)
            {
                return Quaternion.Identity;
            }

            from = Vector3.Normalize(from);
            to = Vector3.Normalize(to);
            var dot = Vector3.Dot(from, to);
            if (dot > 0.999999f)
            {
                return Quaternion.Identity;
            }

            if (dot < -0.999999f)
            {
                var axis = Vector3.Cross(from, Vector3.UnitX);
                if (axis.LengthSquared() < 0.000001f)
                {
                    axis = Vector3.Cross(from, Vector3.UnitY);
                }

                return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
            }

            var cross = Vector3.Cross(from, to);
            return Quaternion.Normalize(new Quaternion(cross, 1f + dot));
        }
    }
}
