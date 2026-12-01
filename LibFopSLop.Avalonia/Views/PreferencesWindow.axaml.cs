using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class PreferencesWindow : Window
    {
        private PreferencesViewModel? _viewModel;

        public PreferencesWindow()
        {
            InitializeComponent();
        }

        public PreferencesWindow(MainViewModel owner)
            : this()
        {
            _viewModel = new PreferencesViewModel(owner);
            DataContext = _viewModel;
        }

        private void OnSaveClick(object? sender, RoutedEventArgs e)
        {
            _viewModel?.Apply();
            Close(true);
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            Close(false);
        }
    }
}
