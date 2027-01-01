using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What can be done with a single thing of one's own without the desktop's inventory window.</summary>
    public sealed partial class MainViewModel
    {
        // Where things lay that went to the Trash since the sign-in; the grid keeps no note of it
        private readonly Dictionary<Guid, Guid> _trashedFrom = [];

        /// <summary>Gives an item another name. One that is a gesture in use goes by it from now on.</summary>
        public async Task RenameItemAsync(InventoryItem item, string name)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (_session.Client is not { } client)
            {
                return;
            }

            var renamed = await client.Inventory.UpdateItemMetadataAsync(item.Id, name, null, SessionToken).ConfigureAwait(true);
            await ReadChangedFoldersAsync(client, renamed, item.ParentId).ConfigureAwait(true);
            await ReloadActiveGestureAsync(item.Id).ConfigureAwait(true);
            DiagnosticsHub.Record("own-item", "Renamed.", new { item.Id, renamed.Name });
        }

        /// <summary>Moves an item to the Trash, after a question only when that breaks outfits or other links.</summary>
        /// <returns>What happened, in words; empty when the user kept it.</returns>
        public async Task<string> TrashItemAsync(InventoryItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (_session.Client is not { } client || client.Inventory.GetSkeleton() is not { } skeleton)
            {
                return "Sign in to Second Life first.";
            }

            if (OwnThings.IsIn(skeleton, item.ParentId, folder => Settings.ProtectedFolders.Contains(folder.Id)))
            {
                return $"{item.Name} is in a folder you protected, so it stays.";
            }

            if (item.AssetType is OwnThings.Clothing or OwnThings.Attachment or OwnThings.BodyPart
                && (await client.Appearance.FetchCurrentOutfitAsync(SessionToken).ConfigureAwait(true)).Links.Any(link => link.TargetId == item.Id))
            {
                return item.AssetType == OwnThings.BodyPart ? $"You are wearing {item.Name}. Wear another one first." : $"You are wearing {item.Name}. Take it off first.";
            }

            var warning = LinkedItemWarning.Describe(OwnThings.FoldersLinkingTo(skeleton, InventoryCache, item.Id), single: true);
            if (warning.Length > 0 && (ConfirmAsync is null || await ConfirmAsync($"Move {item.Name} to the Trash?", warning).ConfigureAwait(true) == false))
            {
                return string.Empty;
            }

            if (item.AssetType == GestureAssetType)
            {
                // One in use has to be put out of use first
                _trashedFrom[item.Id] = item.ParentId;
                return await TrashGesturesAsync([item.Id]).ConfigureAwait(true);
            }

            var trashed = await client.Inventory.TrashItemAsync(item.Id, SessionToken).ConfigureAwait(true);
            _trashedFrom[item.Id] = item.ParentId;
            await ReadChangedFoldersAsync(client, trashed, item.ParentId).ConfigureAwait(true);
            DiagnosticsHub.Record("own-item", "Moved to the Trash.", new { item.Id, item.Name });
            return $"{item.Name} is in the Trash. You can put it back from there.";
        }

        /// <summary>Out of the Trash, to where it was if that is known, else into the folder for its kind (LLItemBridge::restoreItem, llinventorybridge.cpp:1955).</summary>
        /// <returns>What happened, in words.</returns>
        public async Task<string> RestoreItemAsync(InventoryItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (_session.Client is not { } client || client.Inventory.GetSkeleton() is not { } skeleton)
            {
                return "Sign in to Second Life first.";
            }

            var type = InventoryViewModel.RestoreFolderType(item.AssetType, item.InventoryType);
            var folder = _trashedFrom.TryGetValue(item.Id, out var before) && OwnThings.IsInTrash(skeleton, before) == false ? skeleton.Folders.FirstOrDefault(known => known.Id == before) : null;
            folder ??= type == TrashFolderType ? null : skeleton.Folders.FirstOrDefault(known => known.PreferredType == type && known.ParentId == skeleton.RootId);
            var restored = await client.Inventory.MoveItemAsync(item.Id, folder?.Id ?? skeleton.RootId, SessionToken).ConfigureAwait(true);
            await ReadChangedFoldersAsync(client, restored, item.ParentId).ConfigureAwait(true);
            DiagnosticsHub.Record("own-item", "Put back.", new { item.Id, item.Name, folder = folder?.Name });
            _trashedFrom.Remove(item.Id);
            return folder is null || folder.Id == skeleton.RootId ? $"{item.Name} is back in your things." : $"{item.Name} is in {folder.Name} now.";
        }

        /// <summary>Deletes an item in the Trash for good, after a question.</summary>
        /// <returns>What happened, in words; empty when the user kept it.</returns>
        public async Task<string> DeleteTrashedItemAsync(InventoryItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (_session.Client is not { } client
                || ConfirmAsync is null
                || await ConfirmAsync($"Delete {item.Name}?", "It is gone for good then and cannot be brought back.").ConfigureAwait(true) == false)
            {
                return string.Empty;
            }

            await client.Inventory.DeleteTrashedItemAsync(item.Id, SessionToken).ConfigureAwait(true);
            InventoryCache.ForgetItem(item.Id);
            await ReadChangedFolderAsync(client, item.ParentId).ConfigureAwait(true);
            DiagnosticsHub.Record("own-item", "Deleted.", new { item.Id, item.Name });
            return $"{item.Name} is deleted.";
        }

        private async Task ReadChangedFoldersAsync(SecondLifeClient client, InventoryItem item, Guid before)
        {
            InventoryCache.RememberItemInFolder(item.ParentId, item, InventorySource.Personal);
            await ReadChangedFolderAsync(client, item.ParentId).ConfigureAwait(true);
            if (before != item.ParentId)
            {
                await ReadChangedFolderAsync(client, before).ConfigureAwait(true);
            }
        }

        /// <summary>The change itself is done by now: that a folder cannot be read must not look like a failure.</summary>
        private async Task ReadChangedFolderAsync(SecondLifeClient client, Guid folderId)
        {
            try
            {
                await ReloadInventoryFolderAsync(client, folderId).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // It is read again when it is opened the next time
                InventoryCache.MarkOutdated([folderId]);
                DiagnosticsHub.Record("own-item", "A changed folder could not be read.", new { folderId, error = exception.Message });
            }
        }
    }
}
