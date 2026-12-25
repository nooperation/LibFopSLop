using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>My land (LLFloaterLandHoldings): the parcels owned, what the groups are given and the land allowance.</summary>
    public partial class LandHoldingsWindow : Window
    {
        private readonly MainViewModel? _owner;
        private bool _isLoading;

        public LandHoldingsWindow()
        {
            InitializeComponent();
        }

        public LandHoldingsWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            ParcelList.SelectionChanged += (_, _) => UpdateButtons();
            Opened += async (_, _) => await LoadAsync();
        }

        private LandHoldingRow? Selected => ParcelList.SelectedItem as LandHoldingRow;

        private async Task LoadAsync()
        {
            if (_isLoading || _owner is not { Client: { } client } owner)
            {
                return;
            }

            _isLoading = true;
            StatusText.Text = "Asking for your land…";
            GroupList.ItemsSource = owner.Groups.Where(static group => group.Contribution > 0).OrderBy(static group => group.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            try
            {
                var balance = await client.Money.GetBalanceAsync(owner.SessionToken);
                AllowanceText.Text = $"You may hold {balance.LandCredit:N0} m² and use {balance.LandCommitted:N0} m², which leaves {balance.LandCredit - balance.LandCommitted:N0} m².";
                var places = await client.Parcels.QueryOwnedPlacesAsync(owner.SessionToken);
                var rows = places.Select(LandHoldingRow.From).OfType<LandHoldingRow>().OrderBy(static row => row.Entry.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
                ParcelList.ItemsSource = rows;
                StatusText.Text = rows.Length switch
                {
                    0 => "You own no land.",
                    1 => "1 parcel.",
                    _ => $"{rows.Length} parcels, {places.Sum(static place => (long)place.ActualArea):N0} m² together.",
                };
                DiagnosticsHub.Record("land-holdings", "Land holdings read.", new { parcels = rows.Length, balance.LandCredit, balance.LandCommitted, text = StatusText.Text });
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = "The connection was closed.";
            }
            catch (Exception exception)
            {
                StatusText.Text = ErrorText.Describe(exception);
                DiagnosticsHub.Record("land-holdings", "Land holdings failed.", new { error = exception.Message });
            }
            finally
            {
                _isLoading = false;
                UpdateButtons();
            }
        }

        private void UpdateButtons()
        {
            MapButton.IsEnabled = Selected is not null;
            TeleportButton.IsEnabled = Selected is not null && _owner?.RlvAllowsTeleportToLocation != false;
        }

        private async void OnTeleportClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is { } row && TeleportButton.IsEnabled && _owner is { } owner)
            {
                // The reply has no height worth using; the official viewer keeps the agent's
                var height = owner.Client?.Avatar.Location?.Position.Z ?? 0;
                await owner.TeleportToHistoryEntryAsync(row.Entry with { GlobalZ = height });
            }
        }

        private void OnMapClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is { } row)
            {
                _owner?.ShowTeleportHistoryEntryOnMap(row.Entry);
            }
        }

        private void OnGroupDoubleTapped(object? sender, RoutedEventArgs e)
        {
            if (GroupList.SelectedItem is GroupViewModel group)
            {
                _owner?.RequestGroupInfo(group.GroupId, group.Name);
            }
        }

        private async void OnRefreshClick(object? sender, RoutedEventArgs e) => await LoadAsync();

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
