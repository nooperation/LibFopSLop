using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// The official "REGION RESTARTING" floater: region name, a once-a-second countdown, opened without taking focus so
    /// the world keeps rendering (and shaking). It follows <see cref="MainViewModel.RegionRestart"/> and closes when the
    /// warning ends (region change or cancellation).
    /// </summary>
    public partial class RegionRestartWindow : Window
    {
        private readonly MainViewModel? _viewModel;
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
        private int _shownSeconds = -1;

        public RegionRestartWindow()
        {
            InitializeComponent();
        }

        public RegionRestartWindow(MainViewModel viewModel)
            : this()
        {
            _viewModel = viewModel;
            _timer.Tick += (_, _) => Refresh();
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
            Closed += (_, _) =>
            {
                _timer.Stop();
                viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            };
            Refresh();
            _timer.Start();
        }

        /// <summary>Re-reads the warning after a re-arm (updateTime).</summary>
        public void Refresh()
        {
            if (_viewModel?.RegionRestart is not { } warning)
            {
                Close();
                return;
            }

            RegionText.Text = $"The region you are in now ({warning.RegionName}) is about to restart. If you stay in this region you will be logged out.";
            LeavingText.IsVisible = _viewModel.WillLeaveBeforeRestart;
            StayButton.IsVisible = _viewModel.WillLeaveBeforeRestart;
            LeaveButton.IsEnabled = _viewModel.CanGoHomeNow;
            var seconds = warning.RemainingSeconds(DateTimeOffset.UtcNow);
            if (seconds != _shownSeconds)
            {
                _shownSeconds = seconds;
                SecondsText.Text = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(MainViewModel.RegionRestart) or nameof(MainViewModel.WillLeaveBeforeRestart))
            {
                Refresh();
            }
        }

        private void OnLeaveClick(object? sender, RoutedEventArgs e)
        {
            _ = _viewModel?.LeaveRestartingRegionAsync();
        }

        private void OnStayClick(object? sender, RoutedEventArgs e)
        {
            _viewModel?.StayThroughRestart();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
