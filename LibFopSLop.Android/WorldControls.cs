using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>What lies over the world while signed in: where one is, the last lines of chat, the stick and a few buttons.</summary>
internal sealed class WorldControls : Panel
{
    private readonly MainViewModel _viewModel;
    private readonly MoveStick _stick = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly Decorator _unread = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
    private readonly Button _chat;
    private readonly Button _down;
    private readonly Button _jump;
    private readonly Border _place;
    private readonly Button _stand;
    private DispatcherTimer? _takeOff;

    public WorldControls(MainViewModel viewModel, Action openMenu, Action openChat, Action leave)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        Margin = new Thickness(12);

        var place = PhoneStyle.Line(size: 14);
        place.Bind(TextBlock.TextProperty, new Binding(nameof(MainViewModel.RegionSummary)));
        var head = new DockPanel { VerticalAlignment = VerticalAlignment.Top, HorizontalSpacing = 8 };
        var menu = PhoneStyle.RoundButton(PhoneIcons.Menu, "Menu", openMenu);
        menu.HorizontalAlignment = HorizontalAlignment.Right;
        DockPanel.SetDock(menu, Dock.Right);
        head.Children.Add(menu);
        var back = PhoneStyle.RoundButton(PhoneIcons.Back, "Leave the 3D world", leave);
        DockPanel.SetDock(back, Dock.Left);
        head.Children.Add(back);
        _place = new Border
        {
            Background = PhoneStyle.OverWorld,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = place,
        };
        head.Children.Add(_place);
        Children.Add(head);

        var strips = new StatusStrips(viewModel) { Margin = new Thickness(0, 64, 0, 0) };
        Children.Add(strips);

        _stick.Pressed += viewModel.BeginMovementHold;
        _stick.Released += viewModel.EndMovementHold;
        Children.Add(_stick);

        _chat = PhoneStyle.RoundButton(PhoneIcons.Chat, "Chat", openChat);
        _stand = PhoneStyle.RoundButton(PhoneIcons.Stand, "Stand up", () => viewModel.StandCommand.Execute(null));
        _down = PhoneStyle.RoundButton(PhoneIcons.Down, "Down", held: isDown => Hold(MovementControls.Down, isDown));
        _jump = PhoneStyle.RoundButton(PhoneIcons.Up, "Jump, hold to fly", held: Jump);
        var buttons = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        var chat = new Panel();
        chat.Children.Add(_chat);
        chat.Children.Add(_unread);
        buttons.Children.Add(chat);
        buttons.Children.Add(_stand);
        buttons.Children.Add(_down);
        // Last, so that it stays under the finger that takes off with it
        buttons.Children.Add(_jump);
        Children.Add(buttons);

        Children.Add(new ItemsControl
        {
            ItemsSource = viewModel.WorldChatLines,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            MaxWidth = 420,
            Margin = new Thickness(0, 0, 90, 132),
            ItemTemplate = new FuncDataTemplate<WorldChatLine>(static (line, _) => ChatLine(line)),
        });
        Refresh();
        AttachedToVisualTree += (_, _) =>
        {
            viewModel.PropertyChanged += OnChanged;
            viewModel.Conversations.CollectionChanged += OnConversationsChanged;
            viewModel.Notifications.Changed += OnConversationsChanged;
            Refresh();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            viewModel.PropertyChanged -= OnChanged;
            viewModel.Conversations.CollectionChanged -= OnConversationsChanged;
            viewModel.Notifications.Changed -= OnConversationsChanged;
        };
    }

    /// <summary>Lets go of everything held, for when the app leaves the screen.</summary>
    public void LetGo()
    {
        _takeOff?.Stop();
        _stick.LetGo();
        _viewModel.ReleaseMovementHolds();
    }

    private static Control ChatLine(WorldChatLine? line)
    {
        if (line is null)
        {
            return new Panel();
        }

        var text = PhoneStyle.Text(line.ToString(), line.IsProblem ? PhoneStyle.Trouble : null, size: 14);
        text.MaxLines = 4;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        var border = new Border
        {
            Background = PhoneStyle.OverWorld,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 3),
            Margin = new Thickness(0, 2, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = text,
        };
        border.Bind(OpacityProperty, new Binding(nameof(WorldChatLine.Opacity)) { Source = line });
        return border;
    }

    private void Hold(MovementControls controls, bool isDown)
    {
        if (isDown)
        {
            _viewModel.BeginMovementHold(controls);
        }
        else
        {
            _viewModel.EndMovementHold(controls);
        }
    }

    /// <summary>Held for half a second it takes off, as the key does (llviewerinput.cpp:90-115).</summary>
    private void Jump(bool isDown)
    {
        _takeOff?.Stop();
        if (isDown == false)
        {
            _viewModel.EndJumpHold();
            return;
        }

        _viewModel.BeginJumpHold();
        _takeOff ??= new DispatcherTimer(TimeSpan.FromSeconds(0.5), DispatcherPriority.Input, (_, _) =>
        {
            _takeOff?.Stop();
            if (_viewModel is { IsConnected: true, IsFlying: false, JumpTakesOff: true } && _viewModel.FlyCommand.CanExecute(null))
            {
                _viewModel.FlyCommand.Execute(null);
            }
        });
        _takeOff.Start();
    }

    private void OnConversationsChanged(object? sender, EventArgs e) => Refresh();

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IsFlying) or nameof(MainViewModel.IsSeated) or nameof(MainViewModel.HasUnreadConversations) or nameof(MainViewModel.WindowTitle)
            or nameof(MainViewModel.IsReconnecting))
        {
            Refresh();
        }
    }

    /// <summary>How many requests were put aside; they are found in the list of chats.</summary>
    public int Waiting
    {
        get;
        set
        {
            field = value;
            Refresh();
        }
    }

    private void Refresh()
    {
        // Nobody walks while the connection comes back; the chat can be read
        var canMove = _viewModel.IsReconnecting == false;
        _place.IsVisible = canMove;
        _stick.IsVisible = canMove;
        _jump.IsVisible = canMove;
        _down.IsVisible = canMove && _viewModel.IsFlying;
        _stand.IsVisible = canMove && _viewModel.IsSeated;
        var unread = _viewModel.Conversations.Sum(static conversation => conversation.UnreadCount) + _viewModel.Notifications.UnreadNotices + Waiting;
        _unread.Child = unread > 0 ? ChatList.Badge(unread) : null;
        AutomationProperties.SetName(_chat, unread > 0 ? $"Chat, {unread} unread or waiting" : "Chat");
    }
}
