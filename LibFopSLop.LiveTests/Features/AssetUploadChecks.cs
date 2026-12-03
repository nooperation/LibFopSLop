using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    internal static class AssetUploadChecks
    {
        // A 32x32 solid JPEG 2000 codestream generated locally for this check; no grid asset is used.
        private const string Jpeg2000Fixture = "/0//UQAvAAAAAAAgAAAAIAAAAAAAAAAAAAABAAAAAQAAAAAAAAAAAAADBwEBBwEBBwEB/1IADAAAAAEABgICAAD/XAApIn8gfuB+4H6gdvB28HbAbwBvAG7gZ1BnUGdoUAVQBVBHV9NX01di/2QAEQABTGF2YzYxLjE5LjEwMP+QAAoAAAAAADIAAf+Tz/wADAXof8P5AwWEv8P5AgB0AAAAAAAAAAAAAAAAAAAAAAAA/9k=";
        private const int MaximumAcceptedCost = 100;

        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token, bool sound = false)
        {
            var benefits = owner.Uploads.Benefits;
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "asset-upload",
                code = "ViewerBenefitsObserved",
                textureUploadCost = benefits?.TextureUploadCost,
                soundUploadCost = benefits?.SoundUploadCost,
                animationUploadCost = benefits?.AnimationUploadCost,
                largeTextureUploadCosts = benefits?.LargeTextureUploadCosts,
                attachmentLimit = benefits?.AttachmentLimit,
            }));

            var expectedCost = (sound ? benefits?.SoundUploadCost : benefits?.TextureUploadCost) ?? 0;
            if (expectedCost > MaximumAcceptedCost)
            {
                throw new LiveCheckException("AssetUploadCostAboveConsentLimit");
            }

            var before = await owner.Money.GetBalanceAsync(token);
            if (before.Amount < expectedCost)
            {
                throw new LiveCheckException("AssetUploadBalanceTooLow");
            }

            var nonce = Guid.NewGuid().ToString("N")[..8];
            UploadedAsset uploaded;
            string name;
            string description;
            if (sound == true)
            {
                // A real Ogg Vorbis file is required: the grid rejects synthetic payloads. The path comes from an environment
                // variable so no binary fixture is committed.
                var fixture = Environment.GetEnvironmentVariable("LIBFOPSLOP_SOUND_FIXTURE");
                if (string.IsNullOrWhiteSpace(fixture) == true || File.Exists(fixture) == false)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "asset-upload", code = "SoundFixtureMissing" }));
                    return;
                }

                var bytes = await File.ReadAllBytesAsync(fixture, token);
                name = $"LibFopSLop sound {nonce}";
                description = $"live sound upload {nonce}";
                uploaded = await owner.Uploads.UploadSoundAsync(bytes, name, description, null, token);
            }
            else
            {
                name = $"LibFopSLop upload {nonce}";
                description = $"live texture upload {nonce}";
                uploaded = await owner.Uploads.UploadTextureAsync(Convert.FromBase64String(Jpeg2000Fixture), name, description, null, token);
            }

            if (uploaded.Item.Item.Name != name || uploaded.Item.Item.Description != description)
            {
                throw new LiveCheckException("AssetUploadItemMetadataMismatch");
            }

            if (uploaded.Item.AssetId != uploaded.AssetId || uploaded.Item.Item.AssetType != (sound ? 1 : 0))
            {
                throw new LiveCheckException("AssetUploadItemAssetMismatch");
            }

            if (uploaded.Item.EveryoneMask is not null and not 0)
            {
                throw new LiveCheckException("AssetUploadEveryoneMaskNotHonored");
            }

            var reread = await owner.Inventory.FetchItemDetailsAsync(uploaded.ItemId, InventorySource.Personal, token);
            if (reread.AssetId != uploaded.AssetId)
            {
                throw new LiveCheckException("AssetUploadReadbackDifferedFromCreationReply");
            }

            var after = uploaded.UploadPrice > 0 ? await owner.Money.GetBalanceAsync(token) : before;
            if (uploaded.UploadPrice > 0 && after.Amount != before.Amount - uploaded.UploadPrice)
            {
                throw new LiveCheckException("AssetUploadChargeNotObserved");
            }

            await owner.Inventory.TrashItemAsync(uploaded.ItemId, token);
            await owner.Inventory.DeleteTrashedItemAsync(uploaded.ItemId, token);
            try
            {
                await owner.Inventory.FetchItemDetailsAsync(uploaded.ItemId, InventorySource.Personal, token);
                throw new LiveCheckException("UploadedItemStillPresent");
            }
            catch (GridException error) when (error.HttpStatus == 404)
            {
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "asset-upload",
                code = sound ? "SoundUploadConfirmedAndRemoved" : "TextureUploadConfirmedAndRemoved",
                itemId = uploaded.ItemId,
                assetId = uploaded.AssetId,
                uploadPrice = uploaded.UploadPrice,
                balanceBefore = before.Amount,
                balanceAfter = after.Amount,
                assetTypeName = uploaded.Item.AssetTypeName,
                nextOwnerMask = uploaded.Item.NextOwnerMask,
                everyoneMask = uploaded.Item.EveryoneMask,
                groupMask = uploaded.Item.GroupMask,
                inventoryTypeName = uploaded.Item.InventoryTypeName,
                parentFolder = uploaded.Item.Item.ParentId,
                observerLoggedIn = observer.Avatar.Id != Guid.Empty,
            }));
        }
    }
}
