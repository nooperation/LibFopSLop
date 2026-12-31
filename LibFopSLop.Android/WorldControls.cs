using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>
/// What lies over the world while signed in: where one is, the last lines of chat, the stick and a few buttons. The chat button
/// puts a line to write in over the world, so that what is said nearby is said without leaving it; the other chats are one
/// button further.
/// </summary>
internal sealed class WorldControls : Panel
{
    private static readonly Thickness s_linesOverStick = new(0, 0, 90, 132);
    private static readonly Thickness s_linesOverWriting = new(0, 0, 0, PhoneStyle.TouchHeight + 12);

    private readonly MainViewModel _viewModel;
    private readonly StackPanel _buttons;
    private readonly ItemsControl _lines;
    private readonly TextBox _say;
    private readonly DockPanel _writing;
    private readonly Button _chats;
    private readonly Decorator _unreadChats = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
    private readonly MoveStick _stick = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly Decorator _unread = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
    private readonly Button _chat;
    private readonly Button _down;
    private readonly PhoneVoice _voice;
    private readonly MicrophoneButton _microphone;
    private readonly Button _jump;
    private readonly Border _place;
    private readonly Button _stand;
    private DispatcherTimer? _takeOff;

    public WorldControls(MainViewModel viewModel, PhoneVoice voice, Action openVoice, Action openMenu, Action openChat, Action leave)
    {
        _viewModel = viewModel;
        _voice = voice;
        DataContext = viewModel;
        Margin = new Thickness(12);

        var place = PhoneStyle.Line(brush: PhoneStyle.Dark.Ink, size: 14);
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

        var strips = new StatusStrips(viewModel, new VoiceBar(voice, openVoice, isOverWorld: true)) { Margin = new Thickness(0, 64, 0, 0) };
        Children.Add(strips);

        _stick.Pressed += viewModel.BeginMovementHold;
        _stick.Released += viewModel.EndMovementHold;
        Children.Add(_stick);

        _chat = PhoneStyle.RoundButton(PhoneIcons.Chat, "Chat", () =>
        {
            if (viewModel.IsConnected)
            {
                Write();
            }
            else
            {
                // Nothing can be said while the connection is away, but the chats can be read
                openChat();
            }
        });
        _stand = PhoneStyle.RoundButton(PhoneIcons.Stand, "Stand up", () => viewModel.StandCommand.Execute(null));
        _down = PhoneStyle.RoundButton(PhoneIcons.Down, "Down", held: isDown => Hold(MovementControls.Down, isDown));
        _jump = PhoneStyle.RoundButton(PhoneIcons.Up, "Jump, hold to fly", held: Jump);
        var buttons = _buttons = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        _microphone = new MicrophoneButton(voice, PhoneStyle.WorldButton, PhoneStyle.OverWorld, PhoneStyle.Dark.Ink);
        buttons.Children.Add(_microphone);
        var chat = new Panel();
        chat.Children.Add(_chat);
        chat.Children.Add(_unread);
        buttons.Children.Add(chat);
        buttons.Children.Add(_stand);
        buttons.Children.Add(_down);
        // Last, so that it stays under the finger that takes off with it
        buttons.Children.Add(_jump);
        Children.Add(buttons);

        _lines = new ItemsControl
        {
            ItemsSource = viewModel.WorldChatLines,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            MaxWidth = 420,
            Margin = s_linesOverStick,
            ItemTemplate = new FuncDataTemplate<WorldChatLine>(static (line, _) => ChatLine(line)),
        };
        Children.Add(_lines);

        _say = PhoneStyle.Box("Say to everyone nearby");
        _say.CornerRadius = new CornerRadius(PhoneStyle.TouchHeight / 2);
        _say.Padding = new Thickness(16, 8);
        _say.MaxHeight = 110;
        _say.TextWrapping = TextWrapping.Wrap;
        TextInputOptions.SetReturnKeyType(_say, TextInputReturnKeyType.Send);
        TextInputOptions.SetAutoCapitalization(_say, true);
        _say.Bind(TextBox.TextProperty, new Binding(nameof(MainViewModel.WorldChatText)) { Mode = BindingMode.TwoWay });
        _say.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Say();
            }
        };
        var send = PhoneStyle.IconButton(PhoneIcons.Send, "Send", Say, PhoneStyle.OnAccent);
        send.Classes.Add("accent");
        send.ClearValue(BackgroundProperty);
        send.VerticalAlignment = VerticalAlignment.Bottom;
        // Tapping it must not take the keyboard away
        send.Focusable = false;
        send.Bind(IsEnabledProperty, new Binding(nameof(MainViewModel.CanSendWorldChat)));
        _chats = PhoneStyle.IconButton(PhoneIcons.Chat, "All chats", () =>
        {
            StopWriting();
            openChat();
        }, PhoneStyle.Dark.Ink);
        _chats.Background = PhoneStyle.OverWorld;
        _chats.Focusable = false;
        var chats = new Panel { VerticalAlignment = VerticalAlignment.Bottom };
        chats.Children.Add(_chats);
        chats.Children.Add(_unreadChats);
        _writing = new DockPanel { VerticalAlignment = VerticalAlignment.Bottom, HorizontalSpacing = 8, IsVisible = false };
        DockPanel.SetDock(chats, Dock.Left);
        DockPanel.SetDock(send, Dock.Right);
        _writing.Children.Add(chats);
        _writing.Children.Add(send);
        // The box lets what is behind it shine through, which on a page is the page
        _writing.Children.Add(new Border { Background = PhoneStyle.Dark.Page, CornerRadius = _say.CornerRadius, VerticalAlignment = VerticalAlignment.Bottom, Child = _say });
        Children.Add(_writing);
        Refresh();
        AttachedToVisualTree += (_, _) =>
        {
            viewModel.PropertyChanged += OnChanged;
            voice.Changed += ShowMicrophone;
            viewModel.Conversations.CollectionChanged += OnConversationsChanged;
            viewModel.Notifications.Changed += OnConversationsChanged;
            Refresh();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            viewModel.PropertyChanged -= OnChanged;
            voice.Changed -= ShowMicrophone;
            viewModel.Conversations.CollectionChanged -= OnConversationsChanged;
            viewModel.Notifications.Changed -= OnConversationsChanged;
        };
    }

    /// <summary>The line to say something nearby with is open, in place of the stick and the buttons.</summary>
    public bool IsWriting => _writing.IsVisible;

    /// <summary>Opens the line to say something nearby with, and the keyboard.</summary>
    public void Write()
    {
        if (_viewModel.IsConnected == false)
        {
            return;
        }

        LetGo();
        _viewModel.WorldChatOpen = true;
        _writing.IsVisible = true;
        Refresh();
        Dispatcher.UIThread.Post(() => _say.Focus(), DispatcherPriority.Loaded);
    }

    /// <summary>Gives the world its stick back. What was written stays for the next time.</summary>
    public void StopWriting()
    {
        if (IsWriting == false)
        {
            return;
        }

        _writing.IsVisible = false;
        _viewModel.WorldChatOpen = false;
        Refresh();
        // The keyboard goes with the focus
        TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
    }

    private async void Say()
    {
        if (_viewModel.CanSendWorldChat == false)
        {
            return;
        }

        try
        {
            await _viewModel.SendWorldChatAsync();
        }
        finally
        {
            // The desktop folds its bar away with every line. Here that would take the keyboard along, in the middle of a talk.
            if (IsWriting)
            {
                _viewModel.WorldChatOpen = true;
            }
        }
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

        var text = PhoneStyle.Text(line.ToString(), line.IsProblem ? PhoneStyle.Dark.Trouble : PhoneStyle.Dark.Ink, size: 14);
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

    /// <summary>Only where talking is possible: much of the land has no voice.</summary>
    private void ShowMicrophone() => _microphone.IsVisible = _voice.IsConnected || _voice.IsInCall || _voice.IsMicrophoneOn;

    private void Refresh()
    {
        ShowMicrophone();
        // Nobody walks while the connection comes back; the chat can be read
        var canMove = _viewModel.IsReconnecting == false;
        var isWriting = IsWriting;
        _place.IsVisible = canMove;
        _stick.IsVisible = canMove && isWriting == false;
        _buttons.IsVisible = isWriting == false;
        _jump.IsVisible = canMove;
        _down.IsVisible = canMove && _viewModel.IsFlying;
        _stand.IsVisible = canMove && _viewModel.IsSeated;
        _lines.Margin = isWriting ? s_linesOverWriting : s_linesOverStick;
        // Nearby chat is read right here; what waits elsewhere is behind the button
        var unread = _viewModel.Conversations.Sum(static conversation => conversation.UnreadCount) + _viewModel.Notifications.UnreadNotices + Waiting;
        _unread.Child = unread > 0 && isWriting == false ? ChatList.Badge(unread) : null;
        _unreadChats.Child = unread > 0 && isWriting ? ChatList.Badge(unread) : null;
        AutomationProperties.SetName(_chat, unread > 0 ? $"Chat, {unread} unread or waiting" : "Chat");
        AutomationProperties.SetName(_chats, unread > 0 ? $"All chats, {unread} unread or waiting" : "All chats");
    }
}
