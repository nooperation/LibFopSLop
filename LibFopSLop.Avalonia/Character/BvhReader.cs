using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>A .bvh file that cannot be used. <see cref="Line"/> counts the lines that are not empty, 0 for the whole file.</summary>
    public sealed class BvhException(string message, int line = 0) : Exception(line == 0 ? message : $"Line {line}: {message}")
    {
        public int Line { get; } = line;
    }

    /// <param name="Animation">The animation in the grid's own format.</param>
    /// <param name="SkippedJoints">Joints of the file that move and that an avatar does not have.</param>
    public sealed record BvhResult(byte[] Animation, float Duration, IReadOnlyList<string> SkippedJoints);

    /// <summary>
    /// Turns a .bvh motion file into the grid's animation format, as LLBVHLoader does (llbvhloader.cpp): the first frame is
    /// the reference pose and is not played, keys that hardly matter are left out, joints that never move are dropped.
    /// The channels are read by their names, where the official loader takes X, Y, Z positions first for granted, and joints
    /// the avatar does not have are left out and named, where it writes them into the file.
    /// </summary>
    public static partial class BvhReader
    {
        public const int DefaultPriority = 2;
        public const float DefaultEase = 0.3f;
        public const uint DefaultHandPose = 1;
        private const float InchesToMeters = 0.02540005f;
        private const float PositionKeyThresholdSquared = 0.03f * 0.03f;
        private const float RotationKeyThreshold = 0.01f;
        private const float PositionMotionThresholdSquared = 0.001f * 0.001f;
        private const float RotationMotionThreshold = 0.001f;
        private const int MaximumFrames = 100_000;

        // The rows (0,1,0), (0,0,1), (1,0,0) of makeTranslation: x to y, y to z, z to x
        private static readonly Quaternion s_frame = new(0.5f, 0.5f, 0.5f, 0.5f);

        private sealed class Joint(string name)
        {
            public string Name { get; } = name;
            public string? OutputName { get; init; }
            public List<string> Channels { get; } = [];
            public string RotationOrder { get; set; } = string.Empty;
            public bool HasPosition { get; set; }
            public int Depth { get; set; }
            public Vector3[] Positions { get; set; } = [];
            public Quaternion[] Rotations { get; set; } = [];
            public bool[] KeepPosition { get; set; } = [];
            public bool[] KeepRotation { get; set; } = [];
        }

        public static BvhResult Read(string text, SecondLifeSkeleton skeleton)
        {
            ArgumentNullException.ThrowIfNull(text);
            ArgumentNullException.ThrowIfNull(skeleton);
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var bone in skeleton.Bones.Take(skeleton.CollisionVolumeStart))
            {
                names[bone.Name] = bone.Name;
                foreach (var alias in bone.Aliases)
                {
                    names[alias] = bone.Name;
                }
            }

            var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var next = 0;
            var joints = ReadHierarchy(lines, ref next, names);
            var frameTime = ReadMotion(lines, ref next, joints, out var frames);

            // Neither the reference frame nor the last one, which only ends the one before, counts for the length
            var duration = Math.Max(frames - 2, 1) * frameTime;
            if (duration > SecondLifeAnimation.MaximumDuration)
            {
                throw new BvhException($"The animation lasts {duration:0.#} seconds. The longest possible is {SecondLifeAnimation.MaximumDuration:0} seconds.");
            }

            var moving = joints.Where(joint => ChooseKeys(joint, frames)).ToArray();
            var used = moving.Where(static joint => joint.OutputName is not null).ToArray();
            if (used.Length == 0)
            {
                throw new BvhException("Nothing in this file moves an avatar.");
            }

            var skipped = moving.Where(static joint => joint.OutputName is null).Select(static joint => joint.Name).ToArray();
            return new BvhResult(Write(used, duration, frameTime), duration, skipped);
        }

        private static List<Joint> ReadHierarchy(string[] lines, ref int next, Dictionary<string, string> names)
        {
            if (Take(lines, ref next).Contains("HIERARCHY", StringComparison.Ordinal) == false)
            {
                throw new BvhException("The file does not begin with HIERARCHY, so it is not a .bvh file.", next);
            }

            var joints = new List<Joint>();
            var open = new Stack<Joint?>();
            while (true)
            {
                var line = Take(lines, ref next);
                if (line.StartsWith('}'))
                {
                    open.TryPop(out _);
                    continue;
                }

                if (line.StartsWith("MOTION", StringComparison.Ordinal))
                {
                    return joints.Count > 0 ? joints : throw new BvhException("There is no ROOT joint.", next);
                }

                if (line.StartsWith("End Site", StringComparison.OrdinalIgnoreCase))
                {
                    Expect(lines, ref next, "{");
                    Expect(lines, ref next, "OFFSET");
                    open.Push(null);
                    NoteDepth(open, 0);
                    continue;
                }

                var words = Words(line);
                if (words[0] is not ("ROOT" or "JOINT"))
                {
                    throw new BvhException("A ROOT or JOINT was expected here.", next);
                }

                if (words.Length < 2)
                {
                    throw new BvhException("The joint has no name.", next);
                }

                var joint = new Joint(words[1]) { OutputName = names.GetValueOrDefault(words[1]) };
                if (joints.Count == 0 && joint.OutputName != "mPelvis")
                {
                    throw new BvhException($"The root joint is \"{joint.Name}\". It must be \"hip\" or \"mPelvis\".", next);
                }

                joints.Add(joint);
                NoteDepth(open, 1);
                Expect(lines, ref next, "{");
                open.Push(joint);
                Expect(lines, ref next, "OFFSET");
                ReadChannels(Expect(lines, ref next, "CHANNELS"), joint, next);
            }
        }

        /// <summary>mChildTreeMaxDepth: how many joints hang below; a joint high up needs finer keys.</summary>
        private static void NoteDepth(Stack<Joint?> open, int depth)
        {
            foreach (var parent in open)
            {
                if (parent is not null)
                {
                    parent.Depth = Math.Max(parent.Depth, depth++);
                }
            }
        }

        private static void ReadChannels(string line, Joint joint, int number)
        {
            foreach (Match channel in ChannelName().Matches(line))
            {
                joint.Channels.Add(channel.Value);
                if (channel.Value.EndsWith("rotation", StringComparison.Ordinal))
                {
                    joint.RotationOrder += channel.Value[0];
                }
                else
                {
                    joint.HasPosition = true;
                }
            }

            var words = Words(line);
            var count = words.Length > 1 && int.TryParse(words[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var given) ? given : joint.Channels.Count;
            if (count != joint.Channels.Count || joint.RotationOrder.Length != 3 || joint.RotationOrder.Distinct().Count() != 3)
            {
                throw new BvhException("The channels must hold the X, Y and Z rotation, and may hold the X, Y and Z position.", number);
            }
        }

        private static float ReadMotion(string[] lines, ref int next, List<Joint> joints, out int frames)
        {
            var words = Words(Expect(lines, ref next, "Frames:"));
            if (words.Length < 2 || int.TryParse(words[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out frames) == false || frames is < 1 or > MaximumFrames)
            {
                throw new BvhException("The number of frames cannot be read.", next);
            }

            words = Words(Expect(lines, ref next, "Frame Time:"));
            if (words.Length < 3 || TryNumber(words[2], out var frameTime) == false || frameTime <= 0)
            {
                throw new BvhException("The frame time cannot be read.", next);
            }

            foreach (var joint in joints)
            {
                joint.Positions = new Vector3[frames];
                joint.Rotations = new Quaternion[frames];
            }

            var needed = joints.Sum(static joint => joint.Channels.Count);
            for (var frame = 0; frame < frames; frame++)
            {
                words = Words(Take(lines, ref next));
                if (words.Length < needed)
                {
                    throw new BvhException($"The frame has {words.Length} numbers, the joints need {needed}.", next);
                }

                var word = 0;
                foreach (var joint in joints)
                {
                    var position = Vector3.Zero;
                    var degrees = Vector3.Zero;
                    foreach (var channel in joint.Channels)
                    {
                        if (TryNumber(words[word++], out var value) == false)
                        {
                            throw new BvhException($"\"{words[word - 1]}\" is not a number.", next);
                        }

                        ref var target = ref channel[1] == 'r' ? ref degrees : ref position;
                        target[channel[0] - 'X'] = value;
                    }

                    joint.Positions[frame] = position;
                    joint.Rotations[frame] = Rotation(degrees, joint.RotationOrder);
                }
            }

            return frameTime;
        }

        /// <summary>mayaQ with the file's order turned round (bvhStringToOrder): the last channel is applied first.</summary>
        private static Quaternion Rotation(Vector3 degrees, string order)
        {
            var result = Quaternion.Identity;
            for (var index = 2; index >= 0; index--)
            {
                var axis = order[index] - 'X';
                var unit = Vector3.Zero;
                unit[axis] = 1;
                result = Then(result, Quaternion.CreateFromAxisAngle(unit, degrees[axis] * (MathF.PI / 180f)));
            }

            return result;
        }

        /// <summary>The viewer's a * b, which turns by a and then by b; System.Numerics writes it the other way round.</summary>
        private static Quaternion Then(Quaternion first, Quaternion second) => Quaternion.Multiply(second, first);

        /// <summary>LLBVHLoader::optimize: marks the keys worth keeping. False when the joint never moves.</summary>
        private static bool ChooseKeys(Joint joint, int frames)
        {
            joint.KeepPosition = Enumerable.Repeat(true, frames).ToArray();
            joint.KeepRotation = Enumerable.Repeat(true, frames).ToArray();
            if (frames == 1)
            {
                return true;
            }

            joint.KeepPosition[0] = false;
            joint.KeepRotation[0] = false;
            var positions = joint.Positions;
            var rotations = joint.Rotations;
            var positionMoves = false;
            var rotationMoves = false;
            var rotationThreshold = RotationKeyThreshold / Math.Max(joint.Depth * 0.33f, 1f);
            var previous = 1;
            var lastPosition = 1;
            var lastRotation = 1;
            var positionSpan = 2;
            var rotationSpan = 2;
            var largest = 0f;
            var largestFrame = 1;
            for (var frame = 1; frame < frames; frame++)
            {
                rotationMoves |= Difference(rotations[previous], rotations[0]) > RotationMotionThreshold;
                if (previous == lastPosition)
                {
                    positionMoves |= Vector3.DistanceSquared(positions[previous], positions[0]) > PositionMotionThresholdSquared;
                }
                else
                {
                    positionMoves |= Vector3.DistanceSquared(positions[frame], positions[0]) > PositionMotionThresholdSquared;
                    var between = Vector3.Lerp(positions[frame], positions[lastPosition], 1f / positionSpan);
                    if (Vector3.DistanceSquared(between, positions[previous]) < PositionKeyThresholdSquared)
                    {
                        joint.KeepPosition[previous] = false;
                        positionSpan++;
                    }
                    else
                    {
                        positionSpan = 2;
                        lastPosition = previous;
                    }
                }

                if (previous != lastRotation)
                {
                    var deviation = Difference(Blend(rotations[frame], rotations[lastRotation], 1f / rotationSpan), rotations[previous]);
                    if (deviation >= rotationThreshold || (frame + 1 == frames && rotationSpan > 2))
                    {
                        rotationSpan = 2;
                        lastRotation = previous;
                        if (largest > 0)
                        {
                            // The frame that was furthest off since the last key is worth one as well
                            joint.KeepRotation[largestFrame] = true;
                            largest = 0;
                        }
                    }
                    else
                    {
                        joint.KeepRotation[previous] = false;
                        rotationSpan++;
                        if (deviation > largest)
                        {
                            largest = deviation;
                            largestFrame = frame;
                        }
                    }
                }

                previous = frame;
            }

            // The loop looks at the frame before; the last one can be the only one that differs
            rotationMoves |= Difference(rotations[^1], rotations[0]) > RotationMotionThreshold;
            positionMoves |= Vector3.DistanceSquared(positions[^1], positions[0]) > PositionMotionThresholdSquared;
            return positionMoves || rotationMoves;
        }

        /// <summary>lerp(t, p, q): straight between the numbers, then made a rotation again.</summary>
        private static Quaternion Blend(Quaternion from, Quaternion to, float amount) =>
            Quaternion.Normalize(Quaternion.Add(Quaternion.Multiply(from, 1f - amount), Quaternion.Multiply(to, amount)));

        private static float Difference(Quaternion left, Quaternion right) =>
            Vector3.Distance(Vector3.Transform(Vector3.UnitX, left), Vector3.Transform(Vector3.UnitX, right))
            + Vector3.Distance(Vector3.Transform(Vector3.UnitY, left), Vector3.Transform(Vector3.UnitY, right));

        /// <summary>LLBVHLoader::serialize.</summary>
        private static byte[] Write(IReadOnlyList<Joint> joints, float duration, float frameTime)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            var ease = Math.Min(DefaultEase, duration / 2);
            AnimationFile.WriteHeader(writer, SecondLifeAnimation.Version, SecondLifeAnimation.SubVersion, duration, joints.Count, new AnimationSettings(
                DefaultPriority, false, 0, duration, ease, ease, DefaultHandPose, string.Empty));
            foreach (var joint in joints)
            {
                // Only the pelvis is taken relative to the reference frame
                var isPelvis = joint.OutputName == "mPelvis";
                var turnBack = isPelvis ? Quaternion.Conjugate(joint.Rotations[0]) : Quaternion.Identity;
                var origin = isPelvis ? joint.Positions[0] : Vector3.Zero;
                AnimationFile.WriteText(writer, joint.OutputName!);
                writer.Write(DefaultPriority);
                writer.Write(joint.KeepRotation.Count(static keep => keep));
                for (var frame = 0; frame < joint.Rotations.Length; frame++)
                {
                    if (joint.KeepRotation[frame])
                    {
                        var rotation = Then(Then(Then(Quaternion.Conjugate(s_frame), joint.Rotations[frame]), turnBack), s_frame);
                        var packed = new Vector3(rotation.X, rotation.Y, rotation.Z) * (rotation.W < 0 ? -1 : 1);
                        writer.Write(AnimationFile.ToU16(Math.Max(frame - 1, 0) * frameTime, 0, duration));
                        AnimationFile.WriteVector(writer, packed, 1);
                    }
                }

                writer.Write(joint.HasPosition ? joint.KeepPosition.Count(static keep => keep) : 0);
                for (var frame = 0; joint.HasPosition && frame < joint.Positions.Length; frame++)
                {
                    if (joint.KeepPosition[frame])
                    {
                        var position = Vector3.Transform(joint.Positions[frame] - origin, Then(turnBack, s_frame)) * InchesToMeters;
                        writer.Write(AnimationFile.ToU16(Math.Max(frame - 1, 0) * frameTime, 0, duration));
                        AnimationFile.WriteVector(writer, position, SecondLifeAnimation.MaximumPelvisOffset);
                    }
                }
            }

            // No constraints
            writer.Write(0);
            writer.Flush();
            return stream.ToArray();
        }

        private static string Take(string[] lines, ref int next) =>
            next < lines.Length ? lines[next++] : throw new BvhException("The file ends too early.", next);

        private static string Expect(string[] lines, ref int next, string start)
        {
            var line = Take(lines, ref next);
            return line.StartsWith(start, StringComparison.Ordinal) ? line : throw new BvhException($"\"{start}\" was expected here.", next);
        }

        private static string[] Words(string line) => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        private static bool TryNumber(string word, out float value) =>
            float.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);

        [GeneratedRegex("[XYZ](?:position|rotation)")]
        private static partial Regex ChannelName();
    }
}
