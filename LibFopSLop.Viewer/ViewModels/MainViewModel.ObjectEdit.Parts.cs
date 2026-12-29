using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        /// <summary>One linked part's target after world-space manipulation math.</summary>
        private sealed record PartTransformTarget(
            Guid Id,
            Vector3? WorldPosition = null,
            Quaternion? WorldRotation = null,
            Vector3? Scale = null,
            bool UniformScale = false);

        /// <summary>
        /// Sends linked-part updates through SetPartTransformAsync (one ObjectUpdate per part, no
        /// linked-set flag, parent-relative values), matching the viewer's Edit Linked Parts path.
        /// </summary>
        private async Task<IReadOnlyList<WorldObjectSnapshot>> ApplyPartTargetsAsync(
            ObjectWorldPoseResolver resolver,
            IReadOnlyList<PartTransformTarget> targets,
            CancellationToken token)
        {
            var client = _session.Client ?? throw new InvalidOperationException("Not connected.");
            var confirmed = new List<WorldObjectSnapshot>(targets.Count);
            foreach (var target in targets)
            {
                var needsPosition = target.WorldPosition is not null;
                var needsRotation = target.WorldRotation is not null;
                if (needsPosition == false && needsRotation == false && target.Scale is null)
                {
                    continue;
                }

                Vector3? localPosition = null;
                Quaternion? localRotation = null;
                if (needsPosition || needsRotation)
                {
                    if (resolver.TryToParentLocal(
                            target.Id,
                            target.WorldPosition ?? Vector3.Zero,
                            target.WorldRotation,
                            out var partPosition,
                            out var partRotation) == false)
                    {
                        throw new InvalidOperationException(
                            $"The parent of selected part {target.Id:D} is not observed in this region.");
                    }

                    if (needsPosition)
                    {
                        localPosition = partPosition;
                    }

                    if (needsRotation)
                    {
                        localRotation = partRotation;
                    }
                }

                confirmed.Add(await client.Objects.SetPartTransformAsync(
                    target.Id,
                    new ObjectPartTransform(localPosition, localRotation, target.Scale)
                    {
                        UniformScale = target.UniformScale,
                    },
                    token).ConfigureAwait(true));
            }

            return confirmed;
        }

        /// <summary>
        /// Worn attachment roots are edited in their attachment point's frame (LLManipTranslate,
        /// llmaniptranslate.cpp:695-713) and sent as linked-set root updates; the offset is clamped to
        /// MAX_ATTACHMENT_DIST like LLViewerJointAttachment::clampObjectPosition (llviewerjointattachment.cpp:382-397).
        /// </summary>
        private static ObjectBatchTransform ToWornRootTransform(ObjectWorldPoseResolver resolver, PartTransformTarget target)
        {
            Vector3? localPosition = null;
            Quaternion? localRotation = null;
            if (target.WorldPosition is not null || target.WorldRotation is not null)
            {
                if (resolver.TryToParentLocal(
                        target.Id,
                        target.WorldPosition ?? Vector3.Zero,
                        target.WorldRotation,
                        out var offset,
                        out var rotation) == false)
                {
                    throw new InvalidOperationException($"Worn attachment {target.Id:D} needs its attachment point frame.");
                }

                if (target.WorldPosition is not null)
                {
                    localPosition = World.WorldAttachmentTransforms.ClampOffset(offset);
                }

                if (target.WorldRotation is not null)
                {
                    localRotation = rotation;
                }
            }

            return new ObjectBatchTransform(
                target.Id,
                new ObjectTransform(localPosition, localRotation, target.Scale) { UniformScale = target.UniformScale });
        }

        /// <summary>
        /// Sends root updates as one MultipleObjectUpdate batch and linked-part updates one at a time,
        /// then returns every confirmed snapshot.
        /// </summary>
        private async Task<IReadOnlyList<WorldObjectSnapshot>> ApplyMixedTransformTargetsAsync(
            ObjectWorldPoseResolver resolver,
            IReadOnlyList<ObjectBatchTransform> rootTransforms,
            IReadOnlyList<PartTransformTarget> partTargets,
            CancellationToken token)
        {
            var confirmed = new List<WorldObjectSnapshot>(rootTransforms.Count + partTargets.Count);
            List<ObjectBatchTransform>? wornRoots = null;
            List<PartTransformTarget>? linkedParts = null;
            foreach (var target in partTargets)
            {
                if (resolver.IsFramedAttachmentRoot(target.Id))
                {
                    (wornRoots ??= new List<ObjectBatchTransform>(rootTransforms.Count + 1)).Add(ToWornRootTransform(resolver, target));
                }
                else if (resolver.IsParentedToAvatar(target.Id))
                {
                    // Without the attachment point's posed frame the world target cannot be turned into
                    // the attachment-relative offset the simulator stores.
                    throw new InvalidOperationException($"Worn attachment {target.Id:D} needs its attachment point frame.");
                }
                else
                {
                    (linkedParts ??= new List<PartTransformTarget>(partTargets.Count)).Add(target);
                }
            }

            if (linkedParts is not null)
            {
                confirmed.AddRange(await ApplyPartTargetsAsync(resolver, linkedParts, token).ConfigureAwait(true));
            }

            if (wornRoots is not null)
            {
                wornRoots.AddRange(rootTransforms);
                rootTransforms = wornRoots;
            }

            if (rootTransforms.Count > 0)
            {
                var client = _session.Client ?? throw new InvalidOperationException("Not connected.");
                confirmed.AddRange(await client.Objects.SetTransformsAsync(rootTransforms, token).ConfigureAwait(true));
            }

            return confirmed;
        }
    }
}
