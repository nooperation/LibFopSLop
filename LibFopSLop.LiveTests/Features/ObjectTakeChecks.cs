using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Where a taken object ends up when no folder is named: a copy in Objects, an object rezzed from inventory in the
    /// folder it came from (handle_take and handle_take_copy, llviewermenu.cpp:5238,5369).
    /// </summary>
    internal static class ObjectTakeChecks
    {
        private const int ObjectsFolderType = 6;

        public static async Task RunAsync(SecondLifeClient owner, Guid originalId, CancellationToken token)
        {
            var skeleton = owner.Inventory.GetSkeleton() ?? throw new LiveCheckException("InventorySkeletonMissing");
            var objects = skeleton.Folders.First(folder => folder.PreferredType == ObjectsFolderType && folder.ParentId == skeleton.RootId).Id;
            var name = (await owner.Objects.GetPropertiesAsync(originalId, token)).Name;
            var origin = await owner.Inventory.CreateFolderAsync(skeleton.RootId, $"~take{Guid.NewGuid():N}"[..13], token);
            Guid? rezzedId = null;
            try
            {
                await owner.Objects.DeRezAsync([originalId], ObjectDeRezDestination.AcquireToAgentInventory, cancellationToken: token);
                var copyPlace = await FindAsync(owner, name, [objects, origin.Id], [], token);
                Write("TakeCopy", copyPlace?.ParentId == objects ? "Objects" : copyPlace is null ? "nowhere" : "elsewhere");

                var item = await owner.Objects.TakeCopyAsync(originalId, origin.Id, token);
                var position = (await owner.Objects.GetStateAsync(originalId, token)).Position ?? throw new LiveCheckException("SourceObjectPositionMissing");
                var target = position + new Vector3(2, 0, 0);
                var rezzed = await owner.Objects.RezInventoryAsync(item.Id, new InventoryObjectPlacement(target - new Vector3(0, 0, 10))
                {
                    Placement = ObjectPlacement.Raycast,
                    RayStart = target + new Vector3(0, 0, 2),
                }, token);
                rezzedId = rezzed.Id;
                var properties = await owner.Objects.GetPropertiesAsync(rezzed.Id, token);
                Write("RezzedFrom", properties.FolderId == origin.Id ? "origin" : properties.FolderId == Guid.Empty ? "unknown" : "elsewhere");

                await owner.Objects.DeRezAsync([rezzed.Id], ObjectDeRezDestination.TakeIntoAgentInventory, cancellationToken: token);
                var known = new HashSet<Guid> { item.Id };
                if (copyPlace is not null)
                {
                    known.Add(copyPlace.Id);
                }

                var taken = await FindAsync(owner, name, [origin.Id, objects], known, token);
                Write("Take", taken?.ParentId == origin.Id ? "origin" : taken?.ParentId == objects ? "Objects" : taken is null ? "nowhere" : "elsewhere");
                if (copyPlace?.ParentId != objects || taken?.ParentId != origin.Id)
                {
                    throw new LiveCheckException("ObjectTakenIntoTheWrongFolder");
                }
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                if (rezzedId is { } left && owner.Objects.FindObserved(left) is not null)
                {
                    await owner.Objects.DeleteAsync(left, cleanup.Token);
                }

                foreach (var folder in new[] { objects, origin.Id })
                {
                    var contents = await owner.Inventory.FetchFolderAsync(folder, InventorySource.Personal, cleanup.Token);
                    foreach (var item in contents.Items.Where(item => item.Name == name))
                    {
                        await owner.Inventory.TrashItemAsync(item.Id, cleanup.Token);
                    }
                }

                await owner.Inventory.MoveFolderAsync(origin.Id, skeleton.Folders.First(folder => folder.PreferredType == 14).Id, cancellationToken: cleanup.Token);
                Write("Cleanup", "Trash");
            }
        }

        private static async Task<InventoryItem?> FindAsync(SecondLifeClient owner, string name, Guid[] folders, HashSet<Guid> known, CancellationToken token)
        {
            for (var attempt = 0; attempt < 12; attempt++)
            {
                await Task.Delay(1500, token);
                foreach (var folder in folders)
                {
                    var contents = await owner.Inventory.FetchFolderAsync(folder, InventorySource.Personal, token);
                    if (contents.Items.FirstOrDefault(item => item.Name == name && known.Contains(item.Id) == false) is { } found)
                    {
                        return found;
                    }
                }
            }

            return (await owner.Inventory.FetchOrphansAsync(token)).FirstOrDefault(item => item.Name == name && known.Contains(item.Id) == false);
        }

        private static void Write(string step, string place)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-take", code = step, place }));
        }
    }
}
