using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Views
{
    public partial class ScriptDialogWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly ScriptDialogRequest? _request;
        private bool _completed;

        public ScriptDialogWindow()
        {
            InitializeComponent();
            Closing += OnClosing;
        }

        public ScriptDialogWindow(MainViewModel owner, ScriptDialogRequest request)
            : this()
        {
            _owner = owner;
            _request = request;
            Title = $"Script dialog from {request.ObjectName}";
            HeadingText.Text = $"“{request.ObjectName}” asks";
            SenderText.Text = $"Owned by {request.OwnerFirstName} {request.OwnerLastName}. Reply channel {request.Channel}.";
            ExpiryText.Text = $"This prompt expires at {request.ExpiresAt.ToLocalTime():h:mm tt}.";
            MessageText.Text = request.Message;

            var buttonIndex = 0;
            foreach (var label in request.Buttons)
            {
                if (label == SimMessages.ScriptTextBoxMarker)
                {
                    buttonIndex++;
                    continue;
                }

                var index = buttonIndex;
                var button = new Button
                {
                    Content = label,
                    Margin = new Thickness(0, 0, 8, 8),
                    MinWidth = 90,
                    Padding = new Thickness(12, 6),
                };
                AutomationProperties.SetName(button, $"Reply with {label}");
                button.Click += async (_, _) =>
                {
                    if (_completed || _owner is null)
                    {
                        return;
                    }

                    _completed = true;
                    Close();
                    await _owner.ReplyScriptDialogAsync(request, index);
                };
                ButtonsPanel.Children.Add(button);
                buttonIndex++;
            }

            TextAnswerPanel.IsVisible = request.IsTextBox;
            MessageText.Focus();
        }

        private async void OnSubmitClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _request is null)
            {
                return;
            }

            var text = TextAnswer.Text ?? string.Empty;
            if (Encoding.UTF8.GetByteCount(text) > 250)
            {
                ErrorText.Text = "The answer is longer than 250 bytes. Shorten it and try again.";
                ErrorText.IsVisible = true;
                return;
            }

            _completed = true;
            Close();
            await _owner.SubmitScriptDialogTextAsync(_request, text);
        }

        private async void OnMuteClick(object? sender, RoutedEventArgs e)
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            Close();
            if (_owner is not null && _request is not null)
            {
                await _owner.MuteScriptDialogAsync(_request);
            }
        }

        private async void OnIgnoreClick(object? sender, RoutedEventArgs e)
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            Close();
            if (_owner is not null && _request is not null)
            {
                await _owner.DismissScriptDialogAsync(_request);
            }
        }

        /// <summary>Closes the window because the library reported the prompt closed on the server.</summary>
        public void CloseBecauseClosedOnServer()
        {
            _completed = true;
            Close();
        }

        private void OnClosing(object? sender, WindowClosingEventArgs e)
        {
            if (_completed || _owner is null || _request is null)
            {
                return;
            }

            _completed = true;
            _ = _owner.DismissScriptDialogAsync(_request);
        }
    }
}
