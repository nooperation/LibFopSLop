using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>LLFloaterInventorySettings.</summary>
    public partial class InventorySettingsWindow : Window
    {
        public InventorySettingsWindow()
        {
            InitializeComponent();
        }

        public InventorySettingsWindow(InventorySettingsViewModel viewModel)
            : this()
        {
            ViewModel = viewModel;
            DataContext = viewModel;
        }

        public InventorySettingsViewModel? ViewModel { get; }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
