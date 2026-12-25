using System.Collections.Specialized;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// One conversation in a window of its own, which stays when the main window is minimised. The conversation also stays in
    /// the main list. It closes with the conversation; a line not yet sent goes back to the main window's box.
    /// </summary>
    public partial class ChatWindow : Window
    {
        private readonly MainWindow? _main;
        private readonly MainViewModel? _viewModel;
        private readonly EmojiCompletionController? _emojiCompletion;
        private readonly GestureCompletionController? _gestureCompletion;
        private readonly MentionCompletionController? _mentionCompletion;
        private bool _sending;

        public ChatWindow()
        {
            InitializeComponent();
        }

        internal ChatWindow(MainWindow main, MainViewModel viewModel, ConversationViewModel conversation)
            : this()
        {
            _main = main;
            _viewModel = viewModel;
            Conversation = conversation;
            DataContext = conversation;
            Topmost = viewModel.Settings.ChatWindowsOnTop;
            OnTopButton.IsChecked = Topmost;
            ShowSolidity();
            Composer.FontSize = viewModel.ChatFontSize;
            Transcript.Attach(main, viewModel);
            Transcript.Conversation = conversation;
            Transcript.QuoteRequested += quote => MainWindow.PutQuote(Composer, quote);
            _emojiCompletion = new EmojiCompletionController(Composer, "chat-window");
            _emojiCompletion.Committed += MainWindow.OnEmojiCompleted;
            _gestureCompletion = new GestureCompletionController(
                Composer,
                "chat-window",
                () => viewModel.ActiveGesturesForCompletion,
                () => conversation.Kind == ConversationKind.Nearby && viewModel.Settings.ChatAutocompleteGestures);
            _gestureCompletion.Committed += MainWindow.OnGestureCompleted;
            _mentionCompletion = new MentionCompletionController(
                Composer,
                "chat-window",
                () => viewModel.MentionPeople(conversation),
                person => viewModel.PickMention(conversation, person));
            Composer.AddHandler(TextInputEvent, main.OnChatTextInput, RoutingStrategies.Bubble, handledEventsToo: true);
            Composer.TextChanged += (_, _) => viewModel.NoteTyping(conversation, Composer.Text ?? string.Empty);
            AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
            viewModel.Conversations.CollectionChanged += OnConversationsChanged;
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
            Activated += (_, _) =>
            {
                conversation.IsReadInOwnWindow = true;
                conversation.MarkRead();
                IdleClock.Touch();
                ShowSolidity();
            };
            Deactivated += (_, _) =>
            {
                conversation.IsReadInOwnWindow = false;
                ShowSolidity();
            };
            Opened += (_, _) => Composer.Focus();
            Closed += OnClosed;
        }

        public ConversationViewModel? Conversation { get; }

        /// <summary>Puts a line into an empty box.</summary>
        internal void TakeDraft(string draft)
        {
            if (string.IsNullOrEmpty(Composer.Text))
            {
                Composer.Text = draft;
                Composer.CaretIndex = draft.Length;
            }
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            if (_viewModel is not { } viewModel || Conversation is not { } conversation)
            {
                return;
            }

            viewModel.Conversations.CollectionChanged -= OnConversationsChanged;
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            conversation.IsReadInOwnWindow = false;
            viewModel.NoteTyping(conversation, string.Empty);
            if (Composer.Text is { Length: > 0 } unsent)
            {
                viewModel.ReturnDraft(conversation, unsent);
            }

            Transcript.Detach();
        }

        private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.ChatFontSize) && _viewModel is { } viewModel)
            {
                Composer.FontSize = viewModel.ChatFontSize;
            }
        }

        private void OnConversationsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            // Pinning takes a conversation out and puts it back, so look when that is over
            Dispatcher.UIThread.Post(() =>
            {
                if (_viewModel is { } viewModel && Conversation is { } conversation && viewModel.Conversations.Contains(conversation) == false)
                {
                    Close();
                }
            });
        }

        private void OnWindowKeyDown(object? sender, KeyEventArgs e)
        {
            if (_emojiCompletion?.HandleKey(e) == true || _gestureCompletion?.HandleKey(e) == true || _mentionCompletion?.HandleKey(e) == true)
            {
                e.Handled = true;
                return;
            }

            if (e.Key == Key.W && e.KeyModifiers == KeyModifiers.Control)
            {
                e.Handled = true;
                Close();
                return;
            }

            if (ReferenceEquals(e.Source, Composer) == false)
            {
                return;
            }

            if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control) == false)
            {
                e.Handled = true;
                _ = SendAsync();
            }
            else if (e.Key is Key.Up or Key.Down && e.KeyModifiers == KeyModifiers.Control && Conversation is { } conversation)
            {
                e.Handled = true;
                if ((e.Key == Key.Up ? conversation.SentLines.Older(Composer.Text ?? string.Empty) : conversation.SentLines.Newer()) is { } line)
                {
                    Composer.Text = line;
                    Composer.CaretIndex = line.Length;
                }
            }
        }

        private void OnSendClick(object? sender, RoutedEventArgs e) => _ = SendAsync();

        private async Task SendAsync()
        {
            if (_sending || _viewModel is not { } viewModel || Conversation is not { IsSilenced: false } conversation)
            {
                return;
            }

            _sending = true;
            try
            {
                var line = Composer.Text ?? string.Empty;
                // What is typed while the line is on its way stays
                if (await viewModel.SendLineAsync(conversation, line).ConfigureAwait(true) && Composer.Text == line)
                {
                    Composer.Text = string.Empty;
                }
            }
            finally
            {
                _sending = false;
                Composer.Focus();
            }
        }

        private void OnEmojiClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { } viewModel)
            {
                var picker = new EmojiPickerWindow(text => MainWindow.InsertAtCaret(Composer, text), viewModel.EmojiUsage, viewModel.SaveEmojiUsage);
                picker.Closed += (_, _) => Composer.Focus();
                picker.Show(this);
            }
        }

        private void OnTopChanged(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { } viewModel && OnTopButton.IsChecked is { } onTop && viewModel.Settings.ChatWindowsOnTop != onTop)
            {
                viewModel.Settings.ChatWindowsOnTop = onTop;
                viewModel.Settings.Save();
                _main?.ApplyChatWindowsOnTop(onTop);
            }
        }

        private void OnSolidityChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_viewModel is { } viewModel && SolidityBox.SelectedItem is ComboBoxItem { Tag: string tag }
                && int.Parse(tag, CultureInfo.InvariantCulture) is var solidity && viewModel.Settings.ChatWindowSolidity != solidity)
            {
                viewModel.Settings.ChatWindowSolidity = solidity;
                viewModel.Settings.Save();
                _main?.ApplyChatWindowSolidity();
            }
        }

        /// <summary>Lets the backgrounds fade while the window is not in use. The text never does.</summary>
        internal void ShowSolidity()
        {
            var solidity = _viewModel?.Settings.ChatWindowSolidity ?? 100;
            SolidityBox.SelectedItem = SolidityBox.Items.OfType<ComboBoxItem>()
                .MinBy(item => Math.Abs(int.Parse((string)item.Tag!, CultureInfo.InvariantCulture) - solidity));
            TransparencyLevelHint = solidity < 100 ? [WindowTransparencyLevel.Transparent] : [];
            // A computer that cannot show through would show black instead
            var canFade = solidity < 100 && IsActive == false && ActualTransparencyLevel == WindowTransparencyLevel.Transparent;
            WindowBackdrop.Opacity = canFade ? Math.Clamp(solidity / 100.0, 0.1, 1.0) : 1.0;
            // Two half see-through layers would show less than half
            TranscriptBackdrop.Opacity = canFade ? 0.0 : 1.0;
        }

        /// <summary>For the diagnostics.</summary>
        internal object DescribeLook() => new
        {
            isActive = IsActive,
            transparency = ActualTransparencyLevel.ToString(),
            backdrop = WindowBackdrop.Opacity,
            x = Position.X,
            y = Position.Y,
        };

        internal void SetOnTop(bool onTop)
        {
            Topmost = onTop;
            OnTopButton.IsChecked = onTop;
        }
    }
}
