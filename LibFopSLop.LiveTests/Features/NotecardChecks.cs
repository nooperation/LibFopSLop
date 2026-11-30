using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class NotecardChecks
    {
        public static async Task RunAsync(SecondLifeClient first, SecondLifeClient second, CancellationToken token)
        {
            foreach (var client in new[] { first, second })
            {
                var skeleton = client.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
                var folder = skeleton.Folders.FirstOrDefault(folder => folder.PreferredType == 7)
                    ?? throw new LiveCheckException("NotecardFolderMissing");
                var nonce = Guid.NewGuid().ToString("N");
                var name = "LibFopSLop note " + nonce;
                var text = "LibFopSLop plain note " + nonce + "\nUnicode: \u20AC and +\nNo trailing newline";
                using var notified = client.Subscribe<InventoryItemNotifiedEvent>();
                await using var notifiedReader = notified.ReadAllAsync(token).GetAsyncEnumerator(token);
                var item = await client.Inventory.CreateNotecardAsync(folder.Id, name, "Temporary live notecard check", token);
                Guid? copiedItem = null;
                // The dataserver still sends UpdateCreateInventoryItem over UDP for a creation made through the legacy message.
                string? notification = null;
                using (var wait = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                using (var waitLinked = CancellationTokenSource.CreateLinkedTokenSource(token, wait.Token))
                {
                    try
                    {
                        while (await notifiedReader.MoveNextAsync())
                        {
                            if (notifiedReader.Current.ItemId == item.Id)
                            {
                                notification = notifiedReader.Current.Bulk ? "Bulk" : "UpdateCreateInventoryItem";
                                break;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (wait.IsCancellationRequested == true && token.IsCancellationRequested == false)
                    {
                    }
                }

                Console.WriteLine(JsonSerializer.Serialize(new { kind = "inventory-notifications", code = notification ?? "NoUdpCreateNotification", item = item.Id }));
                try
                {
                    foreach (var content in new[] { text, text + "\nEdited existing asset" })
                    {
                        var assetId = await client.Inventory.SaveNotecardAsync(item.Id, content, token);
                        var note = await client.Inventory.GetNotecardAsync(item.Id, token);
                        if (note.ItemId != item.Id || note.AssetId != assetId || note.Text != content || note.PacketCount < 1)
                        {
                            throw new LiveCheckException("NotecardContentReadbackMismatch");
                        }
                    }
                    var copiedName = name + " copy";
                    var copy = await client.Inventory.CopyItemAsync(item.Id, folder.Id, InventorySource.Personal, copiedName, token);
                    copiedItem = copy.Id;
                    var copyDetails = await client.Inventory.FetchItemDetailsAsync(copy.Id, InventorySource.Personal, token);
                    if (copyDetails.Item.Name != copiedName || copy.ParentId != folder.Id)
                    {
                        throw new LiveCheckException("CopyInventoryNewNameMismatch");
                    }

                    // ChangeInventoryItemFlags has no AIS-visible readback on this grid (probed on notecards and
                    // landmarks), so live coverage stays offline-only; see docs/coverage-todos.md.
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "inventory-notecards",
                        code = "CreationSaveEditExactUnicodeDownloadAndRenameCopyConfirmed",
                        copy = copy.Id,
                        copyName = copyDetails.Item.Name,
                    }));
                }
                finally
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    if (copiedItem is { } copied)
                    {
                        await client.Inventory.TrashItemAsync(copied, cleanup.Token);
                        await client.Inventory.DeleteTrashedItemAsync(copied, cleanup.Token);
                    }

                    await client.Inventory.TrashItemAsync(item.Id, cleanup.Token);
                    await client.Inventory.DeleteTrashedItemAsync(item.Id, cleanup.Token);
                    var after = await client.Inventory.FetchFolderAsync(folder.Id, cancellationToken: cleanup.Token);
                    if (after.Items.Any(child => child.Id == item.Id || (copiedItem is { } copyId && child.Id == copyId)) == true)
                    {
                        throw new LiveCheckException("NotecardCleanupUnconfirmed");
                    }
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "inventory-notecards", code = "OnlyCreatedItemsRemovedAndAbsenceConfirmed" }));
                }
            }
        }
    }
}
