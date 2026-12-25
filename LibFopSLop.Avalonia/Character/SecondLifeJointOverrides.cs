using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// The avatar-wide joint position overrides contributed by every rigged mesh an avatar wears, matching
    /// LLVOAvatar::addAttachmentOverridesForObject and LLJoint's override maps. Each mesh's alternate inverse bind
    /// translations become position overrides on the shared skeleton when they differ from the joint's default
    /// position by more than 0.1 mm; when several meshes override one joint the largest mesh id wins
    /// (LLVector3OverrideMap::findActiveOverride). Every rigged mesh, the classic body, and the attachment points are
    /// then posed on that one overridden skeleton.
    /// </summary>
    public sealed class SecondLifeJointOverrides : IEquatable<SecondLifeJointOverrides>
    {
        /// <summary>LL_JOINT_TRESHOLD_POS_OFFSET: 0.1 mm.</summary>
        public const float PositionThreshold = 0.0001f;

        /// <summary>llvovolume.cpp JOINT_COUNT_REQUIRED_FOR_FULLRIG.</summary>
        public const int FullRigJointCount = 1;

        private readonly Vector3?[] _positions;
        private readonly bool[] _scaleLocks;
        private readonly Dictionary<string, Vector3> _attachmentPointPositions;

        private SecondLifeJointOverrides(Vector3?[] positions, bool[] scaleLocks, Dictionary<string, Vector3> attachmentPointPositions, float pelvisFixup)
        {
            _positions = positions;
            _scaleLocks = scaleLocks;
            _attachmentPointPositions = attachmentPointPositions;
            PelvisFixup = pelvisFixup;
        }

        /// <summary>The active pelvis fixup; LLVOAvatar::getRenderPosition raises the whole avatar by it.</summary>
        public float PelvisFixup { get; }

        public bool IsEmpty => PelvisFixup == 0 && _attachmentPointPositions.Count == 0 && Array.TrueForAll(_positions, position => position is null);

        public Vector3? PositionFor(int boneIndex)
        {
            return boneIndex >= 0 && boneIndex < _positions.Length ? _positions[boneIndex] : null;
        }

        public bool IsScaleLocked(int boneIndex)
        {
            return boneIndex >= 0 && boneIndex < _scaleLocks.Length && _scaleLocks[boneIndex];
        }

        public bool TryGetAttachmentPointPosition(string name, out Vector3 position)
        {
            return _attachmentPointPositions.TryGetValue(name, out position);
        }

        /// <summary>Collects the winning overrides from the rigged meshes worn by one avatar.</summary>
        public static SecondLifeJointOverrides Build(SecondLifeAvatarDefinition definition, IEnumerable<(Guid MeshId, WorldMeshSkin Skin)> meshes)
        {
            ArgumentNullException.ThrowIfNull(definition);
            ArgumentNullException.ThrowIfNull(meshes);

            var skeleton = definition.Skeleton;
            var positions = new Vector3?[skeleton.Bones.Count];
            var positionOwners = new Guid?[skeleton.Bones.Count];
            var scaleOwners = new Guid?[skeleton.Bones.Count];
            var attachmentPositions = new Dictionary<string, (Vector3 Position, Guid Owner)>(StringComparer.Ordinal);
            var pelvisFixup = 0f;
            Guid? pelvisFixupOwner = null;

            foreach (var (meshId, skin) in meshes)
            {
                if (skin.AltInverseBindMatrices is not { } alternate
                    || alternate.Length == 0
                    || alternate.Length != skin.JointNames.Length
                    || skin.JointNames.Length < FullRigJointCount)
                {
                    continue;
                }

                for (var index = 0; index < skin.JointNames.Length; index++)
                {
                    var name = skin.JointNames[index];
                    var position = alternate[index].Translation;
                    var boneIndex = skeleton.IndexOf(name);
                    if (boneIndex >= 0)
                    {
                        var bone = skeleton.Bones[boneIndex];
                        if (IsAboveThreshold(position, bone.DefaultPosition) == false)
                        {
                            continue;
                        }

                        if (Wins(meshId, positionOwners[boneIndex]))
                        {
                            positions[boneIndex] = position;
                            positionOwners[boneIndex] = meshId;
                        }

                        // Unlike positions the lock is always the default scale, so only ownership matters.
                        if (skin.LockScaleIfJointPosition && Wins(meshId, scaleOwners[boneIndex]))
                        {
                            scaleOwners[boneIndex] = meshId;
                        }

                        continue;
                    }

                    var attachmentPoint = FindAttachmentPoint(definition, name);
                    if (attachmentPoint is null || IsAboveThreshold(position, attachmentPoint.Position) == false)
                    {
                        continue;
                    }

                    if (attachmentPositions.TryGetValue(name, out var existing) == false || Wins(meshId, existing.Owner))
                    {
                        attachmentPositions[name] = (position, meshId);
                    }
                }

                if (skin.PelvisOffset != 0 && Wins(meshId, pelvisFixupOwner))
                {
                    pelvisFixup = skin.PelvisOffset;
                    pelvisFixupOwner = meshId;
                }
            }

            var scaleLocks = new bool[skeleton.Bones.Count];
            for (var index = 0; index < scaleLocks.Length; index++)
            {
                scaleLocks[index] = scaleOwners[index] is not null;
            }

            var attachmentPointPositions = attachmentPositions.ToDictionary(pair => pair.Key, pair => pair.Value.Position, StringComparer.Ordinal);
            return new SecondLifeJointOverrides(positions, scaleLocks, attachmentPointPositions, pelvisFixup);
        }

        public bool Equals(SecondLifeJointOverrides? other)
        {
            if (other is null)
            {
                return false;
            }
            if (ReferenceEquals(this, other))
            {
                return true;
            }
            if (PelvisFixup != other.PelvisFixup
                || _positions.Length != other._positions.Length
                || _positions.AsSpan().SequenceEqual(other._positions) == false
                || _scaleLocks.AsSpan().SequenceEqual(other._scaleLocks) == false
                || _attachmentPointPositions.Count != other._attachmentPointPositions.Count)
            {
                return false;
            }

            foreach (var (name, position) in _attachmentPointPositions)
            {
                if (other._attachmentPointPositions.TryGetValue(name, out var otherPosition) == false || otherPosition != position)
                {
                    return false;
                }
            }

            return true;
        }

        public override bool Equals(object? obj)
        {
            return Equals(obj as SecondLifeJointOverrides);
        }

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(PelvisFixup);
            foreach (var position in _positions)
            {
                hash.Add(position);
            }

            return hash.ToHashCode();
        }

        private static bool IsAboveThreshold(Vector3 position, Vector3 defaultPosition)
        {
            return Vector3.DistanceSquared(position, defaultPosition) > PositionThreshold * PositionThreshold;
        }

        /// <summary>LLUUID::operator&lt; compares the sixteen bytes in wire order; the largest id is the active override.</summary>
        private static bool Wins(Guid candidate, Guid? current)
        {
            if (current is not { } existing)
            {
                return true;
            }

            Span<byte> candidateBytes = stackalloc byte[16];
            Span<byte> existingBytes = stackalloc byte[16];
            candidate.TryWriteBytes(candidateBytes, bigEndian: true, out _);
            existing.TryWriteBytes(existingBytes, bigEndian: true, out _);
            return candidateBytes.SequenceCompareTo(existingBytes) > 0;
        }

        private static SecondLifeAttachmentPointDefinition? FindAttachmentPoint(SecondLifeAvatarDefinition definition, string name)
        {
            foreach (var point in definition.AttachmentPoints)
            {
                if (string.Equals(point.Name, name, StringComparison.Ordinal))
                {
                    return point;
                }
            }

            return null;
        }
    }
}
