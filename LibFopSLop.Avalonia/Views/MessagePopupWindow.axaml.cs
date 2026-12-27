using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views;

/// <summary>
/// The newest messages of one chat in the corner of the screen, with a box to answer. It never takes the keyboard by itself
/// and goes away after a while, but not under the pointer or with an answer begun.
/// </summary>
public partial class MessagePopupWindow : Window
{
    internal const int MaximumLines = 3;
    internal static readonly TimeSpan ShownFor = TimeSpan.FromSeconds(12);

    private readonly ObservableCollection<ChatMessage> _lines = [];
    private readonly DispatcherTimer _timer = new() { Interval = ShownFor };
    private readonly MainViewModel? _viewModel;
    private bool _sending;

    public MessagePopupWindow()
    {
        InitializeComponent();
        Lines.ItemsSource = _lines;
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        _timer.Tick += (_, _) => OnTimeIsUp();
        Closed += OnClosed;
    }

    internal MessagePopupWindow(MainViewModel viewModel, ConversationViewModel conversation)
        : this()
    {
        _viewModel = viewModel;
        Conversation = conversation;
        Title = $"Message: {conversation.ShownTitle}";
        ChatTitle.Text = conversation.ShownTitle;
        // An answer to nearby chat is heard by everybody around, which a small window makes easy to forget
        Reply.PlaceholderText = conversation.Kind == ConversationKind.Nearby ? "Say to everyone nearby" : "Reply";
        Reply.IsEnabled = conversation.CanType;
        SendButton.IsEnabled = conversation.CanType;
        Reply.TextChanged += (_, _) => viewModel.NoteTyping(conversation, Reply.Text ?? string.Empty);
    }

    internal ConversationViewModel? Conversation { get; }

    /// <summary>With one other person the title says who it is.</summary>
    public bool NamesSenders => Conversation?.Kind != ConversationKind.Direct;

    internal IReadOnlyList<ChatMessage> ShownLines => _lines;

    internal bool HasReply => string.IsNullOrEmpty(Reply.Text) == false;

    /// <summary>The user wants to see the chat itself.</summary>
    internal event EventHandler? OpenRequested;

    internal void Add(ChatMessage message)
    {
        _lines.Add(message);
        while (_lines.Count > MaximumLines)
        {
            _lines.RemoveAt(0);
        }

        _timer.Stop();
        _timer.Start();
    }

    private void OnTimeIsUp()
    {
        if (IsPointerOver == false && HasReply == false && Reply.IsKeyboardFocusWithin == false && _sending == false)
        {
            Close();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _timer.Stop();
        if (_viewModel is { } viewModel && Conversation is { } conversation)
        {
            viewModel.NoteTyping(conversation, string.Empty);
            if (HasReply)
            {
                viewModel.ReturnDraft(conversation, Reply.Text!);
            }
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && ReferenceEquals(e.Source, Reply))
        {
            e.Handled = true;
            _ = SendAsync();
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void OnOpenClick(object? sender, RoutedEventArgs e) => OpenRequested?.Invoke(this, EventArgs.Empty);

    private void OnSendClick(object? sender, RoutedEventArgs e) => _ = SendAsync();

    private async Task SendAsync()
    {
        if (_sending || HasReply == false || _viewModel is not { } viewModel || Conversation is not { IsSilenced: false } conversation)
        {
            return;
        }

        _sending = true;
        try
        {
            var line = Reply.Text!;
            if (await viewModel.SendLineAsync(conversation, line).ConfigureAwait(true) && Reply.Text == line)
            {
                Reply.Text = string.Empty;
                conversation.MarkRead();
                Close();
            }
        }
        finally
        {
            _sending = false;
        }
    }
}
