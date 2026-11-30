using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    internal static class GestureSaveChecks
    {

        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var skeleton = client.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
            var folder = skeleton.Folders.FirstOrDefault(candidate => candidate.PreferredType == 21)
                ?? throw new LiveCheckException("GestureFolderMissing");
            var contents = await client.Inventory.FetchFolderAsync(folder.Id, cancellationToken: token);
            var source = contents.Items.FirstOrDefault(candidate => candidate.AssetType == 21)
                ?? throw new LiveCheckException("PersonalGestureItemMissing");
            var original = await client.Inventory.GetGestureAssetAsync(source.Id, token);

            // The viewer creates the gesture item first and saves the asset into that new item, so the uploader only
            // ever sees items the agent owns and may modify. Re-uploading into a borrowed item is refused by the grid.
            var nonce = Guid.NewGuid().ToString("N")[..8];
            var created = await client.Inventory.CreateGestureAsync(folder.Id, "LibFopSLop Gesture " + nonce, "live check", token);
            if (created.AssetType != 21 || created.InventoryType != 20)
            {
                throw new LiveCheckException("GestureCreatedWithWrongTypes");
            }

            var activated = false;
            Guid? similarId = null;
            var similarActivated = false;
            try
            {
                var probe = new GestureFile(255, 0, "libfopslop" + nonce, string.Empty, [new GestureChatStep("/libfopslop " + nonce)]);
                var probeAssetId = await client.Inventory.SaveGestureAsync(created.Id, probe, token);
                var saved = await client.Inventory.GetGestureAsync(created.Id, token);
                if (saved.AssetId != probeAssetId || saved.Gesture.Trigger != probe.Trigger || saved.Gesture.Steps.Count != 1)
                {
                    throw new LiveCheckException("GestureSaveReadbackMismatch");
                }

                var uploaded = await client.Inventory.GetGestureAssetAsync(created.Id, token);
                if (uploaded.Asset.SequenceEqual(GestureCodec.Encode(probe)) == false)
                {
                    throw new LiveCheckException("GestureSaveBytesMismatch");
                }

                // Activate through the outfit, verify the COF link is the persistent active state, save the active
                // gesture (the library re-sends ActivateGestures with the new asset), then deactivate.
                await client.Appearance.SetGestureActiveAsync(created.Id, true, token);
                activated = true;
                var activeOutfit = await client.Appearance.FetchCurrentOutfitAsync(token);
                if (activeOutfit.Links.Any(link => link.IsFolderLink == false && link.TargetId == created.Id) == false)
                {
                    throw new LiveCheckException("GestureActivationCofLinkMissing");
                }

                var activeProbe = new GestureFile(255, 0, "libfopslop2" + nonce, string.Empty,
                    [new GestureChatStep("/libfopslop2 " + nonce)]);
                var activeAssetId = await client.Inventory.SaveGestureAsync(created.Id, activeProbe, token);
                var savedActive = await client.Inventory.GetGestureAsync(created.Id, token);
                if (savedActive.AssetId != activeAssetId || savedActive.Gesture.Trigger != activeProbe.Trigger)
                {
                    throw new LiveCheckException("ActiveGestureSaveReadbackMismatch");
                }

                // A second gesture with the same trigger must deactivate the first one, matching
                // LLGestureMgr::deactivateSimilarGestures.
                var similar = await client.Inventory.CreateGestureAsync(folder.Id, "LibFopSLop Similar " + nonce, "same trigger", token);
                similarId = similar.Id;
                await client.Inventory.SaveGestureAsync(similar.Id,
                    new GestureFile(255, 0, activeProbe.Trigger, string.Empty, [new GestureChatStep("/libfopslop2 " + nonce)]), token);
                await client.Appearance.SetGestureActiveAsync(similar.Id, true, token);
                similarActivated = true;
                var afterSimilar = await client.Appearance.FetchCurrentOutfitAsync(token);
                if (afterSimilar.Links.Any(link => link.IsFolderLink == false && link.TargetId == similar.Id) == false)
                {
                    throw new LiveCheckException("SimilarGestureCofLinkMissing");
                }
                if (afterSimilar.Links.Any(link => link.IsFolderLink == false && link.TargetId == created.Id) == true)
                {
                    throw new LiveCheckException("SimilarGestureDidNotDeactivateExisting");
                }
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "gesture-save",
                    code = "SameTriggerGestureDeactivated",
                    similarId = similar.Id,
                }));
                await client.Appearance.SetGestureActiveAsync(similar.Id, false, token);
                similarActivated = false;
                var afterSimilarOff = await client.Appearance.FetchCurrentOutfitAsync(token);
                if (afterSimilarOff.Links.Any(link => link.IsFolderLink == false && link.TargetId == similar.Id) == true)
                {
                    throw new LiveCheckException("SimilarGestureDeactivationCofLinkRemains");
                }

                await client.Appearance.SetGestureActiveAsync(created.Id, false, token);
                activated = false;
                var inactiveOutfit = await client.Appearance.FetchCurrentOutfitAsync(token);
                if (inactiveOutfit.Links.Any(link => link.IsFolderLink == false && link.TargetId == created.Id) == true)
                {
                    throw new LiveCheckException("GestureDeactivationCofLinkRemains");
                }

                // Byte-identical re-upload of a real grid asset proves the encoder was never the variable.
                var realAssetId = await client.Inventory.SaveGestureAssetAsync(created.Id, original.Asset, token);
                var realUploaded = await client.Inventory.GetGestureAssetAsync(created.Id, token);
                if (realUploaded.AssetId != realAssetId || realUploaded.Asset.SequenceEqual(original.Asset) == false)
                {
                    throw new LiveCheckException("GestureSaveExactAssetMismatch");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "gesture-save",
                    code = "GestureCreatedSavedActivatedReactivatedAndDeactivated",
                    itemId = created.Id,
                    probeAssetId,
                    activeAssetId,
                    realAssetId,
                    bytes = original.Asset.Length,
                }));
            }
            finally
            {
                if (activated == true)
                {
                    using var deactivate = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    try
                    {
                        await client.Appearance.SetGestureActiveAsync(created.Id, false, deactivate.Token);
                    }
                    catch (Exception error) when (error is InvalidOperationException or GridException or ObjectException)
                    {
                    }
                }

                if (similarActivated == true && similarId is { } activeSimilar)
                {
                    using var deactivate = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    try
                    {
                        await client.Appearance.SetGestureActiveAsync(activeSimilar, false, deactivate.Token);
                    }
                    catch (Exception error) when (error is InvalidOperationException or GridException or ObjectException)
                    {
                    }
                }

                await client.Inventory.TrashItemAsync(created.Id, token);
                if (similarId is { } similarItem)
                {
                    await client.Inventory.TrashItemAsync(similarItem, token);
                }
            }
        }
    }
}