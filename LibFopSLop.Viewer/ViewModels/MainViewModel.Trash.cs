using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Tells when Trash holds so much that signing in may suffer (the official "TrashIsFull").</summary>
    public sealed partial class MainViewModel
    {
        private DispatcherTimer? _trashTimer;
        private bool _wasTrashOverfull;

        /// <summary>Diagnostics: another limit than <see cref="TrashContents.Limit"/>.</summary>
        internal int? TrashLimitOverride { get; set; }

        internal TrashContents? CountTrash() => Client?.Inventory.GetSkeleton() is { } skeleton
            ? TrashContents.Count(skeleton, folderId =>
                InventoryCache.FindFolderItems(folderId, InventorySource.Personal, static _ => true) is { } items
                    ? items.Count + (InventoryCache.FindFolderLinks(folderId, InventorySource.Personal)?.Count ?? 0)
                    : null)
            : null;

        private void WatchTrash()
        {
            InventoryCache.SyncCompleted += (_, _) => Dispatcher.UIThread.Post(CheckTrashSoon);
            InventoryFoldersChanged += _ => CheckTrashSoon();
            InventoryCache.FolderUpdated += (_, _) =>
            {
                // A sync reads thousands of folders and tells when it is done
                if (InventoryCache.IsSyncing == false)
                {
                    Dispatcher.UIThread.Post(CheckTrashSoon);
                }
            };
        }

        /// <summary>Once things have been quiet for a few seconds: emptying a folder into it changes it item by item.</summary>
        internal void CheckTrashSoon()
        {
            if (_trashTimer is null)
            {
                _trashTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                _trashTimer.Tick += (_, _) =>
                {
                    _trashTimer.Stop();
                    CheckTrash();
                };
            }

            _trashTimer.Stop();
            _trashTimer.Start();
        }

        internal TrashContents? CheckTrash()
        {
            if (IsConnected == false || CountTrash() is not { } trash)
            {
                _wasTrashOverfull = false;
                return null;
            }

            var isOverfull = trash.Total >= (TrashLimitOverride ?? TrashContents.Limit);
            if (isOverfull && _wasTrashOverfull == false)
            {
                var text = $"Trash holds {trash.Describe()}. So much in it may cause problems signing in. Inventory > Empty Trash deletes it for good; look through it first.";
                Notifications.Add(new NotificationHistoryEntry(NotificationHistoryTab.System, "TrashIsFull", "Trash is very full", text, string.Empty, TrueTime.UtcNow, isCaution: true));
                AddSystemMessage(text, ChatMessageKind.Notice);
                DiagnosticsHub.Record("inventory", "Trash is very full.", trash);
            }

            _wasTrashOverfull = isOverfull;
            return trash;
        }
    }
}
