using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Script info: the official Script info floater's parcel memory panel and the My scripts floater as two tabs.
    /// Each tab loads once when opened and again only on Refresh List; Refresh stays disabled while a request is in
    /// flight (the official guards against hammering it, llfloaterscriptlimits.cpp:760-772). Object return is not
    /// offered (it mutates land).
    /// </summary>
    public partial class ScriptInfoWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly CancellationTokenSource _closed = new();

        public ScriptInfoWindow()
        {
            InitializeComponent();
        }

        public ScriptInfoWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            ParcelGrid.SelectionChanged += (_, _) => HighlightButton.IsEnabled = ParcelGrid.SelectedItem is ScriptInfoParcelRow { Position: not null };
            Closed += (_, _) =>
            {
                _closed.Cancel();
                _closed.Dispose();
            };
            _ = LoadParcelAsync();
            _ = LoadAvatarAsync();
        }

        private async Task LoadParcelAsync()
        {
            if (_owner is null)
            {
                return;
            }

            ParcelRefresh.IsEnabled = false;
            ParcelStatus.Text = "Retrieving information...";
            ParcelGrid.ItemsSource = null;
            try
            {
                var view = await _owner.LoadParcelScriptInfoAsync(CancellationTokenSource.CreateLinkedTokenSource(_closed.Token, _owner.SessionToken).Token).ConfigureAwait(true);
                ParcelStatus.Text = view.Rows.Count == 0 && view.ParcelsListed.Length == 0 ? "You do not have permission to examine this parcel" : string.Empty;
                ParcelsListed.Text = view.ParcelsListed;
                ParcelMemory.Text = view.MemoryUsed;
                ParcelUrls.Text = view.UrlsUsed;
                ParcelGrid.ItemsSource = view.Rows;
            }
            catch (OperationCanceledException) when (_closed.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                ParcelStatus.Text = $"Error requesting information: {ErrorText.Describe(error)}";
                DiagnosticsHub.Record("script-info", "Parcel script info failed.", new { error = error.GetType().Name, error.Message });
            }

            ParcelRefresh.IsEnabled = true;
        }

        private async Task LoadAvatarAsync()
        {
            if (_owner is null)
            {
                return;
            }

            AvatarRefresh.IsEnabled = false;
            AvatarStatus.Text = "Retrieving information...";
            AvatarGrid.ItemsSource = null;
            try
            {
                var view = await _owner.LoadMyScriptInfoAsync(CancellationTokenSource.CreateLinkedTokenSource(_closed.Token, _owner.SessionToken).Token).ConfigureAwait(true);
                AvatarStatus.Text = view.Rows.Count == 0 ? "No scripted attachments." : string.Empty;
                AvatarMemory.Text = view.MemoryUsed;
                AvatarUrls.Text = view.UrlsUsed;
                AvatarGrid.ItemsSource = view.Rows;
            }
            catch (OperationCanceledException) when (_closed.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                AvatarStatus.Text = $"Error requesting information: {ErrorText.Describe(error)}";
                DiagnosticsHub.Record("script-info", "Attachment script info failed.", new { error = error.GetType().Name, error.Message });
            }

            AvatarRefresh.IsEnabled = true;
        }

        private void OnParcelRefreshClick(object? sender, RoutedEventArgs e) => _ = LoadParcelAsync();

        private void OnAvatarRefreshClick(object? sender, RoutedEventArgs e) => _ = LoadAvatarAsync();

        private void OnHighlightClick(object? sender, RoutedEventArgs e)
        {
            if (ParcelGrid.SelectedItem is ScriptInfoParcelRow row)
            {
                _owner?.HighlightScriptInfoObject(row);
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
