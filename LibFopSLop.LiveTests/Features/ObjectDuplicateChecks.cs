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
