using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class PersonalScriptCreationChecks
    {
        public static async Task RunAsync(SecondLifeClient first, SecondLifeClient second, CancellationToken token)
        {
            foreach (var client in new[] { first, second })
            {
                var skeleton = client.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
                var folder = skeleton.Folders.FirstOrDefault(folder => folder.PreferredType == 10) ?? throw new LiveCheckException("ScriptsFolderMissing");
                using var events = client.Subscribe<PersonalScriptCreatedEvent>();
                var nonce = Guid.NewGuid().ToString("N");
                var item = await client.Inventory.CreateScriptAsync(folder.Id, "LibFopSLop script " + nonce, "Temporary live personal script check", token);
                try
                {
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
                    await using var reader = events.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                    if (await reader.MoveNextAsync() != true || reader.Current.Item != item || item.AssetType != 10 || item.InventoryType != 10)
                    {
                        throw new LiveCheckException("PersonalScriptCreationEventOrTypeMismatch");
                    }
                    var initial = await client.Inventory.GetScriptSourceAsync(item.Id, token);
                    if (initial.ItemId != item.Id || initial.AssetId == Guid.Empty || string.IsNullOrWhiteSpace(initial.Source) == true)
                    {
                        throw new LiveCheckException("CreatedPersonalScriptDefaultSourceUnavailable");
                    }
                    var source = $"// LibFopSLop new personal script {nonce}\ndefault {{ state_entry() {{ }} }}\n";
                    var compiled = await client.Inventory.UploadScriptAsync(item.Id, source, token);
                    var stored = await client.Inventory.GetScriptSourceAsync(item.Id, token);
                    if (compiled.Compiled != true || compiled.SourceStored != true || stored.AssetId != compiled.UploadedAssetId || stored.Source != source)
                    {
                        throw new LiveCheckException("CreatedPersonalScriptCompileOrSourceUnconfirmed");
                    }
                    var details = await client.Inventory.FetchItemDetailsAsync(item.Id, cancellationToken: token);
                    if (details.Item != item || details.OwnerId != client.Avatar.Id || details.NextOwnerMask != 0x7FFFFFFF)
                    {
                        throw new LiveCheckException("PersonalScriptCreationMetadataUnconfirmed");
                    }
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "inventory-scripts", code = "CreatedOwnedLslScriptEventCompileAndExactSourceConfirmed" }));
                }
                finally
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    await client.Inventory.TrashItemAsync(item.Id, cleanup.Token);
                    await client.Inventory.DeleteTrashedItemAsync(item.Id, cleanup.Token);
                    var after = await client.Inventory.FetchFolderAsync(folder.Id, cancellationToken: cleanup.Token);
                    if (after.Items.Any(child => child.Id == item.Id) == true)
                    {
                        throw new LiveCheckException("PersonalScriptCleanupUnconfirmed");
                    }
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "inventory-scripts", code = "OnlyCreatedPersonalScriptRemovedAndAbsenceConfirmed" }));
                }
            }
        }
    }
}
