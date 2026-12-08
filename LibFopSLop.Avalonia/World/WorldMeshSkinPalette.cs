using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Builds the per-joint palette used by rigged classic meshes: inverse bind times posed joint world,
    /// matching LLSkinningUtil::initSkinningMatrixPalette. Joint position overrides from the alternate inverse bind
    /// matrices and the pelvis fixup are avatar-wide (<see cref="SecondLifeJointOverrides"/>), so the pose passed in
    /// must already include them; every rigged mesh on an avatar shares that one skeleton.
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
            var palette = new Matrix4x4[Math.Min(skin.JointNames.Length, MaximumJoints)];
            for (var index = 0; index < palette.Length; index++)
            {
                var boneIndex = skeleton.IndexOf(skin.JointNames[index]);
                if (boneIndex < 0)
                {
                    // The viewer scrubs unknown joint names to mPelvis before skinning.
                    boneIndex = pelvisIndex;
                }

                palette[index] = boneIndex >= 0 && boneIndex < pose.WorldMatrices.Length
                    ? skin.InverseBindMatrices[index] * pose.WorldMatrices[boneIndex]
                    : skin.InverseBindMatrices[index];
            }

            return palette;
        }
    }
}
