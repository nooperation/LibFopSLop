using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The objects a resident in view wears, where, and who made them. Read once, and again with Refresh.</summary>
    public partial class WornListWindow : Window
    {
        private readonly MainViewModel? _model;
        private Guid _agentId;
        private string _name = string.Empty;
        private int _generation;

        public WornListWindow()
        {
            InitializeComponent();
        }

        public WornListWindow(MainViewModel model)
            : this()
        {
            _model = model;
            RowList.SelectionChanged += (_, _) => UpdateButtons();
            RowList.DoubleTapped += (_, _) => ShowCreator();
        }

        public async Task ShowAsync(Guid agentId, string name)
        {
            if (_model is not { } model)
            {
                return;
            }

            var generation = ++_generation;
            _agentId = agentId;
            _name = name;
            Title = $"What {name} wears";
            StatusText.Show("Reading…");
            RowList.ItemsSource = null;
            UpdateButtons();
            var rows = await model.LoadWornListAsync(agentId);
            if (generation != _generation)
            {
                return;
            }

            RowList.ItemsSource = rows;
            StatusText.Show(rows switch
            {
                null => $"{name} is not in view.",
                [] => $"{name} wears no objects, or they are still loading. Clothing layers and HUDs cannot be seen.",
                _ => $"{name} wears {rows.Count} object{(rows.Count == 1 ? string.Empty : "s")}. Clothing layers and HUDs cannot be seen.",
            });
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            CreatorButton.IsEnabled = RowList.SelectedItem is WornObjectRow row && row.CreatorId != Guid.Empty;
            CopyButton.IsEnabled = RowList.ItemCount > 0;
        }

        private void ShowCreator()
        {
            if (RowList.SelectedItem is WornObjectRow row && row.CreatorId != Guid.Empty)
            {
                _model?.RequestResidentProfile(row.CreatorId, row.CreatorName);
            }
        }

        private void OnCreatorClick(object? sender, RoutedEventArgs e) => ShowCreator();

        private async void OnCopyClick(object? sender, RoutedEventArgs e)
        {
            if (Clipboard is not { } clipboard)
            {
                return;
            }

            var lines = RowList.Items.OfType<WornObjectRow>().Select(static row => $"{row.Place}\t{row.Name}\t{row.CreatorName}").ToArray();
            await clipboard.SetTextAsync(string.Join(Environment.NewLine, lines));
            StatusText.Show($"Copied {lines.Length} line{(lines.Length == 1 ? string.Empty : "s")}.");
        }

        private void OnRefreshClick(object? sender, RoutedEventArgs e) => _ = ShowAsync(_agentId, _name);

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
