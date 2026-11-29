using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectInventoryMetadataChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var script = await ObjectScriptChecks.RunAsync(owner, objectId, token);
            var itemId = script.Details.Item.Id;
            var nonce = $"LibFopSLop metadata {Guid.NewGuid():N}";
            var source = CounterSource(nonce);
            using var messages = owner.Subscribe<ObjectInstantMessageEvent>();
            using var edits = owner.Subscribe<ObjectInventoryItemMetadataChangedEvent>();
            var (compiled, compiledState) = await ObjectScriptChecks.UploadAndObserveAsync(owner, objectId, itemId, source, true, token);
            if (compiled.Compiled != true || compiledState.Running != true)
            {
                throw new LiveCheckException("MetadataScriptCompilationUnconfirmed");
            }
            var before = (await owner.Objects.GetInventoryAsync(objectId, token)).Items.Single(item => item.Details.Item.Id == itemId);
            var originalSource = await owner.Objects.GetScriptSourceAsync(objectId, itemId, token);
            if (originalSource.Source != source || originalSource.AssetId != compiled.AssetId)
            {
                throw new LiveCheckException("TaskMetadataSourceBaselineUnconfirmed");
            }
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "task-metadata-baseline",
                assetAvailable = before.Details.AssetId is { } assetId && assetId != Guid.Empty,
                descriptionStillMatchesCreation = before.Details.Item.Description == script.Details.Item.Description,
                compiledAssetMatchesMetadata = before.Details.AssetId == compiled.AssetId,
            }));
            await VerifyTouchAsync(owner, observer, objectId, nonce, 1, script.Details.Item.Name, messages, token);
            var renamed = await owner.Objects.UpdateInventoryMetadataAsync(objectId, itemId, name: nonce, cancellationToken: token);
            await VerifyEditAsync(edits, objectId, renamed, token);
            if (renamed.Details.AssetId != before.Details.AssetId || renamed.Details.Item.Description != before.Details.Item.Description)
            {
                throw new LiveCheckException("TaskRenameAssetOrDescriptionMismatch");
            }
            await VerifyTouchAsync(owner, observer, objectId, nonce, 2, nonce, messages, token);
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-inventory-metadata", code = "RenameAndContinuousScriptStateConfirmed" }));
            const string Description = "Updated task description +\nSecond line";
            var described = await owner.Objects.UpdateInventoryMetadataAsync(objectId, itemId, description: Description, cancellationToken: token);
            await VerifyEditAsync(edits, objectId, described, token);
            if (described.Details.Item.Name != nonce || described.Details.Item.Description != Description || described.Details.AssetId != before.Details.AssetId)
            {
                throw new LiveCheckException("TaskDescriptionMetadataMismatch");
            }
            await VerifyTouchAsync(owner, observer, objectId, nonce, 3, nonce, messages, token);
            var downloaded = await owner.Objects.GetScriptSourceAsync(objectId, itemId, token);
            var state = await owner.Objects.GetScriptStateAsync(objectId, itemId, token);
            if (downloaded.Source != source || downloaded.AssetId != originalSource.AssetId || state.Running != true || state.Mono != compiledState.Mono)
            {
                throw new LiveCheckException("TaskMetadataSourceOrRuntimePreservationUnconfirmed");
            }
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-inventory-metadata",
                code = "RenameDescriptionEventsUnchangedAssetSourceAndContinuousObserverTriggeredExecutionConfirmed",
            }));
        }

        private static async Task VerifyEditAsync(EventSubscription<ObjectInventoryItemMetadataChangedEvent> events, Guid objectId, ObjectInventoryItem item, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            await foreach (var change in events.ReadAllAsync(stop.Token))
            {
                if (change.ObjectId == objectId && change.ItemId == item.Details.Item.Id && change.Item == item.Details.Item)
                {
                    return;
                }
            }
            throw new LiveCheckException("TaskMetadataEventUnconfirmed");
        }

        internal static string CounterSource(string nonce)
        {
            return $$"""
                integer touches = 0;
                default
                {
                    touch_start(integer count)
                    {
                        touches++;
                        llInstantMessage(llGetOwner(), "{{nonce}} " + (string)touches + " " + (string)llDetectedKey(0) + " [" + llGetScriptName() + "]");
                    }
                }
                """;
        }

        internal static async Task VerifyTouchAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, string nonce, int count, string name,
            EventSubscription<ObjectInstantMessageEvent> events, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            await observer.Objects.RequestTouchAsync(objectId, stop.Token);
            var expected = $"{nonce} {count} {observer.Avatar.Id:D} [{name}]";
            await foreach (var message in events.ReadAllAsync(stop.Token))
            {
                if (message.ObjectId == objectId && message.OwnerId == owner.Avatar.Id && message.Text == expected)
                {
                    return;
                }
            }
            throw new LiveCheckException("TaskMetadataScriptTouchUnconfirmed");
        }
    }
}
