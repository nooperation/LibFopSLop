using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>One row of the attach chooser; public so the compiled XAML template can bind to it.</summary>
    public sealed record AttachPointRow(AttachmentPointInfo Info, string Title, string GroupLabel)
    {
        public int Number => Info.Number;

        public override string ToString() => $"{Title}, {GroupLabel}";
    }

    public partial class AttachWindow : Window
    {
        private AttachmentPromptRequest _request = new(string.Empty, []);
        private IReadOnlyList<AttachPointRow> _rows = [];

        public AttachWindow()
        {
            InitializeComponent();
        }

        public AttachWindow(AttachmentPromptRequest request)
            : this()
        {
            _request = request;
            ItemText.Text = $"Choose where to attach {request.ItemName}.";
            BuildRows();
            ApplyFilter();
            Opened += (_, _) => SearchBox.Focus();
        }

        private void BuildRows()
        {
            var occupants = _request.Occupants.ToDictionary(occupant => occupant.Point, occupant => occupant.Name);
            _rows = AttachmentPoints.All
                .Select(info =>
                {
                    var label = occupants.TryGetValue(info.Point, out var occupant) == true
                        ? $"{info.DisplayName} ({occupant})"
                        : info.DisplayName;
                    return new AttachPointRow(info, label, info.IsHud == true ? "HUD" : "Body");
                })
                .ToArray();
        }

        private void ApplyFilter()
        {
            // The group's initial SelectedIndex can fire while the rest of the template is still loading.
            if (SearchBox is null || GroupBox is null || PointList is null || CountText is null || AttachButton is null)
            {
                return;
            }

            var text = SearchBox.Text?.Trim() ?? string.Empty;
            var group = GroupBox.SelectedIndex;
            var selected = (PointList.SelectedItem as AttachPointRow)?.Info.Point;
            var rows = _rows
                .Where(row => group switch
                {
                    1 => row.Info.IsHud == false,
                    2 => row.Info.IsHud == true,
                    _ => true,
                })
                .Where(row => text.Length == 0
                    || row.Title.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                    || row.Info.Number.ToString(System.Globalization.CultureInfo.InvariantCulture).Contains(text, StringComparison.Ordinal))
                .ToArray();
            PointList.ItemsSource = rows;
            CountText.Text = $"{rows.Length} point{(rows.Length == 1 ? string.Empty : "s")}";
            AttachButton.IsEnabled = rows.Length > 0;
            PointList.SelectedItem = rows.FirstOrDefault(row => row.Info.Point == selected)
                ?? rows.FirstOrDefault(row => row.Info.Point == AttachmentPoint.Chest)
                ?? rows.FirstOrDefault();
        }

        private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
        {
            ApplyFilter();
        }

        private void OnGroupChanged(object? sender, SelectionChangedEventArgs e)
        {
            ApplyFilter();
        }

        private void OnPointDoubleTapped(object? sender, TappedEventArgs e)
        {
            OnAttachClick(sender, e);
        }

        private void OnAttachClick(object? sender, RoutedEventArgs e)
        {
            if (PointList.SelectedItem is AttachPointRow row)
            {
                Close(row.Info.Point);
            }
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            Close(null);
        }
    }
}
