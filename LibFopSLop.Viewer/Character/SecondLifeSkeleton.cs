using System.Globalization;
using System.Numerics;
using System.Xml;
using System.Xml.Linq;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>One joint in the viewer avatar skeleton, in XML depth-first order.</summary>
    public sealed class SecondLifeSkeletonBone
    {
        internal SecondLifeSkeletonBone(
            int index,
            int depthFirstIndex,
            string name,
            IReadOnlyList<string> aliases,
            int parentIndex,
            Vector3 position,
            Vector3 rotationDegrees,
            Vector3 scale,
            Vector3 pivot,
            bool isBaseSupport)
        {
            Index = index;
            DepthFirstIndex = depthFirstIndex;
            Name = name;
            Aliases = aliases;
            ParentIndex = parentIndex;
            DefaultPosition = position;
            // The avatar stands at its pelvis (LLAvatarAppearance::buildCharacter, llavatarappearance.cpp:878)
            Position = parentIndex < 0 ? Vector3.Zero : position;
            RotationDegrees = rotationDegrees;
            Scale = scale;
            Pivot = pivot;
            IsBaseSupport = isBaseSupport;
            RestRotation = SecondLifeSkeleton.CreateRotation(rotationDegrees);
        }

        /// <summary>
        /// <see cref="SecondLifeSkeleton.CreateRotation"/> of <see cref="RotationDegrees"/>, built once: every
        /// un-animated joint used to rebuild three axis-angle matrices (with sin/cos) on every animation tick.
        /// </summary>
        public Matrix4x4 RestRotation { get; }

        public int Index { get; }

        public int DepthFirstIndex { get; }

        public string Name { get; }

        public IReadOnlyList<string> Aliases { get; }

        /// <summary>Parent joint index, or -1 for a top-level bone whose parent is the implicit root.</summary>
        public int ParentIndex { get; }

        /// <summary>Where the joint rests. The pelvis is at the avatar's own position, not at the 1.067 m of the file.</summary>
        public Vector3 Position { get; }

        /// <summary>The file's position, which tells whether a mesh moves the joint (LLJoint::getDefaultPosition, llavatarappearance.cpp:641).</summary>
        public Vector3 DefaultPosition { get; }

        /// <summary>Euler angles in degrees, applied X then Y then Z (the viewer's mayaQ XYZ order).</summary>
        public Vector3 RotationDegrees { get; }

        public Vector3 Scale { get; }

        public Vector3 Pivot { get; }

        public bool IsBaseSupport { get; }

        internal List<int> ChildIndexes { get; } = [];
    }

    /// <summary>The viewer's avatar_skeleton.xml, including the implicit root joint used by skinning.</summary>
    public sealed class SecondLifeSkeleton
    {
        public const string DefaultFileName = "avatar_skeleton.xml";

        private readonly Dictionary<string, int> _indexByName;

        private SecondLifeSkeleton(IReadOnlyList<SecondLifeSkeletonBone> bones, IReadOnlyList<int> topLevelIndexes, int collisionVolumeStart)
        {
            Bones = bones;
            TopLevelIndexes = topLevelIndexes;
            CollisionVolumeStart = collisionVolumeStart;
            _indexByName = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var bone in bones)
            {
                _indexByName[bone.Name] = bone.Index;
                foreach (var alias in bone.Aliases)
                {
                    _indexByName.TryAdd(alias, bone.Index);
                }
            }
        }

        public IReadOnlyList<SecondLifeSkeletonBone> Bones { get; }

        public IReadOnlyList<int> TopLevelIndexes { get; }

        /// <summary>
        /// Index of the first collision volume (LLAvatarJointCollisionVolume); volumes run from here to the end of
        /// <see cref="Bones"/>, in document order like LLVOAvatar::mCollisionVolumes.
        /// </summary>
        public int CollisionVolumeStart { get; }

        public static SecondLifeSkeleton LoadDefault()
        {
            return Load(ViewerCharacterAssets.Open(DefaultFileName));
        }

        public static SecondLifeSkeleton Load(Stream stream)
        {
            ArgumentNullException.ThrowIfNull(stream);

            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreWhitespace = true,
                IgnoreComments = true,
            };
            using var reader = XmlReader.Create(stream, settings);
            var document = XDocument.Load(reader);

            var root = document.Root;
            if (root is null || string.Equals(root.Name.LocalName, "linden_skeleton", StringComparison.Ordinal) == false)
            {
                throw new InvalidDataException("The avatar skeleton document has no linden_skeleton root.");
            }

            var bones = new List<SecondLifeSkeletonBone>();
            var topLevelIndexes = new List<int>();
            foreach (var element in root.Elements())
            {
                if (string.Equals(element.Name.LocalName, "bone", StringComparison.Ordinal) == true)
                {
                    topLevelIndexes.Add(ParseBone(element, -1, bones));
                }
            }

            var expectedBones = ParseIntAttribute(root, "num_bones", 0);
            if (expectedBones > 0 && expectedBones != bones.Count)
            {
                throw new InvalidDataException($"The avatar skeleton declares {expectedBones} bones but contains {bones.Count}.");
            }

            // Fitted meshes also weight collision volumes. Append them to preserve the existing
            // skeletal joint indices used by animation and classic avatar meshes.
            var collisionVolumeStart = bones.Count;
            var parentIndexes = bones.ToDictionary(bone => bone.Name, bone => bone.Index, StringComparer.Ordinal);
            foreach (var volume in root.Descendants("collision_volume"))
            {
                var parentName = (string?)volume.Parent?.Attribute("name");
                if (parentName is null || !parentIndexes.TryGetValue(parentName, out var parentIndex))
                {
                    throw new InvalidDataException("An avatar collision volume has no skeletal parent.");
                }

                ParseBone(volume, parentIndex, bones);
            }

            return new SecondLifeSkeleton(bones.AsReadOnly(), topLevelIndexes.AsReadOnly(), collisionVolumeStart);
        }

        public bool TryGetBone(string name, out SecondLifeSkeletonBone bone)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (_indexByName.TryGetValue(name, out var index) == true)
            {
                bone = Bones[index];
                return true;
            }

            bone = null!;
            return false;
        }

        public int IndexOf(string name)
        {
            return _indexByName.TryGetValue(name, out var index) == true ? index : -1;
        }

        /// <summary>
        /// Builds world transforms for the skeleton after visual-parameter distortions. Distortion arrays are indexed
        /// by <see cref="SecondLifeSkeletonBone.Index"/> and add to the XML position and scale, matching
        /// LLPolySkeletalDistortion::apply.
        /// </summary>
        public SecondLifeSkeletonPose CreatePose(
            IReadOnlyList<Vector3>? positionOffsets = null,
            IReadOnlyList<Vector3>? scaleOffsets = null,
            SecondLifeAnimationSample? animation = null,
            IReadOnlyList<Vector3>? positionOverrides = null,
            IReadOnlyList<Vector3>? scaleOverrides = null,
            IReadOnlyList<Matrix4x4>? rotationOverrides = null,
            SecondLifeJointOverrides? jointOverrides = null)
        {
            var pose = CreatePoseBuffer();
            PopulatePose(pose, positionOffsets, scaleOffsets, animation, positionOverrides, scaleOverrides, rotationOverrides, jointOverrides);
            return pose;
        }

        internal SecondLifeSkeletonPose CreatePoseBuffer()
        {
            return new SecondLifeSkeletonPose(Bones.Count);
        }

        /// <summary>
        /// Writes the pose into an existing pose object's arrays. Callers that only consume the pose
        /// synchronously (such as animesh palette evaluation) reuse one scratch pose to avoid allocating
        /// six bone-sized arrays per object per tick.
        /// </summary>
        internal void PopulatePose(
            SecondLifeSkeletonPose pose,
            IReadOnlyList<Vector3>? positionOffsets = null,
            IReadOnlyList<Vector3>? scaleOffsets = null,
            SecondLifeAnimationSample? animation = null,
            IReadOnlyList<Vector3>? positionOverrides = null,
            IReadOnlyList<Vector3>? scaleOverrides = null,
            IReadOnlyList<Matrix4x4>? rotationOverrides = null,
            SecondLifeJointOverrides? jointOverrides = null)
        {
            ArgumentNullException.ThrowIfNull(pose);
            if (pose.LocalPositions.Length != Bones.Count)
            {
                throw new ArgumentException("Pose bone count must match the skeleton bone count.", nameof(pose));
            }
            if (positionOffsets is not null && positionOffsets.Count != Bones.Count)
            {
                throw new ArgumentException("Position offset count must match the skeleton bone count.", nameof(positionOffsets));
            }
            if (scaleOffsets is not null && scaleOffsets.Count != Bones.Count)
            {
                throw new ArgumentException("Scale offset count must match the skeleton bone count.", nameof(scaleOffsets));
            }
            if (positionOverrides is not null && positionOverrides.Count != Bones.Count)
            {
                throw new ArgumentException("Position override count must match the skeleton bone count.", nameof(positionOverrides));
            }
            if (scaleOverrides is not null && scaleOverrides.Count != Bones.Count)
            {
                throw new ArgumentException("Scale override count must match the skeleton bone count.", nameof(scaleOverrides));
            }
            if (rotationOverrides is not null && rotationOverrides.Count != Bones.Count)
            {
                throw new ArgumentException("Rotation override count must match the skeleton bone count.", nameof(rotationOverrides));
            }

            for (var index = 0; index < Bones.Count; index++)
            {
                var bone = Bones[index];
                var animatedPosition = animation?.PositionFor(index);
                var animatedRotation = animation?.RotationFor(index);
                // .anm position keys are absolute parent-relative joint positions (LLJointState),
                // so a key replaces the skeleton rest position and visual-parameter position deltas.
                // Joints without a position curve keep the rest pose. Worn mesh joint overrides replace
                // the shape-distorted position (LLJoint::setPosition with attachment overrides), but
                // LLPose::apply sets animated positions without them, so position keys still win.
                var position = positionOverrides is not null
                    ? positionOverrides[index]
                    : animatedPosition is { } keyedPosition
                        ? keyedPosition
                        : jointOverrides?.PositionFor(index) is { } overriddenPosition
                            ? overriddenPosition
                            : bone.Position + (positionOffsets is null ? Vector3.Zero : positionOffsets[index]);
                var scale = scaleOverrides is not null
                    ? scaleOverrides[index]
                    : jointOverrides?.IsScaleLocked(index) == true
                        ? bone.Scale
                        : bone.Scale + (scaleOffsets is null ? Vector3.Zero : scaleOffsets[index]);
                pose.LocalPositions[index] = position;
                pose.LocalScales[index] = scale;
                pose.LocalRotations[index] = rotationOverrides is not null
                    ? rotationOverrides[index]
                    : animatedRotation is { } rotation
                        ? Matrix4x4.CreateFromQuaternion(rotation)
                        : bone.RestRotation;

                if (bone.ParentIndex < 0)
                {
                    // The active pelvis fixup raises the avatar's render position, carrying every joint.
                    pose.WorldPositions[index] = position + new Vector3(0, 0, jointOverrides?.PelvisFixup ?? 0);
                    pose.WorldRotations[index] = pose.LocalRotations[index];
                }
                else
                {
                    var parentIndex = bone.ParentIndex;
                    var parentScale = pose.LocalScales[parentIndex];
                    var scaledPosition = new Vector3(
                        position.X * parentScale.X,
                        position.Y * parentScale.Y,
                        position.Z * parentScale.Z);
                    pose.WorldPositions[index] = pose.WorldPositions[parentIndex] + Vector3.Transform(scaledPosition, pose.WorldRotations[parentIndex]);
                    pose.WorldRotations[index] = pose.LocalRotations[index] * pose.WorldRotations[parentIndex];
                }

                pose.WorldMatrices[index] = ComposeScaleRotationTranslation(
                    pose.LocalScales[index],
                    pose.WorldRotations[index],
                    pose.WorldPositions[index]);
            }
        }

        /// <summary>
        /// <c>CreateScale(scale) * rotation * CreateTranslation(translation)</c> without the two general 4x4
        /// multiplies: scale multiplies rotation rows 1-3, then each row r becomes (r.xyz + r.w * translation, r.w).
        /// Equal to the product form for any <paramref name="rotation"/> (the dropped terms are exact zeros).
        /// </summary>
        internal static Matrix4x4 ComposeScaleRotationTranslation(Vector3 scale, in Matrix4x4 rotation, Vector3 translation)
        {
            var row1 = new Vector4(rotation.M11, rotation.M12, rotation.M13, rotation.M14) * scale.X;
            var row2 = new Vector4(rotation.M21, rotation.M22, rotation.M23, rotation.M24) * scale.Y;
            var row3 = new Vector4(rotation.M31, rotation.M32, rotation.M33, rotation.M34) * scale.Z;
            var row4 = new Vector4(rotation.M41, rotation.M42, rotation.M43, rotation.M44);
            var offset = new Vector4(translation, 0f);
            row1 += offset * row1.W;
            row2 += offset * row2.W;
            row3 += offset * row3.W;
            row4 += offset * row4.W;
            return new Matrix4x4(
                row1.X, row1.Y, row1.Z, row1.W,
                row2.X, row2.Y, row2.Z, row2.W,
                row3.X, row3.Y, row3.Z, row3.W,
                row4.X, row4.Y, row4.Z, row4.W);
        }

        public static Matrix4x4 CreateRotation(Vector3 degrees)
        {
            var radians = degrees * (MathF.PI / 180f);
            return Matrix4x4.CreateFromAxisAngle(Vector3.UnitX, radians.X)
                * Matrix4x4.CreateFromAxisAngle(Vector3.UnitY, radians.Y)
                * Matrix4x4.CreateFromAxisAngle(Vector3.UnitZ, radians.Z);
        }

        /// <summary>The viewer's totalSkinOffset: the summed pivot of this joint and every base-support ancestor.</summary>
        internal Vector3 TotalSkinOffset(int boneIndex)
        {
            var total = Vector3.Zero;
            var current = boneIndex;
            while (current >= 0)
            {
                var bone = Bones[current];
                if (bone.IsBaseSupport == true)
                {
                    total += bone.Pivot;
                }

                current = bone.ParentIndex;
            }

            return total;
        }

        internal int GetBaseSkeletonAncestor(int boneIndex)
        {
            var parentIndex = Bones[boneIndex].ParentIndex;
            while (parentIndex >= 0 && Bones[parentIndex].ParentIndex >= 0 && Bones[parentIndex].IsBaseSupport == false)
            {
                parentIndex = Bones[parentIndex].ParentIndex;
            }

            return parentIndex;
        }

        private static int ParseBone(XElement element, int parentIndex, List<SecondLifeSkeletonBone> bones)
        {
            var name = ParseStringAttribute(element, "name");
            if (string.IsNullOrEmpty(name) == true)
            {
                throw new InvalidDataException("An avatar skeleton bone has no name.");
            }

            var aliases = ParseStringAttribute(element, "aliases")
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var boneIndex = bones.Count;
            var bone = new SecondLifeSkeletonBone(
                boneIndex,
                bones.Count,
                name,
                Array.AsReadOnly(aliases),
                parentIndex,
                ParseVector3Attribute(element, "pos"),
                ParseVector3Attribute(element, "rot"),
                ParseVector3Attribute(element, "scale", Vector3.One),
                ParseVector3Attribute(element, "pivot"),
                string.Equals(ParseStringAttribute(element, "support", "base"), "base", StringComparison.OrdinalIgnoreCase) == true);
            bones.Add(bone);
            if (parentIndex >= 0)
            {
                bones[parentIndex].ChildIndexes.Add(boneIndex);
            }

            foreach (var child in element.Elements())
            {
                if (string.Equals(child.Name.LocalName, "bone", StringComparison.Ordinal) == true)
                {
                    ParseBone(child, boneIndex, bones);
                }
            }

            return boneIndex;
        }

        internal static string ParseStringAttribute(XElement element, string name, string defaultValue = "")
        {
            var attribute = element.Attribute(name);
            return attribute?.Value ?? defaultValue;
        }

        internal static int ParseIntAttribute(XElement element, string name, int defaultValue)
        {
            var attribute = element.Attribute(name);
            if (attribute is null)
            {
                return defaultValue;
            }

            return int.TryParse(attribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) == true
                ? value
                : defaultValue;
        }

        internal static float ParseFloatAttribute(XElement element, string name, float defaultValue)
        {
            var attribute = element.Attribute(name);
            if (attribute is null)
            {
                return defaultValue;
            }

            return float.TryParse(attribute.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) == true
                ? value
                : defaultValue;
        }

        internal static bool ParseBoolAttribute(XElement element, string name, bool defaultValue)
        {
            var attribute = element.Attribute(name);
            if (attribute is null)
            {
                return defaultValue;
            }

            return bool.TryParse(attribute.Value, out var value) == true ? value : defaultValue;
        }

        internal static Vector3 ParseVector3Attribute(XElement element, string name, Vector3? defaultValue = null)
        {
            var attribute = element.Attribute(name);
            if (attribute is null)
            {
                return defaultValue ?? Vector3.Zero;
            }

            var parts = attribute.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 3
                || float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) == false
                || float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) == false
                || float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z) == false)
            {
                return defaultValue ?? Vector3.Zero;
            }

            return new Vector3(x, y, z);
        }
    }

    /// <summary>
    /// Bone offsets worked out from an appearance: some 700 parameters and their drivers, the same for every pose of an avatar
    /// until it changes its shape. The worn weights are replaced as a whole when they change, so the reference tells them apart.
    /// </summary>
    internal sealed class SecondLifeSkeletonShape(
        byte[] visualParameters,
        IReadOnlyDictionary<int, float>? wornWeights,
        Vector3[] positionOffsets,
        Vector3[] scaleOffsets)
    {
        public Vector3[] PositionOffsets { get; } = positionOffsets;

        public Vector3[] ScaleOffsets { get; } = scaleOffsets;

        public bool IsOf(ReadOnlySpan<byte> parameters, IReadOnlyDictionary<int, float>? weights) =>
            ReferenceEquals(wornWeights, weights) && parameters.SequenceEqual(visualParameters);
    }

    /// <summary>World-space transforms for one distorted skeleton.</summary>
    public sealed class SecondLifeSkeletonPose
    {
        /// <summary>What an avatar's shape does to the bones, from the last time this buffer was posed.</summary>
        internal SecondLifeSkeletonShape? Shape { get; set; }

        internal SecondLifeSkeletonPose(int boneCount)
        {
            LocalPositions = new Vector3[boneCount];
            LocalScales = new Vector3[boneCount];
            LocalRotations = new Matrix4x4[boneCount];
            WorldPositions = new Vector3[boneCount];
            WorldRotations = new Matrix4x4[boneCount];
            WorldMatrices = new Matrix4x4[boneCount];
        }

        /// <summary>
        /// Matrix-only pose for publishing to the renderer/overlay builders. Those consumers only
        /// read <see cref="WorldMatrices"/>; the full local/world transform arrays stay in the
        /// animation tick's reusable scratch pose, so the 30 Hz publish no longer allocates six
        /// bone-sized arrays per avatar.
        /// </summary>
        private SecondLifeSkeletonPose(Matrix4x4[] worldMatrices)
        {
            LocalPositions = Array.Empty<Vector3>();
            LocalScales = Array.Empty<Vector3>();
            LocalRotations = Array.Empty<Matrix4x4>();
            WorldPositions = Array.Empty<Vector3>();
            WorldRotations = Array.Empty<Matrix4x4>();
            WorldMatrices = worldMatrices;
        }

        internal static SecondLifeSkeletonPose CreatePublished(SecondLifeSkeletonPose source)
        {
            ArgumentNullException.ThrowIfNull(source);
            var matrices = GC.AllocateUninitializedArray<Matrix4x4>(source.WorldMatrices.Length);
            source.WorldMatrices.AsSpan().CopyTo(matrices);
            return new SecondLifeSkeletonPose(matrices);
        }

        internal static SecondLifeSkeletonPose CreatePublishedBuffer(int boneCount)
        {
            return new SecondLifeSkeletonPose(new Matrix4x4[boneCount]);
        }

        public Vector3[] LocalPositions { get; }

        public Vector3[] LocalScales { get; }

        public Matrix4x4[] LocalRotations { get; }

        public Vector3[] WorldPositions { get; }

        public Matrix4x4[] WorldRotations { get; }

        public Matrix4x4[] WorldMatrices { get; }
    }
}
