using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol;

namespace LibFopSLop.LiveTests.Features
{
    internal static class GestureSaveChecks
    {

        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var skeleton = client.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
            var folder = skeleton.Folders.FirstOrDefault(candidate => candidate.PreferredType == 21)
                ?? throw new LiveCheckException("GestureFolderMissing");
            var contents = await client.Inventory.FetchFolderAsync(folder.Id, cancellationToken: token);
            var source = contents.Items.FirstOrDefault(candidate => candidate.AssetType == 21)
                ?? throw new LiveCheckException("PersonalGestureItemMissing");
            var original = await client.Inventory.GetGestureAssetAsync(source.Id, token);

            // The viewer creates the gesture item first and saves the asset into that new item, so the uploader only
            // ever sees items the agent owns and may modify. Re-uploading into a borrowed item is refused by the grid.
            var nonce = Guid.NewGuid().ToString("N")[..8];
            var created = await client.Inventory.CreateGestureAsync(folder.Id, "LibFopSLop Gesture " + nonce, "live check", token);
            if (created.AssetType != 21 || created.InventoryType != 20)
            {
                throw new LiveCheckException("GestureCreatedWithWrongTypes");
            }

            try
            {
                var probe = new GestureFile(255, 0, "libfopslop" + nonce, string.Empty, [new GestureChatStep("/libfopslop " + nonce)]);
                var probeAssetId = await client.Inventory.SaveGestureAsync(created.Id, probe, token);
                var saved = await client.Inventory.GetGestureAsync(created.Id, token);
                if (saved.AssetId != probeAssetId || saved.Gesture.Trigger != probe.Trigger || saved.Gesture.Steps.Count != 1)
                {
                    throw new LiveCheckException("GestureSaveReadbackMismatch");
                }

                var uploaded = await client.Inventory.GetGestureAssetAsync(created.Id, token);
                if (uploaded.Asset.SequenceEqual(GestureCodec.Encode(probe)) == false)
                {
                    throw new LiveCheckException("GestureSaveBytesMismatch");
                }

                // Byte-identical re-upload of a real grid asset proves the encoder was never the variable.
                var realAssetId = await client.Inventory.SaveGestureAssetAsync(created.Id, original.Asset, token);
                var realUploaded = await client.Inventory.GetGestureAssetAsync(created.Id, token);
                if (realUploaded.AssetId != realAssetId || realUploaded.Asset.SequenceEqual(original.Asset) == false)
                {
                    throw new LiveCheckException("GestureSaveExactAssetMismatch");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "gesture-save",
                    code = "GestureCreatedSavedAndReadBack",
                    itemId = created.Id,
                    probeAssetId,
                    realAssetId,
                    bytes = original.Asset.Length,
                }));
            }
            finally
            {
                await client.Inventory.TrashItemAsync(created.Id, token);
            }
        }
    }
}