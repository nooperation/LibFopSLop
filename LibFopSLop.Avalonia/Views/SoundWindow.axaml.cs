using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    public partial class SoundWindow : Window
    {
        private readonly SoundWindowViewModel? _viewModel;

        public SoundWindow()
        {
            InitializeComponent();
        }

        public SoundWindow(MainViewModel owner, Guid itemId, string name, InventorySource source)
            : this()
        {
            _viewModel = new SoundWindowViewModel(owner, itemId, name, source);
            DataContext = _viewModel;
            Title = $"Sound — {name}";
            Opened += async (_, _) => await _viewModel.LoadAsync();
            Closed += (_, _) => _viewModel.Dispose();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
