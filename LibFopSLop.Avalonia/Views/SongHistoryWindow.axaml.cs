using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record SongRow(PlayedSong Song)
    {
        public string Time => Song.When.LocalDateTime.ToString("t", CultureInfo.CurrentCulture);

        public override string ToString() => $"{Song.Title}, {Time}";
    }

    /// <summary>What the parcel music has played. Copy takes the chosen songs, or all of them when none is chosen.</summary>
    public partial class SongHistoryWindow : Window
    {
        private readonly SongHistory? _history;

        public SongHistoryWindow()
        {
            InitializeComponent();
        }

        public SongHistoryWindow(SongHistory history)
            : this()
        {
            _history = history;
            history.Changed += OnHistoryChanged;
            Closed += (_, _) => history.Changed -= OnHistoryChanged;
            Fill();
        }

        private void OnHistoryChanged(object? sender, EventArgs e) => Fill();

        private void Fill()
        {
            var chosen = Chosen().Select(static row => row.Song).ToHashSet();
            var rows = (_history?.Songs ?? []).Select(static song => new SongRow(song)).ToArray();
            SongList.ItemsSource = rows;
            foreach (var row in rows.Where(row => chosen.Contains(row.Song)))
            {
                SongList.SelectedItems?.Add(row);
            }

            StatusText.Text = rows.Length == 0
                ? "No songs yet. They appear here while the parcel music plays, if the station names them."
                : $"{rows.Length} {(rows.Length == 1 ? "song" : "songs")} since the viewer started.";
            CopyButton.IsEnabled = rows.Length > 0;
            ClearButton.IsEnabled = rows.Length > 0;
        }

        private IEnumerable<SongRow> Chosen() => SongList.SelectedItems?.OfType<SongRow>() ?? [];

        private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            CopyButton.Content = Chosen().Any() ? "Copy selected" : "Copy";
        }

        private async void OnCopyClick(object? sender, RoutedEventArgs e)
        {
            var rows = Chosen().OrderByDescending(static row => row.Song.When).ToArray();
            if (rows.Length == 0)
            {
                rows = SongList.ItemsSource?.OfType<SongRow>().ToArray() ?? [];
            }

            if (rows.Length == 0 || Clipboard is not { } clipboard)
            {
                return;
            }

            try
            {
                await clipboard.SetTextAsync(string.Join(Environment.NewLine, rows.Select(static row => row.Song.Title)));
                StatusText.Text = rows.Length == 1 ? "Copied one song." : $"Copied {rows.Length} songs.";
            }
            catch (Exception exception)
            {
                StatusText.Text = $"Could not copy: {exception.Message}";
            }
        }

        private void OnClearClick(object? sender, RoutedEventArgs e) => _history?.Clear();

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
