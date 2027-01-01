using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Audio;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>
/// The whole screen: Second Life in text only or the 3D world with its controls, over either a page such as a chat, over
/// that the sign-in form while nobody is signed in, and questions on top of everything.
/// </summary>
internal sealed class PhoneScreen : Panel
{
    // The offline scene has nobody to sign in, but its world wants to be seen
    internal static readonly bool IsFixture = ViewerTestHooks.Enabled && Environment.GetEnvironmentVariable("LIBFOPSLOP_WORLD_FIXTURE") == "1";

    // From here on a bar at the side costs less than one below, and a list and a chat fit next to each other
    private const double WideWidth = 600;
    private const double TwoPanesWidth = 700;
    private const double ListWidth = HomeScreen.RailWidth + 300;

    private readonly MainViewModel _viewModel;
    private readonly CoverablePanel _over = new();
    private readonly Panel _safe = new();
    private readonly WorldControls _controls;
    private readonly HomeScreen _home;
    private readonly Decorator _page = new();
    private readonly StatusStrips _pageStrips;
    private readonly DockPanel _pageFrame = new();
    private bool _wasIn;
    private readonly Stack<Control> _pagesBelow = [];
    private readonly PhoneToast _toast = new();
    private LinkTarget? _linkAfterSignIn;
    private readonly MessageBanner _banner;
    private readonly SignInPanel _signIn;
    private readonly CardStack _cards;
    private readonly PhoneQuestions _questions;
    private readonly PhonePayments _payments;
    private readonly PersonPages _personPages;
    private readonly ChatMenus _chatMenus;
    private readonly PlacePages _placePages;
    private readonly ItemPages _itemPages;
    private readonly NoticePages _noticePages;
    private readonly PhoneMusic _music;
    private readonly PhoneVoice _voice;
    private WorldLayer? _worldLayer;
    private ChatList? _homeChats;
    private bool _isTyping;
    private bool _isTakingPicture;
    private string _toldRegion = string.Empty;
    private TopLevel? _topLevel;
    private bool _isInFront = true;
    private Size _room;

    public PhoneScreen(MainViewModel viewModel, PhoneMusic music, PhoneVoice voice)
    {
        _viewModel = viewModel;
        _music = music;
        _voice = voice;
        _cards = new CardStack { HoldsBack = () => viewModel.IsDoNotDisturb };
        _personPages = new PersonPages(OpenChatWith, OpenProfile, OpenGroup, Give, (id, name) => ShowPage(new PicturePanel(viewModel, id, name, ClosePage)), OpenPick, voice, OpenVoice,
            (id, name) => _cards.Show(VoicePanel.VoiceOf(viewModel, id, name)),
            (id, name) => OpenMap(MapGoal.OfFriend(viewModel, id, name)));
        _placePages = new PlacePages(GoTo, place => OpenMap(MapGoal.Of(_viewModel, place)), CopyLink, OpenPage);
        _itemPages = new ItemPages(viewModel, _cards, _placePages, _personPages, ShowPage, ClosePage, LeaveForPlace, _toast.Tell);
        _noticePages = new NoticePages(viewModel, _placePages, OpenGroup, ShowPage, ClosePage);
        _chatMenus = new ChatMenus(viewModel, _cards, OpenChatPeople, OpenGroup, OpenPeople, chat => _ = AddPeopleAsync(chat));
        _questions = new PhoneQuestions(viewModel, voice, _cards, _itemPages, OpenProfile, ShowSelectedChat);
        _payments = new PhonePayments(viewModel, _cards, _toast.Tell);
        viewModel.PickResidentsAsync = picker => PickPeopleAsync(picker);
        Background = PhoneStyle.Page;
        // The world goes behind the bars of the system, what is read and tapped does not
        TopLevel.SetAutoSafeAreaPadding(this, false);

        _controls = new WorldControls(viewModel, voice, OpenVoice, ShowMenu, OpenChats, CloseWorld);
        _home = new HomeScreen(viewModel, new VoiceBar(voice, OpenVoice), ContentOf, OpenWorld);
        _signIn = new SignInPanel(viewModel, _cards);
        _cards.Chosen += _toast.Expect;
        _cards.AsideChanged += () =>
        {
            var count = _cards.Aside.Count;
            if (count > _home.Waiting)
            {
                _toast.Tell("You can answer it later, under Chats.");
            }

            _home.Waiting = _controls.Waiting = count;
        };
        _cards.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty)
            {
                _over.IsCovered = _cards.IsVisible;
            }
        };
        _safe.Children.Add(_home);
        // Over the world everything is dark, also what the theme draws: the box to write in, a button while it is pressed
        _safe.Children.Add(new ThemeVariantScope { RequestedThemeVariant = ThemeVariant.Dark, Child = _controls });
        _pageStrips = new StatusStrips(viewModel, new VoiceBar(voice, OpenVoice)) { Margin = new Thickness(12, 0) };
        DockPanel.SetDock(_pageStrips, Dock.Top);
        _pageFrame.Children.Add(_pageStrips);
        _pageFrame.Children.Add(_page);
        _safe.Children.Add(_pageFrame);
        _safe.Children.Add(_signIn);
        _safe.Children.Add(_toast);
        _banner = new MessageBanner(ShowChat);
        _safe.Children.Add(_banner);
        _over.Children.Add(_safe);
        Children.Add(_over);
        Children.Add(_cards);

        if (viewModel.IsTextOnly == false)
        {
            OpenWorld();
        }

        _safe.SizeChanged += (_, e) =>
        {
            _home.IsWide = e.NewSize.Width >= WideWidth;
            ShowControls();
        };
        ShowState();
    }

    /// <summary>The 3D view while there is one.</summary>
    public WorldView? World => _worldLayer?.World;

    public void Tell(string text) => _toast.Tell(text);

    public void Ask(PhoneCard card) => _cards.Show(card);

    public Task<bool> AskForMusicAsync(UrlPermissionRequest request) => _questions.AskForMusicAsync(request);

    /// <summary>What the viewer has to say.</summary>
    public void Hear(Announcement announcement)
    {
        // A line at the top says already that the connection was lost and comes back
        if (_viewModel.State == SessionState.Disconnecting && _viewModel.CanReconnect && _viewModel.ReconnectAutomatically)
        {
            return;
        }

        // So does one about the silence
        if (announcement.Text == MainViewModel.SilenceStartedText)
        {
            return;
        }

        _toast.Hear(announcement);
    }

    /// <summary>Whether somebody can see the app.</summary>
    public void SetInFront(bool isInFront)
    {
        _isInFront = isInFront;
        if (isInFront == false)
        {
            // The finger that held it will not be seen lifting
            _controls.LetGo();
        }

        ShowControls();
    }

    /// <summary>
    /// Behind other apps there is no surface, and Avalonia then measures for one pixel, arranges for the whole screen and does
    /// not measure again afterwards: whatever changed meanwhile would lie across everything else.
    /// </summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        if (_room == default || (availableSize.Width > 1 && availableSize.Height > 1))
        {
            _room = availableSize;
        }

        return base.MeasureOverride(_room);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _viewModel.PropertyChanged += OnChanged;
        _viewModel.MessagePopupRequested += OnMessage;
        _questions.Attach();
        _payments.Attach();
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null)
        {
            _topLevel.BackRequested += OnBack;
            _topLevel.ScalingChanged += OnScalingChanged;
            if (_topLevel.InsetsManager is { } insets)
            {
                insets.DisplayEdgeToEdgePreference = true;
                insets.SafeAreaChanged += OnSafeAreaChanged;
            }

            if (_topLevel.InputPane is { } keyboard)
            {
                keyboard.StateChanged += OnKeyboardChanged;
            }
        }

        KeepClear();
        ShowState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _viewModel.PropertyChanged -= OnChanged;
        _viewModel.MessagePopupRequested -= OnMessage;
        _questions.Detach();
        _payments.Detach();
        if (_topLevel is not null)
        {
            _topLevel.BackRequested -= OnBack;
            _topLevel.ScalingChanged -= OnScalingChanged;
            if (_topLevel.InsetsManager is { } insets)
            {
                insets.SafeAreaChanged -= OnSafeAreaChanged;
            }

            if (_topLevel.InputPane is { } keyboard)
            {
                keyboard.StateChanged -= OnKeyboardChanged;
            }
        }

        _topLevel = null;
    }

    private void OnScalingChanged(object? sender, EventArgs e) => KeepClear();

    private void OnSafeAreaChanged(object? sender, SafeAreaChangedArgs e) => KeepClear();

    private void OnKeyboardChanged(object? sender, InputPaneStateEventArgs e) => KeepClear();

    /// <summary>Keeps what is read and tapped clear of the system's bars, the camera hole and the keyboard.</summary>
    private void KeepClear()
    {
        var safe = _topLevel?.InsetsManager?.SafeAreaPadding ?? default;
        // Its height is told without the bar below it
        var keyboard = _topLevel?.InputPane is { State: InputPaneState.Open } pane ? pane.OccludedRect.Height : 0;
        if (_isTyping && keyboard == 0)
        {
            // Put away with its own key: the stick comes back with that one step
            _controls.StopWriting();
        }

        _home.IsTyping = _isTyping = keyboard > 0;
        _safe.Margin = _cards.Covered = new Thickness(safe.Left, safe.Top, safe.Right, safe.Bottom + keyboard);
        ShowControls();
    }

    private void OnBack(object? sender, RoutedEventArgs e)
    {
        if (_cards.HasCard)
        {
            _cards.Dismiss();
            e.Handled = true;
        }
        else if (_page.Child is not null)
        {
            if (_page.Child is not IGoesBack page || page.GoBack() == false)
            {
                ClosePage();
            }

            e.Handled = true;
        }
        else if (_controls.IsVisible)
        {
            if (_controls.IsWriting)
            {
                _controls.StopWriting();
            }
            else
            {
                CloseWorld();
            }

            e.Handled = true;
        }
        else if ((_home.IsVisible && _home.GoBack()) || (_signIn.IsVisible && _signIn.GoBack()))
        {
            e.Handled = true;
        }
        else if (MainActivity.Current?.MoveTaskToBack(true) == true)
        {
            // As Android itself does since version 12: the screen is kept for coming back, instead of being made anew
            e.Handled = true;
        }
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.State) && _viewModel.State == SessionState.Disconnected)
        {
            // Whether it is signed in again by itself is known a moment later
            Dispatcher.UIThread.Post(ShowState, DispatcherPriority.Send);
        }
        else if (e.PropertyName is nameof(MainViewModel.State) or nameof(MainViewModel.IsReconnecting))
        {
            ShowState();
        }
        else if (e.PropertyName == nameof(MainViewModel.RegionSummary))
        {
            TellArrival();
        }
        else if (e.PropertyName == nameof(MainViewModel.CurrentWorldFrameRateCap) && _viewModel.IsWorldViewVisible)
        {
            MainActivity.LimitRefreshRate(_viewModel.CurrentWorldFrameRateCap);
        }
    }

    /// <summary>Without the 3D world nothing else shows that a teleport is over.</summary>
    private void TellArrival()
    {
        var region = _viewModel.IsConnected ? _viewModel.RegionSummary : string.Empty;
        if (_worldLayer is null && region.Length > 0 && _toldRegion.Length > 0 && region != _toldRegion && _viewModel.IsReconnecting == false)
        {
            _toast.Tell($"You are now in {region}.");
        }

        _toldRegion = region;
    }

    private void ShowState()
    {
        // While a lost connection comes back by itself everything stays in its place, with a line about it at the top
        var isComingBack = _wasIn && _viewModel.IsReconnecting;
        var isIn = IsFixture || isComingBack || _viewModel.State is SessionState.Connected or SessionState.Disconnecting;
        _wasIn = isIn;
        if (isComingBack)
        {
            _controls.LetGo();
            _cards.ForgetOffers();
        }

        _signIn.IsVisible = isIn == false;
        if (_viewModel.State == SessionState.Connected && MainActivity.Current is { } activity)
        {
            PhoneNotifications.AskPermission(activity);
        }

        if (isIn == false)
        {
            _banner.Hide();
            _controls.LetGo();
            CloseAllPages();
            _cards.ForgetOffers();
            _home.Clear();
        }
        else
        {
            _home.ShowFirst();
            if (_viewModel.State == SessionState.Connected && _linkAfterSignIn is { } link)
            {
                _linkAfterSignIn = null;
                _ = ShowLinkAsync(link);
            }
        }

        // Signing out ends it, a lost connection that comes back by itself does not
        if (_viewModel.State == SessionState.Disconnected && _viewModel.IsReconnecting == false && _viewModel.Settings.StartsInWorld == false)
        {
            CloseWorld();
        }

        ShowControls();
    }

    private Control ContentOf(HomeTab tab)
    {
        // A chat next to the list belongs to the list
        CloseAllPages();
        var content = MakeContent(tab);
        _homeChats = content as ChatList;
        return content;
    }

    private Control MakeContent(HomeTab tab) => tab switch
    {
        HomeTab.People => new PeoplePanel(_viewModel, _cards, null, _personPages, OpenGroupChat),
        HomeTab.Places => new PlacesPanel(_viewModel, _cards, null, _placePages, _toast.Expect, OpenMap, _music),
        HomeTab.You => new YouPanel(_viewModel, () => OpenProfile(_viewModel.SelfId, _viewModel.SelfName), OpenOutfits, OpenGestures, OpenThings, OpenPayments, OpenSettings, AskSignOut),
        _ => new ChatList(_viewModel, _cards, _chatMenus, null, ShowChat, () => _ = WriteToSomebodyAsync(), _noticePages.OpenReceived, SearchChats),
    };

    public void OpenWorld()
    {
        if (_worldLayer is not null)
        {
            return;
        }

        CloseAllPages();
        _worldLayer = new WorldLayer(_viewModel, _cards, _personPages);
        Children.Insert(0, _worldLayer);
        _viewModel.IsTextOnly = false;
        _voice.SetWorldOpen(true);
        ShowControls();
    }

    public void CloseWorld()
    {
        if (_worldLayer is null)
        {
            return;
        }

        _controls.LetGo();
        _controls.StopWriting();
        ReleaseWorld();
        _viewModel.IsTextOnly = true;
        _voice.SetWorldOpen(false);
        ShowControls();
    }

    /// <summary>Android makes the screen anew: the view model lives on and must not keep the 3D view and the pages of this one.</summary>
    public void Release()
    {
        ReleaseWorld();
        DropPages();
    }

    private void ReleaseWorld()
    {
        if (_worldLayer is not { } layer)
        {
            return;
        }

        _worldLayer = null;
        // Off the screen first: that frees what the graphics chip holds
        Children.Remove(layer);
        layer.World.Release();
        layer.Children.Clear();
        PhoneStyle.ForgetGone(layer);
        PhoneStyle.ForgetGone(this);
    }

    private void ShowControls()
    {
        var isPage = _page.Child is not null;
        var isFree = _signIn.IsVisible == false && isPage == false;
        _controls.IsVisible = isFree && _worldLayer is not null;
        // On a wide screen the list stays next to the chat, except while typing takes half of the height
        var isBeside = _worldLayer is null && _signIn.IsVisible == false && _page.Child is ChatPanel && _isTyping == false && _safe.Bounds.Width >= TwoPanesWidth;
        _home.IsVisible = isBeside || (isFree && _worldLayer is null);
        _home.Width = isBeside ? ListWidth : double.NaN;
        _home.HorizontalAlignment = isBeside ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        _pageFrame.Margin = new Thickness(isBeside ? ListWidth : 0, 0, 0, 0);
        _pageFrame.IsVisible = isPage;
        // The list next to it has its own
        _pageStrips.IsVisible = isBeside == false;
        if (_homeChats is not null)
        {
            _homeChats.Shown = isBeside ? _viewModel.SelectedConversation : null;
        }

        // Clear of the stick over the world, and of the line to write in on a page
        _toast.VerticalAlignment = _controls.IsVisible ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        if (_controls.IsVisible)
        {
            _banner.Hide();
        }

        // There is no world to see until the connection is back
        _over.Background = _controls.IsVisible && _viewModel.IsReconnecting == false ? null : PhoneStyle.Page;
        // Android goes on giving out frames for a while after the app has left the screen, and behind a page nobody sees
        // the world. Behind the sign-in form it draws: its shaders are compiled meanwhile.
        var isSeen = _worldLayer is not null && _isInFront && isPage == false && (_viewModel.IsReconnecting && _signIn.IsVisible == false) == false;
        if (World is { } world)
        {
            world.IsHeld = isSeen == false;
        }

        _viewModel.IsWorldViewVisible = isSeen;
        MainActivity.KeepScreenOn(isSeen);
        MainActivity.LimitRefreshRate(isSeen ? _viewModel.CurrentWorldFrameRateCap : 0);
        ShowBars();
    }

    /// <summary>
    /// Android's clock and battery: dark on a light page, light over the world and on a dark page. Avalonia sets them by
    /// the app's theme alone and keeps its manager to itself, so its property is set by name.
    /// </summary>
    private void ShowBars()
    {
        if (_topLevel?.InsetsManager is not { } insets)
        {
            return;
        }

        var isOnLight = PhoneStyle.Look.IsLight && _over.Background is not null;
        try
        {
            insets.GetType().GetProperty("SystemBarTheme")?.SetValue(insets, isOnLight ? SystemBarTheme.Light : SystemBarTheme.Dark);
        }
        catch (Exception exception) when (exception is ArgumentException or System.Reflection.TargetException or System.Reflection.TargetInvocationException or MethodAccessException)
        {
            // A later Avalonia may name it otherwise: the bars then follow the theme, which is right everywhere but over the world
        }
    }

    private void ShowPage(Control page)
    {
        _controls.LetGo();
        if (_page.Child is { } below)
        {
            if (below is ChatPanel chat)
            {
                chat.Covered = _viewModel.SelectedConversation;
            }

            LeaveChat();
            _pagesBelow.Push(below);
        }

        _page.Child = page;
        ShowControls();
    }

    /// <summary>Back to the page it was opened from, or to the world.</summary>
    private void ClosePage()
    {
        LeaveChat();
        var closed = _page.Child;
        _pagesBelow.TryPop(out var below);
        if (below is ChatPanel { Covered: { } covered })
        {
            if (_viewModel.Conversations.Contains(covered))
            {
                _viewModel.SelectedConversation = covered;
            }
            else
            {
                // It was closed meanwhile, and must not come back as nearby chat
                _pagesBelow.TryPop(out below);
            }
        }

        _page.Child = below;
        PhoneStyle.ForgetGone(_page);
        // Not before: who waits for its answer looks whether it is still open
        (closed as IReleasable)?.Release();
        // Takes the keyboard away with the box that was typed in
        _topLevel?.FocusManager?.Focus(null);
        ShowControls();
    }

    private void CloseAllPages()
    {
        DropPages();
        ClosePage();
    }

    /// <summary>None of the open pages is come back to.</summary>
    private void DropPages()
    {
        LeaveChat();
        IReleasable[] closed = [.. _pagesBelow.Append(_page.Child).OfType<IReleasable>()];
        _pagesBelow.Clear();
        _page.Child = null;
        PhoneStyle.ForgetGone(_page);
        foreach (var page in closed)
        {
            page.Release();
        }
    }

    /// <summary>What is selected counts as read, and with the page closed nobody reads it. Nearby chat stands over the world.</summary>
    private void LeaveChat()
    {
        if (_page.Child is ChatPanel && _viewModel.Conversations.FirstOrDefault(static conversation => conversation.Kind == ConversationKind.Nearby) is { } nearby)
        {
            _viewModel.SelectedConversation = nearby;
        }
    }

    private void OpenChatWith(Guid id, string name)
    {
        _viewModel.OpenDirectMessage(id, name);
        // It may not be allowed, see RLV
        if (_viewModel.SelectedConversation is { } chat && chat.TargetId == id)
        {
            ShowChat(chat);
        }
    }

    /// <summary>The view model has chosen a chat by itself; as long as it is not on the screen it must not count as read.</summary>
    private void ShowSelectedChat()
    {
        if (_viewModel.SelectedConversation is { Kind: not ConversationKind.Nearby } chat)
        {
            ShowChat(chat);
        }
    }

    private void OpenGroupChat(GroupViewModel group)
    {
        _ = _viewModel.OpenGroupChatAsync(group);
        if (_viewModel.SelectedConversation is { } chat && chat.TargetId == group.GroupId)
        {
            ShowChat(chat);
        }
    }

    /// <summary>
    /// A message that is told about. Behind other apps Android tells it; here it is shown unless its chat is being read.
    /// Over the 3D world the line itself stands for a while, next to the button that opens the chats.
    /// </summary>
    private void OnMessage(object? sender, MessagePopupRequest request)
    {
        var isRead = _page.Child is ChatPanel && ReferenceEquals(_viewModel.SelectedConversation, request.Conversation);
        if (_isInFront && _signIn.IsVisible == false && _controls.IsVisible == false && isRead == false)
        {
            _banner.Show(request.Conversation, request.Message, MessageParts.Text(request.Message.MessageText, request.Message.Links, _viewModel.ChatLinkNames));
        }
    }

    private void ShowChat(ConversationViewModel chat)
    {
        _banner.HideFor(chat);
        // Back leads to the list of chats, however this one was opened, and never through a row of chats
        if (_worldLayer is null)
        {
            DropPages();
            _home.Show(HomeTab.Chats);
        }
        else if (_page.Child is not ChatList)
        {
            DropPages();
            ShowPage(new ChatList(_viewModel, _cards, _chatMenus, ClosePage, ShowChat, () => _ = WriteToSomebodyAsync(), _noticePages.OpenReceived, SearchChats));
        }

        _viewModel.SelectedConversation = chat;
        ShowPage(new ChatPanel(_viewModel, _cards, _chatMenus, ClosePage, _personPages, _placePages, _itemPages));
    }

    /// <summary>Where the user is: the tab and, when one is open, the chat. For a screen that is made again in other colours.</summary>
    internal (HomeTab Tab, Guid? Chat) Place =>
        (_home.Shown ?? HomeTab.Chats, _page.Child is ChatPanel ? _viewModel.SelectedConversation?.TargetId : null);

    /// <summary>The offers that wait for an answer here, for the screen that takes this one's place.</summary>
    internal IReadOnlyList<(object Key, bool IsAside)> Offers => _cards.Offers;

    internal void AskAgain(IReadOnlyList<(object Key, bool IsAside)> offers)
    {
        _cards.StartAside(offers.Where(static offer => offer.IsAside).Select(static offer => offer.Key));
        _questions.AskAgain(offers.Select(static offer => offer.Key));
    }

    /// <summary>Puts a new screen where the old one was.</summary>
    internal void Return((HomeTab Tab, Guid? Chat) place)
    {
        if (_signIn.IsVisible)
        {
            return;
        }

        if (_worldLayer is null)
        {
            _home.Show(place.Tab);
        }

        if (place.Chat is { } chat)
        {
            OpenConversation(chat);
        }
    }

    /// <summary>From a notification.</summary>
    public void OpenConversation(Guid target)
    {
        if (_signIn.IsVisible == false && _viewModel.Conversations.FirstOrDefault(conversation => conversation.TargetId == target) is { } conversation)
        {
            ShowChat(conversation);
        }
    }

    /// <summary>From a notification.</summary>
    public void OpenNotice(Guid id)
    {
        if (_signIn.IsVisible == false && _viewModel.Notifications.GroupNotices.FirstOrDefault(entry => entry.Id == id) is { } entry)
        {
            CloseAllPages();
            _noticePages.OpenReceived();
            _noticePages.Open(entry);
        }
    }

    /// <summary>The list of chats; with nearby chat alone there is nothing to choose from.</summary>
    private void OpenChats()
    {
        if (_cards.Aside.Count == 0 && _viewModel.Notifications.GroupNotices.Count == 0 && _viewModel.Conversations is [{ Kind: ConversationKind.Nearby } nearby])
        {
            ShowChat(nearby);
        }
        else
        {
            ShowPage(new ChatList(_viewModel, _cards, _chatMenus, ClosePage, ShowChat, () => _ = WriteToSomebodyAsync(), _noticePages.OpenReceived, SearchChats));
        }
    }

    private void OpenPeople()
    {
        if (_worldLayer is null)
        {
            CloseAllPages();
            _home.Show(HomeTab.People);
        }
        else
        {
            ShowPage(new PeoplePanel(_viewModel, _cards, ClosePage, _personPages, OpenGroupChat));
        }
    }

    private void OpenProfile(Guid id, string name)
    {
        // It is told by the page itself
        _toast.Forget();
        ShowPage(new ProfilePanel(_viewModel, _cards, id, name, _personPages, _placePages, ClosePage));
    }

    private void OpenPick(Guid owner, Guid id, string name)
    {
        _toast.Forget();
        ShowPage(new PickPanel(_viewModel, _cards, _personPages, _placePages, owner, id, name, ClosePage));
    }

    /// <summary>
    /// A Second Life link was tapped in another app. Whoever wrote it chose it, so it only shows where it leads. Signed out, a
    /// place becomes the one to start at, once; a person or a group is shown after signing in.
    /// </summary>
    public void OpenLink(string link)
    {
        if (LinkTarget.Of(link) is not { } target)
        {
            _toast.Tell("This link cannot be opened here.");
            return;
        }

        if (_signIn.IsVisible == false)
        {
            _ = ShowLinkAsync(target);
        }
        else if (target.Place is { } place && _viewModel.State == SessionState.Disconnected)
        {
            _linkAfterSignIn = null;
            _viewModel.Login.StartOnceAt(SlUrl.FormatLocation(place.Region, place.Position));
            _toast.Tell($"You will start in {place.Region}.");
        }
        else
        {
            _linkAfterSignIn = target;
            _toast.Tell("It opens when you are signed in.");
        }
    }

    private async Task ShowLinkAsync(LinkTarget target)
    {
        if (target.Place is { } place)
        {
            _cards.Show(new PhoneCard(nameof(OpenLink), $"Go to {place.Region}?", $"The link leads to {place.Text}.",
                [new CardChoice("Teleport", () => _placePages.Go(place), isMain: true) { Icon = PhoneIcons.Place }, .. _placePages.LookAt(place)]) { IsMenu = true });
            return;
        }

        if (_viewModel.Client is not { } client)
        {
            return;
        }

        string name;
        try
        {
            name = target.IsGroup
                ? (await client.Names.ResolveGroupNameAsync(target.Id, _viewModel.SessionToken).ConfigureAwait(true)).Name
                : (await client.Names.ResolveAgentNameAsync(target.Id, _viewModel.SessionToken).ConfigureAwait(true)).FullName;
        }
        catch (Exception)
        {
            _toast.Tell(target.IsGroup ? "The group of this link was not found." : "The person of this link was not found.");
            return;
        }

        if (target.IsGroup)
        {
            OpenGroup(target.Id, name);
        }
        else
        {
            OpenProfile(target.Id, name);
        }
    }

    private void OpenGroup(Guid id, string name)
    {
        _toast.Forget();
        ShowPage(new GroupPanel(_viewModel, id, name, _personPages, _placePages, OpenGroupChat, _noticePages.OpenOlder, ClosePage));
    }

    private void OpenChatPeople(ConversationViewModel chat) => ShowPage(new ChatPeoplePanel(_viewModel, _cards, chat, _personPages, ClosePage));

    private void OpenVoice()
    {
        if (_page.Child is not VoicePanel)
        {
            ShowPage(new VoicePanel(_viewModel, _voice, _cards, _personPages, ClosePage));
        }
    }

    private void OpenPlaces() => ShowPage(new PlacesPanel(_viewModel, _cards, ClosePage, _placePages, LeaveForPlace, OpenMap, _music));

    private void OpenMap() => OpenMap(null);

    private void OpenMap(MapGoal? goal)
    {
        // Says why not
        if (_viewModel.RlvPermits(RlvViewerFeature.WorldMap))
        {
            ShowPage(new MapPanel(_viewModel, ClosePage, LeaveForPlace, goal));
        }
    }

    private void CopyLink(LinkedPlace place)
    {
        _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(place.Url);
        // From Android 13 on the system shows what was copied
        if (OperatingSystem.IsAndroidVersionAtLeast(33) == false)
        {
            _toast.Tell("The link is copied.");
        }
    }

    /// <summary>As on the desktop: only an address with something wrong about it is asked about.</summary>
    private void OpenPage(Uri address)
    {
        var warnings = LinkSafety.Describe(LinkSafety.Check(address.AbsoluteUri));
        if (warnings.Count == 0 || _viewModel.EvaluateUrl(address, UrlUse.WebLink) == UrlVerdict.Allow)
        {
            Launch();
            return;
        }

        _cards.Show(new PhoneCard(nameof(OpenPage), "Open this web page?", $"{LinkSafety.TrueAddress(address)}\n\n{string.Join('\n', warnings)}",
        [
            new CardChoice("Do not open", static () => { }, isMain: true),
            new CardChoice("Open anyway", Launch) { IsGrave = true },
        ]));

        void Launch() => _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(address);
    }

    private void GoTo(LinkedPlace place)
    {
        LeaveForPlace();
        _ = _viewModel.TeleportToRegionPointAsync(place.Region, place.Position.X, place.Position.Y, place.Position.Z);
    }

    /// <summary>Picks one of one's things for somebody; the view model asks before it is sent.</summary>
    private void Give(Guid id, string name) => _ = _viewModel.GivePickedItemsAsync(id, name, async canGive =>
    {
        var answer = new TaskCompletionSource<InventoryItem?>();
        var page = new ThingsPanel(_viewModel, _itemPages, ClosePage, new ThingChoice($"Give to {name}", canGive, "This cannot be given away", item => answer.TrySetResult(item)));
        ShowPage(page);
        var chosen = await answer.Task.ConfigureAwait(true);
        if (_page.Child == page)
        {
            ClosePage();
        }

        // Its announcement tells how it went
        _toast.Expect();
        return chosen is null ? [] : [chosen];
    });

    private async Task<ResidentPickerResult?> PickPeopleAsync(ResidentPickerViewModel picker, PickDetour? detour = null)
    {
        var answer = new TaskCompletionSource<ResidentPickerResult?>();
        var page = new PeoplePickPanel(_viewModel, picker, ClosePage, result => answer.TrySetResult(result), detour);
        ShowPage(page);
        var picked = await answer.Task.ConfigureAwait(true);
        if (_page.Child == page)
        {
            ClosePage();
        }

        _toast.Expect();
        return picked;
    }

    /// <summary>A new message: to one person with a tap, or to several at once.</summary>
    private async Task WriteToSomebodyAsync()
    {
        var wantsSeveral = false;
        var picker = _viewModel.CreateResidentPicker(new ResidentPickerRequest("New message", string.Empty, "Write") { Maximum = 1 });
        var picked = await PickPeopleAsync(picker, new PickDetour(PhoneIcons.People, "Several people", "One chat that all of them read", () =>
        {
            wantsSeveral = true;
            ClosePage();
        })).ConfigureAwait(true);
        if (wantsSeveral)
        {
            picker = _viewModel.CreateResidentPicker(new ResidentPickerRequest("Several people", "Everybody you choose reads all that is said in the chat.", "Start the chat"));
            picked = await PickPeopleAsync(picker).ConfigureAwait(true);
        }

        switch (picked)
        {
            case { Residents: [var person] }:
                OpenChatWith(person.AgentId, person.Name);
                break;
            case { Residents: { Count: > 1 } people }:
                await ShowStartedAsync(_viewModel.StartConversationWithAsync(people)).ConfigureAwait(true);
                break;
        }
    }

    /// <summary>With more people a chat with one person becomes a new one, which comes on the screen.</summary>
    private Task AddPeopleAsync(ConversationViewModel chat) => ShowStartedAsync(_viewModel.AddPeopleToConversationAsync(chat));

    private async Task ShowStartedAsync(Task starting)
    {
        ConversationViewModel[] before = [.. _viewModel.Conversations];
        await starting.ConfigureAwait(true);
        if (_viewModel.SelectedConversation is { Kind: ConversationKind.Conference } started && before.Contains(started) == false)
        {
            ShowChat(started);
        }
    }

    private void SearchChats() => ShowPage(new ChatSearchPanel(_viewModel, ClosePage, new ChatSearchPages(ShowChat, OpenEarlierChat, OpenSavedMessage)));

    private void OpenEarlierChat(ConversationLogEntry entry)
    {
        _ = _viewModel.OpenLoggedConversationAsync(entry);
        // It may not be allowed, see RLV
        if (_viewModel.SelectedConversation is { } chat && chat.TargetId == entry.ParticipantId)
        {
            ShowChat(chat);
        }
    }

    private void OpenSavedMessage(SavedMessage message)
    {
        var (open, earlier) = _viewModel.FindSavedChat(message.Chat);
        Action? openChat = open is not null ? () => ShowChat(open) : earlier is not null ? () => OpenEarlierChat(earlier) : null;
        var isDirect = open?.Kind == ConversationKind.Direct || earlier?.Type == ConversationLogType.Direct;
        ShowPage(new SavedChatPanel(_viewModel, open?.ShownTitle ?? earlier?.Name ?? message.Chat, message, isDirect, openChat, ClosePage));
    }

    private void OpenOutfits() => ShowPage(new OutfitsPanel(_viewModel, _cards, () => ShowPage(new WornPanel(_viewModel, _cards, ClosePage)), ClosePage));

    private void OpenGestures() => ShowPage(new GesturesPanel(_viewModel, _cards, _toast.Tell, _worldLayer is null ? null : ClosePage, ClosePage));

    private void OpenThings() => ShowPage(new ThingsPanel(_viewModel, _itemPages, ClosePage));

    private void OpenPayments() => ShowPage(new PaymentsPanel(_viewModel, _cards, _personPages, OpenGroup, ClosePage));

    internal void OpenSettings() => ShowPage(new SettingsPanel(_viewModel, _cards, ClosePage, OpenBlocked));

    private void OpenBlocked() => ShowPage(new BlockedPanel(_viewModel, _cards, ClosePage));

    /// <summary>A teleport was asked for: back to where its progress is seen.</summary>
    private void LeaveForPlace()
    {
        CloseAllPages();
        _toast.Expect();
    }

    private void ShowMenu()
    {
        _controls.LetGo();
        _controls.StopWriting();
        _cards.Show(new PhoneCard(nameof(ShowMenu), _viewModel.SelfName, _viewModel.ParcelSummaryText,
        [
            new CardChoice("Take a picture", () => _ = TakePictureAsync()) { Icon = PhoneIcons.Camera },
            new CardChoice(_viewModel.IsFlying ? "Stop flying" : "Fly", () => _viewModel.FlyCommand.Execute(null)) { Icon = _viewModel.IsFlying ? PhoneIcons.Land : PhoneIcons.Fly },
            new CardChoice(_viewModel.IsRunning ? "Walk" : "Run", () => _viewModel.RunCommand.Execute(null)) { Icon = _viewModel.IsRunning ? PhoneIcons.Walk : PhoneIcons.Run },
            new CardChoice(_viewModel.IsSeated ? "Stand up" : "Sit on the ground", () => _viewModel.SitStandCommand.Execute(null)) { Icon = _viewModel.IsSeated ? PhoneIcons.Stand : PhoneIcons.Sit },
            new CardChoice("Camera behind me", () => _viewModel.RenderCamera.ResetView()) { Icon = PhoneIcons.Undo },
            .. _voice.IsOn ? [new CardChoice("Voice", OpenVoice) { Icon = PhoneIcons.Headset }] : Array.Empty<CardChoice>(),
            .. MusicMenu.For(_music).Select(static entry => new CardChoice(entry.Title, entry.Act) { Icon = entry.Icon }),
            new CardChoice("Gestures", OpenGestures) { Icon = PhoneIcons.Play },
            new CardChoice("Outfits", OpenOutfits) { Icon = PhoneIcons.Hanger },
            new CardChoice("Your things", OpenThings) { Icon = PhoneIcons.Folder },
            new CardChoice("Leave the 3D world", CloseWorld) { Icon = PhoneIcons.Back },
            new CardChoice("Sign out", AskSignOut) { Icon = PhoneIcons.SignOut, IsGrave = true },
        ])
        {
            IsMenu = true,
            Tiles =
            [
                new CardChoice("Map", OpenMap) { Icon = PhoneIcons.Map },
                new CardChoice("Places", OpenPlaces) { Icon = PhoneIcons.Place },
                new CardChoice("People", OpenPeople) { Icon = PhoneIcons.People },
                new CardChoice("Settings", OpenSettings) { Icon = PhoneIcons.Settings },
            ],
        });
    }

    /// <summary>What the world shows, as many dots as the screen has, without the names and buttons over it.</summary>
    private async Task TakePictureAsync()
    {
        if (_isTakingPicture || _worldLayer is not { } layer)
        {
            return;
        }

        _isTakingPicture = true;
        try
        {
            var world = layer.World;
            var scale = _topLevel?.RenderScaling ?? 1;
            var limit = world.MaximumSnapshotSize;
            var options = new WorldSnapshotOptions(
                Math.Clamp((int)Math.Round(world.Bounds.Width * scale), 16, limit),
                Math.Clamp((int)Math.Round(world.Bounds.Height * scale), 16, limit));
            var jpeg = await world.CaptureSnapshotAsync(options, TimeSpan.FromSeconds(10), _viewModel.SessionToken).ConfigureAwait(true) is { } capture
                ? await Task.Run(() => SnapshotEncoder.Encode(capture, SnapshotFormat.Jpeg, jpegQuality: 92)).ConfigureAwait(true)
                : null;
            if (_worldLayer != layer)
            {
                return;
            }

            if (jpeg is null)
            {
                _toast.Tell("The picture could not be taken. Try again.");
                return;
            }

            _viewModel.PlayUiSound(SoundIds.UiSnapshot);
            DiagnosticsHub.Record("snapshot", "Snapshot taken on the phone.", new { options.Width, options.Height, bytes = jpeg.Length });
            ShowPage(new PhotoPanel(jpeg, ClosePage, _toast.Tell));
        }
        catch (OperationCanceledException)
        {
            // Signed out
        }
        catch (Exception exception)
        {
            _toast.Tell("The picture could not be taken.");
            DiagnosticsHub.Record("snapshot", "Snapshot not taken.", new { error = exception.Message });
        }
        finally
        {
            _isTakingPicture = false;
        }
    }

    private void AskSignOut() => _cards.Show(new PhoneCard(nameof(AskSignOut), "Sign out?", "You leave the world and get no more messages here.",
    [
        new CardChoice("Sign out", () =>
        {
            if (_viewModel.DisconnectCommand.CanExecute(null))
            {
                _viewModel.DisconnectCommand.Execute(null);
            }
        }, isMain: true),
        new CardChoice("Stay signed in", static () => { }),
    ]));
}
