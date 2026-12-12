using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Live check for DetachAttachmentIntoInv, the viewer's detach-into-inventory path
    /// (LLVOAvatarSelf::detachAttachmentIntoInventory, llvoavatarself.cpp:1305-1340). A copied object is
    /// attached at a chosen point, then detached by its inventory item id with the official message
    /// (never translated to ObjectDetach); the worn object must disappear while the inventory item stays.
    /// </summary>
    internal static class DetachInventoryAttachmentChecks
    {
        public static Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            return ObjectInventoryCopyChecks.RunAsync(owner, observer, objectId, token, async (item, ct) =>
            {
                var baseline = owner.Objects.GetObserved().Select(root => root.Id).ToHashSet();
                WorldObjectSnapshot? attached = null;
                try
                {
                    await owner.Appearance.AttachItemAsync(item.Id, AttachmentPoint.TailTip, add: true, ct);
                    attached = await InventoryAttachChecks.WaitForOwnedAttachmentAsync(owner, baseline, item, ct);
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "inventory-detach-inv",
                        code = "AttachmentObservedBeforeDetach",
                        objectId = attached.Id,
                        itemId = item.Id,
                    }));

                    // The exact viewer message: the simulator detaches the object and keeps the item.
                    await owner.Objects.DetachAttachmentIntoInventoryAsync(item.Id, ct);
                    await InventoryAttachChecks.WaitUntilGoneAsync(owner, attached.Id, ct);

                    var retained = await owner.Inventory.FetchItemDetailsAsync(item.Id, cancellationToken: ct);
                    if (retained.Item.Id != item.Id
                        || retained.OwnerId != owner.Avatar.Id
                        || retained.Item.ParentId != item.ParentId)
                    {
                        throw new LiveCheckException("DetachIntoInventoryItemRetentionUnconfirmed");
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "inventory-detach-inv",
                        code = "DetachIntoInventoryConfirmed",
                        objectId = attached.Id,
                        itemId = item.Id,
                        parentId = retained.Item.ParentId,
                    }));
                    attached = null;
                }
                finally
                {
                    if (attached is not null)
                    {
                        try
                        {
                            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                            await owner.Objects.DetachAttachmentAsync(attached.Id, cleanup.Token);
                        }
                        catch (Exception error) when (error is ObjectException or OperationCanceledException)
                        {
                            // Best effort: the harness logout also detaches anything left worn.
                        }
                    }
                }
            });
        }
    }
}
