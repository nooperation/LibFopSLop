using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Object details (LLFloaterInspect): one row per prim of the selected linksets with owner, creator and creation
    /// date, plus owner/creator profile buttons. Data loads once per open or Refresh; nothing polls.
    /// </summary>
    public partial class ObjectInspectWindow : Window
    {
        private readonly MainViewModel? _owner;
        private IReadOnlyList<Guid> _rootIds = [];
        private int _loadGeneration;

        public ObjectInspectWindow()
        {
            InitializeComponent();
        }

        public ObjectInspectWindow(MainViewModel owner, IReadOnlyList<Guid> rootIds)
            : this()
        {
            _owner = owner;
            RowList.SelectionChanged += (_, _) => UpdateButtons();
            Retarget(rootIds);
        }

        public void Retarget(IReadOnlyList<Guid> rootIds)
        {
            _rootIds = rootIds.ToArray();
            _ = LoadAsync();
        }

        private async Task LoadAsync()
        {
            if (_owner is null)
            {
                return;
            }

            var generation = ++_loadGeneration;
            StatusText.Text = "Reading object properties…";
            RowList.ItemsSource = null;
            UpdateButtons();
            var rows = await _owner.LoadObjectInspectRowsAsync(_rootIds);
            if (generation != _loadGeneration)
            {
                return;
            }

            RowList.ItemsSource = rows;
            StatusText.Text = rows.Count == 1
                ? "1 prim."
                : $"{rows.Count} prims in {_rootIds.Count} selected object{(_rootIds.Count == 1 ? string.Empty : "s")}.";
            if (rows.Count > 0)
            {
                RowList.SelectedIndex = 0;
            }

            UpdateButtons();
        }

        private void UpdateButtons()
        {
            var row = RowList.SelectedItem as ObjectInspectRow;
            OwnerButton.IsEnabled = row is { OwnerId: var owner } && owner != Guid.Empty;
            CreatorButton.IsEnabled = row is { CreatorId: var creator } && creator != Guid.Empty;
        }

        private void OnOwnerClick(object? sender, RoutedEventArgs e)
        {
            if (RowList.SelectedItem is ObjectInspectRow row && row.OwnerId != Guid.Empty)
            {
                _owner?.RequestResidentProfile(row.OwnerId, row.OwnerName);
            }
        }

        private void OnCreatorClick(object? sender, RoutedEventArgs e)
        {
            if (RowList.SelectedItem is ObjectInspectRow row && row.CreatorId != Guid.Empty)
            {
                _owner?.RequestResidentProfile(row.CreatorId, row.CreatorName);
            }
        }

        private void OnRefreshClick(object? sender, RoutedEventArgs e)
        {
            _ = LoadAsync();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
