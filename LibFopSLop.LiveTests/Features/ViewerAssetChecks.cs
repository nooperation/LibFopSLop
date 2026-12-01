using System.Text;
using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ViewerAssetChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var skeleton = client.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
            var notecards = skeleton.Folders.FirstOrDefault(folder => folder.PreferredType == 7)
                ?? throw new LiveCheckException("NotecardFolderMissing");
            var name = "LibFopSLop asset " + Guid.NewGuid().ToString("N")[..8];
            var item = await client.Inventory.CreateNotecardAsync(notecards.Id, name, "Temporary ViewerAsset check", token);
            try
            {
                var text = "LIBFOPSLOP-VIEWER-ASSET " + Guid.NewGuid().ToString("N");
                var assetId = await client.Inventory.SaveNotecardAsync(item.Id, text, token);
                var transferred = await client.Inventory.GetNotecardAsync(item.Id, token);

                byte[] bytes;
                try
                {
                    bytes = await client.Inventory.GetAssetAsync(assetId, ViewerAssetType.Notecard, token);
                }
                catch (GridException error) when (error.Code == GridErrorCode.CapabilityNotGranted)
                {
                    // The current grid does not grant ViewerAsset, so the viewer's HTTP asset path never runs here.
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "viewer-asset", code = "ViewerAssetNotGranted" }));
                    return;
                }

                var downloaded = new UTF8Encoding(false, true).GetString(bytes);
                if (downloaded != transferred.Text)
                {
                    throw new LiveCheckException("ViewerAssetBytesDifferFromTransfer");
                }

                if (downloaded.Contains(text, StringComparison.Ordinal) == false)
                {
                    throw new LiveCheckException("ViewerAssetTextMissing");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "viewer-asset",
                    code = "ViewerAssetDownloadMatchesAuthorizedTransfer",
                    assetId,
                    bytes = bytes.Length,
                    transferBytes = Encoding.UTF8.GetByteCount(transferred.Text),
                }));
            }
            finally
            {
                await client.Inventory.TrashItemAsync(item.Id, token);
                await client.Inventory.DeleteTrashedItemAsync(item.Id, token);
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "viewer-asset", code = "OnlyCreatedNotecardRemoved" }));
        }
    }
}
