using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class TaskInventoryCopyChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token,
            Func<InventoryItem, CancellationToken, Task>? experiment = null)
        {
            var script = await ObjectScriptChecks.RunAsync(owner, objectId, token);
            var itemId = script.Details.Item.Id;
            var folderId = owner.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.PreferredType == 10)?.Id
                ?? throw new LiveCheckException("ScriptsFolderMissing");
            var existing = (await owner.Inventory.FetchFolderAsync(folderId, cancellationToken: token)).Items.Select(item => item.Id).ToHashSet();
            var nonce = $"LibFopSLop task copy {Guid.NewGuid():N}";
            var source = ObjectInventoryMetadataChecks.CounterSource(nonce);
            using var messages = owner.Subscribe<ObjectInstantMessageEvent>();
            using var copies = owner.Subscribe<ObjectInventoryItemCopiedEvent>();
            var compiled = await owner.Objects.UploadScriptAsync(objectId, itemId, source, running: true, cancellationToken: token);
            var compiledState = await owner.Objects.GetScriptStateAsync(objectId, itemId, token);
            if (compiled.Compiled != true || compiledState.Running != true)
            {
                throw new LiveCheckException("TaskCopyScriptCompilationUnconfirmed");
            }
            var originalSource = await owner.Objects.GetScriptSourceAsync(objectId, itemId, token);
            var sourceItem = (await owner.Objects.GetInventoryAsync(objectId, token)).Items.Single(item => item.Details.Item.Id == itemId);
            if (originalSource.Source != source || originalSource.AssetId != compiled.AssetId)
            {
                throw new LiveCheckException("TaskCopySourceBaselineUnconfirmed");
            }
            await ObjectInventoryMetadataChecks.VerifyTouchAsync(owner, observer, objectId, nonce, 1, script.Details.Item.Name, messages, token);
            try
            {
                var copied = await owner.Objects.CopyInventoryItemAsync(objectId, itemId, folderId, token);
                var details = await owner.Inventory.FetchItemDetailsAsync(copied.Id, cancellationToken: token);
                var copiedSource = await owner.Inventory.GetScriptSourceAsync(copied.Id, token);
                if (existing.Contains(copied.Id) == true || details.OwnerId != owner.Avatar.Id || details.CreatorId != sourceItem.Details.CreatorId
                    || details.Item.ParentId != folderId || details.Item.Name != script.Details.Item.Name
                    || copiedSource.AssetId != originalSource.AssetId || copiedSource.Source != source)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "task-inventory-copy",
                        code = "CopyReadbackDiagnostic",
                        newItem = existing.Contains(copied.Id) == false,
                        ownerMatches = details.OwnerId == owner.Avatar.Id,
                        creatorMatches = details.CreatorId == sourceItem.Details.CreatorId,
                        folderMatches = details.Item.ParentId == folderId,
                        nameMatches = details.Item.Name == script.Details.Item.Name,
                        assetMatches = copiedSource.AssetId == originalSource.AssetId,
                        assetAvailable = details.AssetId is { } asset && asset != Guid.Empty,
                    }));
                    throw new LiveCheckException("TaskCopyPersonalAssetReadbackMismatch");
                }
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
                var confirmed = false;
                await foreach (var receipt in copies.ReadAllAsync(stop.Token))
                {
                    if (receipt.ObjectId == objectId && receipt.SourceItemId == itemId && receipt.Item.Id == copied.Id
                        && (receipt.AssetId is null || receipt.AssetId == originalSource.AssetId))
                    {
                        confirmed = true;
                        break;
                    }
                }
                if (confirmed == false)
                {
                    throw new LiveCheckException("TaskCopyEventUnconfirmed");
                }
                await ObjectInventoryMetadataChecks.VerifyTouchAsync(owner, observer, objectId, nonce, 2, script.Details.Item.Name, messages, token);
                var retainedSource = await owner.Objects.GetScriptSourceAsync(objectId, itemId, token);
                var state = await owner.Objects.GetScriptStateAsync(objectId, itemId, token);
                if (retainedSource.AssetId != originalSource.AssetId || retainedSource.Source != source || state.Running != true || state.Mono != compiledState.Mono)
                {
                    throw new LiveCheckException("TaskCopySourceRuntimePreservationUnconfirmed");
                }
                await observer.Objects.GetStateAsync(objectId, token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "task-inventory-copy", code = "PersonalAssetAndOriginalSourceContinuousObserverTriggeredRuntimeConfirmed" }));
                if (experiment is not null)
                {
                    await experiment(copied, token);
                    await ObjectInventoryMetadataChecks.VerifyTouchAsync(owner, observer, objectId, nonce, 3, script.Details.Item.Name, messages, token);
                    var afterExperiment = await owner.Objects.GetScriptSourceAsync(objectId, itemId, token);
                    if (afterExperiment.AssetId != originalSource.AssetId || afterExperiment.Source != source)
                    {
                        throw new LiveCheckException("PersonalScriptEditChangedTaskOriginal");
                    }
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "task-inventory-copy", code = "PersonalEditsLeaveOriginalSourceAndContinuousRuntimeUnchanged" }));
                }
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                var after = await owner.Inventory.FetchFolderAsync(folderId, cancellationToken: cleanup.Token);
                foreach (var item in after.Items.Where(item => existing.Contains(item.Id) == false && item.Name == script.Details.Item.Name && item.AssetType == 10))
                {
                    var details = await owner.Inventory.FetchItemDetailsAsync(item.Id, cancellationToken: cleanup.Token);
                    if (details.OwnerId != owner.Avatar.Id || details.CreatorId != sourceItem.Details.CreatorId)
                    {
                        throw new LiveCheckException("TaskCopyCleanupOwnershipMismatch");
                    }
                    await owner.Inventory.TrashItemAsync(item.Id, cleanup.Token);
                    await owner.Inventory.DeleteTrashedItemAsync(item.Id, cleanup.Token);
                }
                var remaining = await owner.Inventory.FetchFolderAsync(folderId, cancellationToken: cleanup.Token);
                if (remaining.Items.Any(item => existing.Contains(item.Id) == false && item.Name == script.Details.Item.Name && item.AssetType == 10) == true)
                {
                    throw new LiveCheckException("TaskCopyCleanupUnconfirmed");
                }
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "task-inventory-copy", code = "OnlyNewTestPersonalScriptCopiesRemoved" }));
            }
        }
    }
}
