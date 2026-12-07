using System.Numerics;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>One spring/damper motion registered by the viewer's LLPhysicsMotionController.</summary>
    public enum SecondLifePhysicsMotionKind
    {
        BreastInOut,
        BreastUpDown,
        BreastLeftRight,
        ButtUpDown,
        ButtLeftRight,
        BellyUpDown,
    }

    /// <summary>
    /// Port of the viewer's LLPhysicsMotion (indra/newview/llphysicsmotion.cpp). The simulation runs in
    /// normalized parameter space: the controller parameter's weight selects the rest position, joint motion
    /// drives a spring/damper, and the resulting position scales the hidden driven morph parameters.
    /// </summary>
    public sealed class SecondLifePhysicsMotion
    {
        private const double TimeIterationStepMax = 0.05;
        private const float WorldToModelScale = 100f;
        private const float JointLocalFactor = 30f;
        private const float Smoothing = 3f;
        private const float MaximumVelocity = 100f;
        private const float MinimumVisualDelta = 0.0005f;

        private const float DefaultMass = 0.2f;
        private const float DefaultGravity = 0f;
        private const float DefaultDamping = 0.05f;
        private const float DefaultDrag = 0.15f;
        private const float DefaultMaxEffect = 0.1f;
        private const float DefaultSpring = 0.1f;
        private const float DefaultGain = 10f;

        private readonly int _driverId;
        private readonly float _driverDefault;
        private readonly float _driverMin;
        private readonly float _driverMax;
        private readonly int[] _controllerIds;
        private readonly float[] _controllerDefaults;
        private readonly (int Id, float Min, float Max)[] _driven;

        private bool _hasLastTime;
        private double _lastTime;
        private float _positionLocal;
        private float _velocityLocal;
        private float _accelerationJointLocal;
        private float _velocityJointLocal;
        private float _positionLastUpdateLocal;
        private Vector3 _positionWorld;

        private SecondLifePhysicsMotion(
            SecondLifePhysicsMotionKind kind,
            string jointName,
            Vector3 motionDirection,
            SecondLifeVisualParamDefinition driver,
            IReadOnlyList<(int Id, float Min, float Max)> driven,
            int[] controllerIds,
            float[] controllerDefaults)
        {
            Kind = kind;
            JointName = jointName;
            MotionDirection = motionDirection;
            _driverId = driver.Id;
            _driverDefault = driver.DefaultWeight;
            _driverMin = driver.MinWeight;
            _driverMax = driver.MaxWeight;
            _driven = driven.ToArray();
            _controllerIds = controllerIds;
            _controllerDefaults = controllerDefaults;
        }

        public SecondLifePhysicsMotionKind Kind { get; }

        public string JointName { get; }

        public Vector3 MotionDirection { get; }

        public bool HasDrivenParameters => _driven.Length > 0;

        public static SecondLifePhysicsMotion? Create(
            SecondLifeAvatarDefinition definition,
            SecondLifePhysicsMotionKind kind)
        {
            ArgumentNullException.ThrowIfNull(definition);
            var config = GetConfiguration(kind);
            var driver = definition.GetParameter(config.DriverName);
            if (driver is null || driver.DrivenParameters.Count == 0)
            {
                return null;
            }

            var driven = new List<(int Id, float Min, float Max)>(driver.DrivenParameters.Count);
            foreach (var info in driver.DrivenParameters)
            {
                var parameter = definition.GetParameter(info.DrivenId);
                if (parameter is not null)
                {
                    driven.Add((parameter.Id, parameter.MinWeight, parameter.MaxWeight));
                }
            }

            var controllerIds = new int[config.ControllerParameters.Length];
            var controllerDefaults = new float[config.ControllerParameters.Length];
            for (var index = 0; index < config.ControllerParameters.Length; index++)
            {
                var entry = config.ControllerParameters[index];
                var parameter = definition.GetParameter(entry.Name);
                controllerIds[index] = parameter?.Id ?? -1;
                controllerDefaults[index] = parameter?.DefaultWeight ?? entry.Default;
            }

            return new SecondLifePhysicsMotion(
                kind,
                config.JointName,
                config.Direction,
                driver,
                driven,
                controllerIds,
                controllerDefaults);
        }

        public void Reset()
        {
            _hasLastTime = false;
            _lastTime = 0;
            _positionLocal = 0;
            _velocityLocal = 0;
            _accelerationJointLocal = 0;
            _velocityJointLocal = 0;
            _positionLastUpdateLocal = 0;
            _positionWorld = Vector3.Zero;
        }

        /// <summary>
        /// Advances one frame. Returns true when the driven position moved far enough that the geometry should
        /// be rebuilt. Driven parameter weights are only written while the simulation steps.
        /// </summary>
        public bool Update(
            double time,
            Vector3 jointWorldPosition,
            Matrix4x4 jointWorldRotation,
            IReadOnlyDictionary<int, float> weights,
            IDictionary<int, float> drivenWeights,
            bool forceMaxEffect = false)
        {
            ArgumentNullException.ThrowIfNull(weights);
            ArgumentNullException.ThrowIfNull(drivenWeights);

            if (float.IsFinite(jointWorldPosition.X) == false
                || float.IsFinite(jointWorldPosition.Y) == false
                || float.IsFinite(jointWorldPosition.Z) == false)
            {
                ResetSampling(time);
                return false;
            }

            if (_hasLastTime == false)
            {
                _hasLastTime = true;
                _lastTime = time;
                _positionWorld = jointWorldPosition;
                return false;
            }

            if (time <= _lastTime)
            {
                return false;
            }

            var timeDelta = time - _lastTime;
            if (timeDelta > 1.0)
            {
                // More than a second passed; restart sampling instead of integrating stale joint motion.
                _lastTime = time;
                _positionWorld = jointWorldPosition;
                _velocityJointLocal = 0;
                _accelerationJointLocal = 0;
                return false;
            }

            var mass = MathF.Max(GetController(weights, 0), 0.0001f);
            var gravity = GetController(weights, 1);
            var spring = GetController(weights, 2);
            var gain = GetController(weights, 3);
            var damping = GetController(weights, 4);
            var drag = GetController(weights, 5);
            var maxEffect = forceMaxEffect == true ? 1f : GetController(weights, 6);

            var driverWeight = weights.TryGetValue(_driverId, out var currentDriver) ? currentDriver : _driverDefault;
            var driverRange = _driverMax - _driverMin;
            var positionUserLocal = driverRange > 0.000001f
                ? Math.Clamp((driverWeight - _driverMin) / driverRange, 0f, 1f)
                : 0f;

            var jointFactorDelta = (float)(timeDelta * JointLocalFactor);
            var positionChangeWorld = (jointWorldPosition - _positionWorld) * WorldToModelScale;
            var velocityJointLocal = ToLocal(positionChangeWorld, jointWorldRotation) / jointFactorDelta;

            var accelerationLocal = (velocityJointLocal - _velocityJointLocal) / jointFactorDelta;
            var accelerationJointLocal = accelerationLocal / Smoothing
                + _accelerationJointLocal * (Smoothing - 1f) / Smoothing;

            var steps = (int)(timeDelta / TimeIterationStepMax) + 1;
            var step = (float)(timeDelta / steps);
            var updateVisuals = false;
            for (var iteration = 0; iteration < steps; iteration++)
            {
                var positionCurrentLocal = Math.Clamp(_positionLocal, 0f, 1f);

                var springLength = positionCurrentLocal - positionUserLocal;
                var forceSpring = -springLength * spring;
                var forceAcceleration = gain * (accelerationJointLocal * mass);
                var forceGravity = ToLocal(Vector3.UnitZ, jointWorldRotation) * gravity * mass;
                var forceDamping = -damping * _velocityLocal;
                var forceDrag = 0.5f * drag * velocityJointLocal * velocityJointLocal
                    * MathF.Sign(velocityJointLocal);
                var forceNet = forceAcceleration + forceGravity + forceSpring + forceDamping + forceDrag;

                var accelerationNewLocal = forceNet / mass;
                var velocityNewLocal = Math.Clamp(
                    _velocityLocal + accelerationNewLocal * step,
                    -MaximumVelocity,
                    MaximumVelocity);
                var positionNewLocal = positionCurrentLocal + velocityNewLocal * step;
                if (maxEffect == 0)
                {
                    positionNewLocal = positionUserLocal;
                }

                if ((positionNewLocal < 0 && velocityNewLocal < 0)
                    || (positionNewLocal > 1 && velocityNewLocal > 0))
                {
                    velocityNewLocal = 0;
                }

                if (float.IsFinite(_positionLocal) == false
                    || float.IsFinite(_velocityLocal) == false
                    || float.IsFinite(positionNewLocal) == false)
                {
                    positionNewLocal = 0;
                    _velocityLocal = 0;
                    _velocityJointLocal = 0;
                    _accelerationJointLocal = 0;
                    _positionLocal = 0;
                    _positionWorld = Vector3.Zero;
                }

                var positionNewLocalClamped = Math.Clamp(positionNewLocal, 0f, 1f);
                SetDrivenWeights(drivenWeights, positionNewLocalClamped, maxEffect);

                var positionDiff = MathF.Abs(_positionLastUpdateLocal - positionNewLocalClamped);
                if (positionDiff > MinimumVisualDelta)
                {
                    updateVisuals = true;
                    _positionLastUpdateLocal = positionNewLocal;
                }

                _velocityLocal = velocityNewLocal;
                _accelerationJointLocal = accelerationJointLocal;
                _positionLocal = positionNewLocal;
            }

            _lastTime = time;
            _positionWorld = jointWorldPosition;
            _velocityJointLocal = velocityJointLocal;
            return updateVisuals;
        }

        private void ResetSampling(double time)
        {
            _hasLastTime = true;
            _lastTime = time;
            _positionWorld = Vector3.Zero;
            _velocityJointLocal = 0;
            _accelerationJointLocal = 0;
        }

        private float GetController(IReadOnlyDictionary<int, float> weights, int index)
        {
            var id = _controllerIds[index];
            return id >= 0 && weights.TryGetValue(id, out var weight) == true
                ? weight
                : _controllerDefaults[index];
        }

        private float ToLocal(Vector3 world, Matrix4x4 jointWorldRotation)
        {
            var direction = Vector3.TransformNormal(MotionDirection, jointWorldRotation);
            var lengthSquared = direction.LengthSquared();
            if (lengthSquared > 0.0000001f)
            {
                direction /= MathF.Sqrt(lengthSquared);
            }

            return Vector3.Dot(world, direction);
        }

        private void SetDrivenWeights(
            IDictionary<int, float> drivenWeights,
            float normalizedPosition,
            float maxEffect)
        {
            var minimum = 0.5f - maxEffect / 2f;
            var maximum = 0.5f + maxEffect / 2f;
            var rescaled = minimum + (maximum - minimum) * normalizedPosition;
            foreach (var driven in _driven)
            {
                // The viewer clamps setVisualParamWeight to the driven parameter's declared range.
                // Max Effect can legitimately push the rescaled value past that range.
                var value = driven.Min + (driven.Max - driven.Min) * rescaled;
                drivenWeights[driven.Id] = float.IsFinite(value)
                    ? Math.Clamp(value, driven.Min, driven.Max)
                    : 0;
            }
        }

        private sealed record MotionConfiguration(
            string DriverName,
            string JointName,
            Vector3 Direction,
            (string Name, float Default)[] ControllerParameters);

        private static MotionConfiguration GetConfiguration(SecondLifePhysicsMotionKind kind)
        {
            return kind switch
            {
                SecondLifePhysicsMotionKind.BreastInOut => new MotionConfiguration(
                    "Breast_Physics_InOut_Controller",
                    "mChest",
                    new Vector3(-1, 0, 0),
                    BreastControllers(
                        "Breast_Physics_InOut_Max_Effect",
                        "Breast_Physics_InOut_Spring",
                        "Breast_Physics_InOut_Gain",
                        "Breast_Physics_InOut_Damping")),
                SecondLifePhysicsMotionKind.BreastUpDown => new MotionConfiguration(
                    "Breast_Physics_UpDown_Controller",
                    "mChest",
                    new Vector3(0, 0, 1),
                    BreastControllers(
                        "Breast_Physics_UpDown_Max_Effect",
                        "Breast_Physics_UpDown_Spring",
                        "Breast_Physics_UpDown_Gain",
                        "Breast_Physics_UpDown_Damping")),
                SecondLifePhysicsMotionKind.BreastLeftRight => new MotionConfiguration(
                    "Breast_Physics_LeftRight_Controller",
                    "mChest",
                    new Vector3(0, -1, 0),
                    BreastControllers(
                        "Breast_Physics_LeftRight_Max_Effect",
                        "Breast_Physics_LeftRight_Spring",
                        "Breast_Physics_LeftRight_Gain",
                        "Breast_Physics_LeftRight_Damping")),
                SecondLifePhysicsMotionKind.ButtUpDown => new MotionConfiguration(
                    "Butt_Physics_UpDown_Controller",
                    "mPelvis",
                    new Vector3(0, 0, -1),
                    LimbControllers(
                        "Butt_Physics_UpDown_Max_Effect",
                        "Butt_Physics_UpDown_Spring",
                        "Butt_Physics_UpDown_Gain",
                        "Butt_Physics_UpDown_Damping")),
                SecondLifePhysicsMotionKind.ButtLeftRight => new MotionConfiguration(
                    "Butt_Physics_LeftRight_Controller",
                    "mPelvis",
                    new Vector3(0, -1, 0),
                    LimbControllers(
                        "Butt_Physics_LeftRight_Max_Effect",
                        "Butt_Physics_LeftRight_Spring",
                        "Butt_Physics_LeftRight_Gain",
                        "Butt_Physics_LeftRight_Damping")),
                _ => new MotionConfiguration(
                    "Belly_Physics_UpDown_Controller",
                    "mPelvis",
                    new Vector3(0, 0, -1),
                    LimbControllers(
                        "Belly_Physics_UpDown_Max_Effect",
                        "Belly_Physics_UpDown_Spring",
                        "Belly_Physics_UpDown_Gain",
                        "Belly_Physics_UpDown_Damping")),
            };
        }

        private static (string Name, float Default)[] BreastControllers(
            string maxEffect,
            string spring,
            string gain,
            string damping)
        {
            return
            [
                ("Breast_Physics_Mass", DefaultMass),
                ("Breast_Physics_Gravity", DefaultGravity),
                (spring, DefaultSpring),
                (gain, DefaultGain),
                (damping, DefaultDamping),
                ("Breast_Physics_Drag", DefaultDrag),
                (maxEffect, DefaultMaxEffect),
            ];
        }

        private static (string Name, float Default)[] LimbControllers(
            string maxEffect,
            string spring,
            string gain,
            string damping)
        {
            var prefix = maxEffect[..maxEffect.IndexOf("_Physics_", StringComparison.Ordinal)];
            return
            [
                ($"{prefix}_Physics_Mass", DefaultMass),
                ($"{prefix}_Physics_Gravity", DefaultGravity),
                (spring, DefaultSpring),
                (gain, DefaultGain),
                (damping, DefaultDamping),
                ($"{prefix}_Physics_Drag", DefaultDrag),
                (maxEffect, DefaultMaxEffect),
            ];
        }
    }

    /// <summary>One avatar's set of physics motions, stepped at the avatar animation rate.</summary>
    public sealed class SecondLifeAvatarPhysicsController
    {
        private readonly (SecondLifePhysicsMotion Motion, int JointIndex)[] _motions;
        private readonly Dictionary<int, float> _drivenWeights = [];

        private SecondLifeAvatarPhysicsController((SecondLifePhysicsMotion Motion, int JointIndex)[] motions)
        {
            _motions = motions;
        }

        public IReadOnlyDictionary<int, float> DrivenWeights => _drivenWeights;

        public bool HasDrivenWeights => _drivenWeights.Count > 0;

        public IReadOnlyList<SecondLifePhysicsMotion> Motions => _motions.Select(entry => entry.Motion).ToArray();

        public static SecondLifeAvatarPhysicsController? Create(SecondLifeAvatarDefinition definition)
        {
            ArgumentNullException.ThrowIfNull(definition);
            var motions = new List<(SecondLifePhysicsMotion, int)>();
            foreach (var kind in Enum.GetValues<SecondLifePhysicsMotionKind>())
            {
                var motion = SecondLifePhysicsMotion.Create(definition, kind);
                if (motion is null)
                {
                    continue;
                }

                var jointIndex = definition.Skeleton.IndexOf(motion.JointName);
                if (jointIndex < 0)
                {
                    continue;
                }

                motions.Add((motion, jointIndex));
            }

            return motions.Count == 0 ? null : new SecondLifeAvatarPhysicsController(motions.ToArray());
        }

        /// <summary>Steps every motion for an avatar standing at the origin with no rotation.</summary>
        public bool Update(
            double time,
            SecondLifeSkeletonPose pose,
            IReadOnlyDictionary<int, float> weights)
        {
            return Update(time, pose, weights, Vector3.Zero, Quaternion.Identity);
        }

        /// <summary>
        /// Steps every motion and returns true when at least one driven position changed visibly. The avatar's
        /// scene transform is applied to the skeleton, so walking and turning move the driven body parts exactly
        /// as they do in the viewer's world-space joint samples.
        /// </summary>
        public bool Update(
            double time,
            SecondLifeSkeletonPose pose,
            IReadOnlyDictionary<int, float> weights,
            Vector3 avatarPosition,
            Quaternion avatarRotation,
            bool forceMaxEffect = false)
        {
            ArgumentNullException.ThrowIfNull(pose);
            ArgumentNullException.ThrowIfNull(weights);
            var avatarRotationMatrix = Matrix4x4.CreateFromQuaternion(avatarRotation);
            var changed = false;
            foreach (var entry in _motions)
            {
                if (entry.JointIndex >= pose.WorldPositions.Length
                    || entry.JointIndex >= pose.WorldRotations.Length)
                {
                    continue;
                }

                var jointPosition = Vector3.Transform(pose.WorldPositions[entry.JointIndex], avatarRotationMatrix)
                    + avatarPosition;
                var jointRotation = pose.WorldRotations[entry.JointIndex] * avatarRotationMatrix;
                changed |= entry.Motion.Update(
                    time,
                    jointPosition,
                    jointRotation,
                    weights,
                    _drivenWeights,
                    forceMaxEffect);
            }

            return changed;
        }

        public void Reset()
        {
            foreach (var entry in _motions)
            {
                entry.Motion.Reset();
            }

            _drivenWeights.Clear();
        }
    }
}
