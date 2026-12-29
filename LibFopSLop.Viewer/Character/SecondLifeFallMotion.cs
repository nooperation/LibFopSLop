using System;
using System.Numerics;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// LLKeyframeFallMotion (llcharacter/llkeyframefallmotion.cpp:60-148), registered for ANIM_AGENT_STANDUP
    /// (llvoavatar.cpp:1268). On activation it captures the rotation from upright to the ground normal under the avatar
    /// (avatar frame, forward kept as close to +X as the slope allows) and the landing speed. Each update multiplies the
    /// pelvis state by a slerp from that tilt back to identity over 50%-75% of the motion, so the avatar rises off a slope
    /// and ends upright. Its ease-in is the preferred pelvis height (never set, so 0) over the downward speed: 0.4 s when
    /// the vertical velocity is exactly zero, otherwise none.
    /// </summary>
    public static class SecondLifeFallMotion
    {
        public static readonly Guid StandupId = new("3da1d753-028a-5446-24f3-9c9b856d9422");

        /// <summary>getEaseInDuration when the avatar had already landed (mVelocityZ == 0).</summary>
        public const float LandedEaseIn = 0.4f;

        /// <summary>LLKeyframeFallMotion::getEaseInDuration with LLCharacter::mPreferredPelvisHeight left at 0.</summary>
        public static float EaseIn(float verticalVelocity) => verticalVelocity == 0f ? LandedEaseIn : 0f;

        /// <summary>onActivate: <c>LLQuaternion(fwd, normal x fwd, normal)</c> with fwd = X projected off the normal.</summary>
        public static Quaternion GroundRotation(Vector3 groundNormal)
        {
            if (groundNormal.LengthSquared() < 1e-12f)
            {
                return Quaternion.Identity;
            }

            var normal = Vector3.Normalize(groundNormal);
            var forward = Vector3.UnitX - normal * Vector3.Dot(normal, Vector3.UnitX);
            if (forward.LengthSquared() < 1e-12f)
            {
                return Quaternion.Identity;
            }

            forward = Vector3.Normalize(forward);
            var left = Vector3.Cross(normal, forward);
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
                forward.X, forward.Y, forward.Z, 0f,
                left.X, left.Y, left.Z, 0f,
                normal.X, normal.Y, normal.Z, 0f,
                0f, 0f, 0f, 1f)));
        }

        /// <summary><c>clamp_rescale(activeTime / duration, 0.5, 0.75, 0, 1)</c>.</summary>
        public static float SlerpAmount(float activeSeconds, float durationSeconds)
        {
            if (durationSeconds <= 0f)
            {
                return 1f;
            }

            return Math.Clamp((activeSeconds / durationSeconds - 0.5f) / 0.25f, 0f, 1f);
        }

        /// <summary>
        /// onUpdate: <c>pelvis * slerp(amount, groundRotation, identity)</c> in LLQuaternion row order (the keyframe
        /// rotation first, then the tilt in the pelvis's parent frame).
        /// </summary>
        public static Quaternion ApplyToPelvis(Quaternion pelvis, Quaternion groundRotation, float amount)
            => SecondLifeConstraintSolver.ComposeRow(pelvis, Quaternion.Slerp(groundRotation, Quaternion.Identity, amount));
    }

    /// <summary>Per-avatar LLKeyframeFallMotion activation state; written on the main thread, read by samplers.</summary>
    public sealed class SecondLifeFallState
    {
        public long StartedTimestamp;
        public Quaternion GroundRotation = Quaternion.Identity;
        public float EaseIn = SecondLifeFallMotion.LandedEaseIn;
    }
}
