using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record HiddenObjectRow(HiddenObject Entry)
    {
        public string Name => Entry.Name;

        public string Detail => (Entry.Region.Length > 0 ? Entry.Region + ", " : string.Empty)
            + (Entry.Always ? "stays hidden" : "hidden until you leave the region");

        public override string ToString() => $"{Name}, {Detail}";
    }

    /// <summary>Lists what the Derender actions hid and shows it again.</summary>
    public partial class HiddenObjectsWindow : Window
    {
        private readonly MainViewModel? _owner;

        public HiddenObjectsWindow()
        {
            InitializeComponent();
        }

        public HiddenObjectsWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            owner.HiddenObjectsChanged += OnHiddenObjectsChanged;
            Closed += (_, _) => owner.HiddenObjectsChanged -= OnHiddenObjectsChanged;
            ObjectList.SelectionChanged += (_, _) => UpdateButtons();
            Refresh();
        }

        private void OnHiddenObjectsChanged(object? sender, EventArgs e) => Refresh();

        private void Refresh()
        {
            var rows = _owner?.HiddenObjects.Select(entry => new HiddenObjectRow(entry)).ToList() ?? [];
            var chosen = ObjectList.SelectedItems?.OfType<HiddenObjectRow>().Select(static row => row.Entry.Id).ToHashSet() ?? [];
            ObjectList.ItemsSource = rows;
            foreach (var row in rows.Where(row => chosen.Contains(row.Entry.Id)))
            {
                ObjectList.SelectedItems?.Add(row);
            }

            StatusText.Text = rows.Count == 0
                ? "Nothing is hidden. Right-click an object and choose Derender to hide it on your screen only."
                : "These objects are hidden on your screen only.";
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            ShowButton.IsEnabled = ObjectList.SelectedItems?.Count > 0;
            ShowAllButton.IsEnabled = ObjectList.ItemCount > 0;
        }

        private void OnShowClick(object? sender, RoutedEventArgs e)
        {
            var index = ObjectList.SelectedIndex;
            foreach (var row in ObjectList.SelectedItems?.OfType<HiddenObjectRow>().ToArray() ?? [])
            {
                _owner?.ShowHiddenObject(row.Entry.Id);
            }

            ObjectList.ChooseNear(index);
        }

        private void OnShowAllClick(object? sender, RoutedEventArgs e)
        {
            foreach (var entry in _owner?.HiddenObjects ?? [])
            {
                _owner!.ShowHiddenObject(entry.Id);
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
