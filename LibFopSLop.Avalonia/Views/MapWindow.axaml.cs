using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class MapWindow : Window
    {
        private readonly MapViewModel? _viewModel;

        public MapWindow()
        {
            InitializeComponent();
        }

        public MapWindow(MainViewModel owner)
            : this()
        {
            _viewModel = new MapViewModel(owner);
            DataContext = _viewModel;
            Opened += (_, _) =>
            {
                if (_viewModel.RefreshCommand.CanExecute(null))
                {
                    _viewModel.RefreshCommand.Execute(null);
                }
            };
        }

        private void OnRegionClicked(object? sender, LibFopSLop.Avalonia.Models.MapRegionClickedEventArgs e)
        {
            _viewModel?.SelectMapPoint(e.RegionX, e.RegionY);
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
