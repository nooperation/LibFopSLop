using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class TaskInventoryInsertionChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid originalId, CancellationToken token)
        {
            await ObjectInventoryCopyChecks.RunAsync(owner, observer, originalId, token, async (item, ct) =>
            {
                var before = await owner.Objects.GetInventoryAsync(originalId, ct);
                if (before.Items.Any(row => row.Details.Item.Id == item.Id) == true)
                {
                    throw new LiveCheckException("TaskInsertionSourceAlreadyPresent");
                }

                var inserted = await owner.Objects.InsertInventoryItemAsync(originalId, item.Id, ct);
                if (inserted.Details.Item.ParentId != originalId
                    || inserted.Details.Item.Name != item.Name
                    || inserted.Details.Item.AssetType != item.AssetType
                    || inserted.Details.Item.InventoryType != item.InventoryType
                    || inserted.Details.OwnerId != owner.Avatar.Id)
                {
                    throw new LiveCheckException("TaskInsertionReadbackMismatch");
                }

                var after = await owner.Objects.GetInventoryAsync(originalId, ct);
                if (after.Items.Count(row => row.Details.Item.Id == inserted.Details.Item.Id) != 1)
                {
                    throw new LiveCheckException("TaskInsertionInventoryMissing");
                }

                var removed = await owner.Objects.RemoveInventoryItemAsync(originalId, inserted.Details.Item.Id, ct);
                if (removed.Items.Any(row => row.Details.Item.Id == inserted.Details.Item.Id) == true)
                {
                    throw new LiveCheckException("TaskInsertionRemovalUnconfirmed");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "task-inventory-insert",
                    code = "PersonalObjectInsertedReadBackAndRemoved",
                    taskItemId = inserted.Details.Item.Id,
                    assetType = inserted.Details.Item.AssetType,
                    inventoryType = inserted.Details.Item.InventoryType,
                }));
            });
        }
    }
}
