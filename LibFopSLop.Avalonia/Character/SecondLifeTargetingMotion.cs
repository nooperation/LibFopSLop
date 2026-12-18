using System;
using System.Numerics;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// LLTargetingMotion (llcharacter/lltargetingmotion.cpp:100-160, lltargetingmotion.h:37-86): while a gun-aim animation
    /// plays, an additive HIGH-priority torso rotation turns the body so the right wrist's aim axis follows the look-at
    /// target ("LookAtPoint", the head-to-target vector). The servo blends from its previous rotation toward the
    /// correction measured on the current pose with a 0.25 s half-life and keeps the torso within 72 degrees.
    /// All vectors and rotations here are in the avatar's local frame (Z up), like the pose.
    /// </summary>
    public static class SecondLifeTargetingMotion
    {
        public const float TorsoTargetHalfLife = 0.25f;
        public const float MinimumPixelArea = 1000f;
        public const float MaximumTorsoAngle = MathF.PI / 2f * 0.8f;

        /// <summary>One LLTargetingMotion::onUpdate; returns the new additive torso rotation.</summary>
        public static Quaternion Update(
            Quaternion previous,
            Vector3 lookAtPoint,
            Quaternion torsoWorld,
            Quaternion rightWristWorld,
            Quaternion torsoLocal,
            float deltaSeconds)
        {
            if (lookAtPoint.LengthSquared() < 1e-12f || float.IsFinite(lookAtPoint.LengthSquared()) == false)
            {
                return previous;
            }

            var aim = AimRotation(Vector3.Normalize(lookAtPoint));
            var handAt = Vector3.Transform(-Vector3.UnitY, rightWristWorld);
            var hand = AimRotation(handAt);

            // (cur_torso * ~right_hand) * target_aim * ~cur_torso, in LLQuaternion row order.
            var ideal = SecondLifeConstraintSolver.ComposeRow(
                SecondLifeConstraintSolver.ComposeRow(
                    SecondLifeConstraintSolver.ComposeRow(torsoWorld, Quaternion.Conjugate(hand)),
                    aim),
                Quaternion.Conjugate(torsoWorld));
            var blended = Quaternion.Normalize(Quaternion.Lerp(
                previous,
                ideal,
                SecondLifeWalkAdjust.Interpolant(TorsoTargetHalfLife, Math.Clamp(deltaSeconds, 0f, SecondLifeWalkAdjust.MaxTimeDelta))));
            var total = SecondLifeHeadMotion.Constrain(SecondLifeConstraintSolver.ComposeRow(blended, torsoLocal), MaximumTorsoAngle);
            var result = SecondLifeConstraintSolver.ComposeRow(total, Quaternion.Conjugate(torsoLocal));
            return float.IsFinite(result.W) ? result : previous;
        }

        /// <summary>
        /// <c>LLQuaternion(at, left, up)</c> with <c>left = Z x at</c>, <c>up = at x left</c>: the rotation taking +X to the
        /// aim direction while keeping its up toward the sky.
        /// </summary>
        public static Quaternion AimRotation(Vector3 at)
        {
            var left = Vector3.Cross(Vector3.UnitZ, at);
            if (left.LengthSquared() < 1e-12f)
            {
                return Quaternion.Identity;
            }

            left = Vector3.Normalize(left);
            var up = Vector3.Normalize(Vector3.Cross(at, left));
            var forward = Vector3.Normalize(at);
            var basis = new Matrix4x4(
                forward.X, forward.Y, forward.Z, 0f,
                left.X, left.Y, left.Z, 0f,
                up.X, up.Y, up.Z, 0f,
                0f, 0f, 0f, 1f);
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(basis));
        }
    }

    /// <summary>Per-avatar LLTargetingMotion state (present only while a gun-aim animation is signalled).</summary>
    public sealed class SecondLifeTargetingState
    {
        public Quaternion Rotation = Quaternion.Identity;
        public long LastTimestamp;
    }
}
