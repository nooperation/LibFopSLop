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

        /// <summary>The objects that wait behind this window are to have theirs as well.</summary>
        public event EventHandler? ShowAllRequested;

        /// <summary>This object and all that wait behind it get nothing.</summary>
        public event EventHandler? DenyAllRequested;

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
            Title = $"The object “{request.ObjectName}” asks for permissions";
            HeadingText.Text = Title;
            BlockOwnerButton.IsVisible = owner.CanBlockOwner(request);
            OwnNameText.IsVisible = ScriptPermissionText.BearsOwnName(request.ObjectName, request.OwnerName, owner.SelfName, owner.SelfUsername);
            OwnNameText.Text = $"It is called like you, but it belongs to {request.OwnerName}. Be careful.";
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

            SpokenQuestion.Explain(
                DenyButton,
                OwnNameText.IsVisible ? OwnNameText.Text : null,
                SenderText.Text,
                _checks.Count == 0 ? "It asks only for permissions this viewer does not support."
                    : $"It asks for: {string.Join(", ", _checks.Values.Select(AutomationProperties.GetName))}.");
            Interruption.BeginAt(this, DenyButton);
        }

        public void SetWaiting(int count)
        {
            WaitingPanel.IsVisible = count > 0;
            WaitingText.Text = count == 1 ? "1 more object asks for permissions." : $"{count} more objects ask for permissions.";
        }

        private void OnShowAllClick(object? sender, RoutedEventArgs e) => ShowAllRequested?.Invoke(this, EventArgs.Empty);

        private void OnDenyAllClick(object? sender, RoutedEventArgs e) => DenyAllRequested?.Invoke(this, EventArgs.Empty);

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

        private async void OnBlockOwnerClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _request is null || _completed)
            {
                return;
            }

            // The library closes this and the others of the same owner when it is done
            await _owner.BlockOwnerAsync(_request);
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
