using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Phone;

internal enum HomeTab
{
    Chats,
    People,
    Places,
    World,
    You,
}

/// <summary>
/// Where the app starts: Second Life in text only, with a bar to change between chats, people, places and oneself. The 3D
/// world is opened from here like a page, and takes no memory before.
/// </summary>
internal sealed class HomeScreen : DockPanel
{
    private const double BarHeight = 72;
    public const double RailWidth = 84;

    private readonly MainViewModel _viewModel;
    private readonly Func<HomeTab, Control> _contentOf;
    private readonly Action _openWorld;
    private readonly Decorator _content = new();
    private readonly UniformGrid _bar = new();
    private readonly Border _barFrame;
    private readonly Dictionary<HomeTab, (Button Button, Border Mark, TextBlock Label)> _tabs = [];
    private readonly Decorator _unread = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
    private HomeTab? _shown;

    /// <summary>The tab that is shown, if any.</summary>
    public HomeTab? Shown => _shown;

    public HomeScreen(MainViewModel viewModel, VoiceBar voice, Func<HomeTab, Control> contentOf, Action openWorld)
    {
        _viewModel = viewModel;
        _contentOf = contentOf;
        _openWorld = openWorld;
        Background = PhoneStyle.Page;
        AddTab(HomeTab.Chats, PhoneIcons.Chat, "Chats");
        AddTab(HomeTab.People, PhoneIcons.People, "People");
        AddTab(HomeTab.Places, PhoneIcons.Place, "Places");
        AddTab(HomeTab.World, PhoneIcons.World, "3D world");
        AddTab(HomeTab.You, PhoneIcons.Person, "You");
        _barFrame = new Border { BorderBrush = PhoneStyle.Card, Child = _bar };
        Children.Add(_barFrame);
        var strips = new StatusStrips(viewModel, voice) { Margin = new Thickness(12, 0) };
        SetDock(strips, Dock.Top);
        Children.Add(strips);
        Children.Add(_content);
        PlaceBar(isWide: false);
        AttachedToVisualTree += (_, _) =>
        {
            viewModel.PropertyChanged += OnChanged;
            viewModel.Conversations.CollectionChanged += OnConversationsChanged;
            viewModel.Notifications.Changed += OnConversationsChanged;
            ShowUnread();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            viewModel.PropertyChanged -= OnChanged;
            viewModel.Conversations.CollectionChanged -= OnConversationsChanged;
            viewModel.Notifications.Changed -= OnConversationsChanged;
        };
    }

    /// <summary>Whether the screen has the room for the bar at the side.</summary>
    public bool IsWide
    {
        set => PlaceBar(value);
    }

    /// <summary>How many requests were put aside; they are found in the list of chats.</summary>
    public int Waiting
    {
        get;
        set
        {
            field = value;
            ShowUnread();
        }
    }

    /// <summary>Whoever types needs the room more than the bar.</summary>
    public bool IsTyping
    {
        set => _barFrame.IsVisible = value == false;
    }

    /// <summary>Back leads to the chats first, and from there out of the app.</summary>
    public bool GoBack()
    {
        if (_content.Child is IGoesBack page && page.GoBack())
        {
            return true;
        }

        if (_shown is null or HomeTab.Chats)
        {
            return false;
        }

        Show(HomeTab.Chats);
        return true;
    }

    /// <summary>Signed in: the chats, unless something is shown already.</summary>
    public void ShowFirst()
    {
        if (_shown is null)
        {
            Show(HomeTab.Chats);
        }
    }

    public void Show(HomeTab tab)
    {
        if (tab == HomeTab.World)
        {
            _openWorld();
            return;
        }

        if (_shown == tab)
        {
            return;
        }

        _shown = tab;
        _content.Child = _contentOf(tab);
        PhoneStyle.ForgetGone(_content);
        foreach (var (key, (button, mark, label)) in _tabs)
        {
            var isShown = key == tab;
            mark.Background = isShown ? PhoneStyle.Own : Brushes.Transparent;
            label.Foreground = isShown ? PhoneStyle.Ink : PhoneStyle.Quiet;
            label.FontWeight = isShown ? FontWeight.SemiBold : FontWeight.Normal;
            Announce(key, button);
        }
    }

    /// <summary>Signed out: the lists of the last account must not stay.</summary>
    public void Clear()
    {
        _shown = null;
        _content.Child = null;
        PhoneStyle.ForgetGone(_content);
    }

    private void AddTab(HomeTab tab, Geometry icon, string name)
    {
        var mark = new Border { Width = 60, Height = 32, CornerRadius = new CornerRadius(16), HorizontalAlignment = HorizontalAlignment.Center, Child = PhoneIcons.Draw(icon) };
        var picture = new Panel { HorizontalAlignment = HorizontalAlignment.Center };
        picture.Children.Add(mark);
        if (tab == HomeTab.Chats)
        {
            picture.Children.Add(_unread);
        }

        var label = PhoneStyle.Line(name, PhoneStyle.Quiet, 12);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        var content = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(picture);
        content.Children.Add(label);
        var button = new Button
        {
            Content = content,
            Background = Brushes.Transparent,
            BorderThickness = default,
            CornerRadius = default,
            Padding = default,
            Focusable = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        button.Click += (_, _) => Show(tab);
        _tabs[tab] = (button, mark, label);
        Announce(tab, button);
        _bar.Children.Add(button);
    }

    private void Announce(HomeTab tab, Button button)
    {
        var name = _tabs[tab].Label.Text;
        var unread = tab == HomeTab.Chats ? Unread() : 0;
        AutomationProperties.SetName(button, name + (unread > 0 ? $", {unread} unread" : string.Empty) + (tab == HomeTab.Chats && Waiting > 0 ? $", {Waiting} waiting" : string.Empty) + (_shown == tab ? ", selected" : string.Empty));
    }

    /// <summary>Below, where the thumb is; at the side when the phone lies on its side and height is scarce.</summary>
    private void PlaceBar(bool isWide)
    {
        SetDock(_barFrame, isWide ? Dock.Left : Dock.Bottom);
        _barFrame.BorderThickness = isWide ? new Thickness(0, 0, 1, 0) : new Thickness(0, 1, 0, 0);
        _barFrame.Height = isWide ? double.NaN : BarHeight;
        _barFrame.Width = isWide ? RailWidth : double.NaN;
        _bar.Columns = isWide ? 1 : _tabs.Count;
        _bar.Rows = isWide ? _tabs.Count : 1;
    }

    private int Unread() => _viewModel.Conversations.Sum(static conversation => conversation.UnreadCount) + _viewModel.Notifications.UnreadNotices;

    private void OnConversationsChanged(object? sender, EventArgs e) => ShowUnread();

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.HasUnreadConversations) or nameof(MainViewModel.WindowTitle))
        {
            ShowUnread();
        }
    }

    private void ShowUnread()
    {
        var unread = Unread() + Waiting;
        _unread.Child = unread > 0 ? ChatList.Badge(unread) : null;
        Announce(HomeTab.Chats, _tabs[HomeTab.Chats].Button);
    }
}
