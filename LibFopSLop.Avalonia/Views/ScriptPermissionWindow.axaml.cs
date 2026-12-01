using Avalonia;
using Avalonia.Automation;
using Avalonia.Media;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    public partial class ScriptPermissionWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly ScriptPermissionRequest? _request;
        private readonly Dictionary<ScriptPermissions, CheckBox> _checks = [];
        private bool _completed;

        public ScriptPermissionWindow()
        {
            InitializeComponent();
            Closing += OnClosing;
        }

        public ScriptPermissionWindow(MainViewModel owner, ScriptPermissionRequest request)
            : this()
        {
            _owner = owner;
            _request = request;
            Title = $"Permissions requested by {request.ObjectName}";
            HeadingText.Text = $"“{request.ObjectName}” requests permissions";
            SenderText.Text = $"Owned by {request.OwnerName}. This prompt expires at {request.ExpiresAt.ToLocalTime():h:mm tt}.";

            foreach (var (permission, label, description) in ScriptPermissionText.Enumerate(
                         request.Requested & ScriptsClient.SupportedPermissions))
            {
                var checkBox = new CheckBox
                {
                    Content = new TextBlock
                    {
                        Text = $"{label}. {description}",
                        TextWrapping = TextWrapping.Wrap,
                    },
                    Margin = new Thickness(0, 2, 0, 2),
                };
                AutomationProperties.SetName(checkBox, label);
                AutomationProperties.SetHelpText(checkBox, description);
                _checks[permission] = checkBox;
                PermissionsPanel.Children.Add(checkBox);
            }

            if (_checks.Count == 0)
            {
                var note = new TextBlock
                {
                    Text = "This object requested only permissions that this viewer does not support. You can deny or mute it.",
                    TextWrapping = TextWrapping.Wrap,
                };
                PermissionsPanel.Children.Add(note);
            }

            Opened += (_, _) => DenyButton.Focus();
        }

        private async void OnAllowClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _request is null || _completed)
            {
                return;
            }

            var granted = ScriptPermissions.None;
            foreach (var (permission, checkBox) in _checks)
            {
                if (checkBox.IsChecked == true)
                {
                    granted |= permission;
                }
            }

            if (granted == ScriptPermissions.None)
            {
                ErrorText.Text = "Select at least one permission, or choose Deny.";
                ErrorText.IsVisible = true;
                return;
            }

            _completed = true;
            Close();
            await _owner.AnswerScriptPermissionsAsync(_request, granted);
        }

        private async void OnDenyClick(object? sender, RoutedEventArgs e)
        {
            await DenyAsync();
        }

        private async void OnMuteClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _request is null || _completed)
            {
                return;
            }

            _completed = true;
            Close();
            await _owner.MuteScriptPermissionAsync(_request);
        }

        private async Task DenyAsync()
        {
            if (_owner is null || _request is null || _completed)
            {
                return;
            }

            _completed = true;
            Close();
            await _owner.AnswerScriptPermissionsAsync(_request, ScriptPermissions.None);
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

            // Closing with the window button is an explicit denial, never a grant.
            _ = DenyAsync();
        }
    }
}
