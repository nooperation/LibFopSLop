using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record WatchedRegionRow(WatchedRegion Region)
    {
        public string Detail => Region.State switch
        {
            RegionState.Online => $"Online since {Since}",
            RegionState.Offline => $"Offline since {Since}",
            _ => "Not known yet",
        };

        public string AccessibleName => $"{Region.Name}, {Detail}";

        private string Since => Region.Since.LocalDateTime.ToString(
            Region.Since.LocalDateTime.Date == DateTime.Today ? "t" : "g", CultureInfo.CurrentCulture);
    }

    /// <summary>The regions whose going down and coming back is reported.</summary>
    public partial class RegionWatchWindow : Window
    {
        private readonly MainViewModel? _owner;

        public RegionWatchWindow()
        {
            InitializeComponent();
        }

        public RegionWatchWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            RegionList.SelectionChanged += (_, _) => UpdateButtons();
            owner.RegionWatchChanged += OnRegionWatchChanged;
            Closed += (_, _) => owner.RegionWatchChanged -= OnRegionWatchChanged;
            Fill();
        }

        private WatchedRegionRow? Selected => RegionList.SelectedItem as WatchedRegionRow;

        private void OnRegionWatchChanged(object? sender, EventArgs e) => Fill();

        private void Fill()
        {
            if (_owner is null)
            {
                return;
            }

            var selected = Selected?.Region.Name;
            var rows = _owner.RegionWatch.Regions.Select(static region => new WatchedRegionRow(region)).ToArray();
            RegionList.ItemsSource = rows;
            RegionList.SelectedItem = rows.FirstOrDefault(row => row.Region.Name == selected);
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            RemoveButton.IsEnabled = Selected is not null;
            MapButton.IsEnabled = Selected?.Region.Region is not null;
            TeleportButton.IsEnabled = Selected?.Region.State == RegionState.Online && _owner?.IsConnected == true;
            HereButton.IsEnabled = _owner is { IsConnected: true, RlvHidesLocation: false };
        }

        private async Task AddAsync(string name)
        {
            if (_owner is not { } owner || AddButton.IsEnabled == false)
            {
                return;
            }

            AddButton.IsEnabled = false;
            StatusText.Text = "Asking the map…";
            try
            {
                var problem = await owner.WatchRegionAsync(name);
                StatusText.Text = problem ?? string.Empty;
                if (problem is null)
                {
                    NameBox.Text = string.Empty;
                }
            }
            finally
            {
                AddButton.IsEnabled = true;
            }
        }

        private async void OnAddClick(object? sender, RoutedEventArgs e) => await AddAsync(NameBox.Text ?? string.Empty);

        private async void OnAddHereClick(object? sender, RoutedEventArgs e) => await AddAsync(_owner?.RegionName ?? string.Empty);

        private async void OnNameKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await AddAsync(NameBox.Text ?? string.Empty);
            }
        }

        private void OnRemoveClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is { } row)
            {
                var index = RegionList.SelectedIndex;
                _owner?.StopWatchingRegion(row.Region.Name);
                RegionList.ChooseNear(index);
            }
        }

        private async void OnTeleportClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is { } row && _owner is { } owner)
            {
                await owner.TeleportToRegionPointAsync(row.Region.Name, 128, 128, 0);
            }
        }

        private void OnMapClick(object? sender, RoutedEventArgs e)
        {
            if (Selected?.Region is { Region: { } region } && _owner is { } owner)
            {
                owner.RequestMapFocus(new LandmarkTarget(region.Name, region.Name, region.RegionHandle, region.X, region.Y, 128, 128, 0) { MarkerLabel = region.Name });
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
