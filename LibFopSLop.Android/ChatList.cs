using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Phone;

/// <summary>All chats, nearby chat first and then the newest: with whom, the last line, and what is unread.</summary>
internal sealed class ChatList : Decorator
{
    private readonly MainViewModel _viewModel;
    private readonly CardStack _cards;
    private readonly ChatMenus _menus;
    private readonly Action<ConversationViewModel> _open;
    private readonly Action _openNotices;
    private readonly StackPanel _list = new();
    private readonly List<ConversationViewModel> _followed = [];
    private bool _isWaiting;
    // What the row of nearby chat says while nobody has said anything there
    private string _nearby = string.Empty;
    private ConversationViewModel? _shown;

    public ChatList(MainViewModel viewModel, CardStack cards, ChatMenus menus, Action? close, Action<ConversationViewModel> open, Action choosePerson, Action openNotices, Action search)
    {
        _viewModel = viewModel;
        _cards = cards;
        _menus = menus;
        _open = open;
        _openNotices = openNotices;
        var add = PhoneStyle.RoundButton(PhoneIcons.Plus, "New message", choosePerson);
        add.Background = PhoneStyle.Accent;
        add.HorizontalAlignment = HorizontalAlignment.Right;
        add.VerticalAlignment = VerticalAlignment.Bottom;
        add.Margin = new Thickness(16);
        // Room to scroll the last chat out from under the button
        _list.Margin = new Thickness(0, 0, 0, 88);
        var content = new Panel();
        content.Children.Add(new PageScroller { Content = _list });
        content.Children.Add(add);
        var title = PhoneStyle.Line("Chats", size: close is null ? 24 : 20, isBold: true);
        title.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetHeadingLevel(title, 1);
        var find = PhoneStyle.IconButton(PhoneIcons.Search, "Find a chat or a message", search);
        DockPanel.SetDock(find, Dock.Right);
        var head = new DockPanel();
        head.Children.Add(find);
        head.Children.Add(title);
        Child = PhoneStyle.PageOf(head, close, content);
        AttachedToVisualTree += (_, _) =>
        {
            viewModel.Conversations.CollectionChanged += OnListChanged;
            viewModel.NearbyAvatars.CollectionChanged += OnNearbyChanged;
            cards.AsideChanged += FillSoon;
            menus.QuietChanged += FillSoon;
            viewModel.ChatLinkLabelsChanged += OnNamesCame;
            viewModel.Notifications.Changed += OnNamesCame;
            Fill();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            viewModel.Conversations.CollectionChanged -= OnListChanged;
            viewModel.NearbyAvatars.CollectionChanged -= OnNearbyChanged;
            cards.AsideChanged -= FillSoon;
            menus.QuietChanged -= FillSoon;
            viewModel.ChatLinkLabelsChanged -= OnNamesCame;
            viewModel.Notifications.Changed -= OnNamesCame;
            Unfollow();
        };
    }

    /// <summary>The chat that is open next to the list.</summary>
    public ConversationViewModel? Shown
    {
        set
        {
            if (_shown != value)
            {
                _shown = value;
                if (_followed.Count > 0)
                {
                    Fill();
                }
            }
        }
    }

    private void OnListChanged(object? sender, NotifyCollectionChangedEventArgs e) => FillSoon();

    /// <summary>People come and go, and are put in another order, all the time in a busy place.</summary>
    private void OnNearbyChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_nearby.Length > 0 && _nearby != WhoIsNearby())
        {
            FillSoon();
        }
    }

    private string WhoIsNearby() => _viewModel.NearbyAvatars.Count(person => person.AgentId != _viewModel.SelfId) switch
    {
        0 => "Nobody else is near you",
        1 => "1 person near you",
        var count => $"{count} people near you",
    };

    private void OnChatChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ConversationViewModel.UnreadCount) or nameof(ConversationViewModel.Title) or nameof(ConversationViewModel.AvatarImage) or nameof(ConversationViewModel.IsPinned))
        {
            FillSoon();
        }
    }

    /// <summary>Once for all that changes together.</summary>
    private void FillSoon()
    {
        if (_isWaiting)
        {
            return;
        }

        _isWaiting = true;
        DispatcherTimer.RunOnce(() =>
        {
            _isWaiting = false;
            if (_followed.Count > 0)
            {
                Fill();
            }
        }, TimeSpan.FromMilliseconds(250));
    }

    private void Unfollow()
    {
        foreach (var chat in _followed)
        {
            chat.PropertyChanged -= OnChatChanged;
            chat.Messages.CollectionChanged -= OnListChanged;
        }

        _followed.Clear();
    }

    private void OnNamesCame(object? sender, EventArgs e) => FillSoon();

    private void Fill()
    {
        Unfollow();
        _nearby = string.Empty;
        _list.Children.Clear();
        if (_cards.Aside is { Count: > 0 } aside)
        {
            var title = aside.Count == 1 ? "1 request is waiting for you" : $"{aside.Count} requests are waiting for you";
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Bell, title, string.Join(", ", aside), _cards.ShowAside));
        }

        // Stands among the chats by the time of the newest one
        var notice = _viewModel.Notifications.GroupNotices.MaxBy(static entry => entry.ReceivedAt);
        var chats = _viewModel.Conversations
            .OrderByDescending(static chat => chat.Kind == ConversationKind.Nearby)
            .ThenByDescending(static chat => chat.IsPinned)
            .ThenByDescending(static chat => chat.Messages.Count > 0 ? chat.Messages[^1].Timestamp : DateTimeOffset.MinValue);
        foreach (var chat in chats)
        {
            if (notice is not null && chat.Kind != ConversationKind.Nearby && chat.IsPinned == false && (chat.Messages.Count == 0 || chat.Messages[^1].Timestamp < notice.ReceivedAt))
            {
                _list.Children.Add(RowOf(notice));
                notice = null;
            }

            _followed.Add(chat);
            chat.PropertyChanged += OnChatChanged;
            chat.Messages.CollectionChanged += OnListChanged;
            _list.Children.Add(RowOf(chat));
        }

        if (notice is not null)
        {
            _list.Children.Add(RowOf(notice));
        }
    }

    /// <summary>What the groups announced, as one row.</summary>
    private Button RowOf(NotificationHistoryEntry newest)
    {
        var unread = _viewModel.Notifications.UnreadNotices;
        var when = NoticePages.When(newest.ReceivedAt, _viewModel.Settings);
        var end = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var time = PhoneStyle.Text(when, PhoneStyle.Quiet, 12);
        time.HorizontalAlignment = HorizontalAlignment.Right;
        end.Children.Add(time);
        if (unread > 0)
        {
            var badge = Badge(unread);
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            end.Children.Add(badge);
        }

        var preview = $"{newest.GroupName}: {newest.Title}".ReplaceLineEndings(" ");
        var row = PhoneStyle.Row(null, "Notices", preview, _openNotices, end).OnOneLine();
        var picture = RoundPicture(PhoneIcons.Notice);
        DockPanel.SetDock(picture, Dock.Left);
        ((DockPanel)row.Content!).Children.Insert(0, picture);
        AutomationProperties.SetName(row, $"Notices{(unread > 0 ? $", {unread} not read" : string.Empty)}, {preview}, {when}");
        return row;
    }

    internal static Border RoundPicture(global::Avalonia.Media.Geometry icon) =>
        new() { Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Background = PhoneStyle.Raised, Child = PhoneIcons.Draw(icon) };

    private Button RowOf(ConversationViewModel chat)
    {
        var said = ChatPreview.Of(chat.Messages, _viewModel.SelfName, withNames: chat.Kind != ConversationKind.Direct, _viewModel.ChatLinkNames);
        if (chat.Kind == ConversationKind.Nearby && said?.Message.IsHistory == true)
        {
            // Said another day, and maybe in another place
            said = null;
        }

        // Only the viewer has written there so far: nearby that is no news, elsewhere it may be
        var last = said?.Message ?? (chat.Kind != ConversationKind.Nearby && chat.Messages.Count > 0 ? chat.Messages[^1] : null);
        var preview = said?.Text
            ?? (chat.Kind == ConversationKind.Nearby ? _nearby = WhoIsNearby()
            : last is null ? "No messages yet"
            : MessageParts.Text(last.MessageText, last.Links, _viewModel.ChatLinkNames).ReplaceLineEndings(" "));
        var end = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (last is not null)
        {
            var time = PhoneStyle.Text(When(last), PhoneStyle.Quiet, 12);
            time.HorizontalAlignment = HorizontalAlignment.Right;
            end.Children.Add(time);
        }

        if (chat.HasUnread)
        {
            var badge = Badge(chat.UnreadCount);
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            end.Children.Add(badge);
        }

        var isQuiet = _menus.IsQuiet(chat);
        if (isQuiet)
        {
            var moon = PhoneIcons.Draw(PhoneIcons.Quiet, 16);
            moon.HorizontalAlignment = HorizontalAlignment.Right;
            end.Children.Add(moon);
        }

        // The finger that held it still lifts, which is a tap for the button
        var wasHeld = false;
        var row = PhoneStyle.Row(null, chat.ShownTitle, preview, () =>
        {
            if (wasHeld == false)
            {
                _open(chat);
            }
        }, end).OnOneLine();
        row.PointerCaptureLost += (_, _) => wasHeld = false;
        if (chat == _shown)
        {
            row.Background = PhoneStyle.Card;
        }

        var content = (DockPanel)row.Content!;
        var picture = chat.Kind == ConversationKind.Nearby
            ? RoundPicture(PhoneIcons.People)
            : PersonMenu.Picture(chat.Initial, chat.InitialBrush, chat.AvatarImage);
        DockPanel.SetDock(picture, Dock.Left);
        content.Children.Insert(0, picture);
        AutomationProperties.SetName(row, $"{chat.ShownTitle}{(chat.HasUnread ? $", {chat.UnreadCount} unread" : string.Empty)}{(isQuiet ? ", quiet" : string.Empty)}, {preview}{(chat == _shown ? ", selected" : string.Empty)}");
        if (chat.Kind != ConversationKind.Nearby)
        {
            row.Holding += (_, e) =>
            {
                if (e.HoldingState == global::Avalonia.Input.HoldingState.Started)
                {
                    wasHeld = true;
                    MainActivity.Buzz();
                    _menus.Show(chat);
                }
            };
        }

        return row;
    }

    /// <summary>The time today, else the day.</summary>
    private string When(ChatMessage message)
    {
        var local = message.Timestamp.ToLocalTime();
        return local.Date == DateTime.Now.Date ? ChatMessage.FormatTimestamp(message.Timestamp, _viewModel.Settings) : local.ToString("d MMM");
    }

    public static Border Badge(int count)
    {
        var number = PhoneStyle.Text(count > 99 ? "99+" : count.ToString(), PhoneStyle.OnAccent, size: 12, isBold: true);
        number.HorizontalAlignment = HorizontalAlignment.Center;
        return new Border
        {
            Background = PhoneStyle.Badge,
            CornerRadius = new CornerRadius(10),
            MinWidth = 20,
            MinHeight = 20,
            Padding = new Thickness(5, 0),
            Child = number,
            IsHitTestVisible = false,
        };
    }
}
