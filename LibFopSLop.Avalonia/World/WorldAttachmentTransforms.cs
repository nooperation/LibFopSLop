using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Composes a worn attachment's region transform from its avatar attachment point and animated joint.
    /// The viewer places the object at the joint, then applies the attachment point's built-in offset and
    /// finally the object's own local offset (SceneWindow's attachment path).
    /// </summary>
    /// <remarks>
    /// The result is a rigid transform: an object's scale is applied to its own geometry only. SL linksets
    /// have no inherited scale, so a tiny root prim must not shrink the hair strands or skirt panels linked
    /// below it. <see cref="WorldAvatarOverlayBuilder"/> multiplies each object's own scale back in.
    /// </remarks>
    public static class WorldAttachmentTransforms
    {
        public static Matrix4x4 Compose(
            WorldSceneObject attachment,
            SecondLifeAttachmentPointDefinition attachmentPoint,
            SecondLifeSkeletonPose pose,
            Matrix4x4 avatarTransform,
            SecondLifeJointOverrides? jointOverrides = null)
        {
            ArgumentNullException.ThrowIfNull(attachment);
            ArgumentNullException.ThrowIfNull(attachmentPoint);
            ArgumentNullException.ThrowIfNull(pose);

            var local = Matrix4x4.CreateFromQuaternion(attachment.Rotation)
                * Matrix4x4.CreateTranslation(attachment.Position);
            var pointPosition = jointOverrides is not null && jointOverrides.TryGetAttachmentPointPosition(attachmentPoint.Name, out var overriddenPosition)
                ? overriddenPosition
                : attachmentPoint.Position;
            var skeleton = SecondLifeAvatarGeometryBuilder.Skeleton;
            var boneIndex = skeleton.IndexOf(attachmentPoint.Joint);
            // LLXformMatrix::update: joints set mScaleChildOffset, so a child's (the attachment point's)
            // offset is scaled by the parent joint's own scale before the parent's world rotation.
            if (boneIndex >= 0 && boneIndex < pose.LocalScales.Length)
            {
                var jointScale = pose.LocalScales[boneIndex];
                if (float.IsFinite(jointScale.X + jointScale.Y + jointScale.Z))
                {
                    pointPosition *= jointScale;
                }
            }

            var point = SecondLifeSkeleton.CreateRotation(attachmentPoint.RotationDegrees)
                * Matrix4x4.CreateTranslation(pointPosition);
            var bone = boneIndex >= 0
                ? pose.WorldRotations[boneIndex] * Matrix4x4.CreateTranslation(pose.WorldPositions[boneIndex])
                : Matrix4x4.Identity;
            return local * point * bone * avatarTransform;
        }

        /// <summary>
        /// Applies one child object's rigid local transform below an already-resolved attachment
        /// transform. The child's own scale is applied at render time, not inherited by its own children.
        /// </summary>
        public static Matrix4x4 ComposeChild(WorldSceneObject child, Matrix4x4 parentTransform)
        {
            ArgumentNullException.ThrowIfNull(child);
            return Matrix4x4.CreateFromQuaternion(child.Rotation)
                * Matrix4x4.CreateTranslation(child.Position)
                * parentTransform;
        }
    }
}
