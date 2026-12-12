using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class InventoryAttachChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid originalId, CancellationToken token)
        {
            await ObjectInventoryCopyChecks.RunAsync(owner, observer, originalId, token, async (item, ct) =>
            {
                var baseline = owner.Objects.GetObserved().Select(root => root.Id).ToHashSet();
                try
                {
                    await owner.Appearance.AttachItemAsync(item.Id, AttachmentPoint.TailTip, add: true, ct);
                    var attached = await WaitForOwnedAttachmentAsync(owner, baseline, item, ct);
                    if (attached.ParentLocalId == 0)
                    {
                        throw new LiveCheckException("InventoryAttachParentNotObserved");
                    }

                    if (attached.AttachmentState is not > 0
                        || AttachmentStateCodec.Decode(attached.AttachmentState.Value) != AttachmentPoint.TailTip)
                    {
                        throw new LiveCheckException("InventoryAttachStateNotObserved");
                    }

                    // ObjectUpdate full rows leave OwnerID null unless the object has a sound or
                    // particles, so the attachment item id and parent avatar are the reliable links.
                    if (attached.AttachmentItemId != item.Id)
                    {
                        throw new LiveCheckException("InventoryAttachItemIdNotObserved");
                    }

                    var peer = await WaitForObservedAsync(observer, attached.Id, ct);
                    if (peer.ParentLocalId == 0)
                    {
                        throw new LiveCheckException("InventoryAttachPeerParentNotObserved");
                    }

                    if (peer.AttachmentState is not > 0
                        || AttachmentStateCodec.Decode(peer.AttachmentState.Value) != AttachmentPoint.TailTip
                        || peer.AttachmentItemId != item.Id)
                    {
                        throw new LiveCheckException("InventoryAttachPeerStateNotObserved");
                    }

                    var retained = await owner.Inventory.FetchItemDetailsAsync(item.Id, cancellationToken: ct);
                    if (retained.Item.Id != item.Id || retained.OwnerId != owner.Avatar.Id || retained.Item.ParentId != item.ParentId)
                    {
                        throw new LiveCheckException("InventoryAttachItemRetentionUnconfirmed");
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "inventory-attach",
                        code = "ChosenPointAttachObservedByOwnerAndPeer",
                        objectId = attached.Id,
                        parentLocalId = attached.ParentLocalId,
                        peerParentLocalId = peer.ParentLocalId,
                        point = "TailTip",
                        add = true,
                    }));
                }
                finally
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    foreach (var candidate in owner.Objects.GetObserved()
                        .Where(root => baseline.Contains(root.Id) == false && root.ParentLocalId != 0).ToArray())
                    {
                        try
                        {
                            var properties = await owner.Objects.GetPropertiesAsync(candidate.Id, cleanup.Token);
                            if (properties.OwnerId != owner.Avatar.Id || properties.Name != item.Name)
                            {
                                continue;
                            }

                            await owner.Objects.DetachAttachmentAsync(candidate.Id, cleanup.Token);
                            await WaitUntilGoneAsync(owner, candidate.Id, cleanup.Token);
                        }
                        catch (Exception error) when (error is ObjectException or TimeoutException or OperationCanceledException)
                        {
                            // Best effort: the harness logout also detaches anything left worn.
                        }
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "inventory-attach", code = "InventoryAttachmentDetachedAndRetained" }));
                }
            });
        }

        internal static async Task<WorldObjectSnapshot> WaitForOwnedAttachmentAsync(SecondLifeClient client, HashSet<Guid> baseline, InventoryItem item, CancellationToken token)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            while (true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                foreach (var candidate in client.Objects.GetObserved())
                {
                    if (baseline.Contains(candidate.Id) || candidate.ParentLocalId == 0)
                    {
                        continue;
                    }

                    try
                    {
                        var properties = await client.Objects.GetPropertiesAsync(candidate.Id, deadline.Token);
                        if (properties.OwnerId == client.Avatar.Id && properties.Name == item.Name)
                        {
                            return candidate;
                        }
                    }
                    catch (ObjectException)
                    {
                    }
                }

                await Task.Delay(TimeSpan.FromMilliseconds(250), deadline.Token);
            }
        }

        private static async Task<WorldObjectSnapshot> WaitForObservedAsync(SecondLifeClient client, Guid id, CancellationToken token)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            while (true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                if (client.Objects.GetObserved().FirstOrDefault(root => root.Id == id) is { } observed)
                {
                    return observed;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(250), deadline.Token);
            }
        }

        internal static async Task WaitUntilGoneAsync(SecondLifeClient client, Guid id, CancellationToken token)
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    await client.Objects.GetStateAsync(id, token);
                }
                catch (ObjectException)
                {
                    return;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(250), token);
            }
        }
    }
}
