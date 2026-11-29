using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectDuplicateChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var source = await owner.Objects.GetStateAsync(objectId, token);
            if (source.Position is not { } position)
            {
                throw new LiveCheckException("DuplicateSourcePositionUnavailable");
            }

            var offset = new Vector3(0.75f, 0, 0.5f);
            Guid? secondSourceId = null;
            var batchCopyIds = new List<Guid>();
            try
            {
                var secondPosition = position + new Vector3(2, 0, 0);
                var second = await owner.Objects.CreateAsync(new ObjectCreation(secondPosition - new Vector3(0, 0, 10))
                {
                    Placement = ObjectPlacement.Raycast,
                    RayStart = secondPosition + new Vector3(0, 0, 2),
                }, token);
                secondSourceId = second.Id;
                var copies = await owner.Objects.DuplicateObjectsAsync([objectId, second.Id], offset, cancellationToken: token);
                if (copies.Count != 2 || copies.Select(item => item.Id).Distinct().Count() != 2)
                {
                    throw new LiveCheckException("BatchDuplicateCountMismatch");
                }

                var peerPositions = new List<string>();
                foreach (var batchCopy in copies)
                {
                    batchCopyIds.Add(batchCopy.Id);
                    var peer = await observer.Objects.GetStateAsync(batchCopy.Id, token);
                    if (peer.Position is not { } peerPosition || peerPosition.Z < position.Z - 2)
                    {
                        throw new LiveCheckException("BatchDuplicatePeerReadbackMismatch");
                    }

                    peerPositions.Add(peerPosition.ToString());
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-duplicate-batch",
                    code = "BatchCopiesConfirmedByPeer",
                    sources = new[] { objectId, second.Id },
                    copies = batchCopyIds.ToArray(),
                    peerPositions,
                }));
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                foreach (var id in batchCopyIds)
                {
                    try
                    {
                        await owner.Objects.DeleteAsync(id, cleanup.Token);
                    }
                    catch (ObjectException)
                    {
                    }
                }
                if (secondSourceId is { } sourceId)
                {
                    try
                    {
                        await owner.Objects.DeleteAsync(sourceId, cleanup.Token);
                    }
                    catch (ObjectException)
                    {
                    }
                }
            }

            var copy = await owner.Objects.DuplicateAsync(objectId, offset, token);
            if (copy.Id == objectId || copy.ParentLocalId != 0)
            {
                throw new LiveCheckException("DuplicateReturnedWrongIdentity");
            }

            var copyProperties = await owner.Objects.GetPropertiesAsync(copy.Id, token);
            if (copyProperties.OwnerId != owner.Avatar.Id)
            {
                throw new LiveCheckException("DuplicateCopyNotOwned");
            }

            var observed = await observer.Objects.GetStateAsync(copy.Id, token);
            if (observed.Id != copy.Id || observed.Position is not { } copyPosition
                || Vector3.Distance(copyPosition, position + offset) > 2)
            {
                throw new LiveCheckException("DuplicatePeerReadbackMismatch");
            }

            var original = await owner.Objects.GetStateAsync(objectId, token);
            if (original.Id != objectId)
            {
                throw new LiveCheckException("DuplicateSourceMissing");
            }

            await owner.Objects.DeleteAsync(copy.Id, token);
            var removed = owner.Objects.GetObserved();
            if (removed.Any(item => item.Id == copy.Id) == true)
            {
                throw new LiveCheckException("DuplicateCopyNotRemoved");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-duplicate",
                code = "CopyObservedByPeerAndRemoved",
                sourceObject = objectId,
                copyObject = copy.Id,
                offsetX = offset.X,
                offsetZ = offset.Z,
                peerPosition = observed.Position,
            }));
        }
    }
}
