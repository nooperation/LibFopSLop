using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Inventory changes this viewer's windows did not make themselves: things given, bought, taken or returned, outfits saved,
    /// folders renamed elsewhere. The item index is corrected at once, the folders concerned are marked for reading again, and an
    /// open inventory window hears about them in one batch.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private static readonly TimeSpan InventoryChangeDelay = TimeSpan.FromMilliseconds(700);

        private readonly HashSet<Guid> _changedInventoryFolders = [];
        private bool _inventoryChangePosted;

        /// <summary>
        /// The personal folders whose contents changed, a moment after the first change of a batch. The set is empty when only the
        /// folder list did.
        /// </summary>
        public event Action<IReadOnlyCollection<Guid>>? InventoryFoldersChanged;

        private void NoteInventoryChange(ClientEvent change)
        {
            var folders = InventoryChanges.Apply(change, InventoryCache);
            InventoryCache.MarkOutdated(folders);
            _changedInventoryFolders.UnionWith(folders);
            if (_inventoryChangePosted)
            {
                return;
            }

            _inventoryChangePosted = true;
            DispatcherTimer.RunOnce(PublishInventoryChange, InventoryChangeDelay);
        }

        private void PublishInventoryChange()
        {
            _inventoryChangePosted = false;
            var folders = _changedInventoryFolders.ToArray();
            _changedInventoryFolders.Clear();
            if (Client is not null)
            {
                InventoryFoldersChanged?.Invoke(folders);
            }
        }
    }
}
