using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectAttachDropChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var before = await owner.Objects.GetStateAsync(objectId, token);
            if (before.ParentLocalId != 0)
            {
                throw new LiveCheckException("AttachSourceNotWorldRoot");
            }

            var attached = await owner.Objects.AttachAsync(objectId, AttachmentPoint.Chest, cancellationToken: token);
            if (attached.ParentLocalId == 0)
            {
                throw new LiveCheckException("AttachParentNotObserved");
            }

            var observedAttach = await observer.Objects.GetStateAsync(objectId, token);
            if (observedAttach.ParentLocalId == 0)
            {
                throw new LiveCheckException("AttachPeerParentNotObserved");
            }

            var dropped = await owner.Objects.DropAttachmentAsync(objectId, token);
            if (dropped.ParentLocalId != 0)
            {
                throw new LiveCheckException("DropParentNotCleared");
            }

            var observedDrop = await observer.Objects.GetStateAsync(objectId, token);
            if (observedDrop.ParentLocalId != 0)
            {
                throw new LiveCheckException("DropPeerParentNotCleared");
            }

            var restored = await owner.Objects.GetPropertiesAsync(objectId, token);
            if (restored.OwnerId != owner.Avatar.Id)
            {
                throw new LiveCheckException("DroppedObjectOwnershipLost");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-attach-drop",
                code = "AttachedThenDroppedConfirmedByBothBots",
                objectId,
                attachedParent = attached.ParentLocalId,
                point = "Chest",
                droppedToRoot = dropped.ParentLocalId == 0,
            }));
        }
    }
}
