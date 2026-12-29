using System.Collections.ObjectModel;
using System.ComponentModel;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One settings item row in My Environments.</summary>
    public sealed record EnvironmentItem(InventoryItem Item, InventorySource Source, EnvironmentItemKind Kind)
    {
        public string Name => Item.Name;

        public string KindText => Kind switch
        {
            EnvironmentItemKind.Sky => "Sky",
            EnvironmentItemKind.Water => "Water",
            _ => "Day cycle",
        };

        public string Glyph => Kind switch
        {
            EnvironmentItemKind.Sky => "☁",
            EnvironmentItemKind.Water => "≈",
            _ => "◐",
        };

        public string SourceText => Source == InventorySource.Library ? "Library" : string.Empty;

        public string AccessibleName => Source == InventorySource.Library ? $"{Name}, {KindText}, Library" : $"{Name}, {KindText}";

        public override string ToString() => AccessibleName;
    }

    /// <summary>LLSettingsType (llinventorysettings.h:43-50): the item flags' low byte.</summary>
    public enum EnvironmentItemKind
    {
        Sky = 0,
        Water = 1,
        DayCycle = 2,
    }

    /// <summary>
    /// My Environments (<c>LLFloaterMyEnvironment</c>, llfloatermyenvironment.cpp:60-330, EV1): every settings item in
    /// My Inventory and the Library (the floater's asset_filtered_inv_panel), filtered by Days/Skies/Water and a name
    /// filter, with Apply Only To Myself and a return to the shared environment. Rows come from the inventory cache,
    /// so the list fills as the background inventory sync lands.
    /// </summary>
    public sealed class MyEnvironmentsViewModel : ObservableObject, IDisposable
    {
        private readonly MainViewModel _owner;
        private bool _showDays = true;
        private bool _showSkies = true;
        private bool _showWater = true;
        private string _filterText = string.Empty;
        private EnvironmentItem? _selected;
        private string _status = string.Empty;
        private IReadOnlyList<EnvironmentItem> _all = [];

        public MyEnvironmentsViewModel(MainViewModel owner)
        {
            _owner = owner;
            ApplyCommand = new AsyncRelayCommand(ApplySelectedAsync, () => _selected is not null);
            UseSharedCommand = new RelayCommand(_owner.ResetPersonalLighting, () => _owner.LocalEnvironmentActive);
            RefreshCommand = new RelayCommand(Refresh);
            EditCommand = new RelayCommand(EditSelected, () => _selected is not null);
            NewDayCycleCommand = new RelayCommand(() => _owner.RequestDayCycleEditor(null, InventorySource.Personal));
            NewSkyCommand = new RelayCommand(() => _owner.RequestEnvironmentEditor(World.SettingsEditorKind.Sky, null, InventorySource.Personal));
            NewWaterCommand = new RelayCommand(() => _owner.RequestEnvironmentEditor(World.SettingsEditorKind.Water, null, InventorySource.Personal));
            _owner.EnvironmentSettingsSaved += OnInventoryChanged;
            _owner.PropertyChanged += OnOwnerPropertyChanged;
            _owner.InventoryCache.SyncCompleted += OnInventoryChanged;
            _owner.InventoryCache.FolderUpdated += OnFolderUpdated;
            Refresh();
        }

        public ObservableCollection<EnvironmentItem> Items { get; } = [];

        public AsyncRelayCommand ApplyCommand { get; }

        public RelayCommand UseSharedCommand { get; }

        public RelayCommand RefreshCommand { get; }

        /// <summary>Edit: the fixed sky/water editor (EV2) or the day cycle editor (EV3) on the selected item.</summary>
        public RelayCommand EditCommand { get; }

        /// <summary>New day cycle: the day cycle editor on a copy of the shared day; Save As creates the item.</summary>
        public RelayCommand NewDayCycleCommand { get; }

        /// <summary>New sky / New water: the editor on a copy of what is showing now; Save As creates the item.</summary>
        public RelayCommand NewSkyCommand { get; }

        public RelayCommand NewWaterCommand { get; }

        public void EditSelected()
        {
            if (_selected is { Kind: EnvironmentItemKind.DayCycle } day)
            {
                _owner.RequestDayCycleEditor(day.Item, day.Source);
            }
            else if (_selected is { } selected)
            {
                _owner.RequestEnvironmentEditor(
                    selected.Kind == EnvironmentItemKind.Sky ? World.SettingsEditorKind.Sky : World.SettingsEditorKind.Water,
                    selected.Item,
                    selected.Source);
            }
        }

        public bool ShowDays
        {
            get => _showDays;
            set
            {
                if (SetProperty(ref _showDays, value))
                {
                    ApplyFilter();
                }
            }
        }

        public bool ShowSkies
        {
            get => _showSkies;
            set
            {
                if (SetProperty(ref _showSkies, value))
                {
                    ApplyFilter();
                }
            }
        }

        public bool ShowWater
        {
            get => _showWater;
            set
            {
                if (SetProperty(ref _showWater, value))
                {
                    ApplyFilter();
                }
            }
        }

        public string FilterText
        {
            get => _filterText;
            set
            {
                if (SetProperty(ref _filterText, value ?? string.Empty))
                {
                    ApplyFilter();
                }
            }
        }

        public EnvironmentItem? Selected
        {
            get => _selected;
            set
            {
                if (SetProperty(ref _selected, value))
                {
                    ApplyCommand.RaiseCanExecuteChanged();
                    EditCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string Status
        {
            get => _status;
            private set => SetProperty(ref _status, value);
        }

        public string ActiveText => _owner.LocalEnvironmentName is { } name
            ? $"Using your own environment: {name}"
            : "Using the shared environment";

        /// <summary>Total rows before the filters (diagnostics).</summary>
        public int TotalCount => _all.Count;

        /// <summary>Re-reads the settings items from the inventory cache.</summary>
        public void Refresh()
        {
            var rows = new List<EnvironmentItem>();
            Collect(rows, InventorySource.Personal);
            Collect(rows, InventorySource.Library);
            rows.Sort(static (left, right) =>
            {
                var source = left.Source.CompareTo(right.Source);
                return source != 0 ? source : string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase);
            });
            _all = rows;
            OnPropertyChanged(nameof(TotalCount));
            ApplyFilter();
        }

        /// <summary>Selects the first visible row with this name (diagnostics).</summary>
        public bool SelectByName(string name)
        {
            Selected = Items.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
            return Selected is not null;
        }

        public async Task<bool> ApplySelectedAsync()
        {
            if (_selected is not { } selected)
            {
                return false;
            }

            Status = $"Loading {selected.Name}…";
            var applied = await _owner.ApplyLocalEnvironmentAsync(selected.Item, selected.Source).ConfigureAwait(true);
            Status = applied ? $"Applied {selected.Name} to yourself." : $"Could not load {selected.Name}.";
            return applied;
        }

        public void Dispose()
        {
            _owner.PropertyChanged -= OnOwnerPropertyChanged;
            _owner.EnvironmentSettingsSaved -= OnInventoryChanged;
            _owner.InventoryCache.SyncCompleted -= OnInventoryChanged;
            _owner.InventoryCache.FolderUpdated -= OnFolderUpdated;
        }

        internal static bool IsSettingsItem(InventoryItem item) => item.AssetType == 56 || item.InventoryType == 25;

        internal static EnvironmentItemKind KindOf(InventoryItem item) => ((item.Flags ?? 0) & 0xFF) switch
        {
            0 => EnvironmentItemKind.Sky,
            1 => EnvironmentItemKind.Water,
            _ => EnvironmentItemKind.DayCycle,
        };

        internal bool Passes(EnvironmentItem item) =>
            item.Kind switch
            {
                EnvironmentItemKind.Sky => _showSkies,
                EnvironmentItemKind.Water => _showWater,
                _ => _showDays,
            }
            && (_filterText.Length == 0 || item.Name.Contains(_filterText, StringComparison.CurrentCultureIgnoreCase));

        private void Collect(List<EnvironmentItem> rows, InventorySource source)
        {
            foreach (var item in _owner.InventoryCache.FindItems(source, IsSettingsItem))
            {
                rows.Add(new EnvironmentItem(item, source, KindOf(item)));
            }
        }

        private void ApplyFilter()
        {
            var selected = _selected;
            Items.Clear();
            foreach (var item in _all)
            {
                if (Passes(item))
                {
                    Items.Add(item);
                }
            }

            Selected = selected is not null && Items.Contains(selected) ? selected : null;
            Status = Items.Count == _all.Count ? $"{_all.Count} environments" : $"{Items.Count} of {_all.Count} environments";
        }

        private void OnOwnerPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(MainViewModel.LocalEnvironmentName) or nameof(MainViewModel.LocalEnvironmentActive))
            {
                OnPropertyChanged(nameof(ActiveText));
                UseSharedCommand.RaiseCanExecuteChanged();
            }
        }

        private void OnFolderUpdated(object? sender, Guid folderId) => OnInventoryChanged(sender, EventArgs.Empty);

        private void OnInventoryChanged(object? sender, EventArgs e)
        {
            // Cache events fire from sync workers; one refresh per burst on the UI thread is plenty.
            if (Interlocked.Exchange(ref _refreshQueued, 1) == 0)
            {
                global::Avalonia.Threading.Dispatcher.UIThread.Post(
                    () =>
                    {
                        Volatile.Write(ref _refreshQueued, 0);
                        Refresh();
                    },
                    global::Avalonia.Threading.DispatcherPriority.Background);
            }
        }

        private int _refreshQueued;
    }
}
