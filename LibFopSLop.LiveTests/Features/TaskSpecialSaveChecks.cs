using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol;

namespace LibFopSLop.LiveTests.Features
{
    internal static class TaskSpecialSaveChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, CancellationToken token)
        {
            var skeleton = owner.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
            var gestureFolder = skeleton.Folders.FirstOrDefault(candidate => candidate.PreferredType == 21)
                ?? throw new LiveCheckException("GestureFolderMissing");
            var materialFolder = skeleton.Folders.FirstOrDefault(candidate => candidate.PreferredType == 57)
                ?? throw new LiveCheckException("MaterialFolderMissing");
            var settingsFolder = skeleton.Folders.FirstOrDefault(candidate => candidate.PreferredType == 56)
                ?? throw new LiveCheckException("SettingsFolderMissing");
            var location = owner.Avatar.Location ?? throw new LiveCheckException("AvatarPositionUnavailable");
            var rezPosition = location.Position + new Vector3(2, 0, 0);
            var nonce = Guid.NewGuid().ToString("N")[..8];
            var personalGesture = await owner.Inventory.CreateGestureAsync(gestureFolder.Id, "Lib task gesture " + nonce, "live check", token);
            var personalMaterial = await owner.Inventory.CreateMaterialAsync(materialFolder.Id, "Lib task material " + nonce, "live check", token);
            var personalSettings = await owner.Inventory.CreateSettingsAsync(settingsFolder.Id, "Lib task settings " + nonce, "live check", token);
            // A task copy needs a complete personal item, so give each one an asset before inserting it.
            var seedGesture = new GestureFile(255, 0, "seedgesture" + nonce, string.Empty, [new GestureChatStep("/seed " + nonce)]);
            await owner.Inventory.SaveGestureAsync(personalGesture.Id, seedGesture, token);
            await owner.Inventory.SaveMaterialAsync(personalMaterial.Id,
                new MaterialAsset(MaterialAsset.CurrentVersion, MaterialCodec.BuildStandardMaterialJson(0.5f, 0.5f, 0.5f)), token);
            var created = await owner.Objects.CreateAsync(new ObjectCreation(rezPosition - new Vector3(0, 0, 10))
            {
                Placement = ObjectPlacement.Raycast,
                RayStart = rezPosition + new Vector3(0, 0, 2),
            }, token);
            try
            {
                // The sandbox region does not grant CreateTaskInventoryItem, so task items come from copying personal ones,
                // which is also how the viewer creates task gestures, materials and settings.
                var gestureItem = await owner.Objects.InsertGestureAsync(created.Id, personalGesture.Id, token);
                var gesture = new GestureFile(255, 0, "taskgesture" + nonce, string.Empty, [new GestureChatStep("/taskgesture " + nonce)]);
                var gestureAssetId = await owner.Objects.SaveGestureAsync(created.Id, gestureItem.Details.Item.Id, gesture, token);
                var gestureRead = await owner.Objects.GetGestureAsync(created.Id, gestureItem.Details.Item.Id, token);
                if (gestureRead.AssetId != gestureAssetId || gestureRead.Gesture.Trigger != gesture.Trigger)
                {
                    throw new LiveCheckException("ObjectGestureSaveMismatch");
                }

                var materialItem = await owner.Objects.InsertMaterialAsync(created.Id, personalMaterial.Id, token);
                var material = new MaterialAsset(MaterialAsset.CurrentVersion,
                    MaterialCodec.BuildStandardMaterialJson(0.3f, 0.6f, 0.2f, metallic: 0.2f, roughness: 0.4f));
                var materialAssetId = await owner.Objects.SaveMaterialAsync(created.Id, materialItem.Details.Item.Id, material, token);
                var materialRead = await owner.Objects.GetMaterialAsync(created.Id, materialItem.Details.Item.Id, token);
                if (materialRead.AssetId != materialAssetId || materialRead.Material.GltfJson != material.GltfJson)
                {
                    throw new LiveCheckException("ObjectMaterialSaveMismatch");
                }

                // Settings items carry the simulator's default asset, so save a copy of it with a changed name instead of
                // inventing a full environment document.
                var settingsItem = await owner.Objects.InsertSettingsAsync(created.Id, personalSettings.Id, token);
                var defaultSettings = await owner.Inventory.GetSettingsAssetAsync(personalSettings.Id, token);
                var decoded = (LlsdXml.Map)SettingsCodec.Decode(defaultSettings.Asset);
                var renamed = SettingsCodec.WithString(decoded, "name", "LibFopSLop task " + nonce);
                var settingsAssetId = await owner.Objects.SaveSettingsAsync(created.Id, settingsItem.Details.Item.Id, renamed, token);
                var settingsRead = await owner.Objects.GetSettingsAsync(created.Id, settingsItem.Details.Item.Id, token);
                if (settingsRead.AssetId != settingsAssetId || settingsRead.SettingsType != SettingsCodec.ReadType(decoded)
                    || (settingsRead.Settings as LlsdXml.Map)?.Entries.TryGetValue("name", out var savedName) != true
                    || (savedName as LlsdXml.Scalar<string>)?.Data != "LibFopSLop task " + nonce)
                {
                    throw new LiveCheckException("ObjectSettingsSaveMismatch");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "task-special-save",
                    code = "TaskGestureMaterialAndSettingsSaved",
                    objectId = created.Id,
                    gesture = new { itemId = gestureItem.Details.Item.Id, gestureAssetId },
                    material = new { itemId = materialItem.Details.Item.Id, materialAssetId },
                    settings = new { itemId = settingsItem.Details.Item.Id, settingsAssetId, type = settingsRead.SettingsType },
                }));
            }
            finally
            {
                await owner.Objects.DeleteAsync(created.Id, token);
                await owner.Inventory.TrashItemAsync(personalGesture.Id, token);
                await owner.Inventory.TrashItemAsync(personalMaterial.Id, token);
                await owner.Inventory.TrashItemAsync(personalSettings.Id, token);
            }
        }
    }
}