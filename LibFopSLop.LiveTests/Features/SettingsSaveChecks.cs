using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol;

namespace LibFopSLop.LiveTests.Features
{
    internal static class SettingsSaveChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var skeleton = client.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
            var folder = skeleton.Folders.FirstOrDefault(candidate => candidate.PreferredType == 56)
                ?? throw new LiveCheckException("SettingsFolderMissing");

            var nonce = Guid.NewGuid().ToString("N")[..8];
            var created = await client.Inventory.CreateSettingsAsync(folder.Id, "LibFopSLop Settings " + nonce, "live check", token);
            try
            {
                if (created.AssetType != 56 || created.InventoryType != 25)
                {
                    throw new LiveCheckException("SettingsCreatedWithWrongTypes");
                }

                // The simulator assigns the default sky/water asset on creation, so that read is the ground truth.
                var original = await client.Inventory.GetSettingsAssetAsync(created.Id, token);
                var decoded = SettingsCodec.Decode(original.Asset);
                var settingsType = SettingsCodec.ReadType(decoded) ?? throw new LiveCheckException("SettingsAssetTypeMissing");

                var renamed = SettingsCodec.WithString((LlsdXml.Map)decoded, "name", "LibFopSLop " + nonce);
                var changedId = await client.Inventory.SaveSettingsAsync(created.Id, renamed, token);
                var changed = await client.Inventory.GetSettingsAsync(created.Id, token);
                if (changed.AssetId != changedId || changed.SettingsType != settingsType
                    || (changed.Settings as LlsdXml.Map)?.Entries.TryGetValue("name", out var name) != true
                    || (name as LlsdXml.Scalar<string>)?.Data != "LibFopSLop " + nonce)
                {
                    throw new LiveCheckException("SettingsSaveReadbackMismatch");
                }

                var restoredId = await client.Inventory.SaveSettingsAssetAsync(created.Id, original.Asset, token);
                var restored = await client.Inventory.GetSettingsAssetAsync(created.Id, token);
                if (restored.AssetId != restoredId || restored.Asset.SequenceEqual(original.Asset) == false)
                {
                    throw new LiveCheckException("SettingsRestoreMismatch");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "settings-save",
                    code = "SettingsCreatedSavedAndRestored",
                    itemId = created.Id,
                    settingsType,
                    originalAssetId = original.AssetId,
                    changedAssetId = changedId,
                    restoredAssetId = restoredId,
                    bytes = original.Asset.Length,
                }));
            }
            finally
            {
                await client.Inventory.TrashItemAsync(created.Id, token);
            }
        }
    }
}
