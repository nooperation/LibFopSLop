using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The <see cref="LagHistory"/> as charts, to see after a lag whether it was the computer, the connection or the region.</summary>
    public partial class LagHistoryWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly DispatcherTimer _timer = new() { Interval = LagHistory.Interval };
        private IReadOnlyList<LagSample> _shown = [];

        public LagHistoryWindow()
        {
            InitializeComponent();
        }

        public LagHistoryWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            Chart.ChosenChanged += (_, _) => Describe();
            _timer.Tick += (_, _) => Refresh();
            Closed += (_, _) => _timer.Stop();
            Refresh();
            _timer.Start();
        }

        internal string StatusLine => StatusText.Text ?? string.Empty;

        internal int ShownSamples => _shown.Count;

        internal void Refresh()
        {
            if (_owner is null)
            {
                return;
            }

            var length = TimeSpan.FromMinutes(RangeBox.SelectedIndex switch { 1 => 30, 2 => 120, _ => 10 });
            var now = DateTimeOffset.UtcNow;
            var hides = _owner.RlvHidesLocation;
            _shown = [.. _owner.LagHistory.Samples.Where(sample => sample.Time >= now - length).Select(sample => hides ? sample with { Region = string.Empty } : sample)];
            Chart.Show(_shown, now - length, now, _owner.Settings.Use24HourClock);
            SaveButton.IsEnabled = _shown.Count > 0;
            Describe();
        }

        internal void Choose(int index) => Chart.Choose(index);

        private void Describe()
        {
            if (_owner is null)
            {
                return;
            }

            var use24Hours = _owner.Settings.Use24HourClock;
            if (Chart.Chosen is { } sample)
            {
                var values = LagMeasure.All.Select((measure, index) => $"{measure.Title}: {measure.Text(sample[index])}");
                StatusText.Text = $"{LagHistory.Clock(sample.Time, use24Hours)}{(sample.Region.Length > 0 ? " in " + sample.Region : string.Empty)}. {string.Join(". ", values)}.";
            }
            else
            {
                StatusText.Text = LagHistory.Describe(_shown, use24Hours);
            }

            AutomationProperties.SetItemStatus(Chart, StatusText.Text);
        }

        private void OnRangeChanged(object? sender, SelectionChangedEventArgs e) => Refresh();

        private async void OnSaveClick(object? sender, RoutedEventArgs e)
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save the lag history",
                SuggestedFileName = "lag.csv",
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
                File.WriteAllText(path, LagHistory.ToCsv(_shown), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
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
