using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>A kept text in the list.</summary>
    public sealed record TextVersionRow(TextVersion Version, string Time, string Detail)
    {
        public override string ToString() => $"{Time}, {Detail}";
    }

    /// <summary>A line of the comparison.</summary>
    public sealed record ComparedLineRow(ComparedLine Line)
    {
        public bool IsRemoved => Line.Change == LineChange.Removed;
        public bool IsAdded => Line.Change == LineChange.Added;
        public bool IsSkipped => Line.Change == LineChange.Skipped;

        // The mark says without colour what changed
        public string Mark => Line.Change switch { LineChange.Removed => "−", LineChange.Added => "+", LineChange.Skipped => "…", _ => " " };
        public string Numbers => $"{NumberText(Line.OldNumber)} {NumberText(Line.NewNumber)}";
        public string Text => Line.Text;

        public override string ToString() => Line.Change switch
        {
            LineChange.Removed => $"Only then, line {Line.OldNumber}: {Text}",
            LineChange.Added => $"Only now, line {Line.NewNumber}: {Text}",
            _ => Text,
        };

        private static string NumberText(int number) => (number == 0 ? string.Empty : number.ToString(CultureInfo.CurrentCulture)).PadLeft(5);
    }

    /// <summary>Lists the earlier texts of a script or notecard and shows what is different in the editor now.</summary>
    public partial class TextVersionsWindow : Window
    {
        private readonly EditorWindow? _editor;
        private string? _text;

        public TextVersionsWindow()
        {
            InitializeComponent();
        }

        public TextVersionsWindow(EditorWindow editor, EditorViewModel item)
            : this()
        {
            _editor = editor;
            Title = $"Earlier versions of {item.ItemName}";
            var rows = item.ListVersions().Select(static version => Describe(version)).ToArray();
            VersionList.ItemsSource = rows;
            StatusText.Text = item.KeepsVersions == false ? "Notecards with items inside are not kept."
                : rows.Length == 0 ? "None yet. The viewer keeps the text each time you save it here, on this computer only."
                : "Choose a version to see what is different from the text in the editor.";
        }

        private static TextVersionRow Describe(TextVersion version)
        {
            return new TextVersionRow(
                version,
                version.KeptUtc.ToLocalTime().ToString("G", CultureInfo.CurrentCulture),
                version.WasSaved ? "saved here" : "as it was before");
        }

        private void OnVersionSelected(object? sender, SelectionChangedEventArgs e) => ShowDifferences();

        private void OnAllChanged(object? sender, RoutedEventArgs e) => ShowDifferences();

        private void ShowDifferences()
        {
            _text = VersionList.SelectedItem is TextVersionRow row ? _editor?.ViewModel?.ReadVersion(row.Version) : null;
            CopyButton.IsEnabled = _text is not null;
            RestoreButton.IsEnabled = _text is not null && _editor?.ViewModel?.CanSave == true;
            if (_text is null || _editor?.ViewModel is not { } item)
            {
                LineList.ItemsSource = null;
                if (VersionList.SelectedItem is not null)
                {
                    StatusText.Text = "This version could not be read.";
                }

                return;
            }

            var lines = TextComparison.Compare(_text, item.Text);
            var removed = lines.Count(static line => line.Change == LineChange.Removed);
            var added = lines.Count(static line => line.Change == LineChange.Added);
            StatusText.Text = removed + added == 0
                ? "The same as the text in the editor."
                : $"Since then {Count(added)} came (+) and {Count(removed)} went (−).";
            LineList.ItemsSource = (AllBox.IsChecked == true ? lines : TextComparison.Fold(lines)).Select(static line => new ComparedLineRow(line)).ToArray();
            DiagnosticsHub.Record("text-versions", StatusText.Text, new { item.ItemId, versions = VersionList.ItemCount, removed, added });
        }

        private static string Count(int lines) => lines == 1 ? "1 line" : $"{lines} lines";

        private async void OnCopyClick(object? sender, RoutedEventArgs e)
        {
            if (Clipboard is not { } clipboard || _text is null)
            {
                return;
            }

            try
            {
                await clipboard.SetTextAsync(_text);
                StatusText.Text = "Copied the text of this version.";
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.Runtime.InteropServices.ExternalException)
            {
                StatusText.Text = "The clipboard is busy. Try again.";
            }
        }

        private void OnRestoreClick(object? sender, RoutedEventArgs e)
        {
            if (_text is null || _editor is null)
            {
                return;
            }

            _editor.PutVersion(_text);
            ShowDifferences();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
