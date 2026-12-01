using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class TaskNotecardSaveChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, CancellationToken token)
        {
            var skeleton = owner.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
            var folder = skeleton.Folders.FirstOrDefault(candidate => candidate.PreferredType == 7)
                ?? throw new LiveCheckException("NotecardFolderMissing");
            var location = owner.Avatar.Location ?? throw new LiveCheckException("AvatarPositionUnavailable");
            var rezPosition = location.Position + new Vector3(2, 0, 0);
            var nonce = Guid.NewGuid().ToString("N");
            var personal = await owner.Inventory.CreateNotecardAsync(folder.Id, "LibFopSLop task save " + nonce, "Temporary task-notecard save check", token);
            Guid? objectId = null;
            try
            {
                await owner.Inventory.SaveNotecardAsync(personal.Id, "before " + nonce, token);
                var created = await owner.Objects.CreateAsync(new ObjectCreation(rezPosition - new Vector3(0, 0, 10))
                {
                    Placement = ObjectPlacement.Raycast,
                    RayStart = rezPosition + new Vector3(0, 0, 2),
                }, token);
                objectId = created.Id;

                var inserted = await owner.Objects.InsertNotecardAsync(created.Id, personal.Id, token);
                var itemId = inserted.Details.Item.Id;

                var after = "after " + nonce + "\nsecond line";
                var saved = await owner.Objects.SaveNotecardAsync(created.Id, itemId, after, token);
                var readback = await owner.Objects.GetNotecardAsync(created.Id, itemId, token);
                if (readback.Text != after || readback.AssetId != saved.AssetId || saved.AssetId == Guid.Empty)
                {
                    throw new LiveCheckException("TaskNotecardSaveReadbackMismatch");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "task-notecard-save",
                    code = "TaskNotecardTextSavedAndReadBack",
                    objectId = created.Id,
                    itemId,
                    assetId = saved.AssetId,
                    bytes = after.Length,
                }));
            }
            finally
            {
                if (objectId is { } id)
                {
                    await owner.Objects.DeleteAsync(id, token);
                }

                await owner.Inventory.TrashItemAsync(personal.Id, token);
                await owner.Inventory.DeleteTrashedItemAsync(personal.Id, token);
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "task-notecard-save", code = "OnlyCreatedItemsRemoved" }));
        }
    }
}
