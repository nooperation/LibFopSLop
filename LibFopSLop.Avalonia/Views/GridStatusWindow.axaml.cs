using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record GridStatusRow(GridStatusEntry Entry)
    {
        public FontWeight Weight => Entry.IsOver ? FontWeight.Normal : FontWeight.SemiBold;

        public string Detail
        {
            get
            {
                var state = Entry.State.Length == 0 ? "Reported" : Entry.State;
                return Entry.State == "Scheduled" ? $"{state} for {Entry.Starts.LocalDateTime:g}" : $"{state}, {Entry.Updated.LocalDateTime:g}";
            }
        }

        public string AccessibleName => $"{Entry.Title}, {Detail}";
    }

    /// <summary>Grid status (LLFloaterGridStatus) without a browser: incidents and planned work. Also usable before signing in.</summary>
    public partial class GridStatusWindow : Window
    {
        private readonly CancellationTokenSource _closed = new();
        private bool _isLoading;

        public GridStatusWindow()
        {
            InitializeComponent();
            Opened += async (_, _) => await LoadAsync();
            Closed += (_, _) => _closed.Cancel();
        }

        private async Task LoadAsync()
        {
            if (_isLoading)
            {
                return;
            }

            _isLoading = true;
            StatusText.Text = "Asking for the grid status…";
            try
            {
                var entries = await GridStatus.ReadAsync(_closed.Token);
                EntryList.ItemsSource = entries.Select(static entry => new GridStatusRow(entry)).ToArray();
                EntryList.SelectedIndex = entries.Count > 0 ? 0 : -1;
                if (entries.Count > 0 && IsActive && FocusManager?.GetFocusedElement() is null or SelectableTextBlock)
                {
                    // The window began at the empty text, as there was no row yet
                    EntryList.UpdateLayout();
                    EntryList.ContainerFromIndex(0)?.Focus(NavigationMethod.Tab);
                }

                var current = entries.Count(static entry => entry.IsOver == false && entry.State != "Scheduled");
                StatusText.Text = current switch
                {
                    0 => "Nothing is reported right now.",
                    1 => "1 report is current.",
                    _ => $"{current} reports are current.",
                };
                DiagnosticsHub.Record("grid-status", StatusText.Text, new { entries = entries.Count, current, first = entries.Take(5).Select(static entry => new { entry.Title, entry.State, entry.Updated }).ToArray() });
            }
            catch (OperationCanceledException) when (_closed.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                StatusText.Text = "The status page cannot be read. Try \"Open in browser\".";
                DiagnosticsHub.Record("grid-status", "Grid status failed.", new { error = exception.Message });
            }
            finally
            {
                _isLoading = false;
            }
        }

        private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            EntryText.Text = (EntryList.SelectedItem as GridStatusRow)?.Entry.Text;
        }

        private async void OnOpenPageClick(object? sender, RoutedEventArgs e)
        {
            await Launcher.LaunchUriAsync((EntryList.SelectedItem as GridStatusRow)?.Entry.Page ?? GridStatus.Page);
        }

        private async void OnRefreshClick(object? sender, RoutedEventArgs e) => await LoadAsync();

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
