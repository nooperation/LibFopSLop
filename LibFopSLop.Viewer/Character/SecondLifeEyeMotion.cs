using System.Numerics;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// Per-avatar LLEyeMotion state: the shared jitter timer and the random jitter/look-away
    /// angles (llheadrotmotion.cpp:464-492).
    /// </summary>
    public sealed class SecondLifeEyeMotionState
    {
        public float Timer { get; set; }

        public float JitterTime { get; set; }

        public float LookAwayTime { get; set; }

        public float JitterYaw { get; set; }

        public float JitterPitch { get; set; }

        public float LookAwayYaw { get; set; }

        public float LookAwayPitch { get; set; }

        public ulong RandomState { get; set; }
    }

    /// <summary>The four eyeball joint rotations for one avatar's eye motion.</summary>
    public readonly record struct SecondLifeEyeMotionResult(
        int LeftEyeIndex,
        int RightEyeIndex,
        int AltLeftEyeIndex,
        int AltRightEyeIndex,
        Quaternion LeftEyeRotation,
        Quaternion RightEyeRotation,
        Quaternion AltLeftEyeRotation,
        Quaternion AltRightEyeRotation);

    /// <summary>
    /// Ports LLEyeMotion (llheadrotmotion.cpp:373-541): point the eyeball joints at the look-at
    /// target, strip roll, apply the 27-degree limit and the interocular vergence, then add the
    /// periodic jitter and look-away motion. Blinks stay on the existing Blink_Left/Right morph
    /// path.
    /// </summary>
    public static class SecondLifeEyeMotion
    {
        public const float EyeJitterMinTime = 0.3f;
        public const float EyeJitterMaxTime = 2.5f;
        public const float EyeJitterMaxYaw = 0.08f;
        public const float EyeJitterMaxPitch = 0.015f;
        public const float EyeLookAwayMinTime = 5f;
        public const float EyeLookAwayMaxTime = 15f;
        public const float EyeLookBackMinTime = 1f;
        public const float EyeLookBackMaxTime = 5f;
        public const float EyeLookAwayMaxYaw = 0.15f;
        public const float EyeLookAwayMaxPitch = 0.12f;
        public const float EyeRotationLimitRadians = MathF.PI * 0.5f * 0.3f;
        public const float VergenceFovealOffsetRadians = 4f * (MathF.PI / 180f);

        /// <summary>
        /// Solves the eye rotations for a look direction in avatar-root-local metres (the same
        /// direction the head motion consumes). <paramref name="headWorldRotation"/> must be the
        /// head's root-relative orientation *after* the look-at head override, because the eye
        /// rotation is expressed in head-local space. A zero direction looks straight ahead with
        /// only the jitter/look-away motion, like LLEyeMotion's no-target branch.
        /// </summary>
        public static bool TrySolve(
            SecondLifeSkeleton skeleton,
            SecondLifeSkeletonPose pose,
            Vector3 lookAtDirectionAvatarLocal,
            Quaternion headWorldRotation,
            float deltaSeconds,
            SecondLifeEyeMotionState state,
            out SecondLifeEyeMotionResult result)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            ArgumentNullException.ThrowIfNull(pose);
            ArgumentNullException.ThrowIfNull(state);
            result = default;

            var leftEyeIndex = skeleton.IndexOf("mEyeLeft");
            var rightEyeIndex = skeleton.IndexOf("mEyeRight");
            var altLeftEyeIndex = skeleton.IndexOf("mFaceEyeAltLeft");
            var altRightEyeIndex = skeleton.IndexOf("mFaceEyeAltRight");
            if (leftEyeIndex < 0 || rightEyeIndex < 0
                || altLeftEyeIndex < 0 || altRightEyeIndex < 0)
            {
                return false;
            }

            var randomState = state.RandomState;
            UpdateTimers(state, deltaSeconds, ref randomState);
            state.RandomState = randomState;

            var distance = lookAtDirectionAvatarLocal.Length();
            var hasTarget = float.IsFinite(distance) && distance > 0.0001f;
            Quaternion targetRotation;
            float vergence;
            if (hasTarget == true)
            {
                var direction = lookAtDirectionAvatarLocal / distance;
                // The eye rotation is in head-local coordinates (LLQuaternion target_eye_rot *=
                // ~mHeadJoint->getWorldRotation()).
                var headLocal = Vector3.Transform(direction, Quaternion.Inverse(headWorldRotation));
                var yaw = MathF.Atan2(headLocal.Y, headLocal.X);
                // Roll is dropped: only the pitch (Y) and yaw (Z) parts survive.
                var pitch = MathF.Asin(Math.Clamp(-headLocal.Z, -1f, 1f));
                targetRotation = Quaternion.CreateFromRotationMatrix(
                    SecondLifeSkeleton.CreateRotation(new Vector3(0f, pitch * (180f / MathF.PI), yaw * (180f / MathF.PI))));
                targetRotation = SecondLifeHeadMotion.Constrain(targetRotation, EyeRotationLimitRadians);
                var leftEyePosition = pose.WorldPositions[leftEyeIndex];
                var rightEyePosition = pose.WorldPositions[rightEyeIndex];
                var interocular = Vector3.Distance(leftEyePosition, rightEyePosition);
                vergence = Math.Clamp(-MathF.Atan2(interocular * 0.5f, distance), -MathF.PI * 0.5f, 0f);
            }
            else
            {
                targetRotation = Quaternion.Identity;
                vergence = 0f;
            }

            vergence += VergenceFovealOffsetRadians;

            // Jitter and look-away are suppressed when the target is very close (the eyes converge).
            var jitter = vergence > -0.05f
                ? Quaternion.CreateFromRotationMatrix(SecondLifeSkeleton.CreateRotation(
                    new Vector3(0f,
                        (state.JitterPitch + state.LookAwayPitch) * (180f / MathF.PI),
                        (state.JitterYaw + state.LookAwayYaw) * (180f / MathF.PI))))
                : Quaternion.Identity;

            var vergenceQuaternion = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, vergence);
            // LLEyeMotion composes verge * jitter * target (row vectors: target first, then
            // jitter, then vergence); SecondLifeConstraintSolver.ComposeRow keeps that order.
            var targetAndJitter = SecondLifeConstraintSolver.ComposeRow(targetRotation, jitter);
            var leftEyeRotation = SecondLifeConstraintSolver.ComposeRow(targetAndJitter, vergenceQuaternion);
            var rightEyeRotation = SecondLifeConstraintSolver.ComposeRow(
                targetAndJitter,
                Quaternion.Conjugate(vergenceQuaternion));

            // The alternate (face-mesh) eyes use their own interocular distance; the target and
            // jitter are shared (adjustEyeTarget is called once per pair).
            var altInterocular = Vector3.Distance(pose.WorldPositions[altLeftEyeIndex], pose.WorldPositions[altRightEyeIndex]);
            var altVergence = hasTarget == false
                ? VergenceFovealOffsetRadians
                : Math.Clamp(-MathF.Atan2(altInterocular * 0.5f, distance), -MathF.PI * 0.5f, 0f) + VergenceFovealOffsetRadians;
            var altVergenceQuaternion = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, altVergence);
            var altLeftEyeRotation = SecondLifeConstraintSolver.ComposeRow(
                targetAndJitter,
                altVergenceQuaternion);
            var altRightEyeRotation = SecondLifeConstraintSolver.ComposeRow(
                targetAndJitter,
                Quaternion.Conjugate(altVergenceQuaternion));

            result = new SecondLifeEyeMotionResult(
                leftEyeIndex,
                rightEyeIndex,
                altLeftEyeIndex,
                altRightEyeIndex,
                leftEyeRotation,
                rightEyeRotation,
                altLeftEyeRotation,
                altRightEyeRotation);
            return true;
        }

        private static void UpdateTimers(SecondLifeEyeMotionState state, float deltaSeconds, ref ulong randomState)
        {
            if (float.IsFinite(deltaSeconds) == false || deltaSeconds < 0f)
            {
                deltaSeconds = 0f;
            }

            state.Timer += MathF.Min(deltaSeconds, 0.25f);
            if (state.Timer > state.JitterTime)
            {
                state.JitterTime = NextRange(ref randomState, EyeJitterMinTime, EyeJitterMaxTime);
                state.JitterYaw = NextSigned(ref randomState) * EyeJitterMaxYaw;
                state.JitterPitch = NextSigned(ref randomState) * EyeJitterMaxPitch;
                // The look-away countdown shares the jitter timer, so it loses the elapsed slice.
                state.LookAwayTime -= MathF.Max(0f, state.Timer);
                state.Timer = 0f;
            }
            else if (state.Timer > state.LookAwayTime)
            {
                if (state.LookAwayYaw == 0f && state.LookAwayPitch == 0f)
                {
                    state.LookAwayYaw = NextSigned(ref randomState) * EyeLookAwayMaxYaw;
                    state.LookAwayPitch = NextSigned(ref randomState) * EyeLookAwayMaxPitch;
                    state.LookAwayTime = NextRange(ref randomState, EyeLookBackMinTime, EyeLookBackMaxTime);
                }
                else
                {
                    state.LookAwayYaw = 0f;
                    state.LookAwayPitch = 0f;
                    state.LookAwayTime = NextRange(ref randomState, EyeLookAwayMinTime, EyeLookAwayMaxTime);
                }
            }
        }

        private static float NextSigned(ref ulong randomState)
        {
            return (NextFloat(ref randomState) * 2f) - 1f;
        }

        private static float NextRange(ref ulong randomState, float minimum, float maximum)
        {
            return minimum + (NextFloat(ref randomState) * (maximum - minimum));
        }

        private static float NextFloat(ref ulong randomState)
        {
            // xorshift64*: deterministic per avatar, no shared Random instance.
            var value = randomState == 0 ? 0x2545F4914F6CDD1DUL : randomState;
            value ^= value >> 12;
            value ^= value << 25;
            value ^= value >> 27;
            randomState = value;
            return (value * 2685821657736338717UL >> 40) / (float)(1 << 24);
        }
    }
}
