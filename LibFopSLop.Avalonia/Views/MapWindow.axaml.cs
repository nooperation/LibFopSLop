using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class MapWindow : Window
    {
        private readonly MapViewModel? _viewModel;
        private readonly MainViewModel? _owner;

        public MapWindow()
        {
            InitializeComponent();
        }

        public MapWindow(MainViewModel owner, LandmarkTarget? landmark = null)
            : this()
        {
            _owner = owner;
            _viewModel = new MapViewModel(owner);
            DataContext = _viewModel;
            StartPlaces();
            Closed += (_, _) => _viewModel.Dispose();
            Opened += async (_, _) =>
            {
                SearchBox.Focus();
                if (landmark is not null)
                {
                    await _viewModel.FocusLandmarkAsync(landmark);
                }
                else if (_viewModel.RefreshCommand.CanExecute(null))
                {
                    _viewModel.RefreshCommand.Execute(null);
                }
            };
        }

        /// <summary>Focuses an already-open map on a landmark target.</summary>
        public Task FocusLandmarkAsync(LandmarkTarget target)
        {
            return _viewModel?.FocusLandmarkAsync(target) ?? Task.CompletedTask;
        }

        private void OnSearchKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || _viewModel is null)
            {
                return;
            }

            if (_viewModel.FindCommand.CanExecute(null) == true)
            {
                _viewModel.FindCommand.Execute(null);
                e.Handled = true;
            }
        }

        private void OnRegionClicked(object? sender, LibFopSLop.Avalonia.Models.MapRegionClickedEventArgs e)
        {
            _viewModel?.SelectMapPoint(e.RegionX, e.RegionY);
        }

        private void OnRegionDoubleTapped(object? sender, LibFopSLop.Avalonia.Models.MapRegionClickedEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            _viewModel.SelectMapPoint(e.RegionX, e.RegionY);
            if (_viewModel.TeleportCommand.CanExecute(null))
            {
                _viewModel.TeleportCommand.Execute(null);
            }
        }

        private void OnWorldMapSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            _viewModel?.SetViewportSize(e.NewSize.Width, e.NewSize.Height);
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
