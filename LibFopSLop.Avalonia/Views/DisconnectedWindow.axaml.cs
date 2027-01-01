using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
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
            SpokenQuestion.Explain(KeepButton, reason);
            // It comes while something is typed: an Enter meant for the chat must not sign in or out
            Opened += (_, _) => KeepButton.Focus();
            viewModel.PropertyChanged += OnOwnerChanged;
            Closed += (_, _) => viewModel.PropertyChanged -= OnOwnerChanged;
        }

        /// <summary>Signing in another way answers the question as well.</summary>
        private void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.State) && _viewModel?.State == SessionState.Connecting)
            {
                _handled = true;
                Close();
            }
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
