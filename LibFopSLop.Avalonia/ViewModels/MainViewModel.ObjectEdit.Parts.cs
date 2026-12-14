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
            if (partTargets.Count > 0)
            {
                confirmed.AddRange(await ApplyPartTargetsAsync(resolver, partTargets, token).ConfigureAwait(true));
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
