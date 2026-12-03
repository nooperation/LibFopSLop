using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class ObjectsWindow : Window
    {
        private readonly ObjectsViewModel? _viewModel;

        public ObjectsWindow()
        {
            InitializeComponent();
        }

        public ObjectsWindow(MainViewModel owner)
            : this()
        {
            _viewModel = new ObjectsViewModel(owner);
            DataContext = _viewModel;
            Closed += (_, _) => _viewModel.Dispose();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
