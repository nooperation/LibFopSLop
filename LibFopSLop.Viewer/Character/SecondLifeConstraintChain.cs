using System.Numerics;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// Resolves an LLKeyframeMotion constraint's joint chain the way the viewer does while
    /// deserializing it (llkeyframemotion.cpp:1977-2022): find the collision volume by name and walk
    /// up its parent joints <c>chainLength + 1</c> times, requiring each parent to be animated by the
    /// motion. The resulting joints are the chain the constraint solver rotates.
    /// </summary>
    public static class SecondLifeConstraintChain
    {
        public sealed record Chain(IReadOnlyList<int> BoneIndexes, IReadOnlyList<string> JointNames);

        public static bool TryResolve(
            SecondLifeSkeleton skeleton,
            string sourceVolume,
            int chainLength,
            IReadOnlyCollection<string> animatedJointNames,
            out Chain? chain)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            ArgumentException.ThrowIfNullOrWhiteSpace(sourceVolume);
            ArgumentNullException.ThrowIfNull(animatedJointNames);

            chain = null;
            if (chainLength < 0 || chainLength > 128)
            {
                return false;
            }

            var volumeIndex = FindBone(skeleton, sourceVolume, StringComparison.Ordinal);
            if (volumeIndex < 0)
            {
                volumeIndex = FindBone(skeleton, sourceVolume, StringComparison.OrdinalIgnoreCase);
            }
            if (volumeIndex < 0)
            {
                return false;
            }

            var indexes = new List<int>(chainLength + 1);
            var names = new List<string>(chainLength + 1);
            var currentIndex = skeleton.Bones[volumeIndex].ParentIndex;
            for (var step = 0; step <= chainLength; step++)
            {
                if (currentIndex < 0 || currentIndex >= skeleton.Bones.Count)
                {
                    return false;
                }

                var bone = skeleton.Bones[currentIndex];
                if (animatedJointNames.Contains(bone.Name) == false)
                {
                    return false;
                }

                indexes.Add(currentIndex);
                names.Add(bone.Name);
                currentIndex = bone.ParentIndex;
            }

            chain = new Chain(indexes.AsReadOnly(), names.AsReadOnly());
            return true;
        }

        /// <summary>
        /// Finds a collision volume (or joint) bone by name, case-insensitively when the exact lookup
        /// misses. The returned index can be passed to <see cref="VolumePosition"/>.
        /// </summary>
        public static bool TryFindVolume(SecondLifeSkeleton skeleton, string name, out int boneIndex)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            boneIndex = FindBone(skeleton, name, StringComparison.Ordinal);
            if (boneIndex < 0)
            {
                boneIndex = FindBone(skeleton, name, StringComparison.OrdinalIgnoreCase);
            }

            return boneIndex >= 0;
        }

        /// <summary>
        /// LLAvatarJointCollisionVolume::getVolumePos: the offset is scaled by the volume joint's
        /// scale, rotated by its world rotation, then added to its world position. The pose's world
        /// matrices are Scale*Rotation*Translation, so a normal transform applies the first two.
        /// </summary>
        public static Vector3 VolumePosition(SecondLifeSkeletonPose pose, int volumeBoneIndex, Vector3 offset)
        {
            ArgumentNullException.ThrowIfNull(pose);
            ArgumentOutOfRangeException.ThrowIfNegative(volumeBoneIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(volumeBoneIndex, pose.WorldPositions.Length);
            return pose.WorldPositions[volumeBoneIndex]
                + Vector3.TransformNormal(offset, pose.WorldMatrices[volumeBoneIndex]);
        }

        private static int FindBone(SecondLifeSkeleton skeleton, string name, StringComparison comparison)
        {
            var exact = skeleton.IndexOf(name);
            if (exact >= 0)
            {
                return exact;
            }

            for (var index = 0; index < skeleton.Bones.Count; index++)
            {
                if (string.Equals(skeleton.Bones[index].Name, name, comparison) == true)
                {
                    return index;
                }
            }

            return -1;
        }
    }
}
