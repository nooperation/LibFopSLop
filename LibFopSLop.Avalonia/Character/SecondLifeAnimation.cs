using System.Numerics;
using System.Text;

namespace LibFopSLop.Avalonia.Character
{
    public readonly record struct SecondLifeRotationKey(float Time, Quaternion Rotation);

    public readonly record struct SecondLifePositionKey(float Time, Vector3 Position);

    public sealed record SecondLifeJointAnimation(
        string JointName,
        int Priority,
        IReadOnlyList<SecondLifeRotationKey> RotationKeys,
        IReadOnlyList<SecondLifePositionKey> PositionKeys);

    /// <summary>
    /// One Linden keyframe animation (.anm) decoded from the viewer's LLKeyframeMotion binary format.
    /// Only joint rotation and position curves are used; constraints, hand pose morphs and scale curves
    /// are not applied (the hand pose value is parsed for diagnostics and future morph support).
    /// </summary>
    public sealed class SecondLifeAnimation
    {
        public const ushort Version = 1;
        public const ushort SubVersion = 0;
        public const float MaximumDuration = 60f;
        public const float MaximumPelvisOffset = 5f;

        // LLHandMotion::eHandPose order (llhandmotion.h). The value is the .anm hand_pose header field.
        public static readonly string[] HandPoseNames =
        [
            "spread",
            "relaxed",
            "point",
            "fist",
            "relaxed_left",
            "point_left",
            "fist_left",
            "relaxed_right",
            "point_right",
            "fist_right",
            "salute_right",
            "typing",
            "peace_right",
            "palm_right",
        ];

        internal SecondLifeAnimation(
            int basePriority,
            float duration,
            bool loop,
            float loopInPoint,
            float loopOutPoint,
            float easeInDuration,
            float easeOutDuration,
            uint handPose,
            IReadOnlyList<SecondLifeJointAnimation> joints)
        {
            BasePriority = basePriority;
            Duration = duration;
            Loop = loop;
            LoopInPoint = loopInPoint;
            LoopOutPoint = loopOutPoint;
            EaseInDuration = easeInDuration;
            EaseOutDuration = easeOutDuration;
            HandPose = handPose;
            Joints = joints;
        }

        public int BasePriority { get; }

        public float Duration { get; }

        public bool Loop { get; }

        public float LoopInPoint { get; }

        public float LoopOutPoint { get; }

        public float EaseInDuration { get; }

        public float EaseOutDuration { get; }

        /// <summary>The animation's hand_pose header field (LLHandMotion::eHandPose); 0 is spread.</summary>
        public uint HandPose { get; }

        public IReadOnlyList<SecondLifeJointAnimation> Joints { get; }

        public static SecondLifeAnimation Load(byte[] data)
        {
            ArgumentNullException.ThrowIfNull(data);
            using var stream = new MemoryStream(data, writable: false);
            return Load(stream);
        }

        public static SecondLifeAnimation Load(Stream stream)
        {
            ArgumentNullException.ThrowIfNull(stream);
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

            var version = ReadUInt16(reader);
            var subVersion = ReadUInt16(reader);
            var oldVersion = version == 0 && subVersion == 1;
            if (oldVersion == false && (version != Version || subVersion != SubVersion))
            {
                throw new InvalidDataException($"Unsupported animation version {version}.{subVersion}.");
            }

            var basePriority = ReadInt32(reader);
            var duration = ReadSingle(reader);
            if (float.IsFinite(duration) == false || duration < 0 || duration > MaximumDuration)
            {
                throw new InvalidDataException("The animation duration is invalid.");
            }

            _ = ReadString(reader);
            var loopInPoint = ReadSingle(reader);
            var loopOutPoint = ReadSingle(reader);
            if (float.IsFinite(loopInPoint) == false || float.IsFinite(loopOutPoint) == false)
            {
                throw new InvalidDataException("The animation loop points are invalid.");
            }

            var loop = ReadInt32(reader) != 0;
            var easeInDuration = ReadSingle(reader);
            var easeOutDuration = ReadSingle(reader);
            if (float.IsFinite(easeInDuration) == false || float.IsFinite(easeOutDuration) == false)
            {
                throw new InvalidDataException("The animation ease durations are invalid.");
            }

            var handPose = ReadUInt32(reader);
            var jointCount = ReadUInt32(reader);
            if (jointCount == 0 || jointCount > 1024)
            {
                throw new InvalidDataException("The animation joint count is invalid.");
            }

            var joints = new List<SecondLifeJointAnimation>((int)jointCount);
            for (var jointIndex = 0u; jointIndex < jointCount; jointIndex++)
            {
                var jointName = ReadString(reader);
                if (jointName.Length == 0)
                {
                    throw new InvalidDataException("An animation joint has no name.");
                }

                var priority = ReadInt32(reader);
                var rotationKeys = ReadRotationKeys(reader, oldVersion, duration);
                var positionKeys = ReadPositionKeys(reader, oldVersion, duration);
                joints.Add(new SecondLifeJointAnimation(jointName, priority, rotationKeys, positionKeys));
            }

            SkipConstraints(reader);
            return new SecondLifeAnimation(
                basePriority,
                duration,
                loop,
                loopInPoint,
                loopOutPoint,
                easeInDuration,
                easeOutDuration,
                handPose,
                joints.AsReadOnly());
        }

        /// <summary>Maps elapsed playback seconds into the animation's loop window (LLKeyframeMotion::update).</summary>
        public float ResolveTime(float elapsedSeconds)
        {
            if (float.IsFinite(elapsedSeconds) == false || elapsedSeconds < 0)
            {
                return 0;
            }
            if (Duration <= 0)
            {
                return 0;
            }
            if (Loop == false)
            {
                return Math.Min(elapsedSeconds, Duration);
            }
            if (elapsedSeconds <= LoopOutPoint)
            {
                return elapsedSeconds;
            }
            if (LoopOutPoint <= LoopInPoint)
            {
                return LoopOutPoint;
            }

            var loopLength = LoopOutPoint - LoopInPoint;
            return LoopInPoint + (elapsedSeconds - LoopOutPoint) % loopLength;
        }

        /// <summary>Per-bone joint priorities declared by this animation; int.MinValue means the bone is untouched.</summary>
        public int[] GetJointPriorities(SecondLifeSkeleton skeleton)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            var priorities = Enumerable.Repeat(int.MinValue, skeleton.Bones.Count).ToArray();
            foreach (var joint in Joints)
            {
                var index = skeleton.IndexOf(joint.JointName);
                if (index >= 0)
                {
                    // LLJoint::USE_MOTION_PRIORITY (-1) means "use the motion's base priority".
                    var priority = joint.Priority == -1 ? BasePriority : joint.Priority;
                    priorities[index] = Math.Max(priorities[index], priority);
                }
            }

            return priorities;
        }

        /// <summary>
        /// The viewer's mMaxPriority: the base priority raised by every joint priority. LLKeyframeMotion
        /// compares it against the current"Hand Pose Priority" to decide which animation's hand pose wins.
        /// Cached for the default skeleton because it is consulted every animation tick.
        /// </summary>
        public int GetMaxPriority(SecondLifeSkeleton skeleton)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            if (ReferenceEquals(_maxPrioritySkeleton, skeleton))
            {
                return _maxPriority;
            }

            var max = BasePriority;
            foreach (var priority in GetJointPriorities(skeleton))
            {
                if (priority > max)
                {
                    max = priority;
                }
            }

            _maxPriority = max;
            _maxPrioritySkeleton = skeleton;
            return max;
        }

        private SecondLifeSkeleton? _maxPrioritySkeleton;
        private int _maxPriority;

        /// <summary>
        /// Eases a motion in over its declared ease-in and, for one-shot motions, out after its duration,
        /// following LLMotionController::updateMotionsByType's cubic step curves.
        /// </summary>
        public float GetBlendWeight(float elapsedSeconds)
        {
            if (float.IsFinite(elapsedSeconds) == false || elapsedSeconds < 0)
            {
                return 0;
            }

            var weight = 1f;
            if (EaseInDuration > 0 && elapsedSeconds < EaseInDuration)
            {
                weight = CubicStep(elapsedSeconds / EaseInDuration);
            }

            if (Loop == false && elapsedSeconds > Duration)
            {
                weight = EaseOutDuration > 0
                    ? Math.Min(weight, CubicStep(1f - (elapsedSeconds - Duration) / EaseOutDuration))
                    : 0;
            }

            return Math.Clamp(weight, 0f, 1f);
        }

        /// <summary>
        /// Blends joint states the way LLJointStateBlender does: iterate the highest-priority state first,
        /// then fold lower-priority states in with their weight. A full-weight state saturates the sum and
        /// hides lower priorities; a fading gesture blends over the base pose. Later entries win ties.
        /// </summary>
        public static SecondLifeAnimationSample? Blend(
            IReadOnlyList<(SecondLifeAnimationSample Sample, int[] Priorities, float Weight)> samples)
        {
            ArgumentNullException.ThrowIfNull(samples);
            if (samples.Count == 0)
            {
                return null;
            }
            if (samples.Count == 1)
            {
                // The common base-pose case needs no fold; Sample arrays are already fresh.
                return samples[0].Sample;
            }

            var boneCount = samples[0].Priorities.Length;
            var rotations = new Quaternion?[boneCount];
            var positions = new Vector3?[boneCount];
            for (var index = 0; index < boneCount; index++)
            {
                var rotationStates = new List<(int Priority, int Order, float Weight, Quaternion Value)>();
                var positionStates = new List<(int Priority, int Order, float Weight, Vector3 Value)>();
                for (var order = 0; order < samples.Count; order++)
                {
                    var (sample, priorities, weight) = samples[order];
                    if (index >= priorities.Length || index >= sample.Rotations.Length)
                    {
                        continue;
                    }

                    var blendWeight = Math.Clamp(weight, 0f, 1f);
                    if (blendWeight <= 0)
                    {
                        continue;
                    }

                    if (sample.Rotations[index] is { } rotation)
                    {
                        rotationStates.Add((priorities[index], order, blendWeight, rotation));
                    }
                    if (index < sample.Positions.Length && sample.Positions[index] is { } position)
                    {
                        positionStates.Add((priorities[index], order, blendWeight, position));
                    }
                }

                rotations[index] = BlendRotations(rotationStates);
                positions[index] = BlendPositions(positionStates);
            }

            return new SecondLifeAnimationSample(rotations, positions);
        }

        private static Quaternion? BlendRotations(
            List<(int Priority, int Order, float Weight, Quaternion Value)> states)
        {
            if (states.Count == 0)
            {
                return null;
            }

            Quaternion? blended = null;
            var weightSum = 0f;
            foreach (var state in states.OrderBy(state => state.Priority).ThenBy(state => state.Order).Reverse())
            {
                if (blended is null)
                {
                    blended = state.Value;
                    weightSum = state.Weight;
                    continue;
                }

                var newSum = Math.Min(1f, state.Weight + weightSum);
                if (newSum <= 0)
                {
                    continue;
                }

                var existingFraction = weightSum / newSum;
                blended = Quaternion.Normalize(Quaternion.Lerp(state.Value, blended.Value, existingFraction));
                weightSum = newSum;
                if (weightSum >= 0.999999f)
                {
                    break;
                }
            }

            return blended;
        }

        private static Vector3? BlendPositions(
            List<(int Priority, int Order, float Weight, Vector3 Value)> states)
        {
            if (states.Count == 0)
            {
                return null;
            }

            Vector3? blended = null;
            var weightSum = 0f;
            foreach (var state in states.OrderBy(state => state.Priority).ThenBy(state => state.Order).Reverse())
            {
                if (blended is null)
                {
                    blended = state.Value;
                    weightSum = state.Weight;
                    continue;
                }

                var newSum = Math.Min(1f, state.Weight + weightSum);
                if (newSum <= 0)
                {
                    continue;
                }

                var existingFraction = weightSum / newSum;
                blended = Vector3.Lerp(state.Value, blended.Value, existingFraction);
                weightSum = newSum;
                if (weightSum >= 0.999999f)
                {
                    break;
                }
            }

            return blended;
        }

        private static float CubicStep(float value)
        {
            var clamped = Math.Clamp(value, 0f, 1f);
            return clamped * clamped * (3f - 2f * clamped);
        }

        public SecondLifeAnimationSample Sample(SecondLifeSkeleton skeleton, float time)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            var rotations = new Quaternion?[skeleton.Bones.Count];
            var positions = new Vector3?[skeleton.Bones.Count];
            foreach (var joint in Joints)
            {
                var index = skeleton.IndexOf(joint.JointName);
                if (index < 0)
                {
                    continue;
                }

                if (joint.RotationKeys.Count > 0)
                {
                    rotations[index] = SampleRotation(joint.RotationKeys, time);
                }
                if (joint.PositionKeys.Count > 0)
                {
                    positions[index] = SamplePosition(joint.PositionKeys, time);
                }
            }

            return new SecondLifeAnimationSample(rotations, positions);
        }

        private static Quaternion SampleRotation(IReadOnlyList<SecondLifeRotationKey> keys, float time)
        {
            var right = FindRight(keys, key => key.Time, time);
            if (right <= 0)
            {
                return keys[Math.Max(0, right)].Rotation;
            }
            if (right >= keys.Count)
            {
                return keys[^1].Rotation;
            }

            var before = keys[right - 1];
            var after = keys[right];
            if (after.Time <= before.Time)
            {
                return after.Rotation;
            }

            var amount = (time - before.Time) / (after.Time - before.Time);
            return Quaternion.Slerp(before.Rotation, after.Rotation, Math.Clamp(amount, 0, 1));
        }

        private static Vector3 SamplePosition(IReadOnlyList<SecondLifePositionKey> keys, float time)
        {
            var right = FindRight(keys, key => key.Time, time);
            if (right <= 0)
            {
                return keys[Math.Max(0, right)].Position;
            }
            if (right >= keys.Count)
            {
                return keys[^1].Position;
            }

            var before = keys[right - 1];
            var after = keys[right];
            if (after.Time <= before.Time)
            {
                return after.Position;
            }

            var amount = Math.Clamp((time - before.Time) / (after.Time - before.Time), 0, 1);
            return Vector3.Lerp(before.Position, after.Position, amount);
        }

        private static int FindRight<T>(IReadOnlyList<T> keys, Func<T, float> timeOf, float time)
        {
            var low = 0;
            var high = keys.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (timeOf(keys[middle]) < time)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return low;
        }

        private static IReadOnlyList<SecondLifeRotationKey> ReadRotationKeys(
            BinaryReader reader,
            bool oldVersion,
            float duration)
        {
            var count = ReadInt32(reader);
            if (count < 0 || count > 1_000_000)
            {
                throw new InvalidDataException("The animation rotation key count is invalid.");
            }

            var byTime = new Dictionary<float, SecondLifeRotationKey>(count);
            for (var index = 0; index < count; index++)
            {
                var time = oldVersion ? ReadSingle(reader) : U16ToF32(ReadUInt16(reader), 0, duration);
                Quaternion rotation;
                if (oldVersion)
                {
                    var x = ReadSingle(reader);
                    var y = ReadSingle(reader);
                    var z = ReadSingle(reader);
                    rotation = CreateEulerZyx(x, y, z);
                }
                else
                {
                    var x = U16ToF32(ReadUInt16(reader), -1, 1);
                    var y = U16ToF32(ReadUInt16(reader), -1, 1);
                    var z = U16ToF32(ReadUInt16(reader), -1, 1);
                    var magnitude = x * x + y * y + z * z;
                    var w = magnitude < 1 ? MathF.Sqrt(1 - magnitude) : 0;
                    rotation = Quaternion.Normalize(new Quaternion(x, y, z, w));
                }

                if (float.IsFinite(time) == false || float.IsFinite(rotation.X) == false)
                {
                    throw new InvalidDataException("The animation rotation key is not finite.");
                }

                byTime[time] = new SecondLifeRotationKey(time, rotation);
            }

            return byTime.Values.OrderBy(key => key.Time).ToArray();
        }

        private static IReadOnlyList<SecondLifePositionKey> ReadPositionKeys(
            BinaryReader reader,
            bool oldVersion,
            float duration)
        {
            var count = ReadInt32(reader);
            if (count < 0 || count > 1_000_000)
            {
                throw new InvalidDataException("The animation position key count is invalid.");
            }

            var byTime = new Dictionary<float, SecondLifePositionKey>(count);
            for (var index = 0; index < count; index++)
            {
                var time = oldVersion ? ReadSingle(reader) : U16ToF32(ReadUInt16(reader), 0, duration);
                Vector3 position;
                if (oldVersion)
                {
                    position = new Vector3(
                        Math.Clamp(ReadSingle(reader), -MaximumPelvisOffset, MaximumPelvisOffset),
                        Math.Clamp(ReadSingle(reader), -MaximumPelvisOffset, MaximumPelvisOffset),
                        Math.Clamp(ReadSingle(reader), -MaximumPelvisOffset, MaximumPelvisOffset));
                }
                else
                {
                    position = new Vector3(
                        U16ToF32(ReadUInt16(reader), -MaximumPelvisOffset, MaximumPelvisOffset),
                        U16ToF32(ReadUInt16(reader), -MaximumPelvisOffset, MaximumPelvisOffset),
                        U16ToF32(ReadUInt16(reader), -MaximumPelvisOffset, MaximumPelvisOffset));
                }

                if (float.IsFinite(time) == false || float.IsFinite(position.X) == false)
                {
                    throw new InvalidDataException("The animation position key is not finite.");
                }

                byTime[time] = new SecondLifePositionKey(time, position);
            }

            return byTime.Values.OrderBy(key => key.Time).ToArray();
        }

        private static void SkipConstraints(BinaryReader reader)
        {
            var count = ReadInt32(reader);
            if (count <= 0 || count > 10)
            {
                return;
            }

            const int ConstraintBytes = 1 + 1 + 16 + 12 + 16 + 12 + 12 + 4 * 4;
            var required = checked((long)count * ConstraintBytes);
            if (reader.BaseStream.Position + required > reader.BaseStream.Length)
            {
                throw new InvalidDataException("The animation constraints are truncated.");
            }

            reader.BaseStream.Seek(required, SeekOrigin.Current);
        }

        private static Quaternion CreateEulerZyx(float xDegrees, float yDegrees, float zDegrees)
        {
            // llkeyframemotion.cpp's mayaQ(..., "ZYX") is zQ * yQ * xQ.
            return Quaternion.CreateFromAxisAngle(Vector3.UnitZ, zDegrees * (MathF.PI / 180f))
                * Quaternion.CreateFromAxisAngle(Vector3.UnitY, yDegrees * (MathF.PI / 180f))
                * Quaternion.CreateFromAxisAngle(Vector3.UnitX, xDegrees * (MathF.PI / 180f));
        }

        private static float U16ToF32(ushort value, float minimum, float maximum)
        {
            return minimum + value / (float)ushort.MaxValue * (maximum - minimum);
        }

        private static string ReadString(BinaryReader reader)
        {
            var bytes = new List<byte>(32);
            while (true)
            {
                if (reader.BaseStream.Position >= reader.BaseStream.Length)
                {
                    throw new InvalidDataException("The animation string is truncated.");
                }

                var value = reader.ReadByte();
                if (value == 0)
                {
                    return Encoding.UTF8.GetString(bytes.ToArray());
                }

                bytes.Add(value);
                if (bytes.Count > 1024)
                {
                    throw new InvalidDataException("The animation string is too long.");
                }
            }
        }

        private static ushort ReadUInt16(BinaryReader reader)
        {
            return reader.ReadUInt16();
        }

        private static uint ReadUInt32(BinaryReader reader)
        {
            return reader.ReadUInt32();
        }

        private static int ReadInt32(BinaryReader reader)
        {
            return reader.ReadInt32();
        }

        private static float ReadSingle(BinaryReader reader)
        {
            return reader.ReadSingle();
        }
    }

    /// <summary>Per-joint local overrides sampled from an animation; null entries keep the bind pose.</summary>
    public sealed class SecondLifeAnimationSample
    {
        internal SecondLifeAnimationSample(Quaternion?[] rotations, Vector3?[] positions)
        {
            Rotations = rotations;
            Positions = positions;
        }

        public Quaternion?[] Rotations { get; }

        public Vector3?[] Positions { get; }

        public Quaternion? RotationFor(int boneIndex)
        {
            return boneIndex >= 0 && boneIndex < Rotations.Length ? Rotations[boneIndex] : null;
        }

        public Vector3? PositionFor(int boneIndex)
        {
            return boneIndex >= 0 && boneIndex < Positions.Length ? Positions[boneIndex] : null;
        }
    }
}
