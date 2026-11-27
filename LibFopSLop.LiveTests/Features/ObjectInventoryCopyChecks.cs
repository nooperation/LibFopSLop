using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectInventoryCopyChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token,
            Func<InventoryItem, CancellationToken, Task>? experiment = null)
        {
            var folderId = owner.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.PreferredType == 6)?.Id
                ?? throw new LiveCheckException("ObjectsFolderMissing");
            var before = await owner.Inventory.FetchFolderAsync(folderId, cancellationToken: token);
            var existing = before.Items.Select(item => item.Id).ToHashSet();
            var source = await owner.Objects.GetPropertiesAsync(objectId, token);
            using var events = owner.Subscribe<ObjectInventoryCopyCreatedEvent>();
            try
            {
                var item = await owner.Objects.TakeCopyAsync(objectId, folderId, token);
                var details = await owner.Inventory.FetchItemDetailsAsync(item.Id, cancellationToken: token);
                if (existing.Contains(item.Id) == true
                    || details.Item.ParentId != folderId
                    || details.OwnerId != owner.Avatar.Id
                    || details.CreatorId != source.CreatorId
                    || details.Item.Name != source.Name)
                {
                    throw new LiveCheckException("ObjectCopyInventoryReadbackUnconfirmed");
                }
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
                var confirmed = false;
                await foreach (var change in events.ReadAllAsync(stop.Token))
                {
                    if (change.ObjectId == objectId && change.ItemId == item.Id && change.FolderId == folderId)
                    {
                        confirmed = true;
                        break;
                    }
                }
                if (confirmed == false)
                {
                    throw new LiveCheckException("ObjectCopyEventUnconfirmed");
                }
                var state = await observer.Objects.GetStateAsync(objectId, token);
                var properties = await observer.Objects.GetPropertiesAsync(objectId, token);
                if (state.Id != objectId || properties.OwnerId != owner.Avatar.Id || properties.Name != source.Name)
                {
                    throw new LiveCheckException("ObjectCopyWorldOriginalUnconfirmed");
                }
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-take-copy", code = "OwnedInventoryItemAndObserverWorldPreservationConfirmed" }));
                if (experiment is not null)
                {
                    await experiment(item, token);
                }
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                var after = await owner.Inventory.FetchFolderAsync(folderId, cancellationToken: cleanup.Token);
                var candidates = after.Items.Where(item => existing.Contains(item.Id) == false && item.Name == source.Name && item.AssetType == 6).ToArray();
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-copy-cleanup", newTestCopies = candidates.Length }));
                foreach (var item in candidates)
                {
                    var details = await owner.Inventory.FetchItemDetailsAsync(item.Id, cancellationToken: cleanup.Token);
                    if (details.OwnerId != owner.Avatar.Id || details.CreatorId != source.CreatorId)
                    {
                        throw new LiveCheckException("ObjectCopyCleanupOwnershipMismatch");
                    }
                    await owner.Inventory.TrashItemAsync(item.Id, cleanup.Token);
                    await owner.Inventory.DeleteTrashedItemAsync(item.Id, cleanup.Token);
                }
                var remaining = await owner.Inventory.FetchFolderAsync(folderId, cancellationToken: cleanup.Token);
                if (remaining.Items.Any(item => existing.Contains(item.Id) == false && item.Name == source.Name) == true)
                {
                    throw new LiveCheckException("ObjectCopyCleanupUnconfirmed");
                }
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-take-copy", code = "OnlyNewTestObjectInventoryCopiesRemoved" }));
            }
        }
    }
}
