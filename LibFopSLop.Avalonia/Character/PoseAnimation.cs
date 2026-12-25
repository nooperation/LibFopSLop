using System.Numerics;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>A pose in an animation: how long the way to it takes, and how long it stays.</summary>
    public readonly record struct PoseStep(AvatarPoseHold Pose, float MoveSeconds, float StaySeconds);

    /// <summary>Makes an animation (LLKeyframeMotion's format) that goes from pose to pose.</summary>
    public static class PoseAnimation
    {
        public const int MaximumSteps = 100;

        /// <summary>Above what stands and walks have, so that the pose shows as it was made.</summary>
        private const int Priority = AnimationFile.HighestPriority;
        private const float ShortestDuration = 0.5f;
        private const float ShortestMove = 0.1f;

        /// <summary>The ways between the poses get this many keys at the most, which keeps a long animation small enough to upload.</summary>
        private const int MostMovingKeys = 200;
        private const float KeyDistance = 0.1f;

        /// <summary>How long the animation gets. The way to the first pose counts only when it goes back there at the end.</summary>
        public static float DurationOf(IReadOnlyList<PoseStep> steps, bool goesBack)
        {
            var seconds = 0f;
            for (var index = 0; index < steps.Count; index++)
            {
                seconds += Stay(steps[index]) + (index > 0 || (goesBack && steps.Count > 1) ? Move(steps[index]) : 0f);
            }

            return Math.Max(seconds, ShortestDuration);
        }

        /// <param name="onlyTurned">Leaves out every joint that nobody turned, so that other animations go on moving it.</param>
        /// <exception cref="InvalidDataException">There is nothing to animate, or it takes too long.</exception>
        public static byte[] Write(SecondLifeSkeleton skeleton, IReadOnlyList<PoseStep> steps, bool goesBack, bool onlyTurned)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            var duration = DurationOf(steps, goesBack);
            if (duration > SecondLifeAnimation.MaximumDuration)
            {
                throw new InvalidDataException($"An animation can be {SecondLifeAnimation.MaximumDuration:0} seconds long, and this one takes {duration:0.#}.");
            }

            var samples = steps.Select(static step => step.Pose.Sample).ToArray();
            var turned = steps.SelectMany(static step => step.Pose.Turns.Keys).Select(skeleton.IndexOf).ToHashSet();
            var hips = steps.Any(static step => step.Pose.Height != 0f) ? skeleton.IndexOf("mPelvis") : -1;
            var joints = Enumerable.Range(0, skeleton.CollisionVolumeStart)
                .Where(bone => turned.Contains(bone) || bone == hips || (onlyTurned == false && (IsMainJoint(skeleton.Bones[bone].Name) || samples.Any(sample => sample.RotationFor(bone) is not null))))
                .ToArray();
            if (joints.Length == 0)
            {
                throw new InvalidDataException("No joint is turned in these poses.");
            }

            var times = TimesOf(steps, goesBack);
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            var loops = goesBack || steps.Count == 1;
            AnimationFile.WriteHeader(writer, SecondLifeAnimation.Version, SecondLifeAnimation.SubVersion, duration, joints.Length, new AnimationSettings(
                Priority, loops, 0, duration, BvhReader.DefaultEase, BvhReader.DefaultEase, BvhReader.DefaultHandPose, string.Empty).Fit(duration));
            foreach (var bone in joints)
            {
                var rest = Quaternion.CreateFromRotationMatrix(skeleton.Bones[bone].RestRotation);
                List<(float Time, Quaternion Value)> rotations = onlyTurned && turned.Contains(bone) == false ? []
                    : KeysOf(times, samples.Select(sample => sample.RotationFor(bone) ?? rest).ToArray(), IsSame, Quaternion.Slerp);
                AnimationFile.WriteText(writer, skeleton.Bones[bone].Name);
                writer.Write(Priority);
                writer.Write(rotations.Count);
                foreach (var (time, value) in rotations)
                {
                    var rotation = Quaternion.Normalize(value);
                    writer.Write(AnimationFile.ToU16(time, 0, duration));
                    AnimationFile.WriteVector(writer, new Vector3(rotation.X, rotation.Y, rotation.Z) * (rotation.W < 0 ? -1 : 1), 1);
                }

                var isPlaced = bone == hips || (onlyTurned == false && samples.Any(sample => sample.PositionFor(bone) is not null));
                List<(float Time, Vector3 Value)> positions = isPlaced == false ? []
                    : KeysOf(times, samples.Select(sample => sample.PositionFor(bone) ?? skeleton.Bones[bone].Position).ToArray(), IsSame, Vector3.Lerp);
                writer.Write(positions.Count);
                foreach (var (time, value) in positions)
                {
                    writer.Write(AnimationFile.ToU16(time, 0, duration));
                    AnimationFile.WriteVector(writer, value, SecondLifeAnimation.MaximumPelvisOffset);
                }
            }

            // No constraints
            writer.Write(0);
            writer.Flush();
            return stream.ToArray();
        }

        /// <summary>The joints that make the pose what it is. The rest (fingers, face, tail, wings) comes along when it is posed.</summary>
        private static bool IsMainJoint(string joint) =>
            joint is "mPelvis" or "mTorso" or "mChest" or "mNeck" or "mHead"
            || joint.StartsWith("mCollar", StringComparison.Ordinal) || joint.StartsWith("mShoulder", StringComparison.Ordinal)
            || joint.StartsWith("mElbow", StringComparison.Ordinal) || joint.StartsWith("mWrist", StringComparison.Ordinal)
            || joint.StartsWith("mHip", StringComparison.Ordinal) || joint.StartsWith("mKnee", StringComparison.Ordinal)
            || joint.StartsWith("mAnkle", StringComparison.Ordinal);

        private static float Move(PoseStep step) => Math.Max(step.MoveSeconds, ShortestMove);

        private static float Stay(PoseStep step) => Math.Max(step.StaySeconds, 0f);

        /// <summary>When each pose is reached and left; going back adds the first one again.</summary>
        private static List<(int Pose, float Arrive, float Leave)> TimesOf(IReadOnlyList<PoseStep> steps, bool goesBack)
        {
            var times = new List<(int Pose, float Arrive, float Leave)>();
            var time = 0f;
            for (var index = 0; index < steps.Count; index++)
            {
                time += index > 0 ? Move(steps[index]) : 0f;
                times.Add((index, time, time + Stay(steps[index])));
                time += Stay(steps[index]);
            }

            if (goesBack && steps.Count > 1)
            {
                time += Move(steps[0]);
                times.Add((0, time, time));
            }

            return times;
        }

        /// <summary>Each way starts and ends slowly. The player goes straight from key to key, so the way is cut into short pieces.</summary>
        private static List<(float Time, T Value)> KeysOf<T>(List<(int Pose, float Arrive, float Leave)> times, T[] values, Func<T, T, bool> isSame, Func<T, T, float, T> blend)
        {
            var keys = new List<(float Time, T Value)> { (0f, values[0]) };
            if (values.All(value => isSame(value, values[0])))
            {
                return keys;
            }

            var moving = 0f;
            for (var index = 1; index < times.Count; index++)
            {
                moving += times[index].Arrive - times[index - 1].Leave;
            }

            var distance = Math.Max(KeyDistance, moving / MostMovingKeys);
            for (var index = 0; index < times.Count; index++)
            {
                var (pose, arrive, leave) = times[index];
                if (index > 0)
                {
                    var from = values[times[index - 1].Pose];
                    var start = times[index - 1].Leave;
                    var pieces = isSame(from, values[pose]) ? 1 : (int)MathF.Ceiling((arrive - start) / distance);
                    for (var piece = 1; piece < pieces; piece++)
                    {
                        var amount = piece / (float)pieces;
                        keys.Add((start + (arrive - start) * amount, blend(from, values[pose], amount * amount * (3f - 2f * amount))));
                    }

                    keys.Add((arrive, values[pose]));
                }

                if (leave > arrive)
                {
                    keys.Add((leave, values[pose]));
                }
            }

            return keys;
        }

        private static bool IsSame(Quaternion left, Quaternion right) => MathF.Abs(Quaternion.Dot(left, right)) > 0.999999f;

        private static bool IsSame(Vector3 left, Vector3 right) => Vector3.DistanceSquared(left, right) < 1e-8f;
    }
}
