using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Phone;

/// <summary>Where the search of the chats leads to.</summary>
internal sealed record ChatSearchPages(Action<ConversationViewModel> OpenChat, Action<ConversationLogEntry> OpenEarlier, Action<SavedMessage> OpenMessage);

/// <summary>Finds chats by who they are with, closed ones too, and by what was said in them.</summary>
internal sealed class ChatSearchPanel : Decorator, IGoesBack
{
    private const int MostEarlier = 30;
    private const int MostChats = 5;
    // One letter is in every message
    private const int ShortestWords = 2;
    private static readonly TimeSpan s_typingPause = TimeSpan.FromMilliseconds(300);

    private readonly MainViewModel _viewModel;
    private readonly ChatSearchPages _pages;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 16) };
    private readonly TextBox _search = PhoneStyle.SearchBox("Find a chat or a message");
    private readonly PageScroller _scroller;
    private readonly DispatcherTimer _typing = new() { Interval = s_typingPause };
    private CancellationTokenSource? _finding;
    private (string Wanted, SavedMessageFinds? Finds, string Trouble) _found = (string.Empty, null, string.Empty);
    private bool _wasShown;

    public ChatSearchPanel(MainViewModel viewModel, Action close, ChatSearchPages pages)
    {
        _viewModel = viewModel;
        _pages = pages;
        _search.TextChanged += (_, _) =>
        {
            _typing.Stop();
            _finding?.Cancel();
            _scroller!.Offset = default;
            Fill();
            if (CanFindMessages && _found.Wanted != Wanted)
            {
                _typing.Start();
            }
        };
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                // Found while typing; takes the keyboard away from over it
                TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
            }
        };
        _typing.Tick += (_, _) => _ = FindAsync();
        _scroller = new PageScroller { Content = _list };
        Child = PhoneStyle.PageOf(_search, close, _scroller);
        AttachedToVisualTree += (_, _) =>
        {
            Fill();
            // Not when it is come back to from what was found
            if (_wasShown == false)
            {
                _wasShown = true;
                Dispatcher.UIThread.Post(() => _search.Focus(), DispatcherPriority.Background);
            }
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _typing.Stop();
            _finding?.Cancel();
        };
    }

    private string Wanted => TextFind.Wanted(_search.Text);

    private bool CanFindMessages => Wanted.Length >= ShortestWords;

    /// <summary>Back empties the search first.</summary>
    public bool GoBack()
    {
        if (string.IsNullOrEmpty(_search.Text))
        {
            return false;
        }

        _search.Text = string.Empty;
        return true;
    }

    private async Task FindAsync()
    {
        _typing.Stop();
        var wanted = Wanted;
        _finding?.Cancel();
        var finding = _finding = CancellationTokenSource.CreateLinkedTokenSource(_viewModel.SessionToken);
        try
        {
            var finds = await _viewModel.FindSavedMessagesAsync(wanted, finding.Token).ConfigureAwait(true);
            _found = (wanted, finds, string.Empty);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            _found = (wanted, null, ErrorText.Describe(exception));
        }

        if (wanted == Wanted)
        {
            Fill();
        }
    }

    private void Fill()
    {
        _list.Children.Clear();
        var wanted = Wanted;
        var earlier = _viewModel.ListEarlierChats();
        if (wanted.Length == 0)
        {
            if (earlier.Count == 0)
            {
                Say("Type a name, or a word that was said.");
                return;
            }

            _list.Children.Add(PhoneStyle.Heading("Earlier chats"));
            foreach (var entry in earlier.Take(MostEarlier))
            {
                _list.Children.Add(RowOf(entry));
            }

            return;
        }

        var chats = _viewModel.Conversations.Where(chat => TextFind.Has(chat.ShownTitle, wanted)).Select(RowOf)
            .Concat(earlier.Where(entry => TextFind.Has(entry.Name, wanted)).Select(RowOf))
            .Take(MostChats)
            .ToArray();
        if (chats.Length > 0)
        {
            _list.Children.Add(PhoneStyle.Heading("Chats"));
            _list.Children.AddRange(chats);
        }

        if (CanFindMessages == false)
        {
            return;
        }

        if (_found.Wanted != wanted)
        {
            Say("Looking through the messages…");
            return;
        }

        if (_found.Finds is not { } finds)
        {
            Say(_found.Trouble);
            return;
        }

        if (finds.Messages.Count > 0)
        {
            _list.Children.Add(PhoneStyle.Heading("Messages"));
            _list.Children.AddRange(finds.Messages.Select(message => RowOf(message, wanted)));
            if (finds.HasMore)
            {
                Say($"These are the newest {finds.Messages.Count}. Type more to find older ones.");
            }
        }
        else
        {
            Say(chats.Length > 0 ? "No message has that in it." : $"No chat and no message has \"{wanted}\" in it.");
        }

        if (_viewModel.Settings.LogChat == false)
        {
            Say("Chats are not being saved, so newer messages are not found.");
        }
    }

    private Button RowOf(ConversationViewModel chat)
    {
        var row = PhoneStyle.Row(null, chat.ShownTitle, string.Empty, () => _pages.OpenChat(chat));
        return WithPicture(row, chat.Kind == ConversationKind.Nearby ? ChatList.RoundPicture(PhoneIcons.People) : PersonMenu.Picture(chat.Initial, chat.InitialBrush, chat.AvatarImage));
    }

    private Button RowOf(ConversationLogEntry entry)
    {
        var row = PhoneStyle.Row(null, entry.Name, string.Empty, () => _pages.OpenEarlier(entry), When(entry.LocalTime));
        return WithPicture(row, PersonMenu.Picture(entry.Name.Length > 0 ? entry.Name[..1].ToUpperInvariant() : "?", PhoneStyle.Raised, null));
    }

    private Button RowOf(SavedMessage message, string wanted)
    {
        var (open, earlier) = _viewModel.FindSavedChat(message.Chat);
        var title = open?.ShownTitle ?? earlier?.Name ?? message.Chat;
        var words = TextFind.Around(SavedChatPanel.WordsOf(_viewModel, message), wanted);
        // In a chat with one person it is enough to tell the own lines
        var sender = message.Sender == _viewModel.SelfName ? "You: "
            : message.Sender.Length > 0 && open?.Kind != ConversationKind.Direct && earlier?.Type != ConversationLogType.Direct ? $"{message.Sender}: " : string.Empty;
        var time = new DateTimeOffset(message.Time);
        var row = PhoneStyle.Row(null, title, sender + words, () => _pages.OpenMessage(message), When(time));
        if (row.AboutOf() is { } about)
        {
            about.Text = null;
            about.Inlines = [new Run(sender)];
            foreach (var (piece, isFound) in TextFind.Split(words, wanted))
            {
                about.Inlines.Add(new Run(piece) { FontWeight = isFound ? FontWeight.Bold : FontWeight.Normal, Foreground = isFound ? PhoneStyle.Ink : PhoneStyle.Quiet });
            }
        }

        AutomationProperties.SetName(row, $"{title}, {sender}{words}, {TimeText(time)}");
        return row;
    }

    private TextBlock When(DateTimeOffset time) => PhoneStyle.Text(TimeText(time), PhoneStyle.Quiet, 12);

    /// <summary>The time today, else the day, with the year when it is another one.</summary>
    private string TimeText(DateTimeOffset time)
    {
        var local = time.ToLocalTime();
        var now = DateTime.Now;
        return local.Date == now.Date ? ChatMessage.FormatTimestamp(time, _viewModel.Settings) : local.ToString(local.Year == now.Year ? "d MMM" : "d MMM yyyy");
    }

    private static Button WithPicture(Button row, Control picture)
    {
        DockPanel.SetDock(picture, Dock.Left);
        ((DockPanel)row.Content!).Children.Insert(0, picture);
        row.MinHeight = 56;
        return row;
    }

    private void Say(string text)
    {
        var line = PhoneStyle.Text(text, PhoneStyle.Quiet);
        line.Margin = new Thickness(16, 8);
        _list.Children.Add(line);
    }
}
