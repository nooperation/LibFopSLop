using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class TaskNotecardChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var skeleton = owner.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
            var folder = skeleton.Folders.FirstOrDefault(folder => folder.PreferredType == 7) ?? throw new LiveCheckException("NotecardFolderMissing");
            var nonce = Guid.NewGuid().ToString("N");
            var name = "LibFopSLop task note " + nonce;
            var lines = new[] { "LibFopSLop task note " + nonce, "second line " + nonce };
            var text = string.Join('\n', lines);
            var personal = await owner.Inventory.CreateNotecardAsync(folder.Id, name, "Temporary personal-to-task notecard", token);
            Guid? taskItemId = null;
            Guid? scriptItemId = null;
            try
            {
                var assetId = await owner.Inventory.SaveNotecardAsync(personal.Id, text, token);
                var baseline = await owner.Inventory.FetchItemDetailsAsync(personal.Id, cancellationToken: token);
                using var events = owner.Subscribe<ObjectNotecardInsertedEvent>();
                ObjectInventoryItem inserted;
                try
                {
                    inserted = await owner.Objects.InsertNotecardAsync(objectId, personal.Id, token);
                }
                catch (ObjectException error) when (error.Code == "PersonalNotecardInsertionMetadataMismatch")
                {
                    await ReportMetadataMismatchAsync(owner, objectId, baseline, token);
                    throw;
                }

                taskItemId = inserted.Details.Item.Id;
                using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token))
                {
                    await using var reader = events.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                    if (await reader.MoveNextAsync() != true
                        || reader.Current.ObjectId != objectId
                        || reader.Current.SourceItemId != personal.Id
                        || reader.Current.Item.Details.Item.Id != taskItemId
                        || reader.Current.AssetId != assetId)
                    {
                        throw new LiveCheckException("TaskNotecardInsertionEventUnconfirmed");
                    }
                }

                var task = await owner.Objects.GetNotecardAsync(objectId, taskItemId.Value, token);
                if (task.ItemId != taskItemId.Value || task.AssetId != assetId || task.Text != text)
                {
                    throw new LiveCheckException("TaskNotecardExactAssetReadbackUnconfirmed");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "personal-task-notecard-metadata",
                    personalCreationDate = baseline.CreatedAt,
                    taskCreationDate = inserted.Details.CreatedAt,
                    personalLastOwner = baseline.LastOwnerId,
                    taskLastOwner = inserted.Details.LastOwnerId,
                    assetMatched = inserted.Details.AssetId == assetId,
                }));

                Console.WriteLine(JsonSerializer.Serialize(new { kind = "personal-task-notecard", code = "InsertionEventAndExactTaskAssetReadbackConfirmed" }));

                var script = await owner.Objects.CreateScriptAsync(objectId, "LibFopSLop note reader " + nonce, "Temporary task notecard reader", cancellationToken: token);
                scriptItemId = script.Details.Item.Id;
                var source = ReaderSource(name, nonce);
                var (compiled, compiledState) = await ObjectScriptChecks.UploadAndObserveAsync(owner, objectId, scriptItemId.Value, source, true, token);
                if (compiled.Compiled != true || compiledState.Running != true)
                {
                    throw new LiveCheckException("TaskNotecardReaderCompilationUnconfirmed");
                }

                using var messages = owner.Subscribe<ObjectInstantMessageEvent>();
                await VerifyLineReadAsync(owner, observer, objectId, nonce, lines, messages, token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "personal-task-notecard", code = "ObserverTouchReadKnownTaskNotecardLineConfirmed" }));

                await owner.Objects.RemoveInventoryItemAsync(objectId, scriptItemId.Value, token);
                scriptItemId = null;
                await owner.Objects.RemoveInventoryItemAsync(objectId, taskItemId.Value, token);
                taskItemId = null;
                var contents = await owner.Objects.GetInventoryAsync(objectId, token);
                if (contents.Items.Any(item => item.Details.Item.Id == inserted.Details.Item.Id || item.Details.Item.Id == script.Details.Item.Id))
                {
                    throw new LiveCheckException("TaskNotecardScopedRemovalUnconfirmed");
                }

                var retained = await owner.Inventory.FetchItemDetailsAsync(personal.Id, cancellationToken: token);
                var retainedNote = await owner.Inventory.GetNotecardAsync(personal.Id, token);
                if (retained != baseline || retainedNote.AssetId != assetId || retainedNote.Text != text)
                {
                    throw new LiveCheckException("PersonalNotecardOriginalRetentionUnconfirmed");
                }

                Console.WriteLine(JsonSerializer.Serialize(new { kind = "personal-task-notecard", code = "ScopedTaskRemovalAndPersonalOriginalRetentionConfirmed" }));
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                if (scriptItemId is { } staleScript)
                {
                    await TryRemoveTaskItemAsync(owner, objectId, staleScript, cleanup.Token);
                }
                if (taskItemId is { } staleNotecard)
                {
                    await TryRemoveTaskItemAsync(owner, objectId, staleNotecard, cleanup.Token);
                }
                if (scriptItemId is not null || taskItemId is not null)
                {
                    var remaining = await owner.Objects.GetInventoryAsync(objectId, cleanup.Token);
                    if (remaining.Items.Any(item => item.Details.Item.Id == scriptItemId || item.Details.Item.Id == taskItemId))
                    {
                        throw new LiveCheckException("TaskNotecardCleanupUnconfirmed");
                    }
                }

                await owner.Inventory.TrashItemAsync(personal.Id, cleanup.Token);
                await owner.Inventory.DeleteTrashedItemAsync(personal.Id, cleanup.Token);
                var after = await owner.Inventory.FetchFolderAsync(folder.Id, cancellationToken: cleanup.Token);
                if (after.Items.Any(item => item.Id == personal.Id))
                {
                    throw new LiveCheckException("TaskNotecardPersonalCleanupUnconfirmed");
                }

                Console.WriteLine(JsonSerializer.Serialize(new { kind = "personal-task-notecard", code = "OnlyCreatedItemsRemovedAndAbsenceConfirmed" }));
            }
        }

        private static string ReaderSource(string notecardName, string nonce)
        {
            return $$"""
                integer line = 0;
                default
                {
                    touch_start(integer count)
                    {
                        llGetNotecardLine("{{notecardName}}", line);
                    }
                    dataserver(key query, string data)
                    {
                        llInstantMessage(llGetOwner(), "{{nonce}}|" + (string)line + "|" + data);
                        line++;
                        if (line < 10)
                        {
                            llGetNotecardLine("{{notecardName}}", line);
                        }
                    }
                }
                """;
        }

        private static async Task VerifyLineReadAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, string nonce, string[] lines,
            EventSubscription<ObjectInstantMessageEvent> messages, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await observer.Objects.RequestTouchAsync(objectId, stop.Token);
                await foreach (var message in messages.ReadAllAsync(stop.Token))
                {
                    if (message.ObjectId != objectId || message.OwnerId != owner.Avatar.Id || message.Text.StartsWith(nonce + "|", StringComparison.Ordinal) == false)
                    {
                        continue;
                    }

                    var parts = message.Text.Split('|', 3);
                    if (parts.Length == 3 && Array.Exists(lines, line => line == parts[2].TrimEnd('\r')))
                    {
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("TaskNotecardScriptLineReadTimeout");
            }

            throw new LiveCheckException("TaskNotecardScriptLineReadUnconfirmed");
        }

        private static async Task TryRemoveTaskItemAsync(SecondLifeClient owner, Guid objectId, Guid itemId, CancellationToken token)
        {
            try
            {
                await owner.Objects.RemoveInventoryItemAsync(objectId, itemId, token);
            }
            catch (ObjectException)
            {
                // The item may already be gone when the primary workflow failed after removal.
            }
        }

        private static async Task ReportMetadataMismatchAsync(SecondLifeClient owner, Guid objectId, InventoryItemDetails source, CancellationToken token)
        {
            var inventory = await owner.Objects.GetInventoryAsync(objectId, token);
            var matches = inventory.Items.Where(item => item.Details.Item.Name == source.Item.Name).ToArray();
            if (matches.Length != 1)
            {
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "personal-task-notecard-metadata", matchedItems = matches.Length }));
                return;
            }

            var task = matches[0].Details;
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
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "personal-task-notecard-metadata", mismatchedFields = checks.Where(check => check.Matches == false).Select(check => check.Field).ToArray() }));
        }
    }
}
