using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    internal static class MaterialInspectChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var skeleton = client.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
            var folder = skeleton.Folders.FirstOrDefault(candidate => candidate.PreferredType == 57)
                ?? throw new LiveCheckException("MaterialFolderMissing");
            var contents = await client.Inventory.FetchFolderAsync(folder.Id, cancellationToken: token);
            var items = contents.Items.Where(item => item.AssetType == 57).ToArray();
            var report = new List<object>();
            foreach (var item in items.Take(2))
            {
                try
                {
                    var raw = await client.Inventory.GetMaterialAssetAsync(item.Id, token);
                    var text = System.Text.Encoding.UTF8.GetString(raw.Asset);
                    var decoded = MaterialCodec.Decode(raw.Asset);
                    report.Add(new
                    {
                        item = item.Name,
                        bytes = raw.Asset.Length,
                        head = text[..Math.Min(80, text.Length)],
                        version = decoded.Version,
                        gltf = decoded.GltfJson[..Math.Min(200, decoded.GltfJson.Length)],
                    });
                }
                catch (Exception error) when (error is FormatException or InvalidOperationException or GridException)
                {
                    report.Add(new { item = item.Name, error = error.GetType().Name, message = error.Message });
                }
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "material-inspect",
                code = items.Length == 0 ? "NoMaterialItems" : "MaterialItemsRead",
                folderItems = contents.Items.Count,
                materials = items.Length,
                report,
            }));
        }
    }
}
