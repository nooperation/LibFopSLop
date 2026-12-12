using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises the InventoryThumbnailUpload capability end to end: upload a real JPEG2000 codestream for an
    /// owned inventory item, then poll AIS until the item reports the uploaded asset as its thumbnail. The image
    /// is an embedded 64×64 checkerboard encoded as a JPEG2000 codestream (the official uploader accepts
    /// dimensions from THUMBNAIL_SNAPSHOT_DIM_MIN=64 to MAX=256, llfloatersimplesnapshot.cpp:46-48); the grid's
    /// default plywood texture is larger and is rejected with "Invalid width: Value too large". The probe folder
    /// is trashed afterwards.
    /// </summary>
    internal static class InventoryThumbnailChecks
    {
        // 64×64 checkerboard, generated with CoreJ2K (rate 1.0, MCT on), 243 bytes.
        private const string TinyJpeg2000Base64 =
            "/0//UQAyAAAAAABAAAAAQAAAAAAAAAAAAAAAQAAAAEAAAAAAAAAAAAAEBwEBBwEBBwEBBwEB/1IADAABAAEBBQQEAAD/XAAjQm8Ybupu6m68ZwBnAGbiX0xfTF9kSANIA0hFT9JP0k9h/5AACgAAAAAAhgAB/1IADAABAAEBBQQEAAD/k8H5gwAByXpzr3nAwgiFwD6gMAHVJs/cFAHYS15ngICAgICAgICAgICAgICAgJA+ISART4iv7UIdskiR9o8AE/9IV/ahDtnQnlKAAAAAAAAwkJf+pQIAAAAABhISkPiEgBFPiK/tQh2zoID/2Q==";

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
                folder = await client.Inventory
                    .CreateFolderAsync(rootId, $"LibFopSLop thumbnail {stamp}", token)
                    .ConfigureAwait(false);
                var item = await client.Inventory
                    .CreateItemAsync(
                        folder.Id,
                        "Thumbnail probe landmark",
                        "LibFopSLop thumbnail upload probe",
                        assetType: 3, // AT_LANDMARK
                        inventoryType: 3, // IT_LANDMARK
                        nextOwnerMask: 0x7FFFFFFF,
                        cancellationToken: token)
                    .ConfigureAwait(false);

                var jpeg2000 = Convert.FromBase64String(TinyJpeg2000Base64);
                if (jpeg2000.Length < 4 || jpeg2000[0] != 0xFF || jpeg2000[1] != 0x4F || jpeg2000[2] != 0xFF || jpeg2000[3] != 0x51)
                {
                    throw new LiveCheckException("ThumbnailSourceIsNotAJpeg2000Codestream");
                }

                var thumbnailId = Guid.Empty;
                try
                {
                    thumbnailId = await client.Inventory
                        .UploadThumbnailAsync(item.Id, jpeg2000, cancellationToken: token)
                        .ConfigureAwait(false);
                }
                catch (AssetUploadException error)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "inventory-thumbnail",
                        code = "UploadFailed",
                        uploadCode = error.Code,
                        error.Detail,
                    }));
                    throw;
                }
                if (thumbnailId == Guid.Empty)
                {
                    throw new LiveCheckException("ThumbnailUploadReturnedNoAsset");
                }

                Guid? stored = null;
                for (var attempt = 0; attempt < 40; attempt++)
                {
                    var details = await client.Inventory
                        .FetchItemDetailsAsync(item.Id, InventorySource.Personal, token)
                        .ConfigureAwait(false);
                    if (details.Item.ThumbnailId == thumbnailId)
                    {
                        stored = details.Item.ThumbnailId;
                        break;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(500), token).ConfigureAwait(false);
                }

                if (stored != thumbnailId)
                {
                    throw new LiveCheckException("ThumbnailNotBoundToItem");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "inventory-thumbnail",
                    code = "ThumbnailUploadedAndBoundToItem",
                    item = item.Id,
                    thumbnail = thumbnailId,
                    bytes = jpeg2000.Length,
                }));
            }
            catch (Exception error)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "inventory-thumbnail",
                    code = "CheckFailed",
                    type = error.GetType().Name,
                    message = error.Message,
                }));
                throw;
            }
            finally
            {
                if (trashId is not null && folder is not null)
                {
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
