using System.Numerics;
using System.Text;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>What the official animation preview lets the maker choose; times in seconds.</summary>
    public sealed record AnimationSettings(int Priority, bool Loop, float LoopIn, float LoopOut, float EaseIn, float EaseOut, uint HandPose, string Emote)
    {
        /// <summary>Loop points in order and inside the animation; without a loop the eases share its length (validateEaseIn, validateEaseOut).</summary>
        public AnimationSettings Fit(float duration)
        {
            var loopOut = Math.Clamp(LoopOut, 0, duration);
            var easeIn = Math.Max(EaseIn, 0);
            var easeOut = Math.Max(EaseOut, 0);
            if (Loop == false && easeIn + easeOut > duration)
            {
                var factor = duration / (easeIn + easeOut);
                easeIn *= factor;
                easeOut *= factor;
            }

            return this with
            {
                Priority = Math.Clamp(Priority, 0, AnimationFile.HighestPriority),
                LoopIn = Math.Clamp(LoopIn, 0, loopOut),
                LoopOut = loopOut,
                EaseIn = easeIn,
                EaseOut = easeOut,
            };
        }
    }

    /// <summary>
    /// An animation file whose settings can be changed without touching its keys (LLKeyframeMotion::serialize,
    /// llkeyframemotion.cpp:2046). Works for both versions of the format.
    /// </summary>
    public sealed class AnimationFile
    {
        /// <summary>LLJoint::HIGHEST_PRIORITY.</summary>
        public const int HighestPriority = 4;

        /// <summary>The faces an animation can bring along: the official preview's names and what the file holds (llanimationstates.cpp:233-251).</summary>
        public static readonly IReadOnlyList<(string Label, string Name)> Emotes =
        [
            ("(None)", string.Empty),
            ("Aaaaah", "express_open_mouth"),
            ("Afraid", "express_afraid_emote"),
            ("Angry", "express_anger_emote"),
            ("Big smile", "express_toothsmile"),
            ("Bored", "express_bored_emote"),
            ("Cry", "express_cry_emote"),
            ("Disdain", "express_disdain"),
            ("Embarrassed", "express_embarrassed_emote"),
            ("Frown", "express_frown"),
            ("Kiss", "express_kiss"),
            ("Laugh", "express_laugh_emote"),
            ("Plllppt", "express_tongue_out"),
            ("Repulsed", "express_repulsed_emote"),
            ("Sad", "express_sad_emote"),
            ("Shrug", "express_shrug_emote"),
            ("Smile", "express_smile"),
            ("Surprise", "express_surprise_emote"),
            ("Wink", "express_wink_emote"),
            ("Worry", "express_worry_emote"),
        ];

        private readonly byte[] _data;
        private readonly ushort _version;
        private readonly ushort _subVersion;
        private readonly int _bodyStart;
        private readonly List<int> _priorityOffsets = [];

        private AnimationFile(byte[] data)
        {
            _data = data;
            using var reader = new BinaryReader(new MemoryStream(data, writable: false));
            _version = reader.ReadUInt16();
            _subVersion = reader.ReadUInt16();
            var priority = reader.ReadInt32();
            Duration = reader.ReadSingle();
            var emote = ReadText(reader);
            var loopIn = reader.ReadSingle();
            var loopOut = reader.ReadSingle();
            var loop = reader.ReadInt32() != 0;
            Settings = new AnimationSettings(priority, loop, loopIn, loopOut, reader.ReadSingle(), reader.ReadSingle(), reader.ReadUInt32(), emote);
            JointCount = reader.ReadInt32();
            _bodyStart = (int)reader.BaseStream.Position;
            var keySize = _version == 0 ? 4 * sizeof(float) : 4 * sizeof(ushort);
            for (var joint = 0; joint < JointCount; joint++)
            {
                ReadText(reader);
                _priorityOffsets.Add((int)reader.BaseStream.Position);
                reader.ReadInt32();
                for (var curve = 0; curve < 2; curve++)
                {
                    var keys = reader.ReadInt32();
                    KeyCount += keys;
                    reader.BaseStream.Seek((long)keys * keySize, SeekOrigin.Current);
                }
            }
        }

        public AnimationSettings Settings { get; }

        public float Duration { get; }

        public int JointCount { get; }

        public int KeyCount { get; }

        /// <exception cref="InvalidDataException">Not an animation the viewer can play.</exception>
        public static AnimationFile Read(byte[] data)
        {
            // Checks everything the walk above takes for granted
            _ = SecondLifeAnimation.Load(data);
            return new AnimationFile(data);
        }

        /// <summary>The file with other settings. Each joint's priority moves with the animation's (LLKeyframeMotion::setPriority).</summary>
        public byte[] With(AnimationSettings settings)
        {
            settings = settings.Fit(Duration);
            using var stream = new MemoryStream(_data.Length + 64);
            using var writer = new BinaryWriter(stream);
            WriteHeader(writer, _version, _subVersion, Duration, JointCount, settings);
            var body = _data[_bodyStart..];
            var change = settings.Priority - Settings.Priority;
            if (change != 0)
            {
                foreach (var offset in _priorityOffsets)
                {
                    var place = body.AsSpan(offset - _bodyStart, sizeof(int));
                    BitConverter.TryWriteBytes(place, Math.Clamp(BitConverter.ToInt32(place) + change, 0, HighestPriority));
                }
            }

            writer.Write(body);
            writer.Flush();
            return stream.ToArray();
        }

        /// <summary>The same animation with left and right swapped, or played faster or slower.</summary>
        /// <exception cref="InvalidDataException">It would become longer than the viewer plays.</exception>
        public AnimationFile Change(bool mirrored, float speed)
        {
            var duration = Duration / speed;
            if (duration > SecondLifeAnimation.MaximumDuration)
            {
                throw new InvalidDataException($"This slow it takes {duration:0.#} seconds. An animation can be {SecondLifeAnimation.MaximumDuration:0} seconds long.");
            }

            using var stream = new MemoryStream(_data.Length + 64);
            using var writer = new BinaryWriter(stream);
            using var reader = new BinaryReader(new MemoryStream(_data, _bodyStart, _data.Length - _bodyStart, writable: false));
            WriteHeader(writer, _version, _subVersion, duration, JointCount, Settings with
            {
                LoopIn = Settings.LoopIn / speed,
                LoopOut = Settings.LoopOut / speed,
                HandPose = mirrored ? MirrorHandPose(Settings.HandPose) : Settings.HandPose,
            });
            for (var joint = 0; joint < JointCount; joint++)
            {
                var name = ReadText(reader);
                WriteText(writer, mirrored ? OtherSide(name) : name);
                writer.Write(reader.ReadInt32());
                CopyKeys(reader, writer, mirrored, speed, isRotation: true);
                CopyKeys(reader, writer, mirrored, speed, isRotation: false);
            }

            CopyConstraints(reader, writer, mirrored, speed);
            writer.Flush();
            return Read(stream.ToArray());
        }

        /// <summary>Seen in a mirror, turns about the lines to the front and upwards go the other way, and so do places to the side.</summary>
        private void CopyKeys(BinaryReader reader, BinaryWriter writer, bool mirrored, float speed, bool isRotation)
        {
            var count = reader.ReadInt32();
            writer.Write(count);
            for (var key = 0; key < count; key++)
            {
                if (_version == 0)
                {
                    writer.Write(reader.ReadSingle() / speed);
                }
                else
                {
                    // A share of the length, which stays the same
                    writer.Write(reader.ReadUInt16());
                }

                for (var axis = 0; axis < 3; axis++)
                {
                    var turns = mirrored && (axis == 1) != isRotation;
                    if (_version == 0)
                    {
                        var value = reader.ReadSingle();
                        writer.Write(turns ? -value : value);
                    }
                    else
                    {
                        var value = reader.ReadUInt16();
                        writer.Write(turns ? (ushort)(ushort.MaxValue - value) : value);
                    }
                }
            }
        }

        private static void CopyConstraints(BinaryReader reader, BinaryWriter writer, bool mirrored, float speed)
        {
            const int NameLength = 16;
            if (reader.BaseStream.Length - reader.BaseStream.Position < sizeof(int))
            {
                writer.Write(0);
                return;
            }

            var count = reader.ReadInt32();
            count = count is > 0 and <= 10 ? count : 0;
            writer.Write(count);
            for (var constraint = 0; constraint < count; constraint++)
            {
                writer.Write(reader.ReadUInt16());
                CopyVolume();
                CopyPlace();
                CopyVolume();
                CopyPlace();
                CopyPlace();
                for (var time = 0; time < 4; time++)
                {
                    writer.Write(reader.ReadSingle() / speed);
                }
            }

            void CopyVolume()
            {
                var name = reader.ReadBytes(NameLength);
                if (mirrored)
                {
                    var end = Array.IndexOf(name, (byte)0);
                    var other = Encoding.UTF8.GetBytes(OtherSide(Encoding.UTF8.GetString(name, 0, end < 0 ? name.Length : end)));
                    if (other.Length <= NameLength)
                    {
                        name = new byte[NameLength];
                        other.CopyTo(name, 0);
                    }
                }

                writer.Write(name);
            }

            void CopyPlace()
            {
                writer.Write(reader.ReadSingle());
                var side = reader.ReadSingle();
                writer.Write(mirrored ? -side : side);
                writer.Write(reader.ReadSingle());
            }
        }

        /// <summary>The joint or body part on the other side: mHipLeft and mHipRight, L_HAND and R_HAND, LEFT_PEC and RIGHT_PEC.</summary>
        internal static string OtherSide(string name)
        {
            ReadOnlySpan<(string Left, string Right)> starts = [("L_", "R_"), ("LEFT_", "RIGHT_")];
            foreach (var (left, right) in starts)
            {
                if (name.StartsWith(left, StringComparison.Ordinal))
                {
                    return right + name[left.Length..];
                }

                if (name.StartsWith(right, StringComparison.Ordinal))
                {
                    return left + name[right.Length..];
                }
            }

            return Services.PoseJoints.OtherSide(name) ?? name;
        }

        /// <summary>Only the poses of one hand that both hands have can change sides (SecondLifeAnimation.HandPoseNames).</summary>
        public static uint MirrorHandPose(uint pose) => pose switch
        {
            >= 4 and <= 6 => pose + 3,
            >= 7 and <= 9 => pose - 3,
            _ => pose,
        };

        internal static void WriteHeader(BinaryWriter writer, ushort version, ushort subVersion, float duration, int joints, AnimationSettings settings)
        {
            writer.Write(version);
            writer.Write(subVersion);
            writer.Write(settings.Priority);
            writer.Write(duration);
            WriteText(writer, settings.Emote);
            writer.Write(settings.LoopIn);
            writer.Write(settings.LoopOut);
            writer.Write(settings.Loop ? 1 : 0);
            writer.Write(settings.EaseIn);
            writer.Write(settings.EaseOut);
            writer.Write(settings.HandPose);
            writer.Write(joints);
        }

        internal static void WriteText(BinaryWriter writer, string text)
        {
            writer.Write(Encoding.UTF8.GetBytes(text));
            writer.Write((byte)0);
        }

        internal static void WriteVector(BinaryWriter writer, Vector3 value, float limit)
        {
            writer.Write(ToU16(value.X, -limit, limit));
            writer.Write(ToU16(value.Y, -limit, limit));
            writer.Write(ToU16(value.Z, -limit, limit));
        }

        /// <summary>To the nearest step. The official loader rounds and then cuts, which can end one step lower.</summary>
        internal static ushort ToU16(float value, float lower, float upper) =>
            (ushort)MathF.Round((Math.Clamp(value, lower, upper) - lower) / (upper - lower) * ushort.MaxValue);

        private static string ReadText(BinaryReader reader)
        {
            var bytes = new List<byte>();
            while (reader.ReadByte() is var value and not 0)
            {
                bytes.Add(value);
            }

            return Encoding.UTF8.GetString([.. bytes]);
        }
    }
}
