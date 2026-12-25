using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class DisconnectedWindow : Window
    {
        private readonly MainViewModel? _viewModel;
        private bool _handled;

        public DisconnectedWindow()
        {
            InitializeComponent();
            Closing += OnClosing;
        }

        public DisconnectedWindow(MainViewModel viewModel, string reason)
            : this()
        {
            _viewModel = viewModel;
            ReasonText.Text = reason;
            ReconnectButton.IsVisible = viewModel.CanReconnect;
            AutomaticBox.IsVisible = viewModel.CanReconnect;
            AutomaticBox.IsChecked = viewModel.ReconnectAutomatically;
        }

        private void OnAutomaticClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is not null)
            {
                _viewModel.ReconnectAutomatically = AutomaticBox.IsChecked == true;
            }
        }

        private void OnReconnectClick(object? sender, RoutedEventArgs e)
        {
            _handled = true;
            _viewModel?.KeepChatOpen();
            _ = _viewModel?.ReconnectAsync();
            Close();
        }

        private void OnKeepChatClick(object? sender, RoutedEventArgs e)
        {
            _handled = true;
            _viewModel?.KeepChatOpen();
            Close();
        }

        private void OnSignInClick(object? sender, RoutedEventArgs e)
        {
            _handled = true;
            _viewModel?.SignInAgain();
            Close();
        }

        private void OnClosing(object? sender, WindowClosingEventArgs e)
        {
            if (_handled == false)
            {
                _handled = true;
                _viewModel?.KeepChatOpen();
            }
        }
    }
}
