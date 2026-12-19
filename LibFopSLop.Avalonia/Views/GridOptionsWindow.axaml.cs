using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>LLFloaterBuildOptions: grid units, extents, sub-unit snapping, opacity and ruler mode.</summary>
    public partial class GridOptionsWindow : Window
    {
        public GridOptionsWindow()
        {
            InitializeComponent();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
