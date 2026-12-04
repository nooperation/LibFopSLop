using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class MapLayerChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var layers = new[]
            {
                MapItemType.Telehub,
                MapItemType.LandForSale,
                MapItemType.LandForSaleAdult,
                MapItemType.PgEvent,
                MapItemType.MatureEvent,
                MapItemType.AdultEvent,
            };

            foreach (var layer in layers)
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(25));
                    var items = await client.Map.GetItemsAsync(0, layer, timeout.Token);
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "map-layer",
                        itemType = layer,
                        count = items.Count,
                        infohubs = layer == MapItemType.Telehub
                            ? items.Count(item => item.Extra2 != 0)
                            : (int?)null,
                        telehubs = layer == MapItemType.Telehub
                            ? items.Count(item => item.Extra2 == 0)
                            : (int?)null,
                        samples = items.Take(5).Select(item => new
                        {
                            item.X,
                            item.Y,
                            item.Id,
                            item.Extra,
                            item.Extra2,
                            item.Name,
                        }),
                        reportedMissing = items
                            .Where(item => item.Name.Contains("DarkWood", StringComparison.OrdinalIgnoreCase)
                                || item.Name.Contains("Lusk", StringComparison.OrdinalIgnoreCase))
                            .Select(item => new
                            {
                                item.X,
                                item.Y,
                                item.Name,
                            })
                            .ToArray(),
                        // The world map places DarkWood at grid 996,1003 and Lusk at 998,1002.
                        // Report any row whose global position falls inside those regions, even
                        // when the parcel or event name does not mention the region.
                        darkWoodItems = items
                            .Where(item => item.X >= 254976 && item.X < 255232
                                && item.Y >= 256768 && item.Y < 257024)
                            .Select(item => new { item.X, item.Y, item.Name })
                            .ToArray(),
                        luskItems = items
                            .Where(item => item.X >= 255488 && item.X < 255744
                                && item.Y >= 256512 && item.Y < 256768)
                            .Select(item => new { item.X, item.Y, item.Name })
                            .ToArray(),
                    }));
                }
                catch (Exception exception) when (exception is not OperationCanceledException || token.IsCancellationRequested == false)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "map-layer",
                        itemType = layer,
                        error = exception.Message,
                        code = (exception as MapException)?.Code,
                    }));
                }
            }
        }
    }
}
