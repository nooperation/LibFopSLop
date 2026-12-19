using Avalonia.Controls;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The sky or water panels of an <see cref="EnvironmentFieldSet"/> (fixed editor and day cycle keyframes).</summary>
    public partial class EnvironmentFieldTabs : UserControl
    {
        public EnvironmentFieldTabs()
        {
            InitializeComponent();
        }

        /// <summary>Selects a tab by header (diagnostics).</summary>
        public bool SelectTab(string header)
        {
            if (DataContext is not EnvironmentFieldSet set
                || set.Tabs.FirstOrDefault(tab => string.Equals(tab.Header, header, StringComparison.OrdinalIgnoreCase)) is not { } tab)
            {
                return false;
            }

            Tabs.SelectedItem = tab;
            return true;
        }
    }
}
