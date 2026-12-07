using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Composes a worn attachment's region transform from its avatar attachment point and animated joint.
    /// The viewer places the object at the joint, then applies the attachment point's built-in offset and
    /// finally the object's own local offset (SceneWindow's attachment path).
    /// </summary>
    public static class WorldAttachmentTransforms
    {
        public static Matrix4x4 Compose(
            WorldSceneObject attachment,
            SecondLifeAttachmentPointDefinition attachmentPoint,
            SecondLifeSkeletonPose pose,
            Matrix4x4 avatarTransform)
        {
            ArgumentNullException.ThrowIfNull(attachment);
            ArgumentNullException.ThrowIfNull(attachmentPoint);
            ArgumentNullException.ThrowIfNull(pose);

            var local = Matrix4x4.CreateScale(attachment.Scale)
                * Matrix4x4.CreateFromQuaternion(attachment.Rotation)
                * Matrix4x4.CreateTranslation(attachment.Position);
            var point = SecondLifeSkeleton.CreateRotation(attachmentPoint.RotationDegrees)
                * Matrix4x4.CreateTranslation(attachmentPoint.Position);
            var skeleton = SecondLifeAvatarGeometryBuilder.Skeleton;
            var boneIndex = skeleton.IndexOf(attachmentPoint.Joint);
            var bone = boneIndex >= 0
                ? pose.WorldRotations[boneIndex] * Matrix4x4.CreateTranslation(pose.WorldPositions[boneIndex])
                : Matrix4x4.Identity;
            return local * point * bone * avatarTransform;
        }

        /// <summary>Applies one child object's local transform below an already-resolved attachment transform.</summary>
        public static Matrix4x4 ComposeChild(WorldSceneObject child, Matrix4x4 parentTransform)
        {
            ArgumentNullException.ThrowIfNull(child);
            return Matrix4x4.CreateScale(child.Scale)
                * Matrix4x4.CreateFromQuaternion(child.Rotation)
                * Matrix4x4.CreateTranslation(child.Position)
                * parentTransform;
        }
    }
}
