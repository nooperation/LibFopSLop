using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class PersonalTaskScriptInsertionChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var skeleton = owner.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
            var folder = skeleton.Folders.FirstOrDefault(folder => folder.PreferredType == 10) ?? throw new LiveCheckException("ScriptsFolderMissing");
            var nonce = Guid.NewGuid().ToString("N");
            var personal = await owner.Inventory.CreateScriptAsync(folder.Id, "LibFopSLop insert " + nonce, "Temporary personal-to-task script", token);
            try
            {
                var source = ObjectInventoryMetadataChecks.CounterSource(nonce);
                var compiled = await owner.Inventory.UploadScriptAsync(personal.Id, source, token);
                if (compiled.Compiled != true || compiled.SourceStored != true)
                {
                    throw new LiveCheckException("PersonalInsertionSourceCompileUnconfirmed");
                }
                var baseline = await owner.Inventory.FetchItemDetailsAsync(personal.Id, cancellationToken: token);
                using var events = owner.Subscribe<ObjectScriptInsertedEvent>();
                using var messages = owner.Subscribe<ObjectInstantMessageEvent>();
                foreach (var running in new[] { false, true })
                {
                    ObjectScriptInsertionResult inserted;
                    try
                    {
                        inserted = await owner.Objects.InsertScriptAsync(objectId, personal.Id, running, token);
                    }
                    catch (ObjectException error) when (error.Code == "PersonalScriptInsertionMetadataMismatch")
                    {
                        await ReportMetadataMismatchAsync(owner, objectId, baseline, token);
                        throw;
                    }
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
                    await using var reader = events.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                    if (await reader.MoveNextAsync() != true || reader.Current.Result != inserted
                        || inserted.State.Running != running || inserted.State.Mono != true || inserted.AssetId != compiled.UploadedAssetId)
                    {
                        throw new LiveCheckException("PersonalScriptInsertionEventOrRuntimeUnconfirmed");
                    }

                    if (running == true)
                    {
                        await ObjectInventoryMetadataChecks.VerifyTouchAsync(owner, observer, objectId, nonce, 1, personal.Name, messages, token);
                        var stopped = await owner.Objects.SetScriptRunningAsync(objectId, inserted.Item.Details.Item.Id, false, token);
                        var restarted = await owner.Objects.SetScriptRunningAsync(objectId, inserted.Item.Details.Item.Id, true, token);
                        if (stopped.Running != false || restarted.Running != true)
                        {
                            throw new LiveCheckException("InsertedScriptStopRestartUnconfirmed");
                        }
                        await ObjectInventoryMetadataChecks.VerifyTouchAsync(owner, observer, objectId, nonce, 2, personal.Name, messages, token);
                    }
                    await owner.Objects.RemoveInventoryItemAsync(objectId, inserted.Item.Details.Item.Id, token);
                    var contents = await owner.Objects.GetInventoryAsync(objectId, token);
                    var retained = await owner.Inventory.FetchItemDetailsAsync(personal.Id, cancellationToken: token);
                    var retainedSource = await owner.Inventory.GetScriptSourceAsync(personal.Id, token);
                    if (contents.Items.Any(item => item.Details.Item.Id == inserted.Item.Details.Item.Id) == true
                        || retained != baseline || retainedSource.AssetId != compiled.UploadedAssetId || retainedSource.Source != source)
                    {
                        throw new LiveCheckException("InsertedScriptRemovalOrOriginalRetentionUnconfirmed");
                    }
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "personal-task-script", code = "InsertionSourceRuntimeOriginalRetentionAndScopedTaskRemovalConfirmed", running }));
                }
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await owner.Inventory.TrashItemAsync(personal.Id, cleanup.Token);
                await owner.Inventory.DeleteTrashedItemAsync(personal.Id, cleanup.Token);
                var after = await owner.Inventory.FetchFolderAsync(folder.Id, cancellationToken: cleanup.Token);
                if (after.Items.Any(item => item.Id == personal.Id) == true)
                {
                    throw new LiveCheckException("PersonalInsertionSourceCleanupUnconfirmed");
                }
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "personal-task-script", code = "OnlyCreatedPersonalSourceRemovedAndAbsenceConfirmed" }));
            }
        }

        private static async Task ReportMetadataMismatchAsync(SecondLifeClient owner, Guid objectId, InventoryItemDetails source, CancellationToken token)
        {
            var inventory = await owner.Objects.GetInventoryAsync(objectId, token);
            var task = inventory.Items.Single(item => item.Details.Item.Name == source.Item.Name).Details;
            (string Field, bool Matches)[] checks =
            [
                ("Parent", task.Item.ParentId == objectId),
                ("Creator", task.CreatorId == source.CreatorId),
                ("Owner", task.OwnerId == source.OwnerId),
                ("Group", task.GroupId == source.GroupId),
                ("LastOwner", (task.LastOwnerId ?? Guid.Empty) == (source.LastOwnerId ?? Guid.Empty) || task.LastOwnerId == source.OwnerId),
                ("Thumbnail", (task.ThumbnailId ?? Guid.Empty) == Guid.Empty),
                ("BaseMask", task.BaseMask == source.BaseMask),
                ("OwnerMask", task.OwnerMask == source.OwnerMask),
                ("GroupMask", task.GroupMask == source.GroupMask),
                ("EveryoneMask", task.EveryoneMask == source.EveryoneMask),
                ("NextOwnerMask", task.NextOwnerMask == source.NextOwnerMask),
                ("Flags", task.Item.Flags == source.Item.Flags),
                ("SaleType", task.SaleType == source.SaleType),
                ("SalePrice", task.SalePrice == source.SalePrice),
                ("CreationDate", task.CreatedAt == source.CreatedAt),
            ];
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "personal-task-script-metadata", mismatchedFields = checks.Where(check => check.Matches == false).Select(check => check.Field).ToArray() }));
        }
    }
}
