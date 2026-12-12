using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Live checks for the two inventory mutations that had no live assertion: ChangeInventoryItemFlags
    /// (the viewer's landmark-visited write path, LLTracker::setLandmarkVisited, lltracker.cpp:815-830)
    /// and MoveInventoryFolder. The dataserver applies both asynchronously to AIS, so each step polls
    /// the folder until the change is visible. Test folders are moved to Trash afterwards like the
    /// other inventory fixtures.
    /// </summary>
    internal static class InventoryFlagsFolderChecks
    {
        // LLInventoryItemFlags::II_FLAGS_LANDMARK_VISITED (llinventory/llinventorydefines.h:58).
        private const uint LandmarkVisited = 1;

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
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "inventory-flags-folders", code = "CreatingFolders" }));
                sourceFolder = await client.Inventory
                    .CreateFolderAsync(rootId, $"LibFopSLop flags source {stamp}", token)
                    .ConfigureAwait(false);
                destinationFolder = await client.Inventory
                    .CreateFolderAsync(rootId, $"LibFopSLop flags destination {stamp}", token)
                    .ConfigureAwait(false);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "inventory-flags-folders",
                    code = "FoldersCreated",
                    source = sourceFolder.Id,
                    destination = destinationFolder.Id,
                }));

                // A landmark item is what the viewer sets the visited flag on; LLTransactionID::tnull
                // makes the dataserver derive the landmark asset itself (LLLandmarkActions::createLandmarkHere,
                // lllandmarkactions.cpp:306-330).
                var item = await client.Inventory.CreateItemAsync(
                    sourceFolder.Id,
                    "Flag probe landmark",
                    "LibFopSLop landmark probe",
                    assetType: 3, // AT_LANDMARK
                    inventoryType: 3, // IT_LANDMARK
                    nextOwnerMask: 0x7FFFFFFF,
                    cancellationToken: token).ConfigureAwait(false);
                var before = (uint)((await client.Inventory
                    .FetchItemDetailsAsync(item.Id, InventorySource.Personal, token)
                    .ConfigureAwait(false)).Item.Flags ?? 0);
                await client.Inventory
                    .ChangeItemFlagsAsync(item.Id, before | LandmarkVisited, token)
                    .ConfigureAwait(false);
                await WaitForItemFlagsAsync(client, sourceFolder.Id, item.Id, before | LandmarkVisited, token)
                    .ConfigureAwait(false);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "inventory-flags-folders",
                    code = "ItemFlagsChanged",
                    item = item.Id,
                    before,
                    after = before | LandmarkVisited,
                }));

                Console.WriteLine(JsonSerializer.Serialize(new { kind = "inventory-flags-folders", code = "MovingFolder" }));
                await client.Inventory
                    .MoveFolderAsync(sourceFolder.Id, destinationFolder.Id, cancellationToken: token)
                    .ConfigureAwait(false);
                await WaitForFolderChildAsync(client, destinationFolder.Id, sourceFolder.Id, token)
                    .ConfigureAwait(false);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "inventory-flags-folders",
                    code = "FolderMoved",
                    folder = sourceFolder.Id,
                    parent = destinationFolder.Id,
                }));
            }
            catch (GridException exception)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "inventory-flags-folders",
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
                    // Moving the destination carries the nested source folder; the second move is a
                    // best-effort fallback when the folder move failed before nesting.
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

        private static async Task WaitForItemFlagsAsync(
            SecondLifeClient client,
            Guid folderId,
            Guid itemId,
            uint expected,
            CancellationToken token)
        {
            for (var attempt = 0; attempt < 20; attempt++)
            {
                var contents = await client.Inventory
                    .FetchFolderAsync(folderId, InventorySource.Personal, token)
                    .ConfigureAwait(false);
                var item = contents.Items.FirstOrDefault(candidate => candidate.Id == itemId);
                if (item?.Flags is { } flags && ((uint)flags & expected) == expected)
                {
                    return;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500), token).ConfigureAwait(false);
            }

            throw new LiveCheckException("ItemFlagsNotPersisted");
        }

        private static async Task WaitForFolderChildAsync(
            SecondLifeClient client,
            Guid parentId,
            Guid childId,
            CancellationToken token)
        {
            for (var attempt = 0; attempt < 20; attempt++)
            {
                var contents = await client.Inventory
                    .FetchFolderAsync(parentId, InventorySource.Personal, token)
                    .ConfigureAwait(false);
                if (contents.Folders.Any(folder => folder.Id == childId))
                {
                    return;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500), token).ConfigureAwait(false);
            }

            throw new LiveCheckException("FolderMoveNotPersisted");
        }
    }
}
