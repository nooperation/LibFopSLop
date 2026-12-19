using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Read-only Region details (RI1, <c>LLFloaterRegionInfo</c>): Region, Debug, Terrain and Covenant tabs.</summary>
    public partial class RegionDetailsWindow : Window
    {
        public RegionDetailsWindow()
        {
            InitializeComponent();
        }

        public RegionDetailsWindow(RegionDetailsViewModel details)
            : this()
        {
            Details = details;
            DataContext = details;
            Opened += (_, _) => _ = details.RefreshAsync();
        }

        public RegionDetailsViewModel? Details { get; }

        /// <summary>Selects a tab by header (diagnostics).</summary>
        public bool SelectTab(string header)
        {
            foreach (var item in Tabs.Items)
            {
                if (item is TabItem tab && string.Equals(tab.Header as string, header, StringComparison.OrdinalIgnoreCase))
                {
                    Tabs.SelectedItem = tab;
                    return true;
                }
            }

            return false;
        }

        private void OnRefreshClick(object? sender, RoutedEventArgs e) => _ = Details?.RefreshAsync();

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
