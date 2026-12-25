using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Three angles in degrees about the lines through a joint: front to back (X), left to right (Y), down to up (Z).</summary>
    public sealed record JointTurn(float X, float Y, float Z)
    {
        [JsonIgnore]
        public bool IsNone => X == 0f && Y == 0f && Z == 0f;

        /// <summary>The same movement on the other side of the body.</summary>
        public JointTurn Mirror() => new(-X, Y, -Z);

        public Quaternion ToRotation()
        {
            const float Radians = MathF.PI / 180f;
            var x = Quaternion.CreateFromAxisAngle(Vector3.UnitX, X * Radians);
            var y = Quaternion.CreateFromAxisAngle(Vector3.UnitY, Y * Radians);
            var z = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, Z * Radians);
            return Quaternion.Concatenate(Quaternion.Concatenate(x, y), z);
        }
    }

    /// <summary>A pose by name: how each joint is turned away from standing with the arms held out.</summary>
    public sealed class SavedAvatarPose
    {
        public string Name { get; set; } = string.Empty;

        public Dictionary<string, JointTurn> Joints { get; set; } = [];

        /// <summary>How far the hips are above (or below) where they are when standing, in metres.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public float Height { get; set; }
    }

    /// <summary>The joints a person can turn, in groups with plain names.</summary>
    public static class PoseJoints
    {
        public static IReadOnlyList<string> Groups { get; } =
            ["Head and neck", "Body", "Left arm", "Right arm", "Left hand", "Right hand", "Left leg", "Right leg", "Face", "Tail", "Wings", "Hind legs"];

        private static readonly Dictionary<string, string> s_names = new(StringComparer.Ordinal)
        {
            ["mPelvis"] = "Hips (the whole body)",
            ["mTorso"] = "Belly",
            ["mChest"] = "Chest",
            ["mSpine1"] = "Spine 1",
            ["mSpine2"] = "Spine 2",
            ["mSpine3"] = "Spine 3",
            ["mSpine4"] = "Spine 4",
            ["mCollar"] = "Collarbone",
            ["mShoulder"] = "Upper arm",
            ["mElbow"] = "Forearm",
            ["mWrist"] = "Hand",
            ["mHip"] = "Thigh",
            ["mKnee"] = "Lower leg",
            ["mAnkle"] = "Foot",
            ["mFoot"] = "Front of the foot",
            ["mToe"] = "Toes",
            ["mEye"] = "Eye",
            ["mFaceRoot"] = "Whole face",
            ["mWingsRoot"] = "Both wings",
            ["mHindLimbsRoot"] = "Both hind legs",
        };

        /// <summary>The group a joint belongs to, or null for one that no one turns.</summary>
        public static string? GroupOf(string joint)
        {
            var left = joint.EndsWith("Left", StringComparison.Ordinal);
            return joint switch
            {
                "mNeck" or "mHead" or "mSkull" or "mEyeLeft" or "mEyeRight" => "Head and neck",
                "mPelvis" or "mTorso" or "mChest" or "mGroin" => "Body",
                _ when joint.StartsWith("mSpine", StringComparison.Ordinal) => "Body",
                _ when joint.StartsWith("mHand", StringComparison.Ordinal) => left ? "Left hand" : "Right hand",
                _ when joint.StartsWith("mFace", StringComparison.Ordinal) => "Face",
                _ when joint.StartsWith("mTail", StringComparison.Ordinal) => "Tail",
                _ when joint.StartsWith("mWing", StringComparison.Ordinal) => "Wings",
                _ when joint.StartsWith("mHind", StringComparison.Ordinal) => "Hind legs",
                _ when StartsWithAny(joint, "mCollar", "mShoulder", "mElbow", "mWrist") => left ? "Left arm" : "Right arm",
                _ when StartsWithAny(joint, "mHip", "mKnee", "mAnkle", "mFoot", "mToe") => left ? "Left leg" : "Right leg",
                _ => null,
            };
        }

        private static bool StartsWithAny(string joint, params ReadOnlySpan<string> starts)
        {
            foreach (var start in starts)
            {
                if (joint.StartsWith(start, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The joint in words: "mHandIndex1Left" is "Index 1 left".</summary>
        public static string NameOf(string joint)
        {
            if (s_names.TryGetValue(joint, out var known))
            {
                return known;
            }

            var side = joint.EndsWith("Left", StringComparison.Ordinal) ? " left" : joint.EndsWith("Right", StringComparison.Ordinal) ? " right" : string.Empty;
            var stem = side.Length == 0 ? joint : joint[..^(side.Length - 1)];
            if (s_names.TryGetValue(stem, out known))
            {
                // The arms and legs have a group for each side
                return stem == "mEye" ? known + side : known;
            }

            stem = stem.StartsWith("mFace", StringComparison.Ordinal) || stem.StartsWith("mHand", StringComparison.Ordinal) ? stem[5..]
                : stem.StartsWith("mHindLimb", StringComparison.Ordinal) ? "Leg" + stem[9..]
                : stem.TrimStart('m');
            var words = new StringBuilder();
            foreach (var c in stem)
            {
                if (words.Length > 0 && (char.IsUpper(c) || (char.IsDigit(c) && char.IsDigit(words[^1]) == false)))
                {
                    words.Append(' ');
                }

                words.Append(words.Length == 0 ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c));
            }

            return joint.StartsWith("mHand", StringComparison.Ordinal) ? words.ToString() : words + side;
        }

        /// <summary>The same joint on the other side of the body, or null for one in the middle.</summary>
        public static string? OtherSide(string joint) =>
            joint.EndsWith("Left", StringComparison.Ordinal) ? string.Concat(joint.AsSpan(0, joint.Length - 4), "Right")
            : joint.EndsWith("Right", StringComparison.Ordinal) ? string.Concat(joint.AsSpan(0, joint.Length - 5), "Left")
            : null;

        /// <summary>The joints of a group from the body outwards.</summary>
        public static IReadOnlyList<string> InGroup(SecondLifeSkeleton skeleton, string group) =>
            skeleton.Bones.Take(skeleton.CollisionVolumeStart).Select(static bone => bone.Name).Where(name => GroupOf(name) == group).ToArray();
    }

    /// <summary>
    /// A pose one avatar is held in on this screen: where the joints were when it began, and how each has been turned since.
    /// </summary>
    public sealed class AvatarPoseHold
    {
        private readonly SecondLifeSkeleton _skeleton;
        private readonly Quaternion?[] _rotations;
        private readonly Vector3?[] _positions;
        private readonly Dictionary<string, JointTurn> _turns = new(StringComparer.Ordinal);
        private volatile SecondLifeAnimationSample _sample;

        /// <param name="start">How the avatar stands at the moment; null begins with the arms held out.</param>
        public AvatarPoseHold(SecondLifeSkeleton skeleton, SecondLifeAnimationSample? start)
        {
            _skeleton = skeleton;
            _rotations = new Quaternion?[skeleton.Bones.Count];
            _positions = new Vector3?[skeleton.Bones.Count];
            if (start is not null)
            {
                Array.Copy(start.Rotations, _rotations, Math.Min(start.Rotations.Length, _rotations.Length));
                Array.Copy(start.Positions, _positions, Math.Min(start.Positions.Length, _positions.Length));
            }

            IsFrozen = start is not null;
            _sample = Build();
        }

        private AvatarPoseHold(AvatarPoseHold other)
        {
            _skeleton = other._skeleton;
            _rotations = other._rotations;
            _positions = other._positions;
            _turns = new Dictionary<string, JointTurn>(other._turns, StringComparer.Ordinal);
            IsFrozen = other.IsFrozen;
            Height = other.Height;
            _sample = other._sample;
        }

        /// <summary>The same pose, which can be turned on its own.</summary>
        public AvatarPoseHold Copy() => new(this);

        /// <summary>The hold began with what the avatar was doing.</summary>
        public bool IsFrozen { get; }

        /// <summary>What the renderer shows. It is replaced as a whole, so other threads may read it.</summary>
        public SecondLifeAnimationSample Sample => _sample;

        public IReadOnlyDictionary<string, JointTurn> Turns => _turns;

        /// <summary>How far the hips are moved up, in metres; below 0 is down.</summary>
        public float Height { get; private set; }

        public void SetHeight(float metres)
        {
            Height = Math.Clamp(metres, -LargestHeight, LargestHeight);
            _sample = Build();
        }

        public const float LargestHeight = 2f;

        public JointTurn TurnOf(string joint) => _turns.GetValueOrDefault(joint, s_none);

        private static readonly JointTurn s_none = new(0f, 0f, 0f);

        public void Turn(string joint, JointTurn turn)
        {
            SetTurn(joint, turn);
            _sample = Build();
        }

        /// <summary>Puts a whole pose in place of the turns so far.</summary>
        public void TurnAll(IEnumerable<KeyValuePair<string, JointTurn>> turns, float height = 0f)
        {
            _turns.Clear();
            Height = Math.Clamp(height, -LargestHeight, LargestHeight);
            foreach (var (joint, turn) in turns)
            {
                SetTurn(joint, turn);
            }

            _sample = Build();
        }

        private void SetTurn(string joint, JointTurn turn)
        {
            if (_skeleton.TryGetBone(joint, out _) == false)
            {
                return;
            }

            if (turn.IsNone)
            {
                _turns.Remove(joint);
            }
            else
            {
                _turns[joint] = turn;
            }
        }

        private SecondLifeAnimationSample Build()
        {
            var rotations = (Quaternion?[])_rotations.Clone();
            foreach (var (joint, turn) in _turns)
            {
                var bone = _skeleton.IndexOf(joint);
                // About the joint's own lines, so a twist of the arm stays one wherever the arm points
                rotations[bone] = Quaternion.Concatenate(turn.ToRotation(), rotations[bone] ?? Quaternion.CreateFromRotationMatrix(_skeleton.Bones[bone].RestRotation));
            }

            var positions = (Vector3?[])_positions.Clone();
            if (Height != 0f)
            {
                var hips = _skeleton.IndexOf("mPelvis");
                positions[hips] = (positions[hips] ?? _skeleton.Bones[hips].Position) + new Vector3(0f, 0f, Height);
            }

            return new SecondLifeAnimationSample(rotations, positions);
        }
    }

    /// <summary>The poses that come with the viewer and those the user kept, one file in the account's folder.</summary>
    public sealed class AvatarPoseStore
    {
        public const string FileName = "poses.json";

        private static readonly JsonSerializerOptions s_options = new() { WriteIndented = true };

        public List<SavedAvatarPose> Poses { get; set; } = [];

        public static IReadOnlyList<SavedAvatarPose> BuiltIn { get; } =
        [
            Both("Arms held out", 0f),
            Both("Arms a little down", 0f, ("mShoulderLeft", -45, 0, 0)),
            Both("Arms at the sides", 0f, ("mShoulderLeft", -78, 0, 0), ("mElbowLeft", 0, 0, -8)),
            Both("Arms forward", 0f, ("mShoulderLeft", 0, 0, -85)),
            Both("Arms up", 0f, ("mCollarLeft", 15, 0, 0), ("mShoulderLeft", 65, 0, 0)),
            Both("Hands on the hips", 0f, ("mShoulderLeft", -45, 0, 0), ("mElbowLeft", -85, 0, 0), ("mWristLeft", 25, 0, 0)),
            Both("Legs apart", -0.05f, ("mShoulderLeft", -45, 0, 0), ("mHipLeft", 20, 0, 0), ("mAnkleLeft", -20, 0, 0)),
            Both("Sitting", -0.47f, ("mShoulderLeft", -70, 0, -15), ("mElbowLeft", 0, 0, -45), ("mHipLeft", 0, -88, 0), ("mKneeLeft", 0, 88, 0)),
            Both("Kneeling", -0.42f, ("mShoulderLeft", -75, 0, 0), ("mKneeLeft", 0, 95, 0), ("mAnkleLeft", 0, 45, 0)),
        ];

        private static SavedAvatarPose Both(string name, float height, params ReadOnlySpan<(string Joint, float X, float Y, float Z)> left)
        {
            var pose = new SavedAvatarPose { Name = name, Height = height };
            foreach (var (joint, x, y, z) in left)
            {
                var turn = new JointTurn(x, y, z);
                pose.Joints[joint] = turn;
                pose.Joints[PoseJoints.OtherSide(joint)!] = turn.Mirror();
            }

            return pose;
        }

        public SavedAvatarPose? Find(string name) => Poses.Find(pose => string.Equals(pose.Name, name, StringComparison.CurrentCultureIgnoreCase));

        /// <summary>Keeps a pose; one with the same name is replaced.</summary>
        public void Keep(string name, IReadOnlyDictionary<string, JointTurn> joints, float height)
        {
            Poses.RemoveAll(pose => string.Equals(pose.Name, name, StringComparison.CurrentCultureIgnoreCase));
            Poses.Add(new SavedAvatarPose { Name = name, Height = height, Joints = new Dictionary<string, JointTurn>(joints, StringComparer.Ordinal) });
            Poses.Sort(static (left, right) => string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase));
        }

        public string Serialize() => JsonSerializer.Serialize(this, s_options);

        /// <summary>Reads a kept file, leaving out what is damaged. Null when it is no such file.</summary>
        public static AvatarPoseStore? Parse(string json)
        {
            try
            {
                if (JsonSerializer.Deserialize<AvatarPoseStore>(json, s_options) is not { } store)
                {
                    return null;
                }

                store.Poses = [.. (store.Poses ?? []).Where(static pose => pose is { Name.Length: > 0, Joints: not null })];
                foreach (var pose in store.Poses)
                {
                    pose.Joints = pose.Joints
                        .Where(static pair => pair.Value is { } turn && float.IsFinite(turn.X) && float.IsFinite(turn.Y) && float.IsFinite(turn.Z))
                        .ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.Ordinal);
                }

                return store;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
