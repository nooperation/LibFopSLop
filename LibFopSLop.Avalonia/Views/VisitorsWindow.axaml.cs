using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record VisitorRow(Guid AgentId, string Region, string Name, string Detail)
    {
        public string AccessibleName => $"{Name}, {Detail}";

        public override string ToString() => AccessibleName;
    }

    /// <summary>The <see cref="VisitorLog"/>: who was in this region, or in all of them, while the user was there.</summary>
    public partial class VisitorsWindow : Window
    {
        private readonly MainViewModel? _owner;
        private IReadOnlyList<Visitor> _shown = [];

        public VisitorsWindow()
        {
            InitializeComponent();
        }

        public VisitorsWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            VisitorList.SelectionChanged += (_, _) => UpdateButtons();
            var timer = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) => Fill());
            Closed += (_, _) => timer.Stop();
            Fill();
            timer.Start();
        }

        private VisitorRow? Selected => VisitorList.SelectedItem as VisitorRow;

        private void Fill()
        {
            if (_owner is null)
            {
                return;
            }

            var isHereOnly = RegionBox.SelectedIndex == 0;
            var filter = FilterBox.Text?.Trim() ?? string.Empty;
            var all = _owner.ListVisitors();
            _shown = [.. all.Where(visitor => (isHereOnly == false || visitor.IsThisRegion)
                && visitor.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase))];
            var use24Hours = _owner.Settings.Use24HourClock;
            var rows = _shown.Select(visitor => new VisitorRow(visitor.AgentId, visitor.Region, visitor.Name, VisitorLog.Describe(visitor, use24Hours, isHereOnly == false))).ToArray();
            var here = _shown.Count(static visitor => visitor.IsHere);
            StatusText.Text = _owner.RlvHidesNearby ? "RLV hides who is nearby."
                : rows.Length > 0 ? $"{rows.Length} {(rows.Length == 1 ? "person" : "people")}, {here} here now. Only while you were there yourself."
                : filter.Length > 0 ? $"Nobody called {filter}."
                : "Nobody yet. People in the region appear here while you are in it.";
            SaveButton.IsEnabled = rows.Length > 0;
            ClearButton.IsEnabled = all.Count > 0;
            if (VisitorList.ItemsSource is IEnumerable<VisitorRow> before && before.SequenceEqual(rows))
            {
                return;
            }

            var selected = Selected;
            VisitorList.ItemsSource = rows;
            VisitorList.SelectedItem = rows.FirstOrDefault(row => row.AgentId == selected?.AgentId && row.Region == selected.Region);
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            ProfileButton.IsEnabled = Selected is not null;
            MessageButton.IsEnabled = Selected is { } row && _owner?.RlvAllowsConversation(row.AgentId) == true;
        }

        private void OnFilterChanged(object? sender, SelectionChangedEventArgs e) => Fill();

        private void OnFilterTextChanged(object? sender, TextChangedEventArgs e) => Fill();

        private void OnMessageClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is { } row && MessageButton.IsEnabled)
            {
                _owner?.OpenDirectMessage(row.AgentId, row.Name);
            }
        }

        private void OnProfileClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is { } row)
            {
                _owner?.RequestResidentProfile(row.AgentId, row.Name);
            }
        }

        private void OnListContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (_owner is { } owner && (e.Source as global::Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is VisitorRow row)
            {
                ResidentMenu.Build(owner, this, row.AgentId, row.Name).Open(VisitorList);
                e.Handled = true;
            }
        }

        private void OnClearClick(object? sender, RoutedEventArgs e)
        {
            _owner?.ClearVisitors();
            Fill();
        }

        private async void OnSaveClick(object? sender, RoutedEventArgs e)
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save the visitors",
                SuggestedFileName = "visitors.csv",
                DefaultExtension = "csv",
                FileTypeChoices = [new FilePickerFileType("Table (CSV)") { Patterns = ["*.csv"] }],
            });
            if (file?.TryGetLocalPath() is { } path)
            {
                Save(path);
            }
        }

        internal void Save(string path)
        {
            try
            {
                // With a byte order mark, without which Excel reads the names wrong
                File.WriteAllText(path, VisitorLog.ToCsv(_shown), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                StatusText.Text = $"Saved as {System.IO.Path.GetFileName(path)}.";
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                StatusText.Text = $"The file could not be saved: {exception.Message}";
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
