using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record AbuseReportRequest(byte Category, string Summary, string Details);

    public sealed record AbuseCategory(byte Value, string Label)
    {
        public override string ToString() => Label;
    }

    public partial class AbuseReportWindow : Window
    {
        private static readonly AbuseCategory[] Categories =
        [
            new(1, "Harassment"),
            new(2, "Assault"),
            new(3, "Disclosure"),
            new(4, "Indecency"),
            new(5, "Disturbing the peace"),
            new(6, "Object or parcel"),
            new(7, "Other"),
        ];

        public AbuseReportWindow()
        {
            InitializeComponent();
            CategoryBox.ItemsSource = Categories;
            CategoryBox.SelectedIndex = 0;
            Opened += (_, _) => SummaryBox.Focus();
        }

        public AbuseReportWindow(string targetName, bool isObject = false)
            : this()
        {
            TargetText.Text = $"Reporting {targetName}";
            AutomationProperties.SetName(TargetText, $"Reporting {targetName}");
            if (isObject)
            {
                // Object reports default to the Object or parcel category (menu_object.xml's
                // Report Abuse target is an object id, not an abuser id).
                CategoryBox.SelectedIndex = 5;
            }
        }

        private void OnSubmitClick(object? sender, RoutedEventArgs e)
        {
            var summary = SummaryBox.Text?.Trim() ?? string.Empty;
            if (summary.Length == 0)
            {
                ErrorText.Show("Enter a short summary of the problem.");
                ErrorText.IsVisible = true;
                SummaryBox.Focus();
                return;
            }

            var category = CategoryBox.SelectedItem is AbuseCategory selected ? selected.Value : (byte)7;
            var details = DetailsBox.Text?.Trim() ?? string.Empty;
            Close(new AbuseReportRequest(category, summary, details));
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            Close(null);
        }
    }
}
