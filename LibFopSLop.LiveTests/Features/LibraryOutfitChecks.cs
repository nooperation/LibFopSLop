using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Finds a classic skirt (and, informationally, a physics wearable) in the Library, copies the skirt into
    /// personal inventory, and wears it through the outfit editor. Used to create a soft-skirt physics target.
    /// </summary>
    internal static class LibraryOutfitChecks
    {
        private const int SkirtWearableType = 12;
        private const int PhysicsWearableType = 15;
        private const int MaximumFolderFetches = 240;

        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            _folderFetches = 0;
            var librarySkeleton = client.Inventory.GetSkeleton(InventorySource.Library)
                ?? throw new LiveCheckException("LibrarySkeletonMissing");
            var skirts = new List<(InventoryItem Item, string Folder)>();
            var physicsItems = new List<(InventoryItem Item, string Folder)>();
            await SearchFolderAsync(
                client,
                librarySkeleton.RootId,
                string.Empty,
                0,
                skirts,
                physicsItems,
                token);

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "library-outfit",
                code = "LibrarySkirts",
                skirts = skirts.Take(20).Select(candidate => new
                {
                    candidate.Item.Id,
                    candidate.Item.Name,
                    candidate.Folder,
                    candidate.Item.Flags,
                }),
            }));
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "library-outfit",
                code = "LibraryPhysics",
                physics = physicsItems.Take(20).Select(candidate => new
                {
                    candidate.Item.Id,
                    candidate.Item.Name,
                    candidate.Folder,
                }),
            }));

            var chosen = skirts
                .OrderByDescending(candidate => Score(candidate.Item.Name, candidate.Folder))
                .ThenBy(candidate => candidate.Item.Name, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (chosen.Item is null)
            {
                throw new LiveCheckException("LibrarySkirtMissing");
            }

            var personalSkeleton = client.Inventory.GetSkeleton()
                ?? throw new LiveCheckException("PersonalSkeletonMissing");
            var destination = personalSkeleton.Folders
                .Where(folder => folder.PreferredType == 5
                    || string.Equals(folder.Name, "Clothing", StringComparison.OrdinalIgnoreCase))
                .Select(folder => (Guid?)folder.Id)
                .FirstOrDefault() ?? personalSkeleton.RootId;

            var (wornItem, outfit) = await client.Appearance.WearLibraryItemAsync(chosen.Item.Id, destination, token);
            var refreshed = await client.Appearance.FetchCurrentOutfitAsync(token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "library-outfit",
                code = "Worn",
                sourceId = chosen.Item.Id,
                sourceName = chosen.Item.Name,
                sourceFolder = chosen.Folder,
                wornItem.Id,
                wornItem.Name,
                wornItem.ParentId,
                destination,
                linksChanged = outfit.LinksChanged,
                bakeStage = outfit.BakeStage.ToString(),
                simulatorRequestsQueued = outfit.SimulatorRequestsQueued,
                outfitLinks = refreshed.Links.Select(link => new { link.Name, link.TargetId, link.IsFolderLink }),
            }));
        }

        private static async Task SearchFolderAsync(
            SecondLifeClient client,
            Guid folderId,
            string path,
            int depth,
            List<(InventoryItem Item, string Folder)> skirts,
            List<(InventoryItem Item, string Folder)> physicsItems,
            CancellationToken token)
        {
            if (depth > 5 || skirts.Count >= 20 || _folderFetches >= MaximumFolderFetches)
            {
                return;
            }

            _folderFetches++;
            InventoryContents contents;
            try
            {
                contents = await client.Inventory.FetchFolderAsync(folderId, InventorySource.Library, token);
            }
            catch (Exception exception) when (exception is GridException or InvalidOperationException or ArgumentException)
            {
                return;
            }

            var folderPath = path.Length == 0 ? contents.Folder.Name : path + "/" + contents.Folder.Name;
            foreach (var item in contents.Items)
            {
                if (item.AssetType != 5 || item.Flags is not { } flags)
                {
                    continue;
                }

                var wearableType = flags & 0xff;
                if (wearableType == SkirtWearableType)
                {
                    skirts.Add((item, folderPath));
                }
                else if (wearableType == PhysicsWearableType)
                {
                    physicsItems.Add((item, folderPath));
                }
            }

            foreach (var child in contents.Folders
                .OrderByDescending(folder => FolderScore(folder.Name))
                .ThenBy(folder => folder.Name, StringComparer.OrdinalIgnoreCase))
            {
                await SearchFolderAsync(client, child.Id, folderPath, depth + 1, skirts, physicsItems, token);
                if (skirts.Count >= 20 || _folderFetches >= MaximumFolderFetches)
                {
                    return;
                }
            }
        }

        private static int FolderScore(string name)
        {
            var score = 0;
            if (name.Contains("skirt", StringComparison.OrdinalIgnoreCase)) score += 8;
            if (name.Contains("girl next door", StringComparison.OrdinalIgnoreCase)) score += 6;
            if (name.Contains("classic", StringComparison.OrdinalIgnoreCase)) score += 4;
            if (name.Contains("clothing", StringComparison.OrdinalIgnoreCase)) score += 3;
            if (name.Contains("female", StringComparison.OrdinalIgnoreCase)) score += 2;
            if (name.Contains("senra", StringComparison.OrdinalIgnoreCase)) score -= 6;
            if (name.Contains("mesh", StringComparison.OrdinalIgnoreCase)) score -= 6;
            return score;
        }

        private static int Score(string name, string folder)
        {
            var score = FolderScore(folder);
            if (name.Contains("skirt", StringComparison.OrdinalIgnoreCase)) score += 10;
            if (name.Contains("long", StringComparison.OrdinalIgnoreCase)) score += 2;
            if (name.Contains("short", StringComparison.OrdinalIgnoreCase)) score -= 2;
            if (name.Contains("mini", StringComparison.OrdinalIgnoreCase)) score -= 2;
            if (name.Contains("senra", StringComparison.OrdinalIgnoreCase)) score -= 8;
            return score;
        }

        private static int _folderFetches;
    }
}
