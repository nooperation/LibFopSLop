using System.Collections.Specialized;
using System.ComponentModel;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.Views;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia;

public partial class MainWindow : Window
{
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private static readonly Cursor TextCursor = new(StandardCursorType.Ibeam);
    private readonly HashSet<ConversationViewModel> _hookedConversations = [];
    private readonly Queue<Func<Task>> _interactionQueue = new();
    private MainViewModel? _viewModel;
    private bool _allowClose;
    private bool _interactionRunning;
    private readonly Dictionary<Guid, ScriptDialogWindow> _scriptDialogWindows = [];
    private readonly Dictionary<Guid, ScriptPermissionWindow> _scriptPermissionWindows = [];
    private InventoryWindow? _inventoryWindow;
    private MapWindow? _mapWindow;
    private ObjectsWindow? _objectsWindow;
    private AttachmentsWindow? _attachmentsWindow;
    private SearchWindow? _searchWindow;
    private UploadWindow? _uploadWindow;
    private MutesWindow? _mutesWindow;
    private ViewerPanelsWindow? _viewerPanelsWindow;
    private AboutLandWindow? _aboutLandWindow;
    private readonly SoundPreviewService _parcelMusic = new();
    private readonly List<ChatTranscriptSpan> _transcriptSpans = [];
    private ConversationViewModel? _renderedConversation;
    private readonly Dictionary<Guid, GroupWindow> _groupWindows = [];
    private readonly Dictionary<Guid, ObjectPropertiesWindow> _objectPropertiesWindows = [];
    private bool _pageUpHeld;
    private bool _pageDownHeld;
    private readonly HashSet<Key> _worldMovementKeys = [];
    private bool _jumpHeld;

    private sealed record ChatTranscriptSpan(
        int Start,
        int End,
        int SenderStart,
        int SenderEnd,
        ChatMessage Message);

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnWindowKeyUp, RoutingStrategies.Tunnel);
        CenterTabs.SelectionChanged += OnCenterTabsSelectionChanged;
        Activated += (_, _) =>
        {
            if (_viewModel is not null)
            {
                _viewModel.IsViewerWindowActive = true;
            }
        };
        Deactivated += (_, _) =>
        {
            if (_viewModel is not null)
            {
                _viewModel.IsViewerWindowActive = false;
            }
        };
        WorldViewport.LostFocus += OnWorldViewportLostFocus;
        WorldViewport.FrameUpdating += (_, _) => _viewModel?.RefreshRenderCamera();
        WorldViewport.ObjectContextRequested += OnWorldObjectContextRequested;
        WorldViewport.ObjectTouchRequested += OnWorldObjectTouchRequested;
    }

    /// <summary>The World tab viewport, exposed for the optional diagnostics endpoint.</summary>
    public WorldViewport? Viewport => WorldViewport;

    /// <summary>Selects the centre Chat or World tab for the optional diagnostics endpoint.</summary>
    public void SelectCenterTab(string tab)
    {
        if (Dispatcher.UIThread.CheckAccess() == false)
        {
            throw new InvalidOperationException("Center tab selection must run on the Avalonia UI thread.");
        }

        CenterTabs.SelectedIndex = string.Equals(tab, "world", StringComparison.OrdinalIgnoreCase) == true
            ? 1
            : string.Equals(tab, "chat", StringComparison.OrdinalIgnoreCase) == true
                ? 0
                : throw new ArgumentOutOfRangeException(nameof(tab), "Use 'chat' or 'world'.");
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MainViewModel viewModel && !ReferenceEquals(_viewModel, viewModel))
        {
            Attach(viewModel);
        }
    }

    private void Attach(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        // The texture-demand scan prefers the projected size of geometry the viewport actually
        // submitted last second over the object-level radius estimate.
        viewModel.DrawnTextureRadiiProvider = () => WorldViewport.CaptureDrawnTextureProjectedRadii();
        viewModel.IsWorldViewVisible = ReferenceEquals(CenterTabs.SelectedItem, WorldTab);
        viewModel.IsViewerWindowActive = IsActive;
        viewModel.FocusComposerRequested += OnFocusComposerRequested;
        viewModel.TranscriptFindRequested += OnTranscriptFindRequested;
        viewModel.CopyTranscriptRequested += OnCopyTranscriptRequested;
        viewModel.TranscriptCopied += OnTranscriptCopied;
        viewModel.ShortcutsRequested += OnShortcutsRequested;
        viewModel.AboutRequested += OnAboutRequested;
        viewModel.PreferencesRequested += OnPreferencesRequested;
        viewModel.ScrollToLatest += OnScrollToLatest;
        viewModel.ConfirmAsync = ShowConfirmAsync;
        viewModel.ExitRequested += (_, _) => Close();
        viewModel.ResidentProfileRequested += OnResidentProfileRequested;
        viewModel.ObjectPropertiesRequested += OnObjectPropertiesRequested;
        viewModel.InventoryRequested += OnInventoryRequested;
        viewModel.MapRequested += OnMapRequested;
        viewModel.MapFocusRequested += OnMapFocusRequested;
        viewModel.ObjectsRequested += OnObjectsRequested;
        viewModel.AttachmentsRequested += OnAttachmentsRequested;
        viewModel.SearchRequested += OnSearchRequested;
        viewModel.MutesRequested += OnMutesRequested;
        viewModel.UploadRequested += OnUploadRequested;
        viewModel.AddFriendRequested += OnAddFriendRequested;
        viewModel.GroupInfoRequested += OnGroupInfoRequested;
        viewModel.GroupNoticesRequested += OnGroupNoticesRequested;
        viewModel.PayRequested += OnPayRequested;
        viewModel.ScriptDialogReceived += OnScriptDialogReceived;
        viewModel.ScriptDialogClosed += OnScriptDialogClosed;
        viewModel.ScriptPermissionReceived += OnScriptPermissionReceived;
        viewModel.ScriptPermissionClosed += OnScriptPermissionClosed;
        viewModel.FriendshipOfferReceived += OnFriendshipOfferReceived;
        viewModel.GroupInvitationReceived += OnGroupInvitationReceived;
        viewModel.InventoryOfferReceived += OnInventoryOfferReceived;
        viewModel.CallingCardOfferReceived += OnCallingCardOfferReceived;
        viewModel.ConferenceInvitationReceived += OnConferenceInvitationReceived;
        viewModel.TeleportOfferReceived += OnTeleportOfferReceived;
        viewModel.SimulatorAlertReceived += OnSimulatorAlertReceived;
        viewModel.DisconnectedNoticeRequested += OnDisconnectedNoticeRequested;
        viewModel.LoadUrlReceived += OnLoadUrlReceived;
        viewModel.UrlFloaterReceived += OnUrlFloaterReceived;
        viewModel.Conversations.CollectionChanged += OnConversationsChanged;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        LocalMapView.DetailZoomRequested += OnLocalMapDetailZoomRequested;
        ViewerThemeManager.ThemeChanged += OnThemeChanged;

        foreach (var conversation in viewModel.Conversations)
        {
            HookConversation(conversation);
        }

        RenderTranscript(viewModel.SelectedConversation);

        // A maximized window can persist a width larger than the current working area. Clamp the
        // restored size and centre it so the nearby column never starts off-screen.
        var screen = Screens.Primary;
        var screenScale = screen?.Scaling ?? 1;
        var availableWidth = screen is null
            ? viewModel.Settings.WindowWidth
            : Math.Max(760, screen.WorkingArea.Width / screenScale - 48);
        var availableHeight = screen is null
            ? viewModel.Settings.WindowHeight
            : Math.Max(480, screen.WorkingArea.Height / screenScale - 48);
        Width = Math.Clamp(viewModel.Settings.WindowWidth, 760, availableWidth);
        Height = Math.Clamp(viewModel.Settings.WindowHeight, 480, availableHeight);
        Opened += (_, _) =>
        {
            if (viewModel.ShowLogin == true)
            {
                var login = this.FindControl<LoginView>("LoginView");
                login?.FocusFirstField();
            }
        };
    }

    private void OnConversationsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
        {
            foreach (ConversationViewModel conversation in e.NewItems)
            {
                HookConversation(conversation);
            }
        }

        if (e.OldItems is not null)
        {
            foreach (ConversationViewModel conversation in e.OldItems)
            {
                conversation.DisplayMessages.CollectionChanged -= OnMessagesChanged;
                _hookedConversations.Remove(conversation);
            }
        }
    }

    private void HookConversation(ConversationViewModel conversation)
    {
        if (_hookedConversations.Add(conversation))
        {
            conversation.DisplayMessages.CollectionChanged += OnMessagesChanged;
        }
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var conversation = _viewModel?.Conversations.FirstOrDefault(candidate =>
            ReferenceEquals(candidate.DisplayMessages, sender));
        if (conversation is not null && ReferenceEquals(conversation, _viewModel?.SelectedConversation))
        {
            RenderTranscript(conversation);
            ScrollConversationToEnd(conversation);
        }
    }

    private void OnScrollToLatest(object? sender, ConversationViewModel conversation)
    {
        ScrollConversationToEnd(conversation);
    }

    private void ScrollConversationToEnd(ConversationViewModel conversation)
    {
        if (_viewModel is not { } viewModel
            || !viewModel.Settings.AutoScrollTranscript
            || !ReferenceEquals(conversation, viewModel.SelectedConversation)
            || ChatTranscript.SelectionStart != ChatTranscript.SelectionEnd)
        {
            return;
        }

        void ScrollNow()
        {
            TranscriptScroller.ScrollToEnd();
        }

        Dispatcher.UIThread.Post(ScrollNow, DispatcherPriority.Background);
        DispatcherTimer.RunOnce(ScrollNow, TimeSpan.FromMilliseconds(150));
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedConversation)
            && _viewModel?.SelectedConversation is { } conversation)
        {
            RenderTranscript(conversation);
            ScrollConversationToEnd(conversation);
        }

        if (e.PropertyName == nameof(MainViewModel.State) && _viewModel is { } viewModel)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (viewModel.IsConnected == true)
                {
                    Composer.Focus();
                }
                else if (viewModel.ShowLogin == true)
                {
                    this.FindControl<LoginView>("LoginView")?.FocusFirstField();
                }
            }, DispatcherPriority.Background);
        }
    }

    private void OnFocusComposerRequested(object? sender, EventArgs e)
    {
        Composer.Focus();
        Composer.CaretIndex = Composer.Text?.Length ?? 0;
    }

    private void OnTranscriptFindRequested(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            TranscriptFindBox.Focus();
            TranscriptFindBox.SelectAll();
        }, DispatcherPriority.Background);
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(
            () => RenderTranscript(_viewModel?.SelectedConversation),
            DispatcherPriority.Background);
    }

    private void RenderTranscript(ConversationViewModel? conversation)
    {
        var preserveSelection = ReferenceEquals(_renderedConversation, conversation);
        var previousStart = preserveSelection ? ChatTranscript.SelectionStart : 0;
        var previousEnd = preserveSelection ? ChatTranscript.SelectionEnd : 0;
        _renderedConversation = conversation;
        _transcriptSpans.Clear();

        var brushes = new TranscriptBrushes(
            ChatBrush("ViewerChatText", Brushes.Black),
            ChatBrush("ViewerChatTimestamp", Brushes.Gray),
            ChatBrush("ViewerChatContext", Brushes.Gray),
            ChatBrush("ViewerChatHistoryText", Brushes.Gray),
            ChatBrush("ViewerChatSenderNearby", Brushes.SteelBlue),
            ChatBrush("ViewerChatSenderWhisper", Brushes.MediumPurple),
            ChatBrush("ViewerChatSenderShout", Brushes.DarkOrange),
            ChatBrush("ViewerChatSenderDirect", Brushes.SeaGreen),
            ChatBrush("ViewerChatSenderGroup", Brushes.MediumVioletRed),
            ChatBrush("ViewerChatSenderConference", Brushes.Teal),
            ChatBrush("ViewerChatSenderSystem", Brushes.Gray),
            ChatBrush("ViewerChatSenderServer", Brushes.DarkOrange),
            ChatBrush("ViewerChatSenderNotice", Brushes.Olive),
            ChatBrush("ViewerChatSenderPresence", Brushes.SteelBlue),
            ChatBrush("ViewerChatSenderError", Brushes.Firebrick),
            ChatBrush("ViewerChatSenderObject", Brushes.DarkOrange),
            ChatBrush("ViewerChatSenderLinden", Brushes.Green),
            ChatBrush("ViewerChatOwnBackground", Brushes.Transparent),
            ChatBrush("ViewerChatSystemBackground", Brushes.Transparent),
            ChatBrush("ViewerChatErrorBackground", Brushes.Transparent));

        var transcript = new System.Text.StringBuilder();
        var runs = new List<Run>();
        void AddText(string text, IBrush brush, IBrush? background = null)
        {
            if (text.Length == 0)
            {
                return;
            }

            transcript.Append(text);
            var run = new Run(text) { Foreground = brush };
            if (background is not null)
            {
                run.Background = background;
            }

            runs.Add(run);
        }

        if (conversation is not null)
        {
            var first = true;
            foreach (var message in conversation.DisplayMessages)
            {
                if (!first)
                {
                    AddText("\n", brushes.Text);
                }

                first = false;
                var messageStart = transcript.Length;
                var messageBackground = message.Kind switch
                {
                    ChatMessageKind.Error => brushes.ErrorBackground,
                    ChatMessageKind.System or ChatMessageKind.Server or ChatMessageKind.Notice => brushes.SystemBackground,
                    _ => message.IsOwn == true ? brushes.OwnBackground : null,
                };
                var messageTextBrush = message.IsHistory ? brushes.History : brushes.Text;
                AddText(message.TimestampText, brushes.Timestamp, messageBackground);
                AddText(message.ContextPrefix, brushes.Context, messageBackground);
                var senderStart = transcript.Length;
                AddText(
                    message.SenderLabel,
                    message.IsHistory ? brushes.History : ChatSenderBrush(message, brushes),
                    messageBackground);
                var senderEnd = transcript.Length;
                const string objectMarker = " (object)";
                if (message.SenderKind == ChatSenderKind.Object
                    && message.SenderSuffix.StartsWith(objectMarker, StringComparison.Ordinal))
                {
                    // The object marker is part of the clickable sender target so a blank object
                    // name still has a visible way to open the owner's profile.
                    AddText(objectMarker, messageTextBrush, messageBackground);
                    senderEnd = transcript.Length;
                    AddText($"{message.SenderSuffix[objectMarker.Length..]} ", messageTextBrush, messageBackground);
                }
                else
                {
                    AddText($"{message.SenderSuffix} ", messageTextBrush, messageBackground);
                }

                AddText(message.MessageText, messageTextBrush, messageBackground);
                _transcriptSpans.Add(new ChatTranscriptSpan(messageStart, transcript.Length, senderStart, senderEnd, message));
            }
        }

        ChatTranscript.Foreground = brushes.Text;
        if (ChatTranscript.Inlines is { } inlines)
        {
            inlines.Clear();
            foreach (var run in runs)
            {
                inlines.Add(run);
            }
        }
        else
        {
            ChatTranscript.Text = transcript.ToString();
        }

        if (preserveSelection && previousStart != previousEnd)
        {
            var maximum = _transcriptSpans.Count == 0 ? 0 : _transcriptSpans[^1].End;
            ChatTranscript.SelectionStart = Math.Clamp(previousStart, 0, maximum);
            ChatTranscript.SelectionEnd = Math.Clamp(previousEnd, 0, maximum);
        }
    }

    private IBrush ChatBrush(string key, IBrush fallback)
    {
        return this.TryFindResource(key, out var value) && value is IBrush brush ? brush : fallback;
    }

    private static IBrush ChatSenderBrush(ChatMessage message, TranscriptBrushes brushes)
    {
        if (message.SenderKind == ChatSenderKind.Object)
        {
            return brushes.Object;
        }

        if (message.Kind == ChatMessageKind.Server)
        {
            return brushes.Server;
        }

        if (message.SenderKind == ChatSenderKind.System)
        {
            return message.Kind switch
            {
                ChatMessageKind.Error => brushes.Error,
                ChatMessageKind.Notice => brushes.Notice,
                _ => brushes.System,
            };
        }

        if (IsLindenName(message.SenderName) == true)
        {
            return brushes.Linden;
        }

        return message.Kind switch
        {
            ChatMessageKind.Whisper => brushes.Whisper,
            ChatMessageKind.Shout => brushes.Shout,
            ChatMessageKind.Direct => brushes.Direct,
            ChatMessageKind.Group => brushes.Group,
            ChatMessageKind.Conference => brushes.Conference,
            ChatMessageKind.System => brushes.System,
            ChatMessageKind.Server => brushes.Server,
            ChatMessageKind.Notice => brushes.Notice,
            ChatMessageKind.Presence => brushes.Presence,
            ChatMessageKind.Error => brushes.Error,
            _ => brushes.Nearby,
        };
    }

    private sealed record TranscriptBrushes(
        IBrush Text,
        IBrush Timestamp,
        IBrush Context,
        IBrush History,
        IBrush Nearby,
        IBrush Whisper,
        IBrush Shout,
        IBrush Direct,
        IBrush Group,
        IBrush Conference,
        IBrush System,
        IBrush Server,
        IBrush Notice,
        IBrush Presence,
        IBrush Error,
        IBrush Object,
        IBrush Linden,
        IBrush OwnBackground,
        IBrush SystemBackground,
        IBrush ErrorBackground);

    private static bool IsLindenName(string name)
    {
        return name.EndsWith(" Linden", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Linden Lab", StringComparison.OrdinalIgnoreCase);
    }

    private void OnChatTranscriptTapped(object? sender, TappedEventArgs e)
    {
        if (_viewModel is null
            || ChatTranscript.SelectionStart != ChatTranscript.SelectionEnd
            || !TryGetTranscriptIndex(e.GetPosition(ChatTranscript), out var index))
        {
            return;
        }

        var span = FindTranscriptSpan(index);
        if (span is { Message.IsSenderInteractive: true }
            && index >= span.SenderStart
            && index < span.SenderEnd)
        {
            _viewModel.RequestResidentProfile(span.Message.ProfileAgentId, span.Message.SenderLabel);
            e.Handled = true;
        }
    }

    private void OnChatTranscriptPointerMoved(object? sender, PointerEventArgs e)
    {
        var overSender = TryGetTranscriptIndex(e.GetPosition(ChatTranscript), out var index)
            && FindTranscriptSpan(index) is { Message.IsSenderInteractive: true } span
            && index >= span.SenderStart
            && index < span.SenderEnd;
        ChatTranscript.Cursor = overSender ? HandCursor : TextCursor;
    }

    private void OnChatTranscriptContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_viewModel?.SelectedConversation is not { } conversation)
        {
            return;
        }

        ChatMessage? message = null;
        if (e.TryGetPosition(ChatTranscript, out var point)
            && TryGetTranscriptIndex(point, out var pointerIndex))
        {
            message = FindTranscriptSpan(pointerIndex)?.Message;
        }

        if (message is null && ChatTranscript.SelectionStart != ChatTranscript.SelectionEnd)
        {
            message = FindTranscriptSpan(ChatTranscript.SelectionStart)?.Message;
        }

        message ??= conversation.DisplayMessages.LastOrDefault();
        var menu = BuildTranscriptMenu(message);
        menu.Open(ChatTranscript);
        e.Handled = true;
    }

    private ContextMenu BuildTranscriptMenu(ChatMessage? message)
    {
        var menu = new ContextMenu();
        var copy = new MenuItem
        {
            Header = "Copy",
            IsEnabled = ChatTranscript.SelectionStart != ChatTranscript.SelectionEnd,
        };
        copy.Click += (_, _) => ChatTranscript.Copy();
        menu.Items.Add(copy);
        var selectAll = new MenuItem { Header = "Select all" };
        selectAll.Click += (_, _) => ChatTranscript.SelectAll();
        menu.Items.Add(selectAll);

        if (message is { IsSenderInteractive: true })
        {
            menu.Items.Add(new Separator());
            AddChatSenderActions(menu, message);
        }

        AddChatParticipantsMenu(menu);
        return menu;
    }

    private void AddChatParticipantsMenu(ContextMenu menu)
    {
        if (_viewModel?.SelectedConversation is not { } conversation)
        {
            return;
        }

        var participants = conversation.DisplayMessages
            .Where(message => message.IsSenderInteractive)
            .GroupBy(message => message.ProfileAgentId)
            .Select(group => group.First())
            .Take(50)
            .ToArray();
        if (participants.Length == 0)
        {
            return;
        }

        var people = new MenuItem { Header = "People in this chat" };
        foreach (var participant in participants)
        {
            var item = new MenuItem
            {
                Header = participant.SenderKind == ChatSenderKind.Object
                    ? $"{participant.SenderLabel} (object owner)"
                    : participant.SenderLabel,
            };
            item.Click += (_, _) => _viewModel.RequestResidentProfile(
                participant.ProfileAgentId,
                participant.SenderLabel);
            people.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(people);
    }

    private void OnNearbyAvatarLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: RadarAvatarViewModel avatar }
            && _viewModel?.Client is { } client)
        {
            _ = avatar.EnsureAvatarImageAsync(client, _viewModel.SessionToken);
        }
    }

    private void OnConversationContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not ListBox list
            || e.Source is not Visual source
            || source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not ConversationViewModel conversation
            || _viewModel is null
            || conversation.Kind == ConversationKind.Nearby)
        {
            return;
        }

        var label = conversation.Kind switch
        {
            ConversationKind.Group => "Leave group chat",
            ConversationKind.Conference => "Leave conference",
            _ => "Close chat",
        };
        var menu = new ContextMenu();
        menu.Items.Add(CreateMenuItem(
            label,
            () => RunInBackground(() => _viewModel.LeaveConversationAsync(conversation))));
        menu.Open(list);
        e.Handled = true;
    }

    private void OnChatGroupInfoClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel?.SelectedConversation is { Kind: ConversationKind.Group } conversation)
        {
            _viewModel.RequestGroupInfo(conversation.TargetId, conversation.Title);
        }
    }

    private void OnChatParticipantsContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not ListBox list
            || e.Source is not Visual source
            || source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not ChatParticipantViewModel participant
            || _viewModel?.SelectedConversation is not { } conversation)
        {
            return;
        }

        var menu = new ContextMenu();
        AddResidentActions(menu, participant.AgentId, participant.Name, isObject: false);
        if (conversation.Kind == ConversationKind.Group && _viewModel is { } viewModel)
        {
            var groupId = conversation.TargetId;
            if (viewModel.CanEjectGroupChatParticipant(groupId, participant.AgentId))
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(CreateMenuItem(
                    "Eject from group…",
                    () => RunInBackground(() => viewModel.EjectGroupChatParticipantAsync(groupId, participant.AgentId, participant.Name))));
            }

            if (viewModel.CanBanGroupChatParticipant(groupId, participant.AgentId))
            {
                menu.Items.Add(CreateMenuItem(
                    "Ban from group…",
                    () => RunInBackground(() => viewModel.BanGroupChatParticipantAsync(groupId, participant.AgentId, participant.Name))));
            }
        }

        menu.Open(list);
        e.Handled = true;
    }

    private void OnNearbyContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Source is not Visual source
            || source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not RadarAvatarViewModel person)
        {
            return;
        }

        var menu = new ContextMenu();
        menu.Items.Add(CreateMenuItem(
            "Walk to",
            () => RunInBackground(() => _viewModel!.WalkToAgentAsync(person.AgentId, person.FormattedName))));
        menu.Items.Add(CreateMenuItem(
            "Follow",
            () => RunInBackground(() => _viewModel!.FollowAgentAsync(person.AgentId, person.FormattedName))));
        menu.Items.Add(new Separator());
        AddResidentActions(menu, person.AgentId, person.Name, isObject: false);
        menu.Open(NearbyList);
        e.Handled = true;
    }

    private void AddChatSenderActions(ContextMenu menu, ChatMessage message)
    {
        AddResidentActions(
            menu,
            message.ProfileAgentId,
            message.SenderLabel,
            message.SenderKind == ChatSenderKind.Object);
    }

    private void AddResidentActions(ContextMenu menu, Guid agentId, string name, bool isObject)
    {
        menu.Items.Add(CreateMenuItem(
            isObject ? "View owner's profile" : "View profile",
            () => Dispatcher.UIThread.Post(
                () => _viewModel?.RequestResidentProfile(agentId, name),
                DispatcherPriority.Background)));
        menu.Items.Add(CreateMenuItem(
            isObject ? "Send IM to owner…" : "Send IM…",
            () => _viewModel?.OpenDirectMessage(agentId, name)));
        menu.Items.Add(CreateMenuItem(
            isObject ? "Add owner as friend…" : "Add friend…",
            () => RunInBackground(() => RequestPrompts.OfferFriendshipAsync(_viewModel!, this, agentId, name))));
        menu.Items.Add(CreateMenuItem(
            "Teleport to…",
            () => RunInBackground(() => _viewModel!.TeleportToAgentAsync(agentId, name))));
        menu.Items.Add(CreateMenuItem(
            "Offer teleport",
            () => RunInBackground(() => RequestPrompts.OfferTeleportAsync(_viewModel!, this, agentId, name))));
        menu.Items.Add(CreateMenuItem(
            "Request teleport",
            () => RunInBackground(() => RequestPrompts.RequestTeleportAsync(_viewModel!, this, agentId, name))));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateMenuItem(
            "Report abuse…",
            () => Dispatcher.UIThread.Post(
                () => _ = ShowAbuseReportAsync(agentId, name),
                DispatcherPriority.Background)));
        menu.Items.Add(CreateMenuItem(
            "Block",
            () => RunInBackground(() => _viewModel!.BlockResidentAsync(agentId, name))));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateMenuItem(
            isObject ? "Copy object name" : "Copy name",
            () => CopyToClipboard(name, "Name copied to the clipboard.")));
        menu.Items.Add(CreateMenuItem(
            "Copy URL",
            () => CopyToClipboard(
                $"secondlife:///app/agent/{agentId}/about",
                "Profile URL copied to the clipboard.")));
        menu.Items.Add(CreateMenuItem(
            "Copy mention URI",
            () => CopyToClipboard(
                $"secondlife:///app/agent/{agentId}/mention",
                "Mention URI copied to the clipboard.")));
    }

    private ChatTranscriptSpan? FindTranscriptSpan(int index)
    {
        foreach (var span in _transcriptSpans)
        {
            if (index >= span.Start && index <= span.End)
            {
                return span;
            }
        }

        return null;
    }

    private bool TryGetTranscriptIndex(Point point, out int index)
    {
        index = 0;
        var layout = ChatTranscript.TextLayout;
        if (layout is null || layout.TextLines.Count == 0)
        {
            return false;
        }

        var relative = new Point(
            point.X - ChatTranscript.Padding.Left,
            point.Y - ChatTranscript.Padding.Top);
        var y = 0.0;
        TextLine? line = null;
        foreach (var candidate in layout.TextLines)
        {
            line = candidate;
            if (relative.Y < y + candidate.Height)
            {
                break;
            }

            y += candidate.Height;
        }

        if (line is null)
        {
            return false;
        }

        var hit = line.GetCharacterHitFromDistance(relative.X);
        index = (int)line.Start + hit.FirstCharacterIndex;
        return true;
    }

    private static MenuItem CreateMenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private void RunInBackground(Func<Task> action)
    {
        _ = RunInBackgroundAsync(action);
    }

    private async Task RunInBackgroundAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception exception)
        {
            _viewModel?.Announcer.Announce($"The action failed: {exception.Message}", AnnouncementPriority.Assertive);
        }
    }

    private void CopyToClipboard(string text, string successMessage)
    {
        _ = CopyToClipboardAsync(text, successMessage);
    }

    private async Task CopyToClipboardAsync(string text, string successMessage)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            _viewModel?.Announcer.Announce("The clipboard is not available.", AnnouncementPriority.Assertive);
            return;
        }

        try
        {
            await clipboard.SetTextAsync(text);
            _viewModel?.Announcer.Announce(successMessage, AnnouncementPriority.Polite);
        }
        catch (Exception exception)
        {
            _viewModel?.Announcer.Announce($"Could not copy the text: {exception.Message}", AnnouncementPriority.Assertive);
        }
    }

    private async Task ShowAbuseReportAsync(Guid agentId, string name)
    {
        if (_viewModel is null)
        {
            return;
        }

        var request = await new AbuseReportWindow(name).ShowDialog<AbuseReportRequest?>(this);
        if (request is not null)
        {
            await _viewModel.ReportAbuseAsync(agentId, name, request.Category, request.Summary, request.Details);
        }
    }

    private async void OnCopyTranscriptRequested(object? sender, string text)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            _viewModel?.Announcer.Announce("The clipboard is not available.", AnnouncementPriority.Assertive);
            return;
        }

        try
        {
            await clipboard.SetTextAsync(text);
            _viewModel?.Announcer.Announce("Transcript copied to the clipboard.", AnnouncementPriority.Polite);
        }
        catch (Exception exception)
        {
            _viewModel?.Announcer.Announce($"Could not copy the transcript: {exception.Message}", AnnouncementPriority.Assertive);
        }
    }

    private void OnTranscriptCopied(object? sender, string message)
    {
        _viewModel?.Announcer.Announce(message, AnnouncementPriority.Polite);
    }

    private void OnShortcutsRequested(object? sender, EventArgs e)
    {
        // Menu commands fire while the menu popup is still closing; open dialogs after it settles.
        Dispatcher.UIThread.Post(() =>
        {
            var window = new ShortcutsWindow();
            window.Show(this);
        }, DispatcherPriority.Background);
    }

    private void OnAboutRequested(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var window = new AboutWindow();
            window.ShowDialog(this);
        }, DispatcherPriority.Background);
    }

    private void OnPreferencesRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            var window = new PreferencesWindow(_viewModel);
            window.ShowDialog(this);
        }, DispatcherPriority.Background);
    }

    private async Task<bool> ShowConfirmAsync(string title, string message)
    {
        var window = new ConfirmWindow(title, message);
        return await window.ShowDialog<bool>(this);
    }

    private void OnTranscriptFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _viewModel?.SelectedConversation is { } conversation)
        {
            conversation.FilterText = string.Empty;
            _viewModel.HideTranscriptFind();
            Composer.Focus();
            e.Handled = true;
        }
    }

    private void OnTranscriptFindClearClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel?.SelectedConversation is { } conversation)
        {
            conversation.FilterText = string.Empty;
            TranscriptFindBox.Focus();
        }
    }

    private void OnFriendsClick(object? sender, RoutedEventArgs e) => ShowViewerPanels(0);

    private void OnGroupsClick(object? sender, RoutedEventArgs e) => ShowViewerPanels(1);

    private void ShowViewerPanels(int tab)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_viewerPanelsWindow is null)
        {
            _viewerPanelsWindow = new ViewerPanelsWindow(_viewModel);
            _viewerPanelsWindow.Closed += (_, _) => _viewerPanelsWindow = null;
            _viewerPanelsWindow.Show(this);
        }
        else
        {
            _viewerPanelsWindow.Activate();
        }

        _viewerPanelsWindow.SelectTab(tab);
    }

    private void OnComposerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            return;
        }

        if (_viewModel?.SendCommand.CanExecute(null) == true)
        {
            _viewModel.SendCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        _viewModel?.SetWindowActive(true);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        _viewModel?.SetWindowActive(false);
        _worldMovementKeys.Clear();
        _jumpHeld = false;
        _viewModel?.ReleaseMovementHolds();
        _pageUpHeld = false;
        _pageDownHeld = false;
    }

    private void OnCenterTabsSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var worldVisible = ReferenceEquals(CenterTabs.SelectedItem, WorldTab);
        if (_viewModel is not null)
        {
            _viewModel.IsWorldViewVisible = worldVisible;
        }

        if (worldVisible == true)
        {
            // Move focus out of the hidden Chat composer so WASD edits the avatar, not a
            // transcript that is no longer visible.
            WorldViewport.Focus();
            return;
        }

        ReleaseWorldMovementKeys();
    }

    private void OnWorldViewportLostFocus(object? sender, RoutedEventArgs e)
    {
        ReleaseWorldMovementKeys();
    }

    private void ReleaseWorldMovementKeys()
    {
        var hadMovementKeys = _worldMovementKeys.Count > 0;
        _worldMovementKeys.Clear();
        _jumpHeld = false;
        if (hadMovementKeys)
        {
            _viewModel?.ReleaseMovementHolds();
        }
    }

    private static bool IsTextEntrySource(object? source)
    {
        return source is TextBox or SelectableTextBlock or ComboBox;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (ReferenceEquals(CenterTabs.SelectedItem, WorldTab) && IsTextEntrySource(e.Source) == false)
        {
            if (WorldKeyboardBindings.MovementForKey(e.Key) is { } controls)
            {
                // KeyDown repeats while a key is held; only the first event starts the hold.
                if (_worldMovementKeys.Add(e.Key))
                {
                    _viewModel?.BeginMovementHold(controls);
                }

                e.Handled = true;
                return;
            }

            if (WorldKeyboardBindings.IsJumpKey(e.Key))
            {
                if (_jumpHeld == false)
                {
                    _jumpHeld = true;
                    if (_viewModel?.JumpCommand.CanExecute(null) == true)
                    {
                        _viewModel.JumpCommand.Execute(null);
                    }
                }

                e.Handled = true;
                return;
            }
        }

        if (e.Key is not (Key.PageUp or Key.PageDown) || IsTextEntrySource(e.Source))
        {
            return;
        }

        if (e.Key == Key.PageUp)
        {
            if (_pageUpHeld == false)
            {
                _pageUpHeld = true;
                _viewModel?.BeginMovementHold(MovementControls.Up);
            }
        }
        else if (_pageDownHeld == false)
        {
            _pageDownHeld = true;
            _viewModel?.BeginMovementHold(MovementControls.Down);
        }

        e.Handled = true;
    }

    private void OnWindowKeyUp(object? sender, KeyEventArgs e)
    {
        if (WorldKeyboardBindings.MovementForKey(e.Key) is { } controls
            && _worldMovementKeys.Remove(e.Key))
        {
            _viewModel?.EndMovementHold(controls);
            e.Handled = true;
            return;
        }

        if (WorldKeyboardBindings.IsJumpKey(e.Key))
        {
            var wasJumpHeld = _jumpHeld;
            _jumpHeld = false;
            if (wasJumpHeld)
            {
                e.Handled = true;
            }

            return;
        }

        if (e.Key == Key.PageUp)
        {
            if (_pageUpHeld == true)
            {
                _pageUpHeld = false;
                _viewModel?.EndMovementHold(MovementControls.Up);
            }

            e.Handled = true;
        }
        else if (e.Key == Key.PageDown)
        {
            if (_pageDownHeld == true)
            {
                _pageDownHeld = false;
                _viewModel?.EndMovementHold(MovementControls.Down);
            }

            e.Handled = true;
        }
    }

    private void OnMovementHoldStarted(object? sender, EventArgs e)
    {
        if (sender is HoldButton { Movement: var movement })
        {
            _viewModel?.BeginMovementHold(movement);
        }
    }

    private void OnMovementHoldEnded(object? sender, EventArgs e)
    {
        if (sender is HoldButton { Movement: var movement })
        {
            _viewModel?.EndMovementHold(movement);
        }
    }

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose || _viewModel is null)
        {
            return;
        }

        e.Cancel = true;
        _parcelMusic.Stop();
        _parcelMusic.Dispose();
        _viewModel.Settings.WindowWidth = Math.Max(760, Bounds.Width);
        _viewModel.Settings.WindowHeight = Math.Max(480, Bounds.Height);
        _viewModel.Settings.Save();
        try
        {
            await _viewModel.DisposeAsync();
        }
        catch (Exception)
        {
        }

        _allowClose = true;
        Close();
    }

    private void OnExitClick(object? sender, EventArgs e)
    {
        Close();
    }

    private void OnRegionClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_viewModel.CurrentParcel is not { } parcel)
        {
            _viewModel.Announcer.Announce(
                "Parcel information is not available yet. Try again in a moment.",
                AnnouncementPriority.Polite);
            return;
        }

        if (_aboutLandWindow is { } existing)
        {
            existing.Activate();
            return;
        }

        _aboutLandWindow = new AboutLandWindow(_viewModel, parcel);
        _aboutLandWindow.Closed += (_, _) => _aboutLandWindow = null;
        _aboutLandWindow.Show(this);
    }

    private async void OnBalanceClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        try
        {
            await _viewModel.RefreshBalanceFromServerAsync();
        }
        catch (Exception exception)
        {
            _viewModel.Announcer.Announce(
                $"The balance could not be refreshed: {ErrorText.Describe(exception)}",
                AnnouncementPriority.Assertive);
        }
    }

    private void OnPlayParcelMusicClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        var url = _viewModel.CurrentParcel?.MusicUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            _viewModel.Announcer.Announce("This parcel has no music stream.", AnnouncementPriority.Polite);
            return;
        }

        try
        {
            _parcelMusic.Volume = (float)(ParcelVolumeSlider.Value / 100.0);
            _parcelMusic.PlayStream(url);
            _viewModel.Announcer.Announce("Parcel music started.", AnnouncementPriority.Polite);
        }
        catch (Exception exception)
        {
            _viewModel.Announcer.Announce(
                $"Parcel music could not be played: {exception.Message}",
                AnnouncementPriority.Assertive);
        }
    }

    private void OnStopParcelMusicClick(object? sender, RoutedEventArgs e)
    {
        _parcelMusic.Stop();
        _viewModel?.Announcer.Announce("Parcel music stopped.", AnnouncementPriority.Polite);
    }

    private void OnParcelVolumeChanged(object? sender, global::Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        _parcelMusic.Volume = (float)(e.NewValue / 100.0);
    }

    private void OnSignInAgainClick(object? sender, RoutedEventArgs e)
    {
        _viewModel?.SignInAgain();
    }

    private void EnqueueInteraction(Func<Task> show)
    {
        _interactionQueue.Enqueue(show);
        if (_interactionRunning)
        {
            return;
        }

        _interactionRunning = true;
        _ = ProcessInteractionsAsync();
    }

    private async Task ProcessInteractionsAsync()
    {
        try
        {
            while (_interactionQueue.TryDequeue(out var next))
            {
                try
                {
                    await next();
                }
                catch (Exception exception)
                {
                    _viewModel?.Announcer.Announce($"A notification could not be shown: {exception.Message}", AnnouncementPriority.Assertive);
                }
            }
        }
        finally
        {
            _interactionRunning = false;
        }
    }

    private async Task<bool> ShowOfferAsync(
        string title,
        string heading,
        string message,
        string sender = "",
        string acceptLabel = "Accept",
        string declineLabel = "Decline",
        bool showAccept = true,
        bool showDecline = true)
    {
        var window = new OfferWindow(title, heading, message, sender, acceptLabel, declineLabel, showAccept, showDecline);
        return await window.ShowDialog<bool>(this);
    }

    private async Task<(bool Accepted, bool Blocked)> ShowOfferWithBlockAsync(
        string title,
        string heading,
        string message,
        string sender = "",
        string acceptLabel = "Accept",
        string declineLabel = "Decline")
    {
        var window = new OfferWindow(
            title,
            heading,
            message,
            sender,
            acceptLabel,
            declineLabel,
            showAccept: true,
            showDecline: true,
            showBlock: true);
        var accepted = await window.ShowDialog<bool>(this);
        return (accepted, window.BlockRequested);
    }

    private void OnScriptDialogReceived(object? sender, ScriptDialogRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        var window = new ScriptDialogWindow(_viewModel, request);
        _scriptDialogWindows[request.Id] = window;
        window.Closed += (_, _) => _scriptDialogWindows.Remove(request.Id);
        window.Show(this);
    }

    private void OnScriptDialogClosed(object? sender, Guid requestId)
    {
        if (_scriptDialogWindows.Remove(requestId, out var window))
        {
            window.CloseBecauseClosedOnServer();
        }
    }

    private void OnScriptPermissionReceived(object? sender, ScriptPermissionRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        var window = new ScriptPermissionWindow(_viewModel, request);
        _scriptPermissionWindows[request.Id] = window;
        window.Closed += (_, _) => _scriptPermissionWindows.Remove(request.Id);
        window.Show(this);
    }

    private void OnScriptPermissionClosed(object? sender, Guid requestId)
    {
        if (_scriptPermissionWindows.Remove(requestId, out var window))
        {
            window.CloseBecauseClosedOnServer();
        }
    }

    private void OnLocalMapPanned(object? sender, EventArgs e)
    {
        _viewModel?.StopLocalMapFollowingSelf();
    }

    private void OnLocalMapDetailZoomRequested(object? sender, bool zoomIn)
    {
        _viewModel?.ZoomLocalMap(zoomIn);
    }

    private async void OnLocalMapDoubleTapped(object? sender, LibFopSLop.Avalonia.Models.MapRegionClickedEventArgs e)
    {
        if (_viewModel is not null)
        {
            await _viewModel.TeleportToLocalMapPointAsync(e.RegionX, e.RegionY);
        }
    }

    private void OnResidentProfileRequested(object? sender, MainViewModel.ProfileRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        var window = new ProfileWindow(_viewModel, request.AgentId, request.Name);
        window.Show(this);
    }

    private void OnObjectPropertiesRequested(object? sender, MainViewModel.ObjectPropertiesRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_objectPropertiesWindows.TryGetValue(request.ObjectId, out var existing))
        {
            existing.Activate();
            return;
        }

        var window = new ObjectPropertiesWindow(_viewModel, request.ObjectId, request.Name);
        _objectPropertiesWindows[request.ObjectId] = window;
        window.Closed += (_, _) => _objectPropertiesWindows.Remove(request.ObjectId);
        window.Show(this);
    }

    /// <summary>
    /// Shows the object/ground context menu for a right click in the world. The official viewer spawns its
    /// object pie menu on right mouse down (LLToolPie::handleRightMouseDown in indra/newview/lltoolpie.cpp);
    /// the viewport raises the request at that point and this method builds the flat equivalent.
    /// </summary>
    private void OnWorldObjectContextRequested(object? sender, WorldViewport.WorldObjectContextRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        var isAvatar = request.IsAvatar;
        var hasObject = request.ObjectId != Guid.Empty;
        var objectName = hasObject
            ? isAvatar
                ? _viewModel.DisplayNameFor(request.ObjectId, "Resident")
                : _viewModel.ResolveObjectDisplayName(request.ObjectId)
            : string.Empty;
        var interaction = hasObject && isAvatar == false
            ? _viewModel.ResolveObjectInteraction(request.ObjectId)
            : default;
        var model = WorldObjectContextMenu.Build(new WorldObjectContextMenuInfo(
            HasObject: hasObject,
            IsAvatar: isAvatar,
            IsAttachment: request.IsAttachment,
            HandlesTouch: interaction.HandlesTouch,
            ClickAction: interaction.ClickAction,
            IsSittable: interaction.IsSittable,
            IsSeatedOnSelection: interaction.IsSeatedOnSelection,
            CanFocus: request.FocusPosition is not null,
            AvatarRenderMode: hasObject && isAvatar
                ? _viewModel.AvatarRenderModeFor(request.ObjectId)
                : WorldAvatarRenderMode.Normal));

        // AI-first observability: the built menu is otherwise only reachable through UI Automation.
        // Agents use this to verify object/ground/sky right-click behaviour from /events.
        DiagnosticsHub.Record("context-menu", "World context menu requested.", new
        {
            objectId = hasObject ? request.ObjectId : (Guid?)null,
            isAvatar,
            isAttachment = request.IsAttachment,
            focusPosition = request.FocusPosition is { } focus
                ? new[] { focus.X, focus.Y, focus.Z }
                : null,
            items = model
                .Where(entry => entry.Action != WorldContextMenuAction.Separator)
                .Select(entry => new { action = entry.Action.ToString(), entry.Label, entry.IsEnabled })
                .ToArray(),
        });

        var menu = new ContextMenu();
        foreach (var entry in model)
        {
            if (entry.Action == WorldContextMenuAction.Separator)
            {
                menu.Items.Add(new Separator());
                continue;
            }

            var item = new MenuItem
            {
                Header = entry.Label,
                IsEnabled = entry.IsEnabled,
            };
            if (entry.IsChecked == true)
            {
                item.ToggleType = MenuItemToggleType.Radio;
                item.IsChecked = true;
            }

            item.Click += (_, _) => ExecuteWorldContextAction(sender, request, entry.Action, objectName);
            menu.Items.Add(item);
        }

        menu.Open(WorldViewport);
    }

    private void ExecuteWorldContextAction(
        object? sender,
        WorldViewport.WorldObjectContextRequest request,
        WorldContextMenuAction action,
        string objectName)
    {
        if (_viewModel is null)
        {
            return;
        }

        // An action converts the transient right-click silhouette into a normal selection, matching
        // LLSelectMgr::convertTransient in indra/newview/llselectmgr.cpp.
        if (sender is WorldViewport viewport)
        {
            viewport.PromoteContextSelection();
        }

        switch (action)
        {
            case WorldContextMenuAction.Touch:
                RunInBackground(() => _viewModel.TouchObjectAsync(
                    request.ObjectId,
                    objectName,
                    BuildTouchSurface(request.Surface),
                    announce: false));
                break;
            case WorldContextMenuAction.Sit:
                RunInBackground(() => _viewModel.SitOnObjectAsync(request.ObjectId, objectName));
                break;
            case WorldContextMenuAction.Pay:
                _viewModel.RequestPayAsync(request.ObjectId, objectName, isObject: true);
                break;
            case WorldContextMenuAction.SitHere:
                if (request.ObjectId == Guid.Empty)
                {
                    _viewModel.SitGroundCommand.Execute(null);
                }
                else
                {
                    RunInBackground(() => _viewModel.SitOnObjectAsync(request.ObjectId, objectName));
                }

                break;
            case WorldContextMenuAction.StandUp:
                _viewModel.StandCommand.Execute(null);
                break;
            case WorldContextMenuAction.ZoomIn:
                if (request.FocusPosition is { } focus)
                {
                    WorldViewport.FocusCameraAt(focus);
                }

                break;
            case WorldContextMenuAction.Properties:
                _viewModel.RequestObjectProperties(request.ObjectId, objectName);
                break;
            case WorldContextMenuAction.Profile:
                _viewModel.RequestResidentProfile(request.ObjectId, objectName);
                break;
            case WorldContextMenuAction.RenderNormal:
                _viewModel.SetAvatarRenderMode(request.ObjectId, WorldAvatarRenderMode.Normal);
                break;
            case WorldContextMenuAction.RenderAlways:
                _viewModel.SetAvatarRenderMode(request.ObjectId, WorldAvatarRenderMode.AlwaysRender);
                break;
            case WorldContextMenuAction.RenderNever:
                _viewModel.SetAvatarRenderMode(request.ObjectId, WorldAvatarRenderMode.NeverRender);
                break;
        }
    }

    private static TouchSurfaceInfo? BuildTouchSurface(WorldViewport.WorldObjectContextSurface? surface)
    {
        if (surface is not { } picked)
        {
            return null;
        }

        return new TouchSurfaceInfo(
            new Vector3(picked.UvCoordinate.X, picked.UvCoordinate.Y, 0),
            new Vector3(picked.StCoordinate.X, picked.StCoordinate.Y, 0),
            picked.FaceIndex,
            Vector3.Zero,
            Vector3.UnitZ,
            Vector3.UnitX);
    }

    /// <summary>
    /// Touches a HUD prim clicked with the left button. HUD scripts drive their buttons from the grab/release
    /// pair, so a plain click forwards the picked child prim's id to the session; the viewport has already
    /// selected the prim through the normal selection path.
    /// </summary>
    private void OnWorldObjectTouchRequested(object? sender, WorldViewport.WorldObjectTouchRequest request)
    {
        if (_viewModel is null || request.ObjectId == Guid.Empty)
        {
            return;
        }

        var name = _viewModel.ResolveObjectDisplayName(request.ObjectId);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = "HUD object";
        }

        // Scripts use llDetectedTouchFace/ST to identify the button on the touched prim. ST is the
        // face's surface coordinate with the origin at the bottom-left (the interpolated mesh UV, the
        // same value the viewer's pick produces); UV is the texture-space coordinate after the face's
        // texture transform, which is what llDetectedTouchUV reports.
        var uv = new Vector3(request.UvCoordinate.X, request.UvCoordinate.Y, 0);
        var st = new Vector3(request.StCoordinate.X, request.StCoordinate.Y, 0);
        var surface = new TouchSurfaceInfo(
            uv,
            st,
            request.FaceIndex,
            Vector3.Zero,
            Vector3.UnitZ,
            Vector3.UnitX);
        RunInBackground(() => _viewModel.TouchObjectAsync(request.ObjectId, name, surface, announce: false));
    }

    private void OnInventoryRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_inventoryWindow is not null)
        {
            _inventoryWindow.Activate();
            return;
        }

        _inventoryWindow = new InventoryWindow(_viewModel);
        _inventoryWindow.Closed += (_, _) => _inventoryWindow = null;
        _inventoryWindow.Show(this);
    }

    private void OnMapRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_mapWindow is not null)
        {
            _mapWindow.Activate();
            return;
        }

        _mapWindow = new MapWindow(_viewModel);
        _mapWindow.Closed += (_, _) => _mapWindow = null;
        _mapWindow.Show(this);
    }

    private void OnMapFocusRequested(object? sender, LandmarkTarget target)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_mapWindow is null)
        {
            _mapWindow = new MapWindow(_viewModel, target);
            _mapWindow.Closed += (_, _) => _mapWindow = null;
            _mapWindow.Show(this);
            return;
        }

        _mapWindow.Activate();
        _ = _mapWindow.FocusLandmarkAsync(target);
    }

    private void OnAttachmentsRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_attachmentsWindow is not null)
        {
            _attachmentsWindow.Activate();
            return;
        }

        _attachmentsWindow = new AttachmentsWindow(_viewModel);
        _attachmentsWindow.Closed += (_, _) => _attachmentsWindow = null;
        _attachmentsWindow.Show(this);
    }

    private void OnObjectsRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_objectsWindow is not null)
        {
            _objectsWindow.Activate();
            return;
        }

        _objectsWindow = new ObjectsWindow(_viewModel);
        _objectsWindow.Closed += (_, _) => _objectsWindow = null;
        _objectsWindow.Show(this);
    }

    private void OnSearchRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_searchWindow is not null)
        {
            _searchWindow.Activate();
            return;
        }

        _searchWindow = new SearchWindow(_viewModel);
        _searchWindow.Closed += (_, _) => _searchWindow = null;
        _searchWindow.Show(this);
    }

    private async void OnAddFriendRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        var name = await new TextPromptWindow(
            "Add friend",
            "Resident name (First Last)").ShowDialog<string?>(this);
        if (!string.IsNullOrWhiteSpace(name))
        {
            var reason = await RequestPrompts.AskReasonAsync(
                this,
                "Add friend",
                $"Message to {name} (optional)",
                "Would you like to be friends?");
            if (reason is not null)
            {
                await _viewModel.OfferFriendshipByNameAsync(name, reason);
            }
        }
    }

    private void OnMutesRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_mutesWindow is not null)
        {
            _mutesWindow.Activate();
            return;
        }

        _mutesWindow = new MutesWindow(_viewModel);
        _mutesWindow.Closed += (_, _) => _mutesWindow = null;
        _mutesWindow.Show(this);
    }

    private void OnUploadRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_uploadWindow is not null)
        {
            _uploadWindow.Activate();
            return;
        }

        _uploadWindow = new UploadWindow(_viewModel);
        _uploadWindow.Closed += (_, _) => _uploadWindow = null;
        _uploadWindow.Show(this);
    }

    private void OnGroupInfoRequested(object? sender, MainViewModel.GroupRequest request)
    {
        ShowGroupWindow(request, initialTab: 0);
    }

    private void OnGroupNoticesRequested(object? sender, MainViewModel.GroupRequest request)
    {
        ShowGroupWindow(request, initialTab: 2);
    }

    private void ShowGroupWindow(MainViewModel.GroupRequest request, int initialTab)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_groupWindows.TryGetValue(request.GroupId, out var existing))
        {
            existing.Activate();
            existing.SelectTab(initialTab);
            return;
        }

        var window = new GroupWindow(_viewModel, request.GroupId, request.Name, initialTab);
        _groupWindows[request.GroupId] = window;
        window.Closed += (_, _) => _groupWindows.Remove(request.GroupId);
        window.Show(this);
    }

    private void OnPayRequested(object? sender, MainViewModel.PayRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        EnqueueInteraction(async () =>
        {
            var suggested = request.SuggestedAmount > 0
                ? request.SuggestedAmount
                : request.IsObject ? _viewModel.GetObjectPayPrice(request.TargetId) : 0;
            var window = new PayWindow(request.TargetName, _viewModel.BalanceText, suggested);
            var result = await window.ShowDialog<PayWindowResult?>(this);
            if (result is not null)
            {
                await _viewModel.PayAsync(request, result.Amount, result.Description);
            }
        });
    }

    private void OnFriendshipOfferReceived(object? sender, FriendshipOfferEvent offer)
    {
        if (_viewModel is null)
        {
            return;
        }

        EnqueueInteraction(async () =>
        {
            var (accept, block) = await ShowOfferWithBlockAsync(
                "Friendship offer",
                $"{offer.SenderName} wants to be your friend",
                string.IsNullOrWhiteSpace(offer.Text) ? "No message was included." : offer.Text,
                offer.IsOffline ? "This offer was delivered offline." : string.Empty);
            if (block == true)
            {
                await _viewModel.RespondToFriendshipOfferAsync(offer, accept: false);
                await _viewModel.BlockResidentAsync(offer.SenderId, offer.SenderName, confirm: false);
                return;
            }

            await _viewModel.RespondToFriendshipOfferAsync(offer, accept);
        });
    }

    private void OnGroupInvitationReceived(object? sender, GroupInvitationEvent invitation)
    {
        if (_viewModel is null)
        {
            return;
        }

        EnqueueInteraction(async () =>
        {
            var payable = invitation.Fee > 0;
            var message = (string.IsNullOrWhiteSpace(invitation.Text) ? "You are invited to join a group." : invitation.Text)
                + (payable
                    ? $"\n\nJoining costs L${invitation.Fee}. Paid group invitations cannot be accepted by this viewer; decline and join through the official viewer if you want to pay."
                    : "\n\nJoining is free.");
            var accept = await ShowOfferAsync(
                "Group invitation",
                $"{invitation.SenderName} invites you to a group",
                message,
                showAccept: !payable,
                acceptLabel: "Join group");
            await _viewModel.RespondToGroupInvitationAsync(invitation, accept);
        });
    }

    private void OnInventoryOfferReceived(object? sender, InventoryOfferEvent offer)
    {
        if (_viewModel is null)
        {
            return;
        }

        EnqueueInteraction(async () =>
        {
            var accept = await ShowOfferAsync(
                "Inventory offer",
                $"{offer.SenderName} offers you an item",
                string.IsNullOrWhiteSpace(offer.Text) ? "An inventory item was offered." : offer.Text,
                $"Asset type {offer.AssetType}. Accept to move it into your inventory.",
                acceptLabel: "Accept into inventory");
            await _viewModel.RespondToInventoryOfferAsync(offer, accept);
        });
    }

    private void OnCallingCardOfferReceived(object? sender, CallingCardOfferedEvent offer)
    {
        if (_viewModel is null)
        {
            return;
        }

        EnqueueInteraction(async () =>
        {
            var name = string.IsNullOrWhiteSpace(offer.SourceName) ? "A resident" : offer.SourceName;
            var accept = await ShowOfferAsync(
                "Calling card",
                $"{name} offers you a calling card",
                "Accepting adds the calling card to your inventory.",
                acceptLabel: "Accept calling card");
            await _viewModel.RespondToCallingCardAsync(offer, accept);
        });
    }

    private void OnConferenceInvitationReceived(object? sender, ConferenceInvitationEvent invitation)
    {
        if (_viewModel is null)
        {
            return;
        }

        EnqueueInteraction(async () =>
        {
            var accept = await ShowOfferAsync(
                "Conference invitation",
                $"{invitation.SenderName} invites you to a conference",
                string.IsNullOrWhiteSpace(invitation.InitialText) ? "Join the conference chat?" : invitation.InitialText,
                acceptLabel: "Join conference");
            if (accept)
            {
                await _viewModel.AcceptConferenceInvitationAsync(invitation);
            }
            else
            {
                await _viewModel.DeclineConferenceInvitationAsync(invitation);
            }
        });
    }

    private void OnTeleportOfferReceived(object? sender, TeleportMessageEvent offer)
    {
        if (_viewModel is null)
        {
            return;
        }

        EnqueueInteraction(async () =>
        {
            if (offer.Kind == TeleportMessageKind.Request)
            {
                var (sendOffer, block) = await ShowOfferWithBlockAsync(
                    "Teleport request",
                    $"{offer.SenderName} wants to teleport to you",
                    string.IsNullOrWhiteSpace(offer.Text) ? "No message was included." : offer.Text,
                    acceptLabel: "Send teleport offer");
                if (block == true)
                {
                    await _viewModel.BlockResidentAsync(offer.SenderId, offer.SenderName, confirm: false);
                    return;
                }

                if (sendOffer == true)
                {
                    await _viewModel.OfferTeleportToAsync(
                        offer.SenderId,
                        offer.SenderName,
                        "Here is the teleport you requested.");
                }
                else
                {
                    _viewModel.AddSystemNotice($"Teleport request from {offer.SenderName} declined.", ChatMessageKind.System);
                }

                return;
            }

            var destination = offer.RegionPosition is { } position
                ? $"Destination: {position.X:0}, {position.Y:0}, {position.Z:0}."
                : string.Empty;
            var (accept, blocked) = await ShowOfferWithBlockAsync(
                "Teleport offer",
                $"{offer.SenderName} offers you a teleport",
                string.IsNullOrWhiteSpace(offer.Text) ? destination : $"{offer.Text}\n\n{destination}",
                offer.RequiresMaturityIncrease
                    ? "This destination requires raising your maturity preference."
                    : string.Empty,
                acceptLabel: "Teleport now");
            if (blocked == true)
            {
                await _viewModel.DeclineTeleportOfferAsync(offer);
                await _viewModel.BlockResidentAsync(offer.SenderId, offer.SenderName, confirm: false);
                return;
            }

            if (accept)
            {
                await _viewModel.AcceptTeleportOfferAsync(offer);
            }
            else
            {
                await _viewModel.DeclineTeleportOfferAsync(offer);
            }
        });
    }

    private void OnSimulatorAlertReceived(object? sender, SimulatorAlertEvent alert)
    {
        EnqueueInteraction(async () =>
        {
            await ShowOfferAsync(
                "Region alert",
                "The region sent an alert",
                alert.Message,
                showAccept: true,
                showDecline: false,
                acceptLabel: "OK");
        });
    }

    private void OnDisconnectedNoticeRequested(object? sender, string reason)
    {
        if (_viewModel is null)
        {
            return;
        }

        var window = new DisconnectedWindow(_viewModel, reason);
        window.Show(this);
        window.Activate();
    }

    private void OnLoadUrlReceived(object? sender, LoadUrlRequestedEvent request)
    {
        EnqueueInteraction(async () =>
        {
            var open = await ShowOfferAsync(
                "Web page request",
                $"{request.ObjectName} wants to open a web page",
                $"{request.Message}\n\n{request.Url}",
                "Only open this page if you trust the object's owner. Opening a page can reveal that you visited it.",
                acceptLabel: "Open page",
                declineLabel: "Not now");
            if (open)
            {
                await OpenWebPageAsync(request.Url);
            }
        });
    }

    private void OnUrlFloaterReceived(object? sender, UrlFloaterRequestedEvent request)
    {
        EnqueueInteraction(async () =>
        {
            var open = await ShowOfferAsync(
                "Web page request",
                "The region wants to open a web page",
                request.Url,
                "Only open this page if you trust the region.",
                acceptLabel: "Open page",
                declineLabel: "Not now");
            if (open)
            {
                await OpenWebPageAsync(request.Url);
            }
        });
    }

    private async Task OpenWebPageAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            _viewModel?.Announcer.Announce("The requested web address is not a valid HTTP or HTTPS address.", AnnouncementPriority.Assertive);
            return;
        }

        var launcher = TopLevel.GetTopLevel(this)?.Launcher;
        if (launcher is null)
        {
            _viewModel?.Announcer.Announce("This platform cannot open a web browser from the viewer.", AnnouncementPriority.Assertive);
            return;
        }

        try
        {
            await launcher.LaunchUriAsync(uri);
            _viewModel?.Announcer.Announce("Opened the web page in the default browser.", AnnouncementPriority.Polite);
        }
        catch (Exception exception)
        {
            _viewModel?.Announcer.Announce($"Could not open the web page: {exception.Message}", AnnouncementPriority.Assertive);
        }
    }
}
