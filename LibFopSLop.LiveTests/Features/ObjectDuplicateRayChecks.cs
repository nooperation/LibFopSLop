using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises ObjectDuplicateOnRay: a target cube is created near the fixture cube, the source is duplicated along
    /// a ray aimed at the target, and the copy must be a new root owned by the agent and placed near the ray end.
    /// The observer independently reads the copy and its ownership. The copy and target are deleted afterwards;
    /// the lifecycle harness deletes the source.
    /// </summary>
    internal static class ObjectDuplicateRayChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var source = await owner.Objects.GetStateAsync(objectId, token);
            var sourcePosition = source.Position ?? throw new LiveCheckException("DuplicateRaySourcePositionMissing");
            Guid? targetId = null;
            Guid? copyId = null;
            try
            {
                var targetPosition = sourcePosition + new Vector3(0, 3, 0);
                var target = await owner.Objects.CreateAsync(new ObjectCreation(targetPosition - new Vector3(0, 0, 10))
                {
                    Placement = ObjectPlacement.Raycast,
                    RayStart = targetPosition + new Vector3(0, 0, 2),
                }, token);
                targetId = target.Id;
                var targetState = await owner.Objects.GetStateAsync(target.Id, token);
                var hit = targetState.Position ?? targetPosition;

                // A vertical ray through the target cube makes the simulator place the copy on its top face.
                var ray = new ObjectDuplicateRay(
                    hit + new Vector3(0, 0, 5),
                    hit + new Vector3(0, 0, -5))
                {
                    RayTargetId = target.Id,
                };
                var copies = await owner.Objects.DuplicateObjectsOnRayAsync([objectId], ray, selectCopies: true, token);
                if (copies.Count != 1)
                {
                    throw new LiveCheckException("DuplicateRayCopyCountMismatch");
                }

                var copy = copies[0];
                copyId = copy.Id;
                var properties = await owner.Objects.GetPropertiesAsync(copy.Id, token);
                if (copy.Id == objectId || copy.ParentLocalId != 0 || properties.OwnerId != owner.Avatar.Id)
                {
                    throw new LiveCheckException("DuplicateRayCopyNotOwnedRoot");
                }

                var copyPosition = copy.Position ?? throw new LiveCheckException("DuplicateRayCopyPositionMissing");
                if (Vector3.Distance(copyPosition, hit) > 5)
                {
                    throw new LiveCheckException("DuplicateRayCopyFarFromRayEnd");
                }

                var peer = await observer.Objects.GetStateAsync(copy.Id, token);
                var peerProperties = await observer.Objects.GetPropertiesAsync(copy.Id, token);
                if (peer.ParentLocalId != 0
                    || peer.Position is not { } peerPosition
                    || Vector3.Distance(peerPosition, copyPosition) > 0.5f
                    || peerProperties.OwnerId != owner.Avatar.Id
                    || peerProperties.CreatorId != properties.CreatorId)
                {
                    throw new LiveCheckException("DuplicateRayPeerReadbackMismatch");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-duplicate-ray",
                    code = "RayCopyObservedNearTarget",
                    source = objectId,
                    target = target.Id,
                    copy = copy.Id,
                    rayEnd = ray.RayEnd.ToString(),
                    copyPosition = copyPosition.ToString(),
                    distance = Math.Round(Vector3.Distance(copyPosition, hit), 2),
                }));
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                foreach (var id in new[] { copyId, targetId })
                {
                    if (id is { } probe && owner.Objects.GetObserved().Any(candidate => candidate.Id == probe))
                    {
                        try
                        {
                            await owner.Objects.DeleteAsync(probe, cleanup.Token);
                        }
                        catch (Exception error) when (error is ObjectException or TimeoutException)
                        {
                        }
                    }
                }
            }
        }
    }
}
