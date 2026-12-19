using System.Text;
using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises the CopyInventoryFromNotecard capability. The audit had no notecard with an embedded item, so this
    /// check builds one: a landmark is created in a probe folder, its legacy inv_item block is synthesized exactly
    /// as LLNotecard::exportEmbeddedItemsStream/LLInventoryItem::exportLegacyStream write it, and the block is
    /// embedded in a notecard saved as raw asset bytes (SaveNotecardAssetAsync). Reading the notecard back confirms
    /// the embedded row; CopyFromNotecardAsync then copies the embedded landmark into the same folder, observed
    /// through AIS. The probe folder is trashed afterwards.
    /// </summary>
    internal static class NotecardCopyChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var skeleton = client.Inventory.GetSkeleton()
                ?? throw new LiveCheckException("InventorySkeletonMissing");
            var rootId = skeleton.RootId;
            var trashId = skeleton.Folders
                .FirstOrDefault(folder => folder.PreferredType == 14 && folder.ParentId == rootId)?.Id;
            var stamp = DateTimeOffset.UtcNow.ToString("HHmmss");
            InventoryFolder? folder = null;
            try
            {
                folder = await client.Inventory.CreateFolderAsync(rootId, $"LibFopSLop notecard copy {stamp}", token);
                var agent = client.Avatar.Id;
                var source = await client.Inventory.CreateItemAsync(
                    folder.Id,
                    "LibFopSLop embedded landmark",
                    "LibFopSLop notecard embed probe",
                    assetType: 3, // AT_LANDMARK
                    inventoryType: 3, // IT_LANDMARK
                    nextOwnerMask: 0x7FFFFFFF,
                    cancellationToken: token);
                var details = await client.Inventory.FetchItemDetailsAsync(source.Id, InventorySource.Personal, token);
                if (details.AssetId is not { } assetId || assetId == Guid.Empty)
                {
                    throw new LiveCheckException("EmbeddedSourceAssetMissing");
                }

                var description = source.Description ?? string.Empty;
                var embedded = NotecardCodec.CreateEmbeddedItem(0, source.Id, folder.Id, assetId, "landmark", "landmark", source.Name,
                    description, agent, agent, 0x7FFFFFFF, 0x7FFFFFFF, 0x7FFFFFFF, creationDate: DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                var notecardAsset = NotecardCodec.Encode("LibFopSLop notecard embedding probe " + embedded.Character + "\n", [embedded]);
                var notecard = await client.Inventory.CreateNotecardAsync(
                    folder.Id, $"LibFopSLop notecard carrier {stamp}", "CopyInventoryFromNotecard probe", token);
                await client.Inventory.SaveNotecardAssetAsync(notecard.Id, notecardAsset, token);

                var read = await client.Inventory.GetNotecardAsync(notecard.Id, token);
                if (read.HasUnparsedEmbeddedItems || read.Items.Count != 1
                    || read.Items[0].AssetId != assetId || read.Items[0].Name != source.Name)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "notecard-copy",
                        code = "EmbeddedItemReadBackDiagnostics",
                        text = read.Text,
                        unparsed = read.HasUnparsedEmbeddedItems,
                        items = read.Items.Select(item => new
                        {
                            item.ItemId,
                            item.ParentId,
                            item.AssetId,
                            item.AssetType,
                            item.InventoryType,
                            item.Name,
                            rawLength = item.Raw.Length,
                        }),
                        expectedItem = source.Id,
                        expectedAsset = assetId,
                        assetBytes = notecardAsset.Length,
                    }));
                    throw new LiveCheckException("EmbeddedItemNotReadBack");
                }

                // The grid copies the embedded row and assigns it a fresh item UUID; the capability answers with
                // the UUID stored in the notecard, not the original inventory item's id.
                var embeddedItemId = read.Items[0].ItemId;

                var before = (await client.Inventory.FetchFolderAsync(folder.Id, InventorySource.Personal, token))
                    .Items.Select(item => item.Id).ToHashSet();
                await client.Inventory.CopyFromNotecardAsync(
                    notecard.Id,
                    embeddedItemId,
                    destinationFolderId: folder.Id,
                    cancellationToken: token);

                Guid? copied = null;
                for (var attempt = 0; attempt < 40 && copied is null; attempt++)
                {
                    var contents = await client.Inventory.FetchFolderAsync(folder.Id, InventorySource.Personal, token);
                    copied = contents.Items
                        .FirstOrDefault(item => before.Contains(item.Id) == false
                            && item.Name == source.Name
                            && item.AssetType == 3)?.Id;
                    if (copied is null)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(500), token);
                    }
                }

                if (copied is null)
                {
                    throw new LiveCheckException("NotecardCopyItemNotObserved");
                }

                var copiedDetails = await client.Inventory.FetchItemDetailsAsync(copied.Value, InventorySource.Personal, token);
                if (copiedDetails.AssetId != assetId || copiedDetails.OwnerId != agent)
                {
                    throw new LiveCheckException("NotecardCopyReadbackMismatch");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "notecard-copy",
                    code = "EmbeddedItemCopiedFromNotecard",
                    notecard = notecard.Id,
                    embedded = source.Id,
                    copied = copied.Value,
                    assetId,
                    copiedAssetId = copiedDetails.AssetId,
                    notecardBytes = notecardAsset.Length,
                }));
            }
            finally
            {
                if (trashId is not null && folder is not null)
                {
                    try
                    {
                        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                        await client.Inventory.MoveFolderAsync(folder.Id, trashId.Value, stamp: false, cleanup.Token);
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
