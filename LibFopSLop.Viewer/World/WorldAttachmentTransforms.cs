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
        /// Posed world frame of a worn root's attachment point: the root's posed transform
        /// (<see cref="Compose"/> = local * point * bone * avatar) with its own local offset and rotation
        /// removed. Manipulator edits of worn roots happen in this frame, like the official
        /// "handle attachments in local space" branches (llmaniptranslate.cpp:695-713).
        /// </summary>
        public static bool TryGetPointFrame(Matrix4x4 posedRoot, Vector3 localPosition, Quaternion localRotation, out WorldRigidPose frame)
        {
            frame = default;
            if (Matrix4x4.Decompose(posedRoot, out _, out var posedRotation, out var posedPosition) == false)
            {
                return false;
            }

            var local = NormalizeOrIdentity(localRotation);
            var rotation = NormalizeOrIdentity(Quaternion.Multiply(NormalizeOrIdentity(posedRotation), Quaternion.Conjugate(local)));
            frame = new WorldRigidPose(posedPosition - Vector3.Transform(localPosition, rotation), rotation);
            return float.IsFinite(frame.Position.X + frame.Position.Y + frame.Position.Z);
        }

        /// <summary>
        /// Clamps a worn root's offset to MAX_ATTACHMENT_DIST (llpanelobject.cpp:96), as
        /// LLViewerJointAttachment::clampObjectPosition does after every manipulator edit (llviewerjointattachment.cpp:382-397).
        /// </summary>
        public static Vector3 ClampOffset(Vector3 offset)
        {
            var length = offset.Length();
            return length > LibFopSLop.Client.ObjectsClient.MaximumAttachmentOffset
                ? offset * (LibFopSLop.Client.ObjectsClient.MaximumAttachmentOffset / length)
                : offset;
        }

        private static Quaternion NormalizeOrIdentity(Quaternion rotation)
        {
            var lengthSquared = rotation.LengthSquared();
            return float.IsFinite(lengthSquared) && lengthSquared > 0.000001f
                ? Quaternion.Normalize(rotation)
                : Quaternion.Identity;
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

        [ThreadStatic]
        private static List<WorldSceneObject>? t_unresolvedChildren;

        /// <summary>
        /// Places every linked child whose parent already has a placement, in <paramref name="transforms"/> and,
        /// when given, independently in <paramref name="localTransforms"/>. One pass is enough when parents come
        /// before their children, as <see cref="WorldScene.CaptureAvatarForest"/> lists them; children met before
        /// their parent are retried until nothing more resolves.
        /// </summary>
        public static void ResolveChildren(
            IReadOnlyList<WorldSceneObject> objects,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId,
            Dictionary<Guid, Matrix4x4> transforms,
            Dictionary<Guid, Matrix4x4>? localTransforms = null)
        {
            ArgumentNullException.ThrowIfNull(objects);
            ArgumentNullException.ThrowIfNull(objectsByLocalId);
            ArgumentNullException.ThrowIfNull(transforms);
            List<WorldSceneObject>? unresolved = null;
            for (var index = 0; index < objects.Count; index++)
            {
                var worldObject = objects[index];
                if (worldObject.ParentLocalId != 0
                    && ResolveChild(worldObject, objectsByLocalId, transforms, localTransforms) == false)
                {
                    if (unresolved is null)
                    {
                        unresolved = t_unresolvedChildren ??= [];
                        unresolved.Clear();
                    }

                    unresolved.Add(worldObject);
                }
            }

            if (unresolved is null)
            {
                return;
            }

            // Out-of-order input: each round places the children whose parent the previous one placed.
            var remaining = unresolved.Count;
            while (remaining > 0)
            {
                var kept = 0;
                for (var index = 0; index < remaining; index++)
                {
                    var worldObject = unresolved[index];
                    if (ResolveChild(worldObject, objectsByLocalId, transforms, localTransforms) == false)
                    {
                        unresolved[kept++] = worldObject;
                    }
                }

                if (kept == remaining)
                {
                    break;
                }

                remaining = kept;
            }

            unresolved.Clear();
        }

        /// <summary>False while a placement the child can still get is missing because its parent has none yet.</summary>
        private static bool ResolveChild(
            WorldSceneObject child,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId,
            Dictionary<Guid, Matrix4x4> transforms,
            Dictionary<Guid, Matrix4x4>? localTransforms)
        {
            var needsWorld = transforms.ContainsKey(child.Id) == false;
            var needsLocal = localTransforms is not null && localTransforms.ContainsKey(child.Id) == false;
            if (needsWorld == false && needsLocal == false)
            {
                return true;
            }

            if (objectsByLocalId.TryGetValue(child.ParentLocalId, out var parent) == false)
            {
                return true;
            }

            var own = Matrix4x4.CreateFromQuaternion(child.Rotation) * Matrix4x4.CreateTranslation(child.Position);
            var complete = true;
            if (needsWorld == true)
            {
                if (transforms.TryGetValue(parent.Id, out var parentTransform) == true)
                {
                    transforms[child.Id] = own * parentTransform;
                }
                else
                {
                    complete = false;
                }
            }

            if (needsLocal == true)
            {
                if (localTransforms!.TryGetValue(parent.Id, out var parentTransform) == true)
                {
                    localTransforms[child.Id] = own * parentTransform;
                }
                else
                {
                    complete = false;
                }
            }

            return complete;
        }
    }
}
