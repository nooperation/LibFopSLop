using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What can be done with a whole folder of one's own, and with the Trash, without the desktop's inventory window.</summary>
    public sealed partial class MainViewModel
    {
        public async Task RenameFolderAsync(InventoryFolder folder, string name)
        {
            ArgumentNullException.ThrowIfNull(folder);
            if (_session.Client is { } client)
            {
                await client.Inventory.RenameFolderAsync(folder.Id, name, SessionToken).ConfigureAwait(true);
                DiagnosticsHub.Record("own-folder", "Renamed.", new { folder.Id, name });
            }
        }

        /// <summary>Moves a folder and all in it to the Trash, after a question that says how much that is.</summary>
        /// <returns>What happened, in words; empty when the user kept it.</returns>
        public async Task<string> TrashFolderAsync(InventoryFolder folder)
        {
            ArgumentNullException.ThrowIfNull(folder);
            if (_session.Client is not { } client || client.Inventory.GetSkeleton() is not { } skeleton || OwnThings.TrashOf(skeleton) is not { } trash)
            {
                return "Sign in to Second Life first.";
            }

            if (OwnThings.HoldsOrIsHeldBy(skeleton, folder.Id, Settings.ProtectedFolders))
            {
                return $"{folder.Name} stays: it is protected, or a folder in it or around it is.";
            }

            // The whole folder goes, so what is worn must not be in it (LLFolderBridge::isItemRemovable looks at the children too)
            var worn = (await client.Appearance.FetchCurrentOutfitAsync(SessionToken).ConfigureAwait(true)).Links;
            if (worn.Any(link => InventoryCache.TryGetItem(link.TargetId, out var item) && OwnThings.IsIn(skeleton, item.ParentId, around => around.Id == folder.Id)))
            {
                return $"{folder.Name} stays: you are wearing something in it, or using a gesture. Take that off, or stop using it, first.";
            }

            var content = TrashContents.CountIn(skeleton, folder.Id, CountKnownItems).Describe();
            var question = $"{(content is null ? "It" : $"It and what is in it ({content})")} can be put back from there.";
            var warning = LinkedItemWarning.Describe(OwnThings.FoldersLinkingInto(skeleton, InventoryCache, folder.Id), single: false);
            if (ConfirmAsync is null || await ConfirmAsync($"Move {folder.Name} to the Trash?", ObjectRemovalWarning.Above(warning, question)).ConfigureAwait(true) == false)
            {
                return string.Empty;
            }

            await client.Inventory.MoveFolderAsync(folder.Id, trash.Id, stamp: true, SessionToken).ConfigureAwait(true);
            _trashedFrom[folder.Id] = folder.ParentId;
            DiagnosticsHub.Record("own-folder", "Moved to the Trash.", new { folder.Id, folder.Name });
            return $"{folder.Name} is in the Trash. You can put it back from there.";
        }

        /// <summary>Out of the Trash, to where it was if that is known, else among the first folders (LLFolderBridge::restoreItem, llinventorybridge.cpp:3886).</summary>
        /// <returns>What happened, in words.</returns>
        public async Task<string> RestoreFolderAsync(InventoryFolder folder)
        {
            ArgumentNullException.ThrowIfNull(folder);
            if (_session.Client is not { } client || client.Inventory.GetSkeleton() is not { } skeleton)
            {
                return "Sign in to Second Life first.";
            }

            var around = _trashedFrom.TryGetValue(folder.Id, out var before) && OwnThings.IsInTrash(skeleton, before) == false ? skeleton.Folders.FirstOrDefault(known => known.Id == before) : null;
            await client.Inventory.MoveFolderAsync(folder.Id, around?.Id ?? skeleton.RootId, stamp: false, SessionToken).ConfigureAwait(true);
            _trashedFrom.Remove(folder.Id);
            DiagnosticsHub.Record("own-folder", "Put back.", new { folder.Id, folder.Name, around = around?.Name });
            return around is null || around.Id == skeleton.RootId ? $"{folder.Name} is back in your things." : $"{folder.Name} is in {around.Name} now.";
        }

        /// <summary>Deletes a folder in the Trash for good, after a question.</summary>
        /// <returns>What happened, in words; empty when the user kept it.</returns>
        public async Task<string> DeleteTrashedFolderAsync(InventoryFolder folder)
        {
            ArgumentNullException.ThrowIfNull(folder);
            if (_session.Client is not { } client || client.Inventory.GetSkeleton() is not { } skeleton || ConfirmAsync is null)
            {
                return string.Empty;
            }

            var content = TrashContents.CountIn(skeleton, folder.Id, CountKnownItems).Describe();
            var question = $"{(content is null ? "It is" : $"It and what is in it ({content}) are")} gone for good then and cannot be brought back.";
            if (await ConfirmAsync($"Delete {folder.Name}?", question).ConfigureAwait(true) == false)
            {
                return string.Empty;
            }

            await client.Inventory.DeleteTrashedFolderAsync(folder.Id, SessionToken).ConfigureAwait(true);
            DiagnosticsHub.Record("own-folder", "Deleted.", new { folder.Id, folder.Name });
            return $"{folder.Name} is deleted.";
        }

        /// <summary>Deletes all in the Trash for good, after a question that says how much that is.</summary>
        /// <returns>What happened, in words; empty when the user kept it.</returns>
        public async Task<string> EmptyTrashAsync()
        {
            if (_session.Client is not { } client || client.Inventory.GetSkeleton() is not { } skeleton || OwnThings.TrashOf(skeleton) is not { } trash || ConfirmAsync is null)
            {
                return string.Empty;
            }

            var content = CountTrash()?.Describe() ?? "all in it";
            if (await ConfirmAsync("Empty the Trash?", $"What is in it ({content}) is gone for good then and cannot be brought back.").ConfigureAwait(true) == false)
            {
                return string.Empty;
            }

            await client.Inventory.PurgeTrashAsync(SessionToken).ConfigureAwait(true);
            await ReadChangedFolderAsync(client, trash.Id).ConfigureAwait(true);
            DiagnosticsHub.Record("own-folder", "Trash emptied.", new { content });
            return "The Trash is empty.";
        }

        private int? CountKnownItems(Guid folderId) => InventoryCache.FindFolderItems(folderId, InventorySource.Personal, static _ => true) is { } items
            ? items.Count + (InventoryCache.FindFolderLinks(folderId, InventorySource.Personal)?.Count ?? 0)
            : null;
    }
}
