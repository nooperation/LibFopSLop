using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The recent notices of all groups in one list.</summary>
    public partial class AllNoticesWindow : Window
    {
        private readonly AllNoticesViewModel? _notices;

        public AllNoticesWindow()
        {
            InitializeComponent();
        }

        public AllNoticesWindow(MainViewModel owner)
            : this()
        {
            _notices = new AllNoticesViewModel(owner);
            DataContext = _notices;
            // Each group that answers changes the line, which is too much to listen to
            _notices.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AllNoticesViewModel.Status) && _notices.IsReading == false)
                {
                    SayAside.Say(this, _notices.Status);
                }
            };
            Closed += (_, _) => _notices.Dispose();
            _ = _notices.ReadAsync();
        }

        private void OnReadClick(object? sender, RoutedEventArgs e) => _ = _notices?.ReadAsync();

        private void OnItemClick(object? sender, RoutedEventArgs e) => _notices?.ReceiveItem();

        private void OnGroupClick(object? sender, RoutedEventArgs e) => _notices?.OpenGroup();

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
