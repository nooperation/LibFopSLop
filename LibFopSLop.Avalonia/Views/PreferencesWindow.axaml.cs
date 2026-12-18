using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class PreferencesWindow : Window
    {
        private PreferencesViewModel? _viewModel;
        private MainViewModel? _owner;

        public PreferencesWindow()
        {
            InitializeComponent();
        }

        public PreferencesWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            _viewModel = new PreferencesViewModel(owner);
            DataContext = _viewModel;
        }

        private void OnSaveClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is null || _viewModel.Apply() == true)
            {
                Close(true);
            }
        }

        private async void OnAutoReplaceLists(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _viewModel is null)
            {
                return;
            }

            // The lists window saves the enabled flag itself; carry this page's unsaved choice in and its result out.
            _owner.AutoReplaceEnabled = _viewModel.AutoReplace;
            await new AutoReplaceWindow(_owner).ShowDialog(this);
            _viewModel.AutoReplace = _owner.AutoReplaceEnabled;
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            Close(false);
        }
    }
}
