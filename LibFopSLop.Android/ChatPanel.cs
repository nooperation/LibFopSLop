using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>One chat: what was said, and the line to write in.</summary>
internal sealed class ChatPanel : Decorator, IGoesBack
{
    private readonly MainViewModel _viewModel;
    private readonly CardStack _cards;
    private readonly ChatMenus _menus;
    private readonly Action _close;
    private static readonly TimeSpan s_together = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan s_shownFound = TimeSpan.FromSeconds(1.5);

    /// <summary>Of 100 messages each, for one tap.</summary>
    private const int MostPagesAtOnce = 5;

    private readonly PageList _lines;
    private readonly TextBox _input;
    private readonly Button _add;
    private readonly Button _newest;
    private readonly Button _older;
    private readonly Decorator _title = new();
    private readonly PersonPages _pages;
    private readonly PlacePages _places;
    private readonly ItemPages _items;
    private ConversationViewModel? _shown;
    private bool _isAtEnd = true;
    private bool _hasVoiceButton;
    private readonly TextBox _find = PhoneStyle.SearchBox("Find in this chat");
    private readonly Control _writing;
    private readonly DockPanel _findFoot = new() { HorizontalSpacing = 8, Margin = new Thickness(16, 8), MinHeight = PhoneStyle.TouchHeight, IsVisible = false };
    private readonly TextBlock _foundCount = PhoneStyle.Text(size: 14);
    private readonly Button _further;
    private bool _isFinding;
    private bool _isLookingFurther;

    /// <summary>What is looked for; empty while the whole chat is shown.</summary>
    private string _wanted = string.Empty;
    private IReadOnlyList<ChatMessage> _found = [];

    /// <summary>The chat to select again when the page that covers this one is closed: what is typed goes to the selected one.</summary>
    public ConversationViewModel? Covered { get; set; }
    private bool _isScrolling;
    private bool _isPlacing;

    public ChatPanel(MainViewModel viewModel, CardStack cards, ChatMenus menus, Action close, PersonPages pages, PlacePages places, ItemPages items)
    {
        _viewModel = viewModel;
        _cards = cards;
        _menus = menus;
        _close = close;
        _pages = pages;
        _places = places;
        _items = items;
        DataContext = viewModel;
        _lines = new PageList { Background = Brushes.Transparent, SelectionMode = SelectionMode.Single };
        AutomationProperties.SetName(_lines, "Messages");
        ScrollViewer.SetHorizontalScrollBarVisibility(_lines, ScrollBarVisibility.Disabled);
        _lines.ItemTemplate = new FuncDataTemplate<ChatMessage>((message, _) => Line(message));
        _lines.Styles.Add(new Style(static selector => selector.OfType<ListBoxItem>())
        {
            Setters = { new Setter(TemplatedControl.PaddingProperty, new Thickness(12, 1)), new Setter(MinHeightProperty, 0d), new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch) },
        });
        _lines.SelectionChanged += (_, _) =>
        {
            if (_lines.SelectedItem is ChatMessage message)
            {
                _lines.SelectedItem = null;
                if (_wanted.Length > 0)
                {
                    StopFinding(message);
                }
                else
                {
                    ShowMessage(message);
                }
            }
        };

        _lines.AddHandler(ScrollViewer.ScrollChangedEvent, OnScrolled);
        // Turned, or the keyboard came: lines break elsewhere, and what was at the end is not any more
        _lines.SizeChanged += (_, _) =>
        {
            if (_isAtEnd)
            {
                ScrollToEnd();
            }
        };

        _newest = PhoneStyle.RoundButton(PhoneIcons.Down, "Newest messages", ScrollToEnd);
        _newest.Width = _newest.Height = PhoneStyle.TouchHeight;
        _newest.Background = PhoneStyle.Raised;
        _newest.HorizontalAlignment = HorizontalAlignment.Right;
        _newest.VerticalAlignment = VerticalAlignment.Bottom;
        _newest.Margin = new Thickness(12);
        _newest.IsVisible = false;
        _older = PhoneStyle.Button("Earlier messages", () => _ = LoadOlderAsync());
        _older.HorizontalAlignment = HorizontalAlignment.Center;
        _older.VerticalAlignment = VerticalAlignment.Top;
        _older.Margin = new Thickness(8);
        _older.Background = PhoneStyle.Raised;
        _older.IsVisible = false;
        var empty = PhoneStyle.Text(brush: PhoneStyle.Quiet);
        empty.Margin = new Thickness(32);
        empty.TextAlignment = TextAlignment.Center;
        empty.IsHitTestVisible = false;
        empty.Bind(TextBlock.TextProperty, new Binding($"{nameof(MainViewModel.SelectedConversation)}.{nameof(ConversationViewModel.EmptyState)}"));
        empty.Bind(IsVisibleProperty, new Binding($"{nameof(MainViewModel.SelectedConversation)}.{nameof(ConversationViewModel.IsEmpty)}") { FallbackValue = false });

        var typing = PhoneStyle.Text(brush: PhoneStyle.Quiet, size: 13);
        typing.Margin = new Thickness(12, 0);
        typing.Bind(TextBlock.TextProperty, new Binding($"{nameof(MainViewModel.SelectedConversation)}.{nameof(ConversationViewModel.TypingText)}"));
        typing.Bind(IsVisibleProperty, new Binding($"{nameof(MainViewModel.SelectedConversation)}.{nameof(ConversationViewModel.HasTyping)}") { FallbackValue = false });

        var input = PhoneStyle.Box("Message");
        input.MaxHeight = 130;
        input.TextWrapping = TextWrapping.Wrap;
        input.CornerRadius = new CornerRadius(PhoneStyle.TouchHeight / 2);
        input.Padding = new Thickness(16, 8);
        _input = input;
        TextInputOptionsFor(input);
        input.Bind(TextBox.TextProperty, new Binding(nameof(MainViewModel.InputText)) { Mode = BindingMode.TwoWay });
        input.Bind(IsEnabledProperty, new Binding($"{nameof(MainViewModel.SelectedConversation)}.{nameof(ConversationViewModel.CanType)}") { FallbackValue = true });
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Send();
            }
        };
        var send = PhoneStyle.IconButton(PhoneIcons.Send, "Send", static () => { }, PhoneStyle.OnAccent);
        send.Classes.Add("accent");
        send.ClearValue(TemplatedControl.BackgroundProperty);
        send.VerticalAlignment = VerticalAlignment.Bottom;
        send.Command = viewModel.SendCommand;
        // Tapping it must not take the keyboard away
        send.Focusable = false;
        var writing = new DockPanel { Margin = new Thickness(8), HorizontalSpacing = 8 };
        DockPanel.SetDock(send, Dock.Right);
        _add = PhoneStyle.IconButton(PhoneIcons.Plus, "Share", ShowShare, PhoneStyle.Quiet);
        _add.VerticalAlignment = VerticalAlignment.Bottom;
        _add.Focusable = false;
        DockPanel.SetDock(_add, Dock.Left);
        writing.Children.Add(send);
        writing.Children.Add(_add);
        writing.Children.Add(input);

        var content = new DockPanel();
        var foot = new StackPanel();
        foot.Children.Add(typing);
        foot.Children.Add(writing);
        _writing = foot;
        _further = PhoneStyle.Button("Look further back", () => _ = LookFurtherAsync());
        // The keyboard stays as it is
        _further.Focusable = false;
        DockPanel.SetDock(_further, Dock.Right);
        _foundCount.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(_foundCount, AutomationLiveSetting.Polite);
        _findFoot.Children.Add(_further);
        _findFoot.Children.Add(_foundCount);
        _find.TextChanged += (_, _) => Find();
        _find.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                // Found already; takes the keyboard away from over the lines
                TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
            }
        };
        DockPanel.SetDock(foot, Dock.Bottom);
        DockPanel.SetDock(_findFoot, Dock.Bottom);
        content.Children.Add(foot);
        content.Children.Add(_findFoot);
        var middle = new Panel();
        middle.Children.Add(_lines);
        middle.Children.Add(empty);
        middle.Children.Add(_older);
        middle.Children.Add(_newest);
        content.Children.Add(middle);
        Child = PhoneStyle.PageOf(_title, () =>
        {
            if (GoBack() == false)
            {
                close();
            }
        }, content);

        AttachedToVisualTree += (_, _) =>
        {
            viewModel.PropertyChanged += OnChanged;
            menus.QuietChanged += ShowTitle;
            pages.Voice.Changed += OnVoiceChanged;
            viewModel.ChatLinkLabelsChanged += OnLinkLabelsChanged;
            Follow(viewModel.SelectedConversation);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            viewModel.PropertyChanged -= OnChanged;
            menus.QuietChanged -= ShowTitle;
            pages.Voice.Changed -= OnVoiceChanged;
            viewModel.ChatLinkLabelsChanged -= OnLinkLabelsChanged;
            Follow(null);
        };
    }

    public bool GoBack()
    {
        if (_isFinding == false)
        {
            return false;
        }

        StopFinding(null);
        return true;
    }

    private void StartFinding()
    {
        _isFinding = true;
        _find.Text = string.Empty;
        _title.Child = _find;
        _writing.IsVisible = false;
        ShowOlder();
        // After the sheet it was chosen from is gone
        Dispatcher.UIThread.Post(() => _find.Focus(), DispatcherPriority.Background);
    }

    /// <param name="message">What to show in the whole chat; the newest when null.</param>
    private void StopFinding(ChatMessage? message)
    {
        _isFinding = false;
        _find.Text = string.Empty;
        // At once, and not when the box tells of its change
        Find();
        _writing.IsVisible = true;
        ShowTitle();
        ShowOlder();
        if (message is not null)
        {
            ShowIn(message);
        }
    }

    private void Find()
    {
        var wanted = TextFind.Wanted(_isFinding ? _find.Text : null);
        if (wanted == _wanted)
        {
            return;
        }

        _wanted = wanted;
        _found = [];
        if (wanted.Length == 0)
        {
            _findFoot.IsVisible = false;
            _lines.ItemsSource = _shown?.DisplayMessages;
        }
        else
        {
            ShowFound(isNew: true);
        }

        ScrollToEnd();
    }

    private void ShowFound(bool isNew = false)
    {
        if (_shown is not { } chat)
        {
            return;
        }

        IReadOnlyList<ChatMessage> found = [.. chat.DisplayMessages.Where(message => TextFind.Has(ShownText(message), _wanted) || TextFind.Has(message.Translation, _wanted))];
        if (isNew || found.SequenceEqual(_found) == false)
        {
            _found = found;
            _lines.ItemsSource = found;
        }

        var since = chat.DisplayMessages.Count == 0 ? string.Empty : DayOf(chat.DisplayMessages[0].Timestamp) switch
        {
            "Today" => " today",
            "Yesterday" => " since yesterday",
            var day => $" since {day}",
        };
        _foundCount.Text = $"{(found.Count == 0 ? "Nothing" : found.Count == 1 ? "1 message" : $"{found.Count:N0} messages")} found{since}";
        _further.IsVisible = chat.HasOlder;
        _further.IsEnabled = _isLookingFurther == false;
        _further.Content = _isLookingFurther ? "Looking…" : "Look further back";
        _findFoot.IsVisible = true;
    }

    /// <summary>Reads on until something is found, but not for ever.</summary>
    private async Task LookFurtherAsync()
    {
        if (_isLookingFurther || _shown is not { } chat)
        {
            return;
        }

        var wanted = _wanted;
        var before = _found.Count;
        _isLookingFurther = true;
        ShowFound();
        try
        {
            for (var page = 0; page < MostPagesAtOnce && chat.HasOlder && IsSame() && _found.Count <= before; page++)
            {
                if (await _viewModel.LoadOlderMessagesAsync(chat).ConfigureAwait(true) == 0)
                {
                    break;
                }

                if (IsSame())
                {
                    ShowFound();
                }
            }
        }
        finally
        {
            _isLookingFurther = false;
        }

        if (_wanted.Length > 0)
        {
            ShowFound();
        }

        if (IsSame() && _found.Count - before is > 0 and var added)
        {
            // The newest of those that came; the others stand above it
            _isAtEnd = false;
            Dispatcher.UIThread.Post(() => _lines.ScrollIntoView(added - 1), DispatcherPriority.Background);
        }

        bool IsSame() => ReferenceEquals(chat, _shown) && wanted == _wanted;
    }

    /// <summary>Shows a line among the others, and for a moment which one it is.</summary>
    private void ShowIn(ChatMessage message)
    {
        _isAtEnd = false;
        _isPlacing = true;
        // The list is measured first, then the line has its place, then it can be moved from the edge
        Dispatcher.UIThread.Post(() =>
        {
            _lines.ScrollIntoView(message);
            Dispatcher.UIThread.Post(() =>
            {
                _isPlacing = false;
                if (_lines.ContainerFromItem(message) is not ContentControl line || _lines.Scroll is not { } scroll)
                {
                    return;
                }

                if (line.TranslatePoint(default, _lines)?.Y is { } top)
                {
                    scroll.Offset = scroll.Offset.WithY(Math.Max(0, scroll.Offset.Y + top - scroll.Viewport.Height / 3));
                }

                line.Background = PhoneStyle.Raised;
                DispatcherTimer.RunOnce(() => line.ClearValue(TemplatedControl.BackgroundProperty), s_shownFound);
            }, DispatcherPriority.Background);
        }, DispatcherPriority.Background);
    }

    /// <summary>The words of a line as they stand on the screen, without who said them.</summary>
    private string ShownText(ChatMessage message)
    {
        if (message.IsHistory && message.SenderLabel.Length == 0 && Logged(message) is { } words)
        {
            return MessageParts.Text(words.Text, LinksOf(message, words), _viewModel.ChatLinkNames);
        }

        return MessageParts.Text(message.MessageText, message.Links, _viewModel.ChatLinkNames);
    }

    private static IEnumerable<SlUrlMatch> LinksOf(ChatMessage message, LoggedChatLine words)
    {
        var start = words.TextStart(message.Text);
        return message.Links.Select(link => link with { Start = link.Start - start });
    }

    /// <summary>What can be given besides words. A place only comes into the box: it is sent when the user sends it.</summary>
    private void ShowShare()
    {
        if (_shown is not { } chat)
        {
            return;
        }

        var choices = new List<CardChoice>();
        if (_viewModel.PlaceHere is { } here)
        {
            choices.Add(new CardChoice($"Where you are: {here.Text}", () => Put(here.Url)) { Icon = PhoneIcons.Here });
        }

        if (chat.Kind == ConversationKind.Direct)
        {
            choices.Add(new CardChoice("Something from your things", () => _pages.Give(chat.TargetId, chat.Title)) { Icon = PhoneIcons.Gift });
        }

        _cards.Show(new PhoneCard(nameof(ShowShare), "Share", choices.Count == 0 ? "Where you are is not known, or hidden by a restriction." : string.Empty, choices) { IsMenu = true });
    }

    private void Put(string words)
    {
        var before = _viewModel.InputText;
        var gap = before.Length == 0 || char.IsWhiteSpace(before[^1]) ? string.Empty : " ";
        // What is typed next must not become a part of the address
        _viewModel.InputText = $"{before}{gap}{words} ";
        _input.Focus();
        _input.CaretIndex = _input.Text?.Length ?? 0;
    }

    private static void TextInputOptionsFor(TextBox box)
    {
        global::Avalonia.Input.TextInput.TextInputOptions.SetReturnKeyType(box, global::Avalonia.Input.TextInput.TextInputReturnKeyType.Send);
        global::Avalonia.Input.TextInput.TextInputOptions.SetAutoCapitalization(box, true);
    }

    /// <summary>
    /// A line in a bubble, the own ones on the right. Lines that follow each other from the same person stand together under
    /// one name; what the viewer says itself has no bubble. What was said nearby before signing in comes from the log as
    /// written lines, and is shown the same way where it can be told who said it (<see cref="LoggedChatLine"/>).
    /// </summary>
    private Control Line(ChatMessage? message)
    {
        if (message is null)
        {
            return new Panel();
        }

        var before = Before(message);
        var line = new StackPanel();
        // Links are read out by what they lead to, as they are shown
        AutomationProperties.SetName(line, message.Links.Count == 0 || message.MessageText.Length == 0
            ? message.AccessibleText
            : message.AccessibleText.Replace(message.MessageText, MessageParts.Text(message.MessageText, message.Links, _viewModel.ChatLinkNames), StringComparison.Ordinal));
        if (before is null || before.Timestamp.ToLocalTime().Date != message.Timestamp.ToLocalTime().Date)
        {
            var day = PhoneStyle.Text(DayOf(message.Timestamp), PhoneStyle.Quiet, 13);
            day.HorizontalAlignment = HorizontalAlignment.Center;
            // Under the button that stands over the first line
            day.Margin = new Thickness(0, before is null && _isFinding == false && _shown is { HasOlder: true } ? 72 : 12, 0, 4);
            line.Children.Add(day);
            before = null;
        }

        var isLogged = message.IsHistory && message.SenderLabel.Length == 0;
        var logged = isLogged ? Logged(message) : null;
        if (logged is null && (isLogged || message.SenderKind is not (ChatSenderKind.Agent or ChatSenderKind.Object)))
        {
            var note = PhoneStyle.Text(brush: message.Kind == ChatMessageKind.Error ? PhoneStyle.Trouble : PhoneStyle.Quiet, size: 14);
            note.Inlines = [];
            AddParts(note);
            Add(note, message.RepeatsText);
            note.Margin = new Thickness(8, 6);
            line.Children.Add(note);
            return line;
        }

        var isOwn = logged is { } said ? said.Sender == _viewModel.SelfName : message.IsOwn;
        var isTogether = before is not null && message.Timestamp - before.Timestamp < s_together && (logged is { } now
            ? before.IsHistory && before.SenderLabel.Length == 0 && Logged(before) is { } earlier && earlier.Sender == now.Sender && earlier.Manner == now.Manner
            : before.SenderId == message.SenderId && before.SenderLabel == message.SenderLabel && before.IsOwn == message.IsOwn);
        var content = new StackPanel { Spacing = 2 };
        if (isTogether == false && isOwn == false && _shown?.Kind != ConversationKind.Direct)
        {
            var name = logged is { } read ? read.Manner.Length > 0 ? $"{read.Sender} {read.Manner}" : read.Sender : message.SenderLabel;
            var isObject = logged?.IsFromObject ?? message.SenderKind == ChatSenderKind.Object;
            content.Children.Add(PhoneStyle.Text(name, isObject ? PhoneStyle.Quiet : PhoneStyle.Name, 14, isBold: true));
        }

        var text = PhoneStyle.Text();
        text.Inlines = [];
        if (message.IsEmote)
        {
            Add(text, message.SenderLabel);
        }

        if (logged is { } words)
        {
            foreach (var part in MessageParts.Of(words.Text, LinksOf(message, words), _viewModel.ChatLinkNames))
            {
                AddMarked(text, part.Text, part.IsLink);
            }
        }
        else
        {
            AddParts(text);
        }

        var foot = PhoneStyle.Line(ChatMessage.FormatTimestamp(message.Timestamp, _viewModel.Settings) + message.RepeatsText + (message.IsUndelivered ? $" · {ChatMessage.UndeliveredText}" : string.Empty),
            message.IsUndelivered ? PhoneStyle.Trouble : PhoneStyle.Quiet, 12);
        foot.HorizontalAlignment = HorizontalAlignment.Right;
        if (message.Translation.Length > 0)
        {
            content.Children.Add(text);
            var translation = PhoneStyle.Text(brush: PhoneStyle.Quiet, size: 14);
            translation.Inlines = [];
            AddMarked(translation, message.Translation);
            content.Children.Add(translation);
            content.Children.Add(foot);
        }
        else
        {
            content.Children.Add(new FootedText(text, foot));
        }
        line.Children.Add(new Border
        {
            Background = isOwn ? PhoneStyle.Own : PhoneStyle.Card,
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(12, 6),
            Margin = isOwn ? new Thickness(48, isTogether ? 1 : 8, 0, 0) : new Thickness(0, isTogether ? 1 : 8, 48, 0),
            HorizontalAlignment = isOwn ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            MaxWidth = 520,
            Child = content,
        });
        return line;

        // Links are told by a line under them; what they open is on the sheet that a tap brings
        void AddParts(TextBlock block)
        {
            foreach (var part in MessageParts.Of(message.MessageText, message.Links, _viewModel.ChatLinkNames))
            {
                AddMarked(block, part.Text, part.IsLink);
            }
        }

        void AddMarked(TextBlock block, string part, bool isLink = false)
        {
            foreach (var (piece, isFound) in TextFind.Split(part, _wanted))
            {
                Add(block, piece, isLink, isFound);
            }
        }

        void Add(TextBlock block, string part, bool isLink = false, bool isFound = false)
        {
            if (part.Length == 0)
            {
                return;
            }

            var run = new Run(part)
            {
                FontStyle = message.IsEmote ? FontStyle.Italic : FontStyle.Normal,
                TextDecorations = isLink ? TextDecorations.Underline : null,
            };
            if (isFound)
            {
                run.Background = PhoneStyle.Name;
                run.Foreground = PhoneStyle.Page;
            }

            block.Inlines!.Add(run);
        }
    }

    /// <summary>Who said a line of the log and what, unless it is not that plain or a link reaches into the name.</summary>
    private static LoggedChatLine? Logged(ChatMessage message)
    {
        if (LoggedChatLine.TryRead(message.Text, out var read) == false)
        {
            return null;
        }

        var start = read.TextStart(message.Text);
        return message.Links.Any(link => link.Start < start) ? null : read;
    }

    private ChatMessage? Before(ChatMessage message)
    {
        IReadOnlyList<ChatMessage>? lines = _wanted.Length > 0 ? _found : _shown?.DisplayMessages;
        // Mostly one of the last
        for (var index = (lines?.Count ?? 0) - 1; index > 0; index--)
        {
            if (ReferenceEquals(lines![index], message))
            {
                return lines[index - 1];
            }
        }

        return null;
    }

    internal static string DayOf(DateTimeOffset time)
    {
        var day = time.ToLocalTime().Date;
        var today = DateTime.Now.Date;
        return day == today ? "Today" : day == today.AddDays(-1) ? "Yesterday" : day.ToString(day.Year == today.Year ? "dddd, d MMMM" : "d MMMM yyyy");
    }

    /// <summary>With whom, over the lines; a tap tells what can be done with them.</summary>
    private Control TitleOf(ConversationViewModel chat)
    {
        var title = PhoneStyle.Line(chat.ShownTitle, size: 18, isBold: true);
        var content = new DockPanel { HorizontalSpacing = 12 };
        var isDirect = chat.Kind == ConversationKind.Direct;
        var state = isDirect || chat.Kind == ConversationKind.Nearby ? string.Empty : StateOf(chat);
        if (chat.Kind != ConversationKind.Nearby)
        {
            var picture = PersonMenu.Picture(chat.Initial, chat.InitialBrush, chat.AvatarImage, 36);
            DockPanel.SetDock(picture, Dock.Left);
            content.Children.Add(picture);
        }

        if (state.Length == 0)
        {
            content.Children.Add(title);
        }
        else
        {
            var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            lines.Children.Add(title);
            lines.Children.Add(PhoneStyle.Line(state, PhoneStyle.Quiet, 13));
            content.Children.Add(lines);
        }

        var button = new Button
        {
            Content = content,
            MinHeight = PhoneStyle.TouchHeight,
            Background = Brushes.Transparent,
            BorderThickness = default,
            Padding = new Thickness(4, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(button, $"{chat.ShownTitle}{(state.Length > 0 ? $", {state}" : string.Empty)}, what to do");
        button.Click += (_, _) =>
        {
            if (isDirect)
            {
                _cards.Show(PersonMenu.For(_viewModel, chat.TargetId, chat.Title, _pages, place: PersonMenuPlace.Chat, more: chat.IsEmpty ? [] : [ChatMenus.FindIn(StartFinding)]));
            }
            else
            {
                _menus.Show(chat, chat.IsEmpty ? null : StartFinding);
            }
        };
        return button;
    }

    /// <summary>The way into voice at the end of the title: a call, or the voice of those nearby.</summary>
    private Control WithVoice(ConversationViewModel chat, Control title)
    {
        var voice = _pages.Voice;
        _hasVoiceButton = CanJoin(chat);
        if (_hasVoiceButton == false)
        {
            return title;
        }

        var button = chat.Kind == ConversationKind.Nearby
            ? PhoneStyle.IconButton(PhoneIcons.Headset, "Join voice nearby", voice.JoinNearby)
            : PhoneStyle.IconButton(PhoneIcons.Phone, chat.Kind == ConversationKind.Direct ? "Call" : "Join the voice call", () => _ = CallAsync(chat));
        button.VerticalAlignment = VerticalAlignment.Center;
        button.Focusable = false;
        DockPanel.SetDock(button, Dock.Right);
        var line = new DockPanel { HorizontalSpacing = 8 };
        line.Children.Add(button);
        line.Children.Add(title);
        return line;
    }

    private async Task CallAsync(ConversationViewModel chat) =>
        await _pages.Voice.CallAsync(() => _viewModel.StartConversationVoiceCallAsync(chat), chat.ShownTitle).ConfigureAwait(true);

    private void OnVoiceChanged()
    {
        if (_shown is { } chat && _hasVoiceButton != CanJoin(chat))
        {
            ShowTitle();
        }
    }

    /// <summary>A call can be made out of nearby voice, which comes back after it.</summary>
    private bool CanJoin(ConversationViewModel chat) => _pages.Voice is { IsOn: true, IsInCall: false } voice && (chat.Kind != ConversationKind.Nearby || voice.IsJoined == false);

    /// <summary>How many hear what is written here, and whether the chat is quiet.</summary>
    private string StateOf(ConversationViewModel chat)
    {
        var people = chat.ParticipantCount switch
        {
            0 => string.Empty,
            1 => "1 person here",
            var count => $"{count} people here",
        };
        return _menus.IsQuiet(chat) ? people.Length > 0 ? $"{people} · Quiet" : "Quiet" : people;
    }

    private void ShowTitle()
    {
        if (_shown is { } chat && _isFinding == false)
        {
            _title.Child = WithVoice(chat, TitleOf(chat));
        }
    }

    private void ShowHint()
    {
        // Who is nearby knows the place
        _add.IsVisible = _shown is { Kind: not ConversationKind.Nearby, IsSilenced: false };
        // Nobody should take nearby chat for a private message
        _input.PlaceholderText = _shown switch
        {
            { IsSilenced: true } => "A moderator turned your text chat off",
            { Kind: ConversationKind.Nearby } => "Say to everyone nearby",
            _ => "Message",
        };
        AutomationProperties.SetName(_input, _input.PlaceholderText);
    }

    private void OnShownChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ConversationViewModel.Title) or nameof(ConversationViewModel.AvatarImage) or nameof(ConversationViewModel.ParticipantsButtonText))
        {
            ShowTitle();
        }
        else if (e.PropertyName == nameof(ConversationViewModel.IsSilenced))
        {
            ShowHint();
        }
        else if (e.PropertyName is nameof(ConversationViewModel.HasOlder) or nameof(ConversationViewModel.IsLoadingOlder))
        {
            ShowOlder();
            if (e.PropertyName == nameof(ConversationViewModel.HasOlder) && _shown is { DisplayMessages.Count: > 0 } chat)
            {
                DrawAgain(chat.DisplayMessages[0]);
            }
        }
    }

    /// <summary>What a line looks like depends on the one before it, and on names that come later.</summary>
    private void DrawAgain(ChatMessage message)
    {
        if (_lines.ContainerFromItem(message) is ContentControl { ContentTemplate: { } template } line)
        {
            line.ContentTemplate = null;
            line.ContentTemplate = template;
        }
    }

    private void OnLinkLabelsChanged(object? sender, EventArgs e)
    {
        foreach (var message in _lines.GetRealizedContainers().Select(_lines.ItemFromContainer).OfType<ChatMessage>().Where(static message => message.Links.Any(static link => link.LabelLookup != SlUrlLabelLookup.None)).ToArray())
        {
            DrawAgain(message);
        }
    }

    /// <summary>Only for who has scrolled up to the first line. The button is for a chat too short to scroll, and for a screen reader.</summary>
    private void ShowOlder()
    {
        _older.IsVisible = _shown is { HasOlder: true } && IsAtStart && _isFinding == false;
        _older.IsEnabled = _shown?.IsLoadingOlder != true;
        _older.Content = _older.IsEnabled ? "Earlier messages" : "Loading…";
    }

    private bool IsAtStart => _lines.Scroll is { Offset.Y: < 40 };

    private async Task LoadOlderAsync()
    {
        if (_shown is not { DisplayMessages.Count: > 0, IsLoadingOlder: false } chat)
        {
            return;
        }

        var first = chat.DisplayMessages[0];
        var place = PlaceOf(first);
        _isAtEnd = false;
        _isPlacing = true;
        if (await _viewModel.LoadOlderMessagesAsync(chat).ConfigureAwait(true) > 0 && ReferenceEquals(chat, _shown))
        {
            // What was read stays in sight
            Dispatcher.UIThread.Post(() =>
            {
                DrawAgain(first);
                _lines.ScrollIntoView(first);
                Dispatcher.UIThread.Post(() =>
                {
                    if (place is { } before && PlaceOf(first) is { } now && _lines.Scroll is { } scroll)
                    {
                        scroll.Offset = scroll.Offset.WithY(Math.Max(0, scroll.Offset.Y + now - before));
                    }

                    _isPlacing = false;
                }, DispatcherPriority.Background);
            }, DispatcherPriority.Background);
        }
        else
        {
            _isPlacing = false;
        }

        double? PlaceOf(ChatMessage message) => _lines.ContainerFromItem(message)?.TranslatePoint(default, _lines)?.Y;
    }

    private void Send()
    {
        if (_viewModel.SendCommand.CanExecute(null))
        {
            _viewModel.SendCommand.Execute(null);
        }
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.SelectedConversation))
        {
            return;
        }

        if (_shown is { } left && _viewModel.Conversations.Contains(left) == false)
        {
            // Left: nearby chat is selected now, and what is typed next would go to everyone
            _close();
        }
        else
        {
            Follow(_viewModel.SelectedConversation);
        }
    }

    private void Follow(ConversationViewModel? conversation)
    {
        if (ReferenceEquals(conversation, _shown))
        {
            return;
        }

        if (_shown is not null)
        {
            _shown.DisplayMessages.CollectionChanged -= OnMessagesChanged;
            _shown.PropertyChanged -= OnShownChanged;
        }

        if (_isFinding && conversation is not null)
        {
            StopFinding(null);
        }

        _shown = conversation;
        _lines.ItemsSource = conversation?.DisplayMessages;
        if (conversation is not null)
        {
            conversation.DisplayMessages.CollectionChanged += OnMessagesChanged;
            conversation.PropertyChanged += OnShownChanged;
            ShowTitle();
            ShowHint();
            conversation.MarkRead();
            ScrollToEnd();
        }
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_wanted.Length > 0)
        {
            // Once for all that comes together
            if (_isLookingFurther == false)
            {
                ShowFound();
            }

            return;
        }

        // Somebody who reads further up is left there
        if (_isAtEnd)
        {
            ScrollToEnd();
        }
    }

    private void OnScrolled(object? sender, ScrollChangedEventArgs e)
    {
        if (_lines.Scroll is not { } scroll)
        {
            return;
        }

        var isSameSize = e.ExtentDelta.Y == 0 && e.ViewportDelta.Y == 0;
        if (scroll.Offset.Y + scroll.Viewport.Height >= scroll.Extent.Height - 80)
        {
            _isAtEnd = true;
        }
        else if (_isScrolling == false && (e.OffsetDelta.Y < 0 || isSameSize))
        {
            _isAtEnd = false;
        }
        else if (_isAtEnd)
        {
            // The keyboard came up, or lines turned out higher than they were taken for
            ScrollToEnd();
        }

        _newest.IsVisible = _isAtEnd == false;
        ShowOlder();
        if (e.OffsetDelta.Y < 0 && _isPlacing == false && _isFinding == false && _isAtEnd == false && IsAtStart && _shown is { HasOlder: true, IsLoadingOlder: false })
        {
            _ = LoadOlderAsync();
        }
    }

    private void ScrollToEnd()
    {
        _isAtEnd = true;
        if (_isScrolling)
        {
            return;
        }

        _isScrolling = true;
        // After the new line has its place
        Dispatcher.UIThread.Post(() =>
        {
            _isScrolling = false;
            if (_lines.ItemCount > 0)
            {
                _lines.ScrollIntoView(_lines.ItemCount - 1);
            }
        }, DispatcherPriority.Background);
    }

    private void ShowMessage(ChatMessage message)
    {
        var choices = new List<CardChoice>();
        if (message.SenderKind == ChatSenderKind.Agent && message.IsOwn == false && message.SenderId != Guid.Empty && message.SenderId != _shown?.TargetId)
        {
            choices.Add(new CardChoice($"Message {message.SenderLabel}", () => _pages.OpenChat(message.SenderId, message.SenderName)) { Icon = PhoneIcons.Chat });
            choices.Add(PersonMenu.ProfileOf(message.SenderId, message.SenderName, _pages));
        }

        // Named by what the address says, not by what the link is called
        foreach (var place in message.Links.Select(static link => LinkedPlace.Of(link.Url)).OfType<LinkedPlace>().Distinct().Take(3))
        {
            choices.Add(new CardChoice($"Teleport to {place.Text}", () => _places.Go(place)) { Icon = PhoneIcons.Place });
            choices.Add(new CardChoice($"{place.Region} on the map", () => _places.ShowOnMap(place)) { Icon = PhoneIcons.Map });
        }

        foreach (var link in message.Links.Where(link => link.Kind != SlUrlKind.Http && link.LabelLookup is SlUrlLabelLookup.Agent or SlUrlLabelLookup.AgentCompleteName && link.Id != Guid.Empty && link.Id != message.SenderId).DistinctBy(static link => link.Id).Take(3))
        {
            if (_viewModel.ChatLinkNames.FindAgentName(link.Id, SlUrlLabelLookup.Agent) is { } name)
            {
                choices.Add(new CardChoice($"Profile of {name}", () => _pages.OpenProfile(link.Id, name)) { Icon = PhoneIcons.Person });
            }
        }

        foreach (var item in message.Links.Select(static link => OwnThings.ItemOf(link.Url)).OfType<Guid>().Distinct().Take(3))
        {
            choices.Add(new CardChoice("Open it", () => _ = _items.OpenAsync(item)) { Icon = PhoneIcons.Folder });
        }

        // The whole address stands on the button: a link may be called anything
        foreach (var address in message.Links.Where(static link => LinkedPlace.Of(link.Url) is null).Select(static link => LinkSafety.ParseWebAddress(link.Url)).OfType<Uri>().Distinct().Take(3))
        {
            if (_viewModel.EvaluateUrl(address, UrlUse.WebLink) != UrlVerdict.Block)
            {
                choices.Add(new CardChoice($"Open {LinkSafety.TrueAddress(address)}", () => _places.OpenPage(address)) { Icon = PhoneIcons.Open });
            }
        }

        choices.Add(new CardChoice("Copy", () => _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(message.CopyText)) { Icon = PhoneIcons.Copy });
        _cards.Show(new PhoneCard(message, message.SenderLabel.Length > 0 ? message.SenderLabel : "Message", MessageParts.Text(message.MessageText, message.Links, _viewModel.ChatLinkNames), choices) { IsMenu = true });
    }
}
