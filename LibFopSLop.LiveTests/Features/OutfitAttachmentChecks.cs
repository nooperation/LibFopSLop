using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class OutfitAttachmentChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var self = await WaitForSelfAsync(client, token);
            var outfit = await client.Appearance.FetchCurrentOutfitAsync(token);
            var linkTargets = outfit.Links.Select(link => link.TargetId).ToHashSet();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "outfit-links",
                code = "CurrentOutfitRead",
                links = outfit.Links.Count,
                items = outfit.Items.Count,
                selfAttachments = self.Attachments.Count,
                linkTargets = outfit.Links.Select(link => new { link.Name, link.TargetId, link.IsFolderLink }),
                attachments = self.Attachments.Select(attachment => new
                {
                    attachment.ObjectId,
                    attachment.AttachmentPoint,
                    inCurrentOutfit = linkTargets.Contains(attachment.ObjectId),
                }),
            }));

            var observed = client.Objects.GetObserved()
                .Where(snapshot => snapshot.AttachmentItemId != Guid.Empty && snapshot.AttachmentState is > 0)
                .ToArray();
            var selfObjectIds = self.Attachments.Select(attachment => attachment.ObjectId).ToHashSet();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "outfit-links",
                code = "ObservedAttachments",
                selfAvatarLocalId = client.Avatar.LocalId,
                observed = observed.Select(snapshot => new
                {
                    snapshot.Id,
                    snapshot.LocalId,
                    snapshot.ParentLocalId,
                    snapshot.Pcode,
                    snapshot.AttachmentItemId,
                    snapshot.AttachmentState,
                    inSelfAppearance = selfObjectIds.Contains(snapshot.Id),
                    inCurrentOutfit = linkTargets.Contains(snapshot.AttachmentItemId),
                    name = snapshot.Properties?.Name,
                    snapshot.OwnerId,
                }),
            }));

            foreach (var snapshot in observed.Where(snapshot => linkTargets.Contains(snapshot.AttachmentItemId) == false))
            {
                foreach (var source in new[] { InventorySource.Personal, InventorySource.Library })
                {
                    try
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(20));
                        var details = await client.Inventory.FetchItemDetailsAsync(snapshot.AttachmentItemId, source, timeout.Token);
                        string? parentFolderName = null;
                        var parentItemCount = 0;
                        var parentSortedIndex = -1;
                        try
                        {
                            var folder = await client.Inventory.FetchFolderAsync(details.Item.ParentId, source, timeout.Token);
                            parentFolderName = folder.Folder.Name;
                            parentItemCount = folder.Items.Count;
                            parentSortedIndex = folder.Items
                                .Select(item => item.Name)
                                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                                .ToList()
                                .IndexOf(details.Item.Name);
                        }
                        catch (Exception)
                        {
                        }

                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "outfit-links",
                            code = "OrphanAttachmentItem",
                            objectId = snapshot.Id,
                            itemId = snapshot.AttachmentItemId,
                            source = source.ToString(),
                            details.Item.Name,
                            details.Item.ParentId,
                            parentFolderName,
                            parentItemCount,
                            parentSortedIndex,
                            details.Item.AssetType,
                            details.Item.InventoryType,
                            details.Item.Flags,
                        }));
                        break;
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "outfit-links",
                            code = "OrphanAttachmentItemFailed",
                            objectId = snapshot.Id,
                            itemId = snapshot.AttachmentItemId,
                            source = source.ToString(),
                            error = exception.Message,
                        }));
                    }
                }
            }
        }

        private static async Task<SelfAppearance> WaitForSelfAsync(SecondLifeClient client, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    if (client.Appearance.Self is { } self)
                    {
                        return self;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), stop.Token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("SelfAppearanceMissing");
            }
        }
    }
}
