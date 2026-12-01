using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol;

namespace LibFopSLop.LiveTests.Features
{
    internal static class MaterialSaveChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var skeleton = client.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
            var folder = skeleton.Folders.FirstOrDefault(candidate => candidate.PreferredType == 57)
                ?? throw new LiveCheckException("MaterialFolderMissing");

            var nonce = Guid.NewGuid().ToString("N")[..8];
            var created = await client.Inventory.CreateMaterialAsync(folder.Id, "LibFopSLop Material " + nonce, "live check", token);
            try
            {
                if (created.AssetType != 57 || created.InventoryType != 26)
                {
                    throw new LiveCheckException("MaterialCreatedWithWrongTypes");
                }

                var json = MaterialCodec.BuildStandardMaterialJson(0.2f, 0.4f, 0.6f, metallic: 0.1f, roughness: 0.7f);
                var material = new MaterialAsset(MaterialAsset.CurrentVersion, json);
                var assetId = await client.Inventory.SaveMaterialAsync(created.Id, material, token);
                var read = await client.Inventory.GetMaterialAsync(created.Id, token);
                if (read.AssetId != assetId || read.Material.Version != material.Version || read.Material.GltfJson != json)
                {
                    throw new LiveCheckException("MaterialSaveReadbackMismatch");
                }

                // Re-uploading the exact bytes proves the wrapper is stable and the grid stores what we sent.
                var raw = await client.Inventory.GetMaterialAssetAsync(created.Id, token);
                var restoredId = await client.Inventory.SaveMaterialAssetAsync(created.Id, raw.Asset, token);
                var restored = await client.Inventory.GetMaterialAssetAsync(created.Id, token);
                if (restored.AssetId != restoredId || restored.Asset.SequenceEqual(raw.Asset) == false)
                {
                    throw new LiveCheckException("MaterialExactAssetMismatch");
                }

                using var document = JsonDocument.Parse(read.Material.GltfJson);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "material-save",
                    code = "MaterialCreatedSavedAndReadBack",
                    itemId = created.Id,
                    assetId,
                    restoredAssetId = restoredId,
                    version = read.Material.Version,
                    bytes = raw.Asset.Length,
                    gltfVersion = document.RootElement.GetProperty("asset").GetProperty("version").GetString(),
                }));
            }
            finally
            {
                await client.Inventory.TrashItemAsync(created.Id, token);
            }
        }
    }
}
