using System;
using System.Numerics;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// LLWalkAdjustMotion + LLKeyframeWalkMotion (llcharacter/llkeyframewalkmotion.cpp:104-311): a servo that compares the
    /// planted foot's ground speed with the avatar's horizontal speed and broadcasts a "Walk Speed" playback multiplier;
    /// every keyframe walk motion advances its own clock by real time × that multiplier, so the feet stop skating when the
    /// avatar moves faster or slower than the cycle was authored for (and the cycle plays backwards when walking back).
    /// </summary>
    public static class SecondLifeWalkAdjust
    {
        /// <summary>Max m/s for which the walk cycle speed adjusts (MAX_WALK_PLAYBACK_SPEED).</summary>
        public const float MaxWalkPlaybackSpeed = 8f;

        /// <summary>Below this horizontal speed the servo damps back to 1 (MIN_WALK_SPEED).</summary>
        public const float MinWalkSpeed = 0.1f;

        public const float TimeEpsilon = 0.001f;
        public const float MaxTimeDelta = 2f;
        public const float SpeedAdjustMaxPerSecond = 2f;
        public const float AnimSpeedMax = 1.5f;
        public const float SpeedAdjustTimeConstant = 0.1f;
        public const float StandingTimeConstant = 0.2f;

        private static readonly Guid Walk = new("6ed24bd8-91aa-4b12-ccc7-c97c857ab4e0");
        private static readonly Guid Run = new("05ddbff8-aaa9-92a1-2b74-8fe77a29b445");
        private static readonly Guid CrouchWalk = new("47f5f6fb-22e5-ae44-f871-73aaaf4a6022");
        private static readonly Guid TurnLeft = new("56e0ba0d-4a9f-7f27-6117-32f2ebbf6135");
        private static readonly Guid TurnRight = new("2d6daa51-3192-6794-8e2e-a15f8338ec30");
        private static readonly Guid FemaleWalk = new("f5fc7433-043d-e819-8298-f519a119b688");

        /// <summary>
        /// AGENT_WALK_ANIMS (llanimationstates.cpp:176): signalling any of them starts walk_adjust
        /// (LLVOAvatar::processAnimationStateChanges).
        /// </summary>
        public static bool StartsWalkAdjust(Guid signalledId)
            => signalledId == Walk || signalledId == Run || signalledId == CrouchWalk
                || signalledId == TurnLeft || signalledId == TurnRight;

        /// <summary>The ids LLVOAvatar registers with LLKeyframeWalkMotion::create (llvoavatar.cpp:1238-1280).</summary>
        public static bool IsKeyframeWalkMotion(Guid id)
            => StartsWalkAdjust(id)
                || id == FemaleWalk
                || id == SecondLifeMotionRemap.WalkNew
                || id == SecondLifeMotionRemap.RunNew
                || id == SecondLifeMotionRemap.FemaleWalkNew
                || id == SecondLifeMotionRemap.FemaleRunNew;

        /// <summary>
        /// LLVOAvatar::updateTimeStep (llvoavatar.cpp:4729-4756): other avatars lose the servo once more than ten avatars
        /// are around and this one covers under 5000 pixels; the self avatar always keeps it.
        /// </summary>
        public static bool AllowedFor(bool isSelf, int avatarCount, float pixelArea)
            => isSelf == true || avatarCount <= 10 || pixelArea >= 5000f;

        /// <summary>LLFlyAdjustMotion's banking limit (MAX_ROLL).</summary>
        public const float MaxFlyRoll = 0.6f;

        /// <summary>LLVOAvatar's in-air threshold between the feet and the ground (FOOT_GROUND_COLLISION_TOLERANCE).</summary>
        public const float FootGroundTolerance = 0.25f;

        /// <summary>LLFlyAdjustMotion's minimum pixel area (MIN_REQUIRED_PIXEL_AREA_FLY_ADJUST).</summary>
        public const float FlyAdjustMinimumPixelArea = 20f;

        /// <summary>
        /// LLFlyAdjustMotion::onUpdate target (llkeyframewalkmotion.cpp, after line 360): yaw rate times
        /// <c>clamp_rescale(speed, 7, 15, 0, -0.6)</c>, so banking only starts above 7 m/s.
        /// </summary>
        public static float FlyTargetRoll(float speed, float angularVelocityZ)
        {
            var t = Math.Clamp((speed - 7f) / 8f, 0f, 1f);
            var target = Math.Clamp(angularVelocityZ, -4f, 4f) * (t * -MaxFlyRoll);
            return float.IsFinite(target) ? target : 0f;
        }

        /// <summary>The roll moves toward its target through a 100 ms critically damped interpolant.</summary>
        public static float NextFlyRoll(float roll, float target, float deltaSeconds)
            => roll + (target - roll) * Interpolant(0.1f, Math.Clamp(deltaSeconds, 0f, MaxTimeDelta));

        /// <summary>LLSmoothInterpolation::calcInterpolant (llcriticaldamp.cpp:117).</summary>
        public static float Interpolant(float timeConstant, float deltaSeconds)
            => timeConstant <= 0 ? 1f : Math.Clamp(1f - MathF.Pow(2f, -deltaSeconds / timeConstant), 0f, 1f);

        /// <summary>LLWalkAdjustMotion::onActivate: speeds start at 0 and the current ankles become the reference.</summary>
        public static void Activate(SecondLifeWalkAdjustState state, Vector2 leftAnkle, Vector2 rightAnkle)
        {
            state.Active = true;
            state.AnimSpeed = 0f;
            state.AdjustedSpeed = 0f;
            state.LastLeftAnkle = leftAnkle;
            state.LastRightAnkle = rightAnkle;
        }

        public static void Deactivate(SecondLifeWalkAdjustState state)
        {
            state.Active = false;
        }

        /// <summary>
        /// One LLWalkAdjustMotion::onUpdate. The ankles are the avatar-root-relative ankle offsets already turned by the
        /// avatar's world rotation (XY only); the root's own movement over the step is <paramref name="velocity"/> ×
        /// <paramref name="deltaSeconds"/>, which is what the dead-reckoned root contributes upstream and is immune to
        /// network position steps.
        /// </summary>
        public static void Update(
            SecondLifeWalkAdjustState state,
            Vector3 velocity,
            Quaternion avatarRotation,
            Vector2 leftAnkle,
            Vector2 rightAnkle,
            float deltaSeconds)
        {
            var deltaTime = Math.Clamp(deltaSeconds, TimeEpsilon, MaxTimeDelta);
            var horizontal = new Vector2(velocity.X, velocity.Y);
            var speed = Math.Clamp(horizontal.Length(), 0f, MaxWalkPlaybackSpeed);
            if (float.IsFinite(speed) == false)
            {
                speed = 0f;
            }

            if (speed > MinWalkSpeed)
            {
                var rootDelta = horizontal * deltaTime;
                var leftDelta = rootDelta + leftAnkle - state.LastLeftAnkle;
                var rightDelta = rootDelta + rightAnkle - state.LastRightAnkle;
                state.LastLeftAnkle = leftAnkle;
                state.LastRightAnkle = rightAnkle;

                // The foot pushing back hardest along the motion is the planted one.
                var leftSlip = Vector2.Dot(leftDelta, horizontal);
                var rightSlip = Vector2.Dot(rightDelta, horizontal);
                var footSlip = rightSlip < leftSlip ? rightDelta : leftDelta;
                var direction = horizontal / horizontal.Length();
                var footSpeed = speed - Vector2.Dot(footSlip, direction) / deltaTime;
                var minimumMultiplier = Math.Clamp(speed, 0f, 1f) * 0.1f;
                var desired = Math.Clamp(speed / footSpeed, minimumMultiplier, AnimSpeedMax);
                if (float.IsNaN(desired) == true)
                {
                    desired = minimumMultiplier;
                }

                var target = state.AdjustedSpeed
                    + (desired - state.AdjustedSpeed) * Interpolant(SpeedAdjustTimeConstant, deltaTime);
                var limit = SpeedAdjustMaxPerSecond * deltaTime;
                state.AdjustedSpeed += Math.Clamp(target - state.AdjustedSpeed, -limit, limit);

                // Sideways motion slows the cycle and backwards motion reverses it.
                var toAvatar = Quaternion.Conjugate(avatarRotation.LengthSquared() < 1e-6f
                    ? Quaternion.Identity
                    : Quaternion.Normalize(avatarRotation));
                var directional = Vector3.Transform(new Vector3(direction, 0f), toAvatar).X;
                state.AnimSpeed = state.AdjustedSpeed * directional;
            }
            else
            {
                state.AnimSpeed += (1f - state.AnimSpeed) * Interpolant(StandingTimeConstant, deltaTime);
            }
        }
    }

    /// <summary>Per-avatar LLFlyAdjustMotion state (present only while the motion is active).</summary>
    public sealed class SecondLifeFlyAdjustState
    {
        public float Roll;
        public long LastTimestamp;
    }

    /// <summary>Per-avatar LLWalkAdjustMotion state.</summary>
    public sealed class SecondLifeWalkAdjustState
    {
        public bool Active;
        public float AnimSpeed = 1f;
        public float AdjustedSpeed;
        public Vector2 LastLeftAnkle;
        public Vector2 LastRightAnkle;
        public long LastTimestamp;

        /// <summary>The "Walk Speed" animation data: removed (1) while the servo is inactive.</summary>
        public float WalkSpeed => Active == true ? AnimSpeed : 1f;
    }

    /// <summary>
    /// LLKeyframeWalkMotion's private clock: real time since activation scaled by the Walk Speed of each update, wrapped
    /// into the cycle when it runs backwards.
    /// </summary>
    public sealed class SecondLifeWalkMotionClock
    {
        private float _lastElapsed;
        private float _adjusted;

        public float Advance(float elapsedSeconds, float walkSpeed, float duration)
        {
            var delta = elapsedSeconds - _lastElapsed;
            if (float.IsFinite(delta) == false || delta < 0f)
            {
                delta = 0f;
            }

            _lastElapsed = elapsedSeconds;
            _adjusted += delta * (float.IsFinite(walkSpeed) ? walkSpeed : 1f);
            if (_adjusted < 0f && duration > 0f)
            {
                return duration + (_adjusted % duration);
            }

            return _adjusted;
        }
    }
}
