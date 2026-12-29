using System;
using System.Collections.Generic;
using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// The two always-on procedural idle motions of LLVOAvatar (llvoavatar.cpp:169-175, 277-480):
    /// <list type="bullet">
    /// <item><c>LLBodyNoiseMotion</c>: HIGH priority, ADDITIVE torso sway of up to about 1 degree from Perlin noise. It
    /// runs on every avatar (processAnimationStateChanges, llvoavatar.cpp:6198-6213) unless a gun-aim animation is
    /// signalled.</item>
    /// <item><c>LLBreatheMotionRot</c>: MEDIUM priority, NORMAL blend chest rotation about Y of
    /// <c>0.05 * sin(t)</c> rad. Only the self avatar starts it (camera reset, llagentcamera.cpp:2417/2460), and
    /// mouselook stops it (llagentcamera.cpp:2326).</item>
    /// </list>
    /// Both need 10,000 px of avatar pixel area (getMinPixelArea).
    /// </summary>
    public static class SecondLifeIdleMotions
    {
        public const float MinimumPixelArea = 10000f;
        public const int MediumPriority = 1;
        public const int HighPriority = 2;
        public const float TorsoNoiseAmountDegrees = 1f;
        public const float TorsoNoiseSpeed = 0.2f;
        public const float BreatheStrength = 0.05f;

        /// <summary>noise.h noise2 repeats every 256 lattice units: 1280 s of body-noise time.</summary>
        public const double NoisePeriodSeconds = 256.0 / TorsoNoiseSpeed;

        private static readonly HashSet<Guid> s_gunAimAnimations =
        [
            new("ea633413-8006-180a-c3ba-96dd1d756720"), // aim_r_rifle
            new("3147d815-6338-b932-f011-16b56d9ac18b"), // aim_r_handgun
            new("b5b4a67d-0aee-30d2-72cd-77b333e932ef"), // aim_r_bazooka
            new("46bb4359-de38-4ed8-6a22-f1f52fe8f506"), // aim_l_bow
        ];

        /// <summary>AGENT_GUN_AIM_ANIMS (llanimationstates.cpp:182): any of them stops body noise.</summary>
        public static bool IsGunAim(Guid id) => s_gunAimAnimations.Contains(id);

        /// <summary>LLBodyNoiseMotion::onUpdate: <c>setQuat(rx, ry, 0)</c> from two noise2 lines through the time axis.</summary>
        public static Quaternion BodyNoise(double seconds)
        {
            var time = (float)(seconds % NoisePeriodSeconds) * TorsoNoiseSpeed;
            const float Scale = TorsoNoiseAmountDegrees * MathF.PI / 180f / 0.42f;
            var rx = Scale * SecondLifeTerrainNoise.Noise2(time, 0f);
            var ry = Scale * SecondLifeTerrainNoise.Noise2(0f, time);
            return FromEuler(rx, ry, 0f);
        }

        /// <summary>LLBreatheMotionRot::onUpdate: <c>LLQuaternion(0.05 * sin(t), Y)</c>.</summary>
        public static Quaternion Breathe(double seconds)
            => Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)(Math.Sin(seconds) * BreatheStrength));

        /// <summary>LLQuaternion::setQuat(roll, pitch, yaw) (llquaternion.cpp:295-311).</summary>
        public static Quaternion FromEuler(float roll, float pitch, float yaw)
        {
            var (sinX, cosX) = MathF.SinCos(roll * 0.5f);
            var (sinY, cosY) = MathF.SinCos(pitch * 0.5f);
            var (sinZ, cosZ) = MathF.SinCos(yaw * 0.5f);
            return new Quaternion(
                sinX * cosY * cosZ + cosX * sinY * sinZ,
                cosX * sinY * cosZ - sinX * cosY * sinZ,
                cosX * cosY * sinZ + sinX * sinY * cosZ,
                cosX * cosY * cosZ - sinX * sinY * sinZ);
        }

        /// <summary>
        /// LLJointStateBlender's additive rotation (llpose.cpp:303-309, 384): the additive state gets the weight the
        /// normal states sorted ahead of it left over, <c>added = nlerp(w, identity, rotation)</c>, and the joint ends
        /// at <c>added * blended</c> (row order: added first).
        /// </summary>
        public static Quaternion ApplyAdditive(Quaternion? blended, Quaternion additive, float remainingWeight)
        {
            var weight = Math.Clamp(remainingWeight, 0f, 1f);
            var added = weight >= 1f ? additive : Quaternion.Lerp(Quaternion.Identity, additive, weight);
            var baseRotation = blended ?? Quaternion.Identity;
            return Quaternion.Normalize(Quaternion.Multiply(baseRotation, added));
        }
    }
}
