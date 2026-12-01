using System.Text;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class GestureInspectChecks
    {
        public static async Task RunAsync(SecondLifeClient first, SecondLifeClient second, CancellationToken token)
        {
            foreach (var (client, label) in new[] { (first, "first"), (second, "second") })
            {
                var skeleton = client.Inventory.GetSkeleton();
                var folder = skeleton?.Folders.FirstOrDefault(candidate => candidate.PreferredType == 21);
                if (folder is null)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "gesture-inspect", code = "GestureFolderMissing", bot = label }));
                    continue;
                }

                var contents = await client.Inventory.FetchFolderAsync(folder.Id, cancellationToken: token);
                var items = contents.Items.Where(candidate => candidate.AssetType == 21).Take(3).ToArray();
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "gesture-inspect",
                    code = "GestureFolderScanned",
                    bot = label,
                    folder = folder.Name,
                    items = items.Length,
                }));

                foreach (var item in items)
                {
                    var asset = await client.Inventory.GetGestureAssetAsync(item.Id, token);
                    var text = Encoding.UTF8.GetString(asset.Asset);
                    var printable = text.All(ch => ch == '\n' || ch == '\r' || ch >= ' ');
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "gesture-inspect",
                        code = "AssetRead",
                        bot = label,
                        itemId = item.Id,
                        name = item.Name,
                        assetId = asset.AssetId,
                        bytes = asset.Asset.Length,
                        printable,
                        text = printable ? text : null,
                        hex = printable ? null : Convert.ToHexString(asset.Asset.AsSpan(0, Math.Min(256, asset.Asset.Length))),
                    }));
                }
            }
        }
    }
}
