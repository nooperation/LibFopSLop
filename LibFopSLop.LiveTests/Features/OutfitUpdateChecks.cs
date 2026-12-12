using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Live check for the outfit-driven UpdateAvatarAppearance path: editing the Current Outfit Folder
    /// posts the new COF version to the region's UpdateAvatarAppearance capability
    /// (LLAppearanceMgr::requestServerAppearanceUpdate, llappearancemgr.cpp:3899-4014) and the simulator
    /// confirms by sending an AvatarAppearance for the agent whose COF version matches. A gesture link is
    /// added and removed so the body's clothing layers are not modified.
    /// </summary>
    internal static class OutfitUpdateChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var self = await WaitForSelfAsync(client, token);
            var skeleton = client.Inventory.GetSkeleton()
                ?? throw new LiveCheckException("InventorySkeletonMissing");
            var gestureFolder = skeleton.Folders.FirstOrDefault(folder => folder.PreferredType == 21);
            InventoryItem? gesture = null;
            if (gestureFolder is not null)
            {
                var contents = await client.Inventory
                    .FetchFolderAsync(gestureFolder.Id, cancellationToken: token)
                    .ConfigureAwait(false);
                gesture = contents.Items.FirstOrDefault(item => item.AssetType == 21);
            }
            if (gesture is null)
            {
                throw new LiveCheckException("OutfitUpdateGestureMissing");
            }

            var before = self.CofVersion;
            var added = await client.Appearance
                .AddItemAsync(gesture.Id, replace: false, token)
                .ConfigureAwait(false);
            if (added.LinksChanged == false)
            {
                throw new LiveCheckException("OutfitUpdateNotApplied");
            }

            var version = added.CurrentOutfit.Folder.Version ?? 0;
            var confirmed = await WaitForCofVersionAsync(client, version, token).ConfigureAwait(false);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "outfit-update",
                code = "OutfitAppearanceConfirmed",
                gesture = gesture.Id,
                cofVersionBefore = before,
                cofVersionAdded = version,
                cofVersionConfirmed = confirmed.CofVersion,
                appearanceVersion = confirmed.AppearanceVersion,
                bakeStage = added.BakeStage?.ToString(),
            }));

            // Remove the link we added so the Current Outfit Folder returns to its previous state.
            var link = added.CurrentOutfit.Links.FirstOrDefault(entry =>
                entry.IsFolderLink == false && entry.TargetId == gesture.Id);
            if (link is null)
            {
                throw new LiveCheckException("OutfitUpdateLinkMissing");
            }

            var removed = await client.Appearance.RemoveItemAsync(link.Id, token).ConfigureAwait(false);
            var removedVersion = removed.CurrentOutfit.Folder.Version ?? 0;
            var restored = await WaitForCofVersionAsync(client, removedVersion, token).ConfigureAwait(false);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "outfit-update",
                code = "OutfitRemovalConfirmed",
                cofVersionRemoved = removedVersion,
                cofVersionConfirmed = restored.CofVersion,
            }));
        }

        private static async Task<SelfAppearance> WaitForSelfAsync(SecondLifeClient client, CancellationToken token)
        {
            return await WaitForCofVersionAsync(client, 0, token).ConfigureAwait(false);
        }

        private static async Task<SelfAppearance> WaitForCofVersionAsync(
            SecondLifeClient client,
            int version,
            CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    if (client.Appearance.Self is { } self && self.CofVersion >= version)
                    {
                        return self;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("OutfitAppearanceNotConfirmed");
            }
        }
    }
}
