using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Builds the per-joint palette used by rigged classic meshes: inverse bind times posed joint world,
    /// matching LLMeshSkinInfo/LLSkinningUtil. Full rigs carry the bind pose's joint translations in the
    /// alternate inverse bind matrices; those translations replace the joint positions before posing.
    /// </summary>
    public static class WorldMeshSkinPalette
    {
        /// <summary>llskinningutil.cpp caps a mesh object at LL_MAX_JOINTS_PER_MESH_OBJECT.</summary>
        public const int MaximumJoints = 110;

        public static Matrix4x4[] Build(
            SecondLifeSkeleton skeleton,
            WorldMeshSkin skin,
            SecondLifeSkeletonPose pose)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            ArgumentNullException.ThrowIfNull(skin);
            ArgumentNullException.ThrowIfNull(pose);

            var pelvisIndex = skeleton.IndexOf("mPelvis");
            var skinPose = BuildBindPose(skeleton, skin, pose, pelvisIndex);
            var pelvisFixup = skin.PelvisOffset != 0
                ? Matrix4x4.CreateTranslation(0, 0, skin.PelvisOffset)
                : Matrix4x4.Identity;
            var palette = new Matrix4x4[Math.Min(skin.JointNames.Length, MaximumJoints)];
            for (var index = 0; index < palette.Length; index++)
            {
                var boneIndex = skeleton.IndexOf(skin.JointNames[index]);
                if (boneIndex < 0)
                {
                    // The viewer scrubs unknown joint names to mPelvis before skinning.
                    boneIndex = pelvisIndex;
                }

                palette[index] = boneIndex >= 0 && boneIndex < skinPose.WorldMatrices.Length
                    ? skin.InverseBindMatrices[index] * skinPose.WorldMatrices[boneIndex] * pelvisFixup
                    : skin.InverseBindMatrices[index] * pelvisFixup;
            }

            return palette;
        }

        /// <summary>
        /// Builds the pose the mesh's inverse bind matrices were authored against. The alternate
        /// matrices' translation is the joint's local position in the bind pose, not a world offset.
        /// </summary>
        private static SecondLifeSkeletonPose BuildBindPose(
            SecondLifeSkeleton skeleton,
            WorldMeshSkin skin,
            SecondLifeSkeletonPose pose,
            int pelvisIndex)
        {
            if (skin.AltInverseBindMatrices is not { } alternate
                || alternate.Length != skin.JointNames.Length)
            {
                return pose;
            }

            var positions = (Vector3[])pose.LocalPositions.Clone();
            var scales = (Vector3[])pose.LocalScales.Clone();
            for (var index = 0; index < skin.JointNames.Length; index++)
            {
                var boneIndex = skeleton.IndexOf(skin.JointNames[index]);
                if (boneIndex < 0)
                {
                    boneIndex = pelvisIndex;
                }
                if (boneIndex < 0 || boneIndex >= positions.Length)
                {
                    continue;
                }

                positions[boneIndex] = alternate[index].Translation;
                if (skin.LockScaleIfJointPosition == true)
                {
                    scales[boneIndex] = skeleton.Bones[boneIndex].Scale;
                }
            }

            return skeleton.CreatePose(
                positionOverrides: positions,
                scaleOverrides: scales,
                rotationOverrides: pose.LocalRotations);
        }
    }
}
