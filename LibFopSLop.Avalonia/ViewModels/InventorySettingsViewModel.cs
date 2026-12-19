namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// LLFloaterInventorySettings (floater_inventory_settings.xml): folder double-click in multi- and single-folder
    /// view, Find original, the favourites display and the attachment double-click behaviour, applied as they change
    /// like the official control-bound controls.
    /// </summary>
    public sealed class InventorySettingsViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private readonly InventoryViewModel _inventory;

        public InventorySettingsViewModel(MainViewModel owner, InventoryViewModel inventory)
        {
            _owner = owner;
            _inventory = inventory;
        }

        public bool FavoritesUseStar
        {
            get => _owner.Settings.InventoryFavoritesUseStar;
            set => SetFavoriteSetting(_owner.Settings.InventoryFavoritesUseStar, value, v => _owner.Settings.InventoryFavoritesUseStar = v);
        }

        public bool FavoritesUseHollowStar
        {
            get => _owner.Settings.InventoryFavoritesUseHollowStar;
            set => SetFavoriteSetting(_owner.Settings.InventoryFavoritesUseHollowStar, value, v => _owner.Settings.InventoryFavoritesUseHollowStar = v);
        }

        public bool FavoritesColorText
        {
            get => _owner.Settings.InventoryFavoritesColorText;
            set => SetFavoriteSetting(_owner.Settings.InventoryFavoritesColorText, value, v => _owner.Settings.InventoryFavoritesColorText = v);
        }

        /// <summary>MultiModeDoubleClickFolder: 0 "Expands &amp; collapses folder", 1 "Opens a new window", 2 "Switches view".</summary>
        public int MultiFolderDoubleClickIndex
        {
            get => Math.Clamp(_owner.Settings.InventoryMultiModeDoubleClickFolder, 0, 2);
            set
            {
                value = Math.Clamp(value, 0, 2);
                if (_owner.Settings.InventoryMultiModeDoubleClickFolder == value)
                {
                    return;
                }

                _owner.Settings.InventoryMultiModeDoubleClickFolder = value;
                _owner.Settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>SingleModeDoubleClickOpenWindow: 0 "Stays in current window", 1 "Opens a new window".</summary>
        public int SingleFolderDoubleClickIndex
        {
            get => _owner.Settings.InventorySingleModeDoubleClickOpenWindow ? 1 : 0;
            set => SetFlag(_owner.Settings.InventorySingleModeDoubleClickOpenWindow, value == 1, v => _owner.Settings.InventorySingleModeDoubleClickOpenWindow = v);
        }

        /// <summary>FindOriginalOpenWindow: 0 "Shows item in main inventory window", 1 "Opens a new single-folder window".</summary>
        public int FindOriginalIndex
        {
            get => _owner.Settings.InventoryFindOriginalOpenWindow ? 1 : 0;
            set => SetFlag(_owner.Settings.InventoryFindOriginalOpenWindow, value == 1, v => _owner.Settings.InventoryFindOriginalOpenWindow = v);
        }

        /// <summary>InventoryAddAttachmentBehavior: 0 "Adds attachment (recommended)", 1 "Wear (removes attachment at that point)".</summary>
        public int AttachmentBehaviorIndex
        {
            get => Math.Clamp(_owner.Settings.InventoryAddAttachmentBehavior, 0, 1);
            set
            {
                value = Math.Clamp(value, 0, 1);
                if (_owner.Settings.InventoryAddAttachmentBehavior == value)
                {
                    return;
                }

                _owner.Settings.InventoryAddAttachmentBehavior = value;
                _owner.Settings.Save();
                OnPropertyChanged();
            }
        }

        private void SetFlag(bool current, bool value, Action<bool> store, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
        {
            if (current == value)
            {
                return;
            }

            store(value);
            _owner.Settings.Save();
            OnPropertyChanged(name);
        }

        private void SetFavoriteSetting(bool current, bool value, Action<bool> store, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
        {
            if (current == value)
            {
                return;
            }

            store(value);
            _owner.Settings.Save();
            OnPropertyChanged(name);
            _inventory.RefreshFavoriteDisplay();
        }
    }
}
