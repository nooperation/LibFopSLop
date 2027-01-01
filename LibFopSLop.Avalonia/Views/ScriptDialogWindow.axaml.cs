using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Views
{
    public partial class ScriptDialogWindow : Window
    {
        private const int ButtonsInRow = 3;
        private const int LongestShown = 14;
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
            Title = request.ObjectName;
            var ownerName = string.Join(
                ' ',
                new[] { request.OwnerFirstName, request.OwnerLastName }.Where(part => string.IsNullOrWhiteSpace(part) == false));
            if (ownerName.Length == 0)
            {
                ownerName = "An object";
            }

            // The official script dialog draws the owner and object line above the script's message,
            // in near-black text directly on the blue dialog surface.
            // notifications.xml ScriptDialog: "[NAME]'s '<nolink>[TITLE]</nolink>'\n[MESSAGE]". Script text links are
            // trusted only from an object attached to our own avatar (LLToastPanel::isNotificationContentTrusted).
            LinkText.SetTrusted(MessageText, owner.IsOwnAttachment(request.ObjectId));
            LinkText.SetText(MessageText, $"{ownerName}'s '<nolink>{request.ObjectName}</nolink>'\n{request.Message}");
            AutomationProperties.SetHelpText(
                MessageText,
                $"Owned by {ownerName}. Reply channel {request.Channel}. This prompt expires at {request.ExpiresAt.ToLocalTime():h:mm tt}.");

            AddButtons(request);
            TextAnswerPanel.IsVisible = request.IsTextBox;
            SubmitButton.IsVisible = request.IsTextBox;
            MuteButton.IsVisible = request.IsTextBox == false;
            IgnoreButton.MinWidth = request.IsTextBox ? 70 : 52;
            Interruption.BeginAt(this, MessageText);
        }

        /// <summary>Three in a row and the first row at the bottom, as scripts expect it (lltoastnotifypanel.cpp:201).</summary>
        internal static IEnumerable<int[]> RowsFromTheTop(int buttons) => Enumerable.Range(0, buttons).Chunk(ButtonsInRow).Reverse();

        private void AddButtons(ScriptDialogRequest request)
        {
            var buttons = request.Buttons.Select(static (label, index) => (Label: label, Index: index))
                .Where(static button => button.Label != SimMessages.ScriptTextBoxMarker)
                .ToArray();
            foreach (var row in RowsFromTheTop(buttons.Length))
            {
                var panel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    // One or two have the middle to themselves
                    HorizontalAlignment = buttons.Length < ButtonsInRow ? HorizontalAlignment.Center : HorizontalAlignment.Left,
                };
                panel.Children.AddRange(row.Select(place => CreateButton(request, buttons[place].Label, buttons[place].Index)));
                ButtonsPanel.Children.Add(panel);
            }
        }

        private Button CreateButton(ScriptDialogRequest request, string label, int index)
        {
            var button = new Button
            {
                Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis },
                Width = 127,
                Height = 28,
                Padding = new Thickness(4, 0),
            }.InSize(13);
            if (label.Length > LongestShown)
            {
                ToolTip.SetTip(button, label);
            }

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
            return button;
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

        public Guid ObjectId => _request?.ObjectId ?? Guid.Empty;

        /// <summary>Closes the window without an answer: the object has sent a newer dialog.</summary>
        public void CloseBecauseReplaced()
        {
            _completed = true;
            Close();
            if (_owner is not null && _request is not null)
            {
                _ = _owner.DropScriptDialogAsync(_request);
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
