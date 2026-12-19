using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Build > Object > Save Back to Object Contents (save_object_back_to_contents, llviewermenu.cpp:5195-5218): an
    /// object rezzed from a prim's contents carries that prim as ObjectProperties FromTaskID, and DeRezObject
    /// DRD_SAVE_INTO_TASK_INVENTORY with the prim as destination writes the edited object back into its contents
    /// while it stays in the world.
    /// </summary>
    internal static class TaskInventorySaveBackChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid originalId, CancellationToken token)
        {
            await ObjectInventoryCopyChecks.RunAsync(owner, observer, originalId, token, async (item, ct) =>
            {
                var inserted = await owner.Objects.InsertInventoryItemAsync(originalId, item.Id, ct);
                var taskItemId = inserted.Details.Item.Id;
                var before = await owner.Objects.GetInventoryAsync(originalId, ct);
                var beforeRow = before.Items.SingleOrDefault(row => row.Details.Item.Id == taskItemId)
                    ?? throw new LiveCheckException("SaveBackTaskItemMissing");
                var source = await owner.Objects.GetStateAsync(originalId, ct);
                var position = source.Position ?? throw new LiveCheckException("SourceObjectPositionMissing");
                var target = position + new Vector3(0, 2, 0);
                Guid? rezzedId = null;
                try
                {
                    var rezzed = await owner.Objects.RezTaskInventoryAsync(originalId, taskItemId, new InventoryObjectPlacement(target - new Vector3(0, 0, 10))
                    {
                        Placement = ObjectPlacement.Raycast,
                        RayStart = target + new Vector3(0, 0, 2),
                    }, ct);
                    rezzedId = rezzed.Id;
                    var rezzedProperties = await owner.Objects.GetPropertiesAsync(rezzed.Id, ct);
                    if (rezzedProperties.FromTaskId != originalId)
                    {
                        throw new LiveCheckException("SaveBackFromTaskIdMissing");
                    }

                    // Edit the rezzed copy so the saved asset must differ from the stored one.
                    var editedScale = new Vector3(0.37f, 0.41f, 0.43f);
                    await owner.Objects.SetTransformAsync(rezzed.Id, new ObjectTransform(Scale: editedScale), ct);
                    await owner.Objects.DeRezAsync([rezzed.Id], ObjectDeRezDestination.SaveIntoTaskInventory, originalId, ct);

                    // The contents serial moves when the simulator writes the object back; the item can keep its id and
                    // the task read need not carry asset ids, so the rez below is the real proof.
                    ObjectInventorySnapshot? current = null;
                    for (var attempt = 0; attempt < 40; attempt++)
                    {
                        await Task.Delay(500, ct);
                        current = await owner.Objects.GetInventoryAsync(originalId, ct);
                        if (current.Serial != before.Serial)
                        {
                            break;
                        }
                    }

                    var savedRow = current?.Items.FirstOrDefault(row => row.Details.Item.Name == beforeRow.Details.Item.Name && row.Details.Item.AssetType == 6);
                    if (current is null || current.Serial == before.Serial || savedRow is null)
                    {
                        throw new LiveCheckException("SaveBackContentsUnchanged");
                    }

                    var stillThere = await observer.Objects.GetStateAsync(rezzed.Id, ct);
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "task-save-back",
                        code = "FromTaskIdSetAndContentsRewritten",
                        serialBefore = before.Serial,
                        serialAfter = current.Serial,
                        itemReplaced = savedRow.Details.Item.Id != taskItemId,
                        contentsCount = current.Items.Count,
                        worldCopyKept = stillThere.Id == rezzed.Id,
                    }));

                    // Rez the saved item to prove the edit is what went back into the contents.
                    var check = await owner.Objects.RezTaskInventoryAsync(originalId, savedRow.Details.Item.Id, new InventoryObjectPlacement(target + new Vector3(0, 2, -10))
                    {
                        Placement = ObjectPlacement.Raycast,
                        RayStart = target + new Vector3(0, 2, 2),
                    }, ct);
                    var checkState = await observer.Objects.GetStateAsync(check.Id, ct);
                    await owner.Objects.DeleteAsync(check.Id, ct);
                    if (checkState.Scale is not { } savedScale || Vector3.DistanceSquared(savedScale, editedScale) > 0.0001f)
                    {
                        throw new LiveCheckException("SaveBackSavedObjectNotEdited");
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "task-save-back", code = "RezzedSavedContentsCarryTheEdit", scale = new[] { savedScale.X, savedScale.Y, savedScale.Z } }));
                }
                finally
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    if (rezzedId is { } worldCopy)
                    {
                        await owner.Objects.DeleteAsync(worldCopy, cleanup.Token);
                    }

                    var contents = await owner.Objects.GetInventoryAsync(originalId, cleanup.Token);
                    foreach (var row in contents.Items.Where(row => row.Details.Item.AssetType == 6 && row.Details.Item.Name == beforeRow.Details.Item.Name).ToArray())
                    {
                        await owner.Objects.RemoveInventoryItemAsync(originalId, row.Details.Item.Id, cleanup.Token);
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "task-save-back", code = "TestCopiesAndContentsRemoved" }));
                }
            });
        }
    }
}
