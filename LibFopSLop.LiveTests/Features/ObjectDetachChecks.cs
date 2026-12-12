using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises the ObjectDetach message (llselectmgr.cpp:5150-5175; the edit-mode detach path) on an attachment
    /// created from an inventory item. The copy is attached at TailTip, the worn object is detached by object id,
    /// both clients must see it leave the avatar, and the inventory item must remain owned in its folder. The
    /// object-copy helper removes the inventory copy afterwards.
    /// </summary>
    internal static class ObjectDetachChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            await ObjectInventoryCopyChecks.RunAsync(owner, observer, objectId, token, async (item, ct) =>
            {
                var baseline = owner.Objects.GetObserved().Select(root => root.Id).ToHashSet();
                Guid? wornId = null;
                try
                {
                    await owner.Appearance.AttachItemAsync(item.Id, AttachmentPoint.TailTip, add: true, ct);
                    var attached = await InventoryAttachChecks.WaitForOwnedAttachmentAsync(owner, baseline, item, ct);
                    wornId = attached.Id;
                    await WaitForParentAsync(observer, attached.Id, expectParent: true, ct);

                    await owner.Objects.DetachAttachmentAsync(attached.Id, ct);
                    await WaitForParentAsync(owner, attached.Id, expectParent: false, ct);
                    await WaitForParentAsync(observer, attached.Id, expectParent: false, ct);

                    var retained = await owner.Inventory.FetchItemDetailsAsync(item.Id, cancellationToken: ct);
                    if (retained.OwnerId != owner.Avatar.Id || retained.Item.ParentId != item.ParentId)
                    {
                        throw new LiveCheckException("DetachInventoryItemNotRetained");
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "object-detach",
                        code = "DetachedByObjectIdAndItemRetained",
                        objectId = attached.Id,
                        itemId = item.Id,
                        point = "TailTip",
                        parentLocalId = retained.Item.ParentId,
                    }));
                }
                finally
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    if (wornId is { } id && owner.Objects.GetObserved().Any(candidate => candidate.Id == id && candidate.ParentLocalId != 0))
                    {
                        try
                        {
                            await owner.Objects.DetachAttachmentAsync(id, cleanup.Token);
                            await WaitForParentAsync(owner, id, expectParent: false, cleanup.Token);
                        }
                        catch (Exception error) when (error is ObjectException or TimeoutException or OperationCanceledException)
                        {
                            // Best effort: the harness logout also detaches anything left worn.
                        }
                    }
                }
            });
        }

        private static async Task<WorldObjectSnapshot?> WaitForParentAsync(SecondLifeClient client, Guid objectId, bool expectParent, CancellationToken token)
        {
            for (var attempt = 0; attempt < 80; attempt++)
            {
                var observed = client.Objects.GetObserved().FirstOrDefault(candidate => candidate.Id == objectId);
                if (expectParent && observed is { ParentLocalId: not 0 })
                {
                    return observed;
                }

                if (expectParent == false && (observed is null || observed.ParentLocalId == 0))
                {
                    return observed;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(250), token);
            }

            throw new LiveCheckException(expectParent ? "DetachProbeAttachNotObserved" : "DetachProbeStillAttached");
        }
    }
}
