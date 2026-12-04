using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    internal static class InventoryLinkChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var skeleton = client.Inventory.GetSkeleton()
                ?? throw new LiveCheckException("InventorySkeletonMissing");
            var rootId = skeleton.RootId;
            var trashId = skeleton.Folders
                .FirstOrDefault(folder => folder.PreferredType == 14 && folder.ParentId == rootId)?.Id;
            var stamp = DateTimeOffset.UtcNow.ToString("HHmmss");
            InventoryFolder? sourceFolder = null;
            InventoryFolder? destinationFolder = null;
            try
            {
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "inventory-links", code = "CreatingSourceFolder" }));
                sourceFolder = await client.Inventory
                    .CreateFolderAsync(rootId, $"LibFopSLop link source {stamp}", token)
                    .ConfigureAwait(false);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "inventory-links", code = "CreatingDestinationFolder" }));
                destinationFolder = await client.Inventory
                    .CreateFolderAsync(rootId, $"LibFopSLop link destination {stamp}", token)
                    .ConfigureAwait(false);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "inventory-links", code = "CreatingNotecard" }));
                var item = await client.Inventory
                    .CreateNotecardAsync(sourceFolder.Id, "Link probe note", "LibFopSLop link probe", token)
                    .ConfigureAwait(false);
                var assetId = await client.Inventory
                    .SaveNotecardAsync(item.Id, "LibFopSLop link probe", token)
                    .ConfigureAwait(false);
                if (assetId == Guid.Empty)
                {
                    throw new LiveCheckException("LinkProbeAssetMissing");
                }

                // The dataserver applies UDP folder/item creation asynchronously to AIS.
                await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "inventory-links", code = "CreatingItemLink" }));
                var itemLink = await client.Inventory
                    .CreateItemLinkAsync(destinationFolder.Id, item.Id, token)
                    .ConfigureAwait(false);
                if (itemLink.IsFolderLink == true || itemLink.TargetId != item.Id)
                {
                    throw new LiveCheckException("ItemLinkReadBackMismatch");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "inventory-links",
                    code = "ItemLinkCreated",
                    linkId = itemLink.Id,
                    targetId = itemLink.TargetId,
                    itemLink.Name,
                }));

                await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "inventory-links", code = "CreatingFolderLink" }));
                var folderLink = await client.Inventory
                    .CreateFolderLinkAsync(destinationFolder.Id, sourceFolder.Id, token)
                    .ConfigureAwait(false);
                if (folderLink.IsFolderLink == false || folderLink.TargetId != sourceFolder.Id)
                {
                    throw new LiveCheckException("FolderLinkReadBackMismatch");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "inventory-links",
                    code = "FolderLinkCreated",
                    linkId = folderLink.Id,
                    targetId = folderLink.TargetId,
                    folderLink.Name,
                }));

                var contents = await client.Inventory
                    .FetchFolderAsync(destinationFolder.Id, InventorySource.Personal, token)
                    .ConfigureAwait(false);
                if (contents.Links.Any(link => link.Id == itemLink.Id) == false
                    || contents.Links.Any(link => link.Id == folderLink.Id) == false)
                {
                    throw new LiveCheckException("LinksMissingFromFolder");
                }

                await client.Inventory
                    .RemoveItemLinkAsync(destinationFolder.Id, itemLink.Id, token)
                    .ConfigureAwait(false);
                await client.Inventory
                    .RemoveFolderLinkAsync(destinationFolder.Id, folderLink.Id, token)
                    .ConfigureAwait(false);

                contents = await client.Inventory
                    .FetchFolderAsync(destinationFolder.Id, InventorySource.Personal, token)
                    .ConfigureAwait(false);
                if (contents.Links.Any(link => link.Id == itemLink.Id || link.Id == folderLink.Id) == true)
                {
                    throw new LiveCheckException("LinksRemainAfterRemoval");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "inventory-links",
                    code = "LinksRemoved",
                }));
            }
            catch (GridException exception)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "inventory-links",
                    code = "HttpError",
                    status = exception.HttpStatus,
                    serverMessage = exception.ServerMessage,
                }));
                throw;
            }
            finally
            {
                if (trashId is not null)
                {
                    foreach (var folder in new[] { destinationFolder, sourceFolder })
                    {
                        if (folder is null)
                        {
                            continue;
                        }

                        try
                        {
                            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                            await client.Inventory.MoveFolderAsync(folder.Id, trashId.Value, stamp: false, cleanup.Token)
                                .ConfigureAwait(false);
                        }
                        catch (Exception)
                        {
                            // Probe cleanup is best effort.
                        }
                    }
                }
            }
        }
    }
}
