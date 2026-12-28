using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Character;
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
    private readonly Queue<Func<Task>> _interactionQueue = new();
    private MainViewModel? _viewModel;
    private bool _allowClose;
    private bool _interactionRunning;
    private readonly Dictionary<Guid, ScriptDialogWindow> _scriptDialogWindows = [];
    private InventoryWindow? _inventoryWindow;

    /// <summary>Inventory windows opened beside the first one.</summary>
    private readonly List<InventoryWindow> _moreInventoryWindows = [];
    private ObjectContentsWindow? _objectContentsWindow;
    private MapWindow? _mapWindow;
    private ObjectsWindow? _objectsWindow;
    private AttachmentsWindow? _attachmentsWindow;
    private SearchWindow? _searchWindow;
    private UploadWindow? _uploadWindow;
    private BulkUploadWindow? _bulkUploadWindow;
    private MutesWindow? _mutesWindow;
    private ConversationLogWindow? _conversationLogWindow;
    private RegionRestartWindow? _regionRestartWindow;
    private ObjectInspectWindow? _objectInspectWindow;
    private TeleportHistoryWindow? _teleportHistoryWindow;
    private BumpsWindow? _bumpsWindow;
    private ScriptInfoWindow? _scriptInfoWindow;
    private AvatarRenderSettingsWindow? _avatarRenderSettingsWindow;
    private PersonalLightingWindow? _personalLightingWindow;
    private LagMeterWindow? _lagMeterWindow;
    private StatisticsWindow? _statisticsWindow;
    private ExperiencesWindow? _experiencesWindow;
    private MyEnvironmentsWindow? _myEnvironmentsWindow;
    private ObjectWeightsWindow? _objectWeightsWindow;
    private RegionDetailsWindow? _regionDetailsWindow;
    private DebugSettingsWindow? _debugSettingsWindow;
    private FixedEnvironmentEditorWindow? _environmentEditorWindow;
    private DayCycleEditorWindow? _dayCycleEditorWindow;
    private readonly Dictionary<Guid, ExperienceProfileWindow> _experienceProfileWindows = [];
    private PerformanceWindow? _performanceWindow;
    private EmojiPickerWindow? _emojiPickerWindow;
    private AutoReplaceWindow? _autoReplaceWindow;

    /// <summary>The open auto-replace settings window, if any (diagnostics).</summary>
    public AutoReplaceWindow? OpenAutoReplaceWindow => _autoReplaceWindow;

    /// <summary>The open lag meter, if any (diagnostics).</summary>
    public LagMeterWindow? OpenLagMeterWindow => _lagMeterWindow;
    public StatisticsWindow? OpenStatisticsWindow => _statisticsWindow;
    public ExperiencesWindow? OpenExperiencesWindow => _experiencesWindow;
    public MyEnvironmentsWindow? OpenMyEnvironmentsWindow => _myEnvironmentsWindow;
    public ObjectWeightsWindow? OpenObjectWeightsWindow => _objectWeightsWindow;
    public RegionDetailsWindow? OpenRegionDetailsWindow => _regionDetailsWindow;
    public DebugSettingsWindow? OpenDebugSettingsWindow => _debugSettingsWindow;
    public FixedEnvironmentEditorWindow? OpenEnvironmentEditorWindow => _environmentEditorWindow;
    public DayCycleEditorWindow? OpenDayCycleEditorWindow => _dayCycleEditorWindow;
    public IReadOnlyDictionary<Guid, ExperienceProfileWindow> OpenExperienceProfileWindows => _experienceProfileWindows;

    /// <summary>The open bumps window, if any (diagnostics).</summary>
    public BumpsWindow? OpenBumpsWindow => _bumpsWindow;
    private ScriptDebugWindow? _scriptDebugWindow;
    private BeaconsWindow? _beaconsWindow;
    private SnapshotWindow? _snapshotWindow;
    private ViewerPanelsWindow? _viewerPanelsWindow;
    private AboutLandWindow? _aboutLandWindow;
    private readonly SoundPreviewService _parcelMusic = new();
    private readonly Dictionary<Guid, GroupWindow> _groupWindows = [];
    private readonly Dictionary<Guid, ObjectPropertiesWindow> _objectPropertiesWindows = [];
    private ObjectEditWindow? _objectEditWindow;
    private AppearanceEditorWindow? _appearanceEditorWindow;
    private ContextMenu? _worldContextMenu;
    private bool _downHeld;
    private bool _flyHeld;
    private readonly Dictionary<Key, MovementControls> _worldMovementKeys = [];
    private readonly Dictionary<Key, WorldCameraInput> _worldCameraKeys = [];
    private readonly Dictionary<Key, WorldFlycamInput> _flycamKeys = [];
    // Every non-modifier key currently down in the World tab. Modifier transitions rescans this set
    // against the new mask, the way LLViewerInput rebuilds held controls each frame
    // (llviewerinput.cpp:1929-1951), so Shift/Alt changes move keys between strafe/turn, movement
    // and camera instead of latching the action from the original key-down.
    private readonly HashSet<Key> _worldHeldKeys = [];
    // Physically held modifier keys, tracked independently of KeyEventArgs.KeyModifiers: synthetic
    // key events carry no modifier flags, and a backend may report the pre-transition state. The
    // modifier rescan must see the exact post-event mask to move keys between bindings.
    private readonly HashSet<Key> _heldModifierKeys = [];
    // Hover tooltip refresh: object properties and resolved owner names can arrive after the first
    // hover, so the open tip is re-resolved twice a second while the pointer stays on the target.
    private readonly DispatcherTimer _hoverTipRefreshTimer;
    private WorldViewport.WorldHoverChangedRequest? _activeHoverTip;
    private bool _flycamMode;
    private bool _jumpHeld;
    private int _jumpAutoFlyGeneration;
    // Official tap-tap-and-hold run (AllowTapTapHoldRun defaults on, NUDGE_TIME 0.25 s).
    private long _lastMovementTapTimestamp;
    private MovementControls _lastMovementTapControls;
    private bool _doubleTapRunActive;
    private bool _cameraDragForwardHeld;
    private Key _doubleTapRunKey;

    public MainWindow()
    {
        InitializeComponent();
        TakeWorldViewOutOfItsTab();
        SetOverlayCache(true);
        PropertyChanged += OnWindowStateChanged;
        _parcelMusic.MusicTitleChanged += OnMusicTitleChanged;
        _parcelMusic.PlaybackStopped += OnMusicEnded;
        StartForegroundWatch();
        StartLagHistory();
        _hoverTipRefreshTimer = new DispatcherTimer(DispatcherPriority.Default)
        {
            Interval = TimeSpan.FromMilliseconds(500),
        };
        _hoverTipRefreshTimer.Tick += (_, _) => RefreshHoverTip();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnWindowKeyUp, RoutingStrategies.Tunnel);
        SpeakButton.AddHandler(PointerPressedEvent, OnSpeakPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        SpeakButton.AddHandler(PointerReleasedEvent, OnSpeakPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        SpeakButton.PointerCaptureLost += (_, _) => OnSpeakPointerReleased(SpeakButton, null);
        // After the movement handlers, including handled keys: held movement keys feed GameControlData (JS4).
        AddHandler(KeyDownEvent, (_, _) => SubmitGameControl(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyUpEvent, (_, _) => SubmitGameControl(), RoutingStrategies.Tunnel, handledEventsToo: true);
        // Auto-replace runs after the TextBox has inserted the typed text, like LLTextEditor::addChar (:1246).
        Composer.AddHandler(TextInputEvent, OnChatTextInput, RoutingStrategies.Bubble, handledEventsToo: true);
        WorldChatComposer.AddHandler(TextInputEvent, OnChatTextInput, RoutingStrategies.Bubble, handledEventsToo: true);
        Composer.AddHandler(KeyDownEvent, OnRecallSentLineKeyDown, RoutingStrategies.Tunnel);
        WorldChatComposer.AddHandler(KeyDownEvent, OnRecallSentLineKeyDown, RoutingStrategies.Tunnel);
        ComposerEmojiCompletion = new EmojiCompletionController(Composer, "chat");
        WorldChatEmojiCompletion = new EmojiCompletionController(WorldChatComposer, "world");
        ComposerEmojiCompletion.Committed += OnEmojiCompleted;
        WorldChatEmojiCompletion.Committed += OnEmojiCompleted;
        // Gesture autocomplete belongs to nearby chat only (LLFloaterIMNearbyChat::onChatBoxKeystroke).
        ComposerGestureCompletion = new GestureCompletionController(
            Composer,
            "chat",
            () => _viewModel?.ActiveGesturesForCompletion,
            () => _viewModel is { Settings.ChatAutocompleteGestures: true, SelectedConversation.Kind: ConversationKind.Nearby });
        WorldChatGestureCompletion = new GestureCompletionController(
            WorldChatComposer,
            "world",
            () => _viewModel?.ActiveGesturesForCompletion,
            () => _viewModel is { Settings.ChatAutocompleteGestures: true });
        ComposerGestureCompletion.Committed += OnGestureCompleted;
        WorldChatGestureCompletion.Committed += OnGestureCompleted;
        ComposerMentionCompletion = new MentionCompletionController(
            Composer,
            "chat",
            () => _viewModel?.MentionPeople(_viewModel.SelectedConversation) ?? [],
            person => _viewModel?.PickMention(_viewModel.SelectedConversation, person) ?? person.Name);
        WorldChatMentionCompletion = new MentionCompletionController(
            WorldChatComposer,
            "world",
            () => _viewModel?.MentionPeople(null) ?? [],
            person => _viewModel?.PickMention(null, person) ?? person.Name);
        StartGamepadPolling();
        // Any input defers the memory budget's idle compaction (a ~1 s pause) until the user stops.
        AddHandler(KeyDownEvent, (_, _) => MemoryBudget.Shared.NotifyUserActivity(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, (_, _) => MemoryBudget.Shared.NotifyUserActivity(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, _) => MemoryBudget.Shared.NotifyUserActivity(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, (_, _) => MemoryBudget.Shared.NotifyUserActivity(), RoutingStrategies.Tunnel, handledEventsToo: true);
        // A held movement key need not auto-repeat; walking or flying still counts as activity.
        var heldKeyActivityTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
        heldKeyActivityTimer.Tick += (_, _) =>
        {
            // A pause would also show in a film, and be heard in voice
            if (_worldHeldKeys.Count > 0 || _film is not null || _viewModel?.IsAnyoneSpeaking == true)
            {
                MemoryBudget.Shared.NotifyUserActivity();
            }
        };
        heldKeyActivityTimer.Start();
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

            // The pointer may be over another application; do not leave a stale tooltip open.
            _activeHoverTip = null;
            _hoverTipRefreshTimer.Stop();
            HoverTipOverlay.IsVisible = false;
        };
        // Write any queued chat log lines when the main window goes away.
        Closed += (_, _) =>
        {
            CloseChatWindows();
            CloseReadMessagePopups(isInFront: true);
            ChatLogService.Flush();
            (DataContext as MainViewModel)?.SaveConversationLogNow();
            (DataContext as MainViewModel)?.FinishSavesBeforeExit();
            // Inventory cache saves are debounced (5 s quiet / 30 s max); write any pending changes on exit.
            (DataContext as MainViewModel)?.InventoryCache.Dispose();
        };
        WorldViewport.LostFocus += OnWorldViewportLostFocus;
        WorldViewport.SelectionFamilyChanged += selected => _viewModel?.SetSelectedForDetail(selected);
        WorldViewport.FrameUpdating += (_, _) =>
        {
            _viewModel?.RefreshRenderCamera();
            if (_viewModel is not null && WorldViewport.Bounds.Height > 0)
            {
                _viewModel.WorldViewAspectRatio = WorldViewport.Bounds.Width / WorldViewport.Bounds.Height;
            }

            _viewModel?.UpdateAgentLookAt(WorldViewport.LookAtPointer);
            // The grab tool sends region-local positions; the scene frame is the agent region, and
            // neighbour objects render at an offset, so only same-region objects may be grabbed.
            WorldViewport.ActiveRegionHandle = _viewModel?.RenderFrameRegion(_viewModel.Client?.Avatar.Location?.RegionHandle ?? 0) ?? 0;
            if (_viewModel is { } frameViewModel)
            {
                WorldViewport.AnimeshPalettes = frameViewModel.AnimeshPalettes;
                WorldViewport.AnimeshPaletteRevision = frameViewModel.AnimeshPaletteRevision;
                WorldViewport.TextureDemandBuckets = frameViewModel.TextureDemandBuckets;
            }
        };
        WorldViewport.ObjectContextRequested += OnWorldObjectContextRequested;
        WorldViewport.PerformanceTuningChanged += (_, update) => _viewModel?.ApplyPerformanceTunerChanges(update);
        WorldViewport.ScriptErrorIconClicked += (_, objectId) => _viewModel?.OpenScriptDebugFor(objectId);
        WorldViewport.InventoryDragEvaluator = EvaluateWorldInventoryDrag;
        WorldViewport.InventoryDropped += OnWorldInventoryDropped;
        WorldViewport.ObjectTouchRequested += OnWorldObjectTouchRequested;
        WorldViewport.ObjectGrabStarted += OnWorldObjectGrabStarted;
        WorldViewport.ObjectGrabMoved += (_, move) => _viewModel?.MoveObjectGrab(move.GrabPosition);
        WorldViewport.ObjectSpinDeltaRequested += (_, delta) => _viewModel?.SpinObjectGrab(delta.DeltaX, delta.DeltaY, delta.PitchAxis);
        WorldViewport.ObjectGrabEnded += (_, _) => RunInBackground(() => _viewModel?.EndObjectGrabAsync() ?? Task.CompletedTask);
        WorldViewport.CameraDragForwardRequested += OnCameraDragForwardRequested;
        WorldViewport.VoiceKeyRequested += OnVoiceKeyRequested;
        WorldViewport.GrabEdgeTurnRequested += (_, request) => _viewModel?.YawBy(request.DeltaYaw);
        WorldViewport.ManipulatorMoveRequested += OnWorldManipulatorMoveRequested;
        WorldViewport.ManipulatorCopyRequested += OnWorldManipulatorCopyRequested;
        WorldViewport.ManipulatorRotateRequested += OnWorldManipulatorRotateRequested;
        WorldViewport.ManipulatorScaleRequested += OnWorldManipulatorScaleRequested;
        WorldViewport.ManipulatorFaceScaleRequested += OnWorldManipulatorFaceScaleRequested;
        // LLSelectMgr::updatePointAt / LLToolGrabBase::handleObjectHit broadcast the selection hint so
        // nearby viewers see the avatar point at the object; the client throttles and owns the effect id.
        WorldViewport.PointAtChanged += (_, request) => _viewModel?.UpdatePointAt(request.ObjectId, request.LocalOffset, request.Grab);
        WorldViewport.LookAtChanged += (_, request) => _viewModel?.UpdateSelectionLookAt(request.ObjectId, request.LocalOffset);
        // Hover tooltip (LLToolPie::handleToolTip): the viewport reports the throttled hover target,
        // the view model resolves name/description/owner/sale, and the shell shows it at the pointer.
        WorldViewport.HoverChanged += (_, hover) => OnWorldHoverChanged(hover);
        WorldViewport.PropertyChanged += (_, change) =>
        {
            if (change.Property == WorldViewport.HasSelectedObjectProperty)
            {
                UpdateAgentEditing();
            }
        };
        // A plain left click is touch-only by user request; typed Sit/Pay/Buy/Open/Zoom actions come
        // from the right-click context menu instead of LLToolPie's left-click action routing.
        WorldViewport.IsSelfSeated = () => _viewModel?.IsSeated == true;
        WorldViewport.WorldNavigateRequested += OnWorldNavigateRequested;
        // Left-drag camera steering turns the body (LLToolPie::steerCameraWithMouse); the local heading must
        // change synchronously, so this is not posted to the background runner.
        WorldViewport.CameraSteerRequested += (_, request) => _viewModel?.SteerCameraBy(request.DeltaYaw);
        WorldViewport.CameraSteerEnded += (_, _) => _viewModel?.EndCameraSteering();
        WorldViewport.MouselookLookRequested += OnMouselookLookRequested;
        WorldViewport.FlycamLookRequested += OnFlycamLookRequested;
        // A script that took the left mouse button receives clicks as AgentUpdate control flags instead of
        // the world selection (LLAgent::leftButtonGrabbed, script_trigger_lbutton).
        WorldViewport.ScriptLeftButtonGrabbed = mouselook => _viewModel?.IsLeftButtonGrabbed(mouselook) == true;
        WorldViewport.MediaFaceClicked = (objectId, face) => _viewModel?.HandleMediaFaceClick(objectId, face) == true;
        WorldViewport.ScriptMouseButtonRequested += (_, request) =>
        {
            _ = _viewModel?.SendScriptMouseButtonAsync(request.Down);
        };
        StartAwayWatch();
        Opened += (_, _) =>
        {
            _viewModel?.SetWindowActive(ForegroundWindow.Is(this));
            StartTaskbarButton();
            if (_viewModel is { } accounts)
            {
                StartAccounts(accounts);
            }
        };
        StartCameraReports();
        WorldViewport.MouselookZoomInRequested += (_, _) =>
        {
            // Zooming in at the minimum follow distance enters mouselook (official scrollCamera).
            if (_viewModel?.IsMouselook != true)
            {
                ToggleMouselook();
            }
        };
    }

    /// <summary>The World tab viewport, exposed for the optional diagnostics endpoint.</summary>
    public WorldViewport? Viewport => WorldViewport;

    /// <summary>True while the World tab's bottom chat bar owns keyboard focus (diagnostics).</summary>
    public bool WorldChatFocused => WorldChatComposer.IsFocused;

    /// <summary>Selects the World tab and focuses its bottom nearby-chat bar (diagnostics).</summary>
    public void FocusWorldChat()
    {
        if (Dispatcher.UIThread.CheckAccess() == false)
        {
            throw new InvalidOperationException("World chat focus must run on the Avalonia UI thread.");
        }

        SelectCenterTab("world");
        if (_viewModel is not null)
        {
            _viewModel.WorldChatOpen = true;
        }

        WorldChatComposer.Focus();
        WorldChatComposer.CaretIndex = WorldChatComposer.Text?.Length ?? 0;
    }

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
        if (CenterTabs.SelectedIndex == 1)
        {
            // Selecting the world gives its viewport keyboard focus, so Enter-to-chat and movement
            // do not depend on whichever text box happened to be focused on the previous tab.
            WorldViewport.Focus();
        }
    }

    /// <summary>Turns the camera to something. The world comes to the front first: its view has no camera before it is shown.</summary>
    private void FrameInWorld(Guid objectId, System.Numerics.Vector3 position)
    {
        if (ReferenceEquals(CenterTabs.SelectedItem, WorldTab))
        {
            WorldViewport.FrameObjectAt(objectId, position);
            return;
        }

        SelectCenterTab("world");
        Dispatcher.UIThread.Post(() => WorldViewport.FrameObjectAt(objectId, position), DispatcherPriority.Background);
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
        viewModel.TextureDemandFocalScaleProvider = () => WorldViewport.TextureDemandFocalScale;
        WorldViewport.FaceCountResolver = viewModel.ResolveObjectFaceCount;
        viewModel.IsWorldViewVisible = ReferenceEquals(CenterTabs.SelectedItem, WorldTab);
        viewModel.IsViewerWindowActive = IsActive;
        viewModel.FocusComposerRequested += OnFocusComposerRequested;
        viewModel.DoNotDisturbEnded += OnDoNotDisturbEnded;
        viewModel.TranscriptFindRequested += OnTranscriptFindRequested;
        viewModel.CopyTranscriptRequested += OnCopyTranscriptRequested;
        viewModel.TranscriptCopied += OnTranscriptCopied;
        viewModel.ShortcutsRequested += OnShortcutsRequested;
        viewModel.AboutRequested += OnAboutRequested;
        viewModel.PreferencesRequested += OnPreferencesRequested;
        viewModel.ConfirmAsync = ShowConfirmAsync;
        TakeInventoryDrops(this);
        TakeFileDrops();
        viewModel.AskPickAsync = (name, description, pictureId) => new PickEditorWindow(viewModel, name, description, pictureId).ShowDialog<PickEditResult?>(DialogOwner);
        viewModel.ShowClassifiedAsync = (classifiedId, fromSearch) => ClassifiedWindow.ShowAsync(viewModel, this, classifiedId, fromSearch);
        viewModel.PickResidentsAsync = picker => new ResidentPickerWindow(picker).ShowDialog<ResidentPickerResult?>(DialogOwner);
        viewModel.AskSignInQuestionAsync = question =>
            new SignInQuestionWindow(question, MainViewModel.CanRememberComputer && viewModel.Settings.RememberAccount).ShowDialog<SignInAnswer?>(this);
        viewModel.ChooseAsync = async (title, message, yes, alt) =>
            await ConfirmWindow.Choice(title, message, yes, alt).ShowDialog<int?>(DialogOwner) ?? -1;
        viewModel.ExitRequested += (_, _) => Close();
        viewModel.ResidentProfileRequested += OnResidentProfileRequested;
        viewModel.ObjectPropertiesRequested += OnObjectPropertiesRequested;
        viewModel.ObjectEditRequested += OnObjectEditRequested;
        viewModel.InventoryRequested += OnInventoryRequested;
        viewModel.RlvFeaturesRevoked += OnRlvFeaturesRevoked;
        viewModel.MapRequested += OnMapRequested;
        viewModel.MapFocusRequested += OnMapFocusRequested;
        viewModel.ChatLinkLabelsChanged += OnChatLinkLabelsChanged;
        viewModel.UrlRulesChanged += OnUrlRulesChanged;
        LinkText.Host = this;
        viewModel.DebugBeaconsRequested += (_, beacons) =>
            WorldViewport.SetDebugBeacons(beacons, WorldDebugBeaconSource.Pathfinding);
        viewModel.FoundObjectBeaconsRequested += (_, beacons) => WorldViewport.SetDebugBeacons(beacons, WorldDebugBeaconSource.ObjectSearch);
        viewModel.ZoomToObjectRequested += (_, target) => FrameInWorld(target.ObjectId, target.Position);
        viewModel.CategoryBeaconsRequested += (_, beacons) =>
        {
            WorldViewport.SetDebugBeacons(beacons, WorldDebugBeaconSource.Categories);
            _beaconHighlights = viewModel.BeaconOptions.Highlights ? beacons.Select(static beacon => beacon.ObjectId).ToArray() : [];
            WorldViewport.SetCategoryHighlights([.. _beaconHighlights, .. _landHighlights]);
        };
        viewModel.ObjectOutlinesChanged += (_, ids) =>
        {
            _landHighlights = ids;
            WorldViewport.SetCategoryHighlights([.. _beaconHighlights, .. _landHighlights]);
        };
        viewModel.RenderParcelOverlayChanged += (_, _) =>
            WorldViewport.SetParcelOverlay(viewModel.RenderParcelOverlay);
        WorldViewport.SetParcelOverlay(viewModel.RenderParcelOverlay);
        viewModel.ObjectsRequested += OnObjectsRequested;
        viewModel.AttachmentsRequested += OnAttachmentsRequested;
        viewModel.SearchRequested += OnSearchRequested;
        viewModel.EventReminderDue += OnEventReminderDue;
        viewModel.TimerDue += OnTimerDue;
        viewModel.SleepTimerNear += OnSleepTimerNear;
        viewModel.SleepTimerDue += (_, _) => StopParcelMusic();
        viewModel.GroupTagPlacesRequested += OnGroupTagPlacesRequested;
        viewModel.AllNoticesRequested += OnAllNoticesRequested;
        viewModel.PlaceSettingsRequested += OnPlaceSettingsRequested;
        viewModel.MutesRequested += OnMutesRequested;
        viewModel.ConversationLogRequested += OnConversationLogRequested;
        viewModel.AttentionRequested += OnAttentionRequested;
        viewModel.MessagePopupRequested += OnMessagePopupRequested;
        viewModel.RegionRestartWarned += OnRegionRestartWarned;
        viewModel.ParcelMusicGainChanged += (_, _) => FadeParcelMusic();
        viewModel.ObjectInspectRequested += OnObjectInspectRequested;
        viewModel.WornListRequested += OnWornListRequested;
        viewModel.SavedChatsOfRequested += (_, account) => ShowSavedChats()?.ShowChatWith(account);
        viewModel.TeleportHistoryRequested += OnTeleportHistoryRequested;
        viewModel.BumpsRequested += OnBumpsRequested;
        viewModel.ScriptInfoRequested += OnScriptInfoRequested;
        viewModel.AvatarRenderSettingsRequested += OnAvatarRenderSettingsRequested;
        viewModel.PersonalLightingRequested += OnPersonalLightingRequested;
        viewModel.LagMeterRequested += OnLagMeterRequested;
        viewModel.StatisticsRequested += OnStatisticsRequested;
        viewModel.ExperiencesRequested += OnExperiencesRequested;
        viewModel.MyEnvironmentsRequested += OnMyEnvironmentsRequested;
        viewModel.EnvironmentEditorRequested += (_, request) => ShowEnvironmentEditor(request.Kind, request.Item, request.Source, request.InObject);
        viewModel.DayCycleEditorRequested += (_, request) => ShowDayCycleEditor(request.Item, request.Source, request.InObject);
        viewModel.ScriptQueueStarted += OnScriptQueueStarted;
        viewModel.ExperienceProfileRequested += OnExperienceProfileRequested;
        viewModel.PerformanceRequested += OnPerformanceRequested;
        viewModel.EmojiPickerRequested += OnEmojiPickerRequested;
        viewModel.AutoReplaceRequested += OnAutoReplaceRequested;
        viewModel.DefaultPermissionsRequested += OnDefaultPermissionsRequested;
        viewModel.CustomizeCameraRequested += OnCustomizeCameraRequested;
        viewModel.PipetteRequested += (_, callback) => WorldViewport.ArmPipette(callback);
        viewModel.ScriptDebugRequested += OnScriptDebugRequested;
        viewModel.BeaconsRequested += OnBeaconsRequested;
        viewModel.SnapshotRequested += OnSnapshotRequested;
        viewModel.SnapshotToDiskRequested += OnSnapshotToDiskRequested;
        viewModel.UploadRequested += OnUploadRequested;
        viewModel.BulkUploadRequested += OnBulkUploadRequested;
        viewModel.AddFriendRequested += OnAddFriendRequested;
        viewModel.GroupInfoRequested += OnGroupInfoRequested;
        viewModel.CreateGroupRequested += OnCreateGroupRequested;
        viewModel.GroupNoticesRequested += OnGroupNoticesRequested;
        viewModel.PayRequested += OnPayRequested;
        viewModel.BuyRequested += OnBuyRequested;
        viewModel.ObjectContentsRequested += OnObjectContentsRequested;
        viewModel.ScriptDialogReceived += OnScriptDialogReceived;
        viewModel.ScriptDialogClosed += OnScriptDialogClosed;
        viewModel.ScriptPermissionReceived += OnScriptPermissionReceived;
        viewModel.ScriptPermissionClosed += OnScriptPermissionClosed;
        viewModel.FriendshipOfferReceived += OnFriendshipOfferReceived;
        viewModel.GroupInvitationReceived += OnGroupInvitationReceived;
        viewModel.InventoryOfferReceived += OnInventoryOfferReceived;
        viewModel.EditsLinkedParts = () => WorldViewport.EditLinkedParts;
        viewModel.AcceptedItemOpenRequested += (_, request) => Dispatcher.UIThread.Post(() => _ = InventoryItemOpener.OpenAsync(this, viewModel, request));
        viewModel.CallingCardOfferReceived += OnCallingCardOfferReceived;
        viewModel.ConferenceInvitationReceived += OnConferenceInvitationReceived;
        viewModel.TeleportOfferReceived += OnTeleportOfferReceived;
        viewModel.SimulatorAlertReceived += OnSimulatorAlertReceived;
        viewModel.DisconnectedNoticeRequested += OnDisconnectedNoticeRequested;
        viewModel.AccountChanged += OnAccountChanged;
        viewModel.LoadUrlReceived += OnLoadUrlReceived;
        viewModel.UrlFloaterReceived += OnUrlFloaterReceived;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        WorldViewport.VoiceIndicators = viewModel.VoiceIndicators;
        WorldViewport.ShowVoiceDots = viewModel.VoiceVisualizerEnabled;
        LocalMapView.DetailZoomRequested += OnLocalMapDetailZoomRequested;
        StartLocalMap();

        ApplyOwnKeys();
        PersonCardTip.Model = viewModel;
        Transcript.Attach(this, viewModel);
        Transcript.QuoteRequested += quote => PutQuote(Composer, quote);
        Transcript.Conversation = viewModel.SelectedConversation;

        RestoreMainWindowPlacement(viewModel.Settings);
        RestoreSidePanels(viewModel.Settings);
        Opened += (_, _) =>
        {
            if (viewModel.ShowLogin == true)
            {
                var login = this.FindControl<LoginView>("LoginView");
                login?.FocusFirstField();
            }
        };
    }

    /// <summary>
    /// Switching an open World view to HUD-only: detach and re-attach the viewport so its OpenGL context is torn down
    /// (OnOpenGlDeinit frees every world mesh, texture and render target) and recreated holding only the HUD.
    /// </summary>
    private void ReleaseWorldViewportResources()
    {
        if (WorldViewport.Parent is not Panel host || TopLevel.GetTopLevel(WorldViewport) is null)
        {
            return;
        }

        var index = host.Children.IndexOf(WorldViewport);
        if (index < 0)
        {
            return;
        }

        var focused = WorldViewport.IsFocused;
        host.Children.RemoveAt(index);
        host.Children.Insert(index, WorldViewport);
        if (focused == true)
        {
            WorldViewport.Focus();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.VoiceVisualizerEnabled) && _viewModel is { } voiceModel)
        {
            WorldViewport.ShowVoiceDots = voiceModel.VoiceVisualizerEnabled;
        }

        if (e.PropertyName == nameof(MainViewModel.SoundOutputId))
        {
            MoveMusic();
        }

        if (e.PropertyName == nameof(MainViewModel.UsesMediaKeys))
        {
            UpdateMediaKeys();
        }

        if (e.PropertyName == nameof(MainViewModel.SleepTimerHeader))
        {
            CloseSleepNotice();
        }

        if (e.PropertyName == nameof(MainViewModel.IsConnected) && _viewModel is { } account)
        {
            MarkAccount(account.IsConnected ? account.SelfLegacyName : null);
        }

        if (e.PropertyName is nameof(MainViewModel.UnreadForTaskbar) or nameof(MainViewModel.ShowsTaskbarState) or nameof(MainViewModel.LongWorkProgress)
            or nameof(MainViewModel.IsConnected) or nameof(MainViewModel.MuteAllAudio) or nameof(MainViewModel.IsDoNotDisturb))
        {
            RefreshTaskbarButton();
        }

        // Mouselook left or refused by the view model (an RLV restriction, a script) keeps the viewport in step.
        if (e.PropertyName == nameof(MainViewModel.IsMouselook) && _viewModel is { } mouselookModel
            && WorldViewport.MouselookMode != mouselookModel.IsMouselook)
        {
            WorldViewport.MouselookMode = mouselookModel.IsMouselook;
        }

        if (e.PropertyName == nameof(MainViewModel.UiControlsVisible) && _viewModel is { } uiModel)
        {
            ApplyUiControlsVisibility(uiModel.UiControlsVisible);
        }

        if (e.PropertyName is nameof(MainViewModel.ShowsChatsPanel) or nameof(MainViewModel.ShowsPeoplePanel))
        {
            ApplySidePanels();
        }

        if (e.PropertyName == nameof(MainViewModel.ShownSideButtons))
        {
            ApplySideButtons();
        }

        if (e.PropertyName == nameof(MainViewModel.WorldHudOnly) && _viewModel?.WorldHudOnly == true)
        {
            ReleaseWorldViewportResources();
        }

        if (e.PropertyName == nameof(MainViewModel.SelectedConversation)
            && _viewModel?.SelectedConversation is { } conversation)
        {
            Transcript.Conversation = conversation;
        }

        if (e.PropertyName == nameof(MainViewModel.WorldChatOpen) && _viewModel?.WorldChatOpen == false)
        {
            // A send or Escape folds the bar away. If focus was anywhere inside it (the text box or
            // the Send button), return it to the viewport so movement keys are not routed into the
            // now-hidden controls.
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            if (focused is Visual focusedVisual
                && (ReferenceEquals(focusedVisual, WorldChatBar)
                    || focusedVisual.GetVisualAncestors().Contains(WorldChatBar)))
            {
                WorldViewport.Focus();
            }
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
        // The composer lives in the Chat tab; F8 (Focus message box) must bring that tab up first.
        if (ReferenceEquals(CenterTabs.SelectedItem, WorldTab))
        {
            SelectCenterTab("chat");
        }

        Dispatcher.UIThread.Post(() =>
        {
            Composer.Focus();
            Composer.CaretIndex = Composer.Text?.Length ?? 0;
        }, DispatcherPriority.Background);
    }

    private void OnTranscriptFindRequested(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            TranscriptFindBox.Focus();
            TranscriptFindBox.SelectAll();
        }, DispatcherPriority.Background);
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
            || _viewModel is null)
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
        menu.Items.Add(CreateMenuItem("Open in its own window", () => OpenChatWindow(conversation)));
        if (conversation.CanAddPeople == true)
        {
            menu.Items.Add(CreateMenuItem(
                "Add people…",
                () => RunInBackground(() => _viewModel.AddPeopleToConversationAsync(conversation))));
        }

        if (MainViewModel.CanPinChat(conversation))
        {
            menu.Items.Add(CreateMenuItem(
                conversation.IsPinned ? "Unpin" : "Pin to the top",
                () => _viewModel.SetChatPinned(conversation, conversation.IsPinned == false)));
        }

        if (conversation.IsNearby)
        {
            var hides = conversation.HidesSenders;
            menu.Items.Add(CreateMenuItem(hides ? "Show everything" : "Hide what objects say", () => _viewModel.NearbyChatShows = hides ? 0 : (int)ShownSenders.People));
        }

        if (_viewModel.CanKeepOutOfLog(conversation))
        {
            var isSaved = _viewModel.IsChatSaved(conversation);
            menu.Items.Add(CreateMenuItem(
                isSaved ? "Do not save this chat on this computer" : "Save this chat on this computer again",
                () => _viewModel.SetChatSaved(conversation, isSaved == false)));
        }

        if (_viewModel.HasUnreadConversations)
        {
            menu.Items.Add(CreateMenuItem("Mark all as read", _viewModel.MarkAllRead));
        }

        if (_viewModel.FinishedMessages(conversation) is { Count: > 0 } finished)
        {
            menu.Items.Add(CreateMenuItem(
                $"Close {(conversation.Kind == ConversationKind.Direct ? "other " : string.Empty)}read messages ({finished.Count})",
                () => RunInBackground(() => _viewModel.CloseFinishedMessagesAsync(conversation))));
        }

        if (conversation.Kind != ConversationKind.Nearby)
        {
            menu.Items.Add(CreateMenuItem(
                label,
                () => RunInBackground(() => _viewModel.AskAndLeaveAsync(conversation))));
        }

        if (conversation.Kind == ConversationKind.Direct && conversation.TargetId != Guid.Empty)
        {
            // menu_conversation.xml has the entries of the person too; one submenu keeps this one short
            var person = new MenuItem { Header = ResidentMenu.WithoutAccessKey(conversation.Title) };
            ResidentMenu.AddTo(person.Items, _viewModel, this, conversation.TargetId, conversation.Title);
            menu.Items.Add(new Separator());
            menu.Items.Add(person);
        }
        else if (conversation.Kind == ConversationKind.Group)
        {
            var group = new MenuItem { Header = ResidentMenu.WithoutAccessKey(conversation.Title) };
            GroupMenu.AddTo(group.Items, _viewModel, this, conversation.TargetId, conversation.Title);
            menu.Items.Add(new Separator());
            menu.Items.Add(group);
        }

        menu.Open(list);
        e.Handled = true;
    }

    private async void OnChatVoiceCallClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel?.SelectedConversation is { CanVoiceCall: true } conversation)
        {
            await _viewModel.StartConversationVoiceCallAsync(conversation);
        }
    }

    private void OnChatAddPeopleClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { SelectedConversation: { CanAddPeople: true } conversation } viewModel)
        {
            RunInBackground(() => viewModel.AddPeopleToConversationAsync(conversation));
        }
    }

    private void OnNewConversationClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { } viewModel)
        {
            RunInBackground(viewModel.StartConversationWithPickedAsync);
        }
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
        ResidentMenu.AddTo(menu.Items, _viewModel, this, participant.AgentId, participant.Name);
        if (conversation.Kind == ConversationKind.Group && _viewModel is { } viewModel)
        {
            var groupId = conversation.TargetId;
            if (viewModel.CanModerateChat(conversation, participant.AgentId))
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(CreateMenuItem(
                    participant.IsTextMuted ? "Allow text chat" : "Stop text chat",
                    () => RunInBackground(() => viewModel.SetParticipantTextMutedAsync(conversation, participant, participant.IsTextMuted == false))));
            }

            if (viewModel.CanModerateVoice(conversation))
            {
                // menu_conversation.xml "Moderator Options": Mute this participant, Mute everyone, Unmute everyone.
                menu.Items.Add(new Separator());
                // The moderator's own row too: "everyone" is that one as well
                if (viewModel.IsVoiceStopped(participant.AgentId) is { } isStopped)
                {
                    menu.Items.Add(CreateMenuItem(
                        isStopped ? "Allow voice" : "Stop voice",
                        () => RunInBackground(() => viewModel.SetVoiceStoppedAsync(conversation, participant.AgentId, participant.Name, isStopped == false))));
                }

                menu.Items.Add(CreateMenuItem("Stop everyone's voice…", () => RunInBackground(() => viewModel.SetEveryonesVoiceStoppedAsync(conversation, stop: true))));
                menu.Items.Add(CreateMenuItem("Allow everyone's voice", () => RunInBackground(() => viewModel.SetEveryonesVoiceStoppedAsync(conversation, stop: false))));
            }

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
        menu.Items.Add(CreateMenuItem(
            "Turn towards",
            () => RunInBackground(() => _viewModel!.TurnTowardResidentAsync(person.AgentId, person.FormattedName))));
        menu.Items.Add(CreateMenuItem("What they wear…", () => _viewModel?.RequestWornList(person.AgentId, person.FormattedName)));
        if (person.InVoice)
        {
            // menu_people_nearby / inspect_avatar: the voice volume floater and Mute voice (LLAvatarActions::toggleMuteVoice).
            menu.Items.Add(CreateMenuItem("Voice volume…", () => ShowVoiceVolume(person.AgentId, person.FormattedName)));
            menu.Items.Add(CreateMenuItem(
                person.IsVoiceMuted ? "Unmute voice" : "Mute voice",
                () => RunInBackground(() => _viewModel!.ToggleVoiceSpeakerMuteAsync(person.AgentId, person.Name))));
        }

        menu.Items.Add(new Separator());
        ResidentMenu.AddTo(menu.Items, _viewModel!, this, person.AgentId, person.Name);
        menu.Items.Add(CreateMenuItem("Copy this list of people", CopyNearbyPeople));
        menu.Open(NearbyList);
        e.Handled = true;
    }

    private void OnHangUpClick(object? sender, RoutedEventArgs e) => _viewModel?.HangUpVoiceCall();

    private void OnAnswerCallClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { } viewModel)
        {
            RunInBackground(() => viewModel.AcceptVoiceCallAsync());
        }
    }

    private void OnDeclineCallClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { } viewModel)
        {
            RunInBackground(() => viewModel.DeclineVoiceCallAsync());
        }
    }

    private bool _speakPointerDown;
    private bool _speakPointerUsed;

    /// <summary>
    /// The Speak button: commands.xml "speak" calls Agent.PressMicrophone on mouse down and ReleaseMicrophone on mouse up
    /// (LLAgent::pressMicrophone -> inputUserControlState), so it toggles or holds per PushToTalkToggle. A keyboard
    /// activation has no hold, so it toggles.
    /// </summary>
    private void OnSpeakPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_viewModel is null || e.GetCurrentPoint(SpeakButton).Properties.IsLeftButtonPressed == false || SpeakButton.IsEnabled == false)
        {
            return;
        }

        _speakPointerDown = true;
        _speakPointerUsed = true;
        _viewModel.VoiceInputUserControlState(true);
    }

    private void OnSpeakPointerReleased(object? sender, PointerEventArgs? e)
    {
        if (_speakPointerDown == false)
        {
            return;
        }

        _speakPointerDown = false;
        _viewModel?.VoiceInputUserControlState(false);
    }

    private void OnSpeakClick(object? sender, RoutedEventArgs e)
    {
        if (_speakPointerUsed)
        {
            _speakPointerUsed = false;
        }
        else
        {
            _viewModel?.ToggleVoicePtt();
        }

    }

    private void ShowVoiceVolume(Guid agentId, string name)
    {
        if (_viewModel is null)
        {
            return;
        }

        new VoiceVolumeWindow(_viewModel, agentId, name).Show(this);
    }

    internal void AddChatSenderActions(ContextMenu menu, ChatMessage message)
    {
        if (message.SenderKind == ChatSenderKind.Object && message.SenderId != Guid.Empty)
        {
            AddObjectOwnerActions(menu, message.ProfileAgentId, message.SenderLabel, message.SenderId);
        }
        else
        {
            ResidentMenu.AddTo(menu.Items, _viewModel!, this, message.ProfileAgentId, message.SenderLabel);
        }
    }

    /// <param name="objectId">The object that spoke, of which <paramref name="agentId"/> is the owner and <paramref name="name"/> the name.</param>
    private void AddObjectOwnerActions(ContextMenu menu, Guid agentId, string name, Guid objectId)
    {
        // Who is asked about, written to or blocked is the owner, and must not get the name of the object
        void WithOwner(Func<string, Task> action) => RunInBackground(async () => await action(await _viewModel!.OwnerNameAsync(agentId, name)));

        menu.Items.Add(CreateMenuItem(
            "View owner's profile",
            () => Dispatcher.UIThread.Post(
                () => WithOwner(owner =>
                {
                    _viewModel?.RequestResidentProfile(agentId, owner);
                    return Task.CompletedTask;
                }),
                DispatcherPriority.Background)));
        var message = CreateMenuItem(
            "Send IM to owner…",
            () => WithOwner(owner =>
            {
                _viewModel?.OpenDirectMessage(agentId, owner);
                return Task.CompletedTask;
            }));
        message.IsEnabled = _viewModel?.RlvAllowsConversation(agentId) != false;
        menu.Items.Add(message);
        menu.Items.Add(CreateMenuItem("Add owner as friend…", () => WithOwner(owner => RequestPrompts.OfferFriendshipAsync(_viewModel!, this, agentId, owner))));
        menu.Items.Add(CreateMenuItem("Teleport to owner…", () => WithOwner(owner => _viewModel!.TeleportToAgentAsync(agentId, owner))));
        menu.Items.Add(CreateMenuItem("Offer owner a teleport", () => WithOwner(owner => RequestPrompts.OfferTeleportAsync(_viewModel!, this, agentId, owner))));
        menu.Items.Add(CreateMenuItem("Request teleport from owner", () => WithOwner(owner => RequestPrompts.RequestTeleportAsync(_viewModel!, this, agentId, owner))));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateMenuItem(
            "Report abuse…",
            () => Dispatcher.UIThread.Post(() => _ = ShowAbuseReportAsync(objectId, name, isObject: true), DispatcherPriority.Background)));
        menu.Items.Add(CreateMenuItem("Block object", () => RunInBackground(() => _viewModel!.MuteObjectAsync(objectId, name))));
        menu.Items.Add(CreateMenuItem("Block owner…", () => WithOwner(owner => _viewModel!.BlockResidentAsync(agentId, owner))));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateMenuItem("Copy object name", () => CopyToClipboard(name, "Name copied to the clipboard.")));
        menu.Items.Add(CreateMenuItem("Copy URL", () => CopyToClipboard($"secondlife:///app/agent/{agentId}/about", "Profile URL copied to the clipboard.")));
        menu.Items.Add(CreateMenuItem("Copy mention URI", () => CopyToClipboard($"secondlife:///app/agent/{agentId}/mention", "Mention URI copied to the clipboard.")));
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

    /// <summary>Help > Copy last crash report: the newest report (this run or an earlier one) as text.</summary>
    private void OnCopyCrashReportClick(object? sender, RoutedEventArgs e)
    {
        if (CrashReporter.ReadLatest(out var path) is { } text && path is not null)
        {
            CopyToClipboard(text, $"Crash report {Path.GetFileName(path)} copied to the clipboard.");
        }
        else
        {
            _viewModel?.Announcer.Announce("There is no crash report.", AnnouncementPriority.Polite);
        }
    }

    /// <summary>
    /// Help > Save a diagnostic report now: the same report without a failure, for a hang or a glitch that throws
    /// nothing. Saved to the crash reports folder and copied.
    /// </summary>
    private void OnSaveDiagnosticReportClick(object? sender, RoutedEventArgs e)
    {
        var path = CrashReporter.Report("manual", exception: null, terminating: false, note: "Requested from the Help menu.");
        if (path is not null && CrashReporter.ReadLatest(out _) is { } text)
        {
            CopyToClipboard(text, $"Diagnostic report {Path.GetFileName(path)} saved and copied to the clipboard.");
        }
        else
        {
            _viewModel?.Announcer.Announce("The diagnostic report could not be written.", AnnouncementPriority.Assertive);
        }
    }

    private async void OnOpenCrashReportsFolderClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var directory = Directory.CreateDirectory(CrashReporter.DirectoryPath);
            if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
            {
                await launcher.LaunchDirectoryInfoAsync(directory);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _viewModel?.Announcer.Announce($"Could not open the folder: {exception.Message}", AnnouncementPriority.Assertive);
        }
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

    private async Task ShowAbuseReportAsync(Guid targetId, string name, bool isObject = false)
    {
        if (_viewModel is null)
        {
            return;
        }

        var request = await new AbuseReportWindow(name, isObject).ShowDialog<AbuseReportRequest?>(this);
        if (request is not null)
        {
            // Object reports set object_id and leave abuser_id empty (llfloaterreporter.cpp
            // LLFloaterReporter::showFromObject; UserReport template field order).
            await _viewModel.ReportAbuseAsync(
                targetId,
                name,
                request.Category,
                request.Summary,
                request.Details,
                isObject);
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
            var window = new ShortcutsWindow(this);
            window.Show(this);
        }, DispatcherPriority.Background);
    }

    private SupportInfo BuildSupportInfo()
    {
        var card = WorldViewport.RendererName;
        var memory = GraphicsMemoryQuery.Query(card);
        var info = new SupportInfo
        {
            GraphicsCard = card.Length > 0 ? card : memory?.AdapterName ?? string.Empty,
            GraphicsMemoryMegabytes = memory?.DedicatedMegabytes ?? 0,
            MemoryMegabytes = memory?.PhysicalMegabytes ?? GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024),
            WindowWidth = (int)(Bounds.Width * RenderScaling),
            WindowHeight = (int)(Bounds.Height * RenderScaling),
            UiScale = _viewModel?.Settings.EffectiveUiScale ?? 1,
            DrawDistance = _viewModel?.Settings.WorldDrawDistance ?? 0,
            Quality = WorldViewport.QualityLevel,
        };
        if (_viewModel is not { IsConnected: true, Client: { } client } viewModel)
        {
            return info;
        }

        try
        {
            info = info with { SimulatorVersion = client.Regions.ChannelVersion, Connection = client.Diagnostics.GetCircuitHealth() };
            return viewModel.RlvHidesLocation || client.Avatar.Location is not { } location
                ? info
                : info with { Region = viewModel.RegionName, Position = location.Position };
        }
        catch (InvalidOperationException)
        {
            // The session ended meanwhile
            return info;
        }
    }

    private void OnAboutRequested(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var window = new AboutWindow(BuildSupportInfo(), _viewModel?.IsConnected == true ? _viewModel.Client : null);
            window.ShowDialog(this);
        }, DispatcherPriority.Background);
    }

    private void OnPreferencesRequested(object? sender, EventArgs e) => ShowPreferences(string.Empty);

    /// <param name="searched">What to look for among the settings, if anything.</param>
    private void ShowPreferences(string searched)
    {
        if (_viewModel is null)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            var window = new PreferencesWindow(_viewModel);
            window.LookFor(searched);
            window.ShowDialog(this);
        }, DispatcherPriority.Background);
    }

    private object? _savedCenterTab;
    private readonly List<Window> _uiHiddenWindows = [];

    /// <summary>
    /// LLViewToggleUI (llviewermenu.cpp:4848-4887): hiding asks first (ConfirmHideUI) and is ignored in mouselook;
    /// showing needs no answer.
    /// </summary>
    public async Task ToggleUiControlsAsync(bool confirm)
    {
        if (_viewModel is not { } model)
        {
            return;
        }

        if (model.UiControlsVisible)
        {
            if (WorldViewport.MouselookMode)
            {
                return;
            }

            if (confirm
                && await ShowConfirmAsync(
                    "Hide all controls",
                    "This action will hide all menu items and buttons. To get them back, click Ctrl+Shift+U again.") == false)
            {
                return;
            }
        }

        model.UiControlsVisible = !model.UiControlsVisible;
    }

    private void OnHideAllControlsClick(object? sender, RoutedEventArgs e) => _ = ToggleUiControlsAsync(confirm: true);

    /// <summary>Tools.EnableSelectNextPart: the four entries need a selection while editing linked parts or faces.</summary>
    private void OnSelectElementsMenuOpened(object? sender, RoutedEventArgs e)
    {
        var enabled = WorldViewport.CanSelectNextPart;
        SelectNextPartMenuItem.IsEnabled = enabled;
        SelectPreviousPartMenuItem.IsEnabled = enabled;
        IncludeNextPartMenuItem.IsEnabled = enabled;
        IncludePreviousPartMenuItem.IsEnabled = enabled;
    }

    private void OnSelectNextPartClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } && Enum.TryParse<WorldSelectNextPartMode>(tag, out var mode))
        {
            WorldViewport.SelectNextPart(mode);
        }
    }

    /// <summary>
    /// LLViewerWindow::setUIVisibility (llviewerwindow.cpp:6383-6405): the bound chrome hides through
    /// UiControlsVisible; here the side columns collapse, the tab strip hides with the World tab selected, and
    /// open floaters (owned windows) hide and come back with the controls.
    /// </summary>
    private void ApplyUiControlsVisibility(bool visible)
    {
        ApplySidePanels();
        var tabStrip = CenterTabs.GetVisualDescendants()
            .OfType<global::Avalonia.Controls.Presenters.ItemsPresenter>()
            .FirstOrDefault(presenter => presenter.Name == "PART_ItemsPresenter" && ReferenceEquals(presenter.TemplatedParent, CenterTabs));
        if (visible == false)
        {
            _savedCenterTab = CenterTabs.SelectedItem;
            CenterTabs.SelectedItem = WorldTab;
            WorldViewMenuButton.IsChecked = false;
            if (tabStrip is not null)
            {
                tabStrip.IsVisible = false;
            }

            _uiHiddenWindows.Clear();
            foreach (var owned in OwnedWindows)
            {
                if (owned.IsVisible)
                {
                    _uiHiddenWindows.Add(owned);
                    owned.Hide();
                }
            }

            WorldViewport.Focus();
        }
        else
        {
            if (tabStrip is not null)
            {
                tabStrip.IsVisible = true;
            }

            if (_savedCenterTab is not null)
            {
                CenterTabs.SelectedItem = _savedCenterTab;
                _savedCenterTab = null;
            }

            foreach (var hidden in _uiHiddenWindows)
            {
                // Hide() detaches an owned window from its owner; show it owned again so it stays above the
                // viewer and is found through OwnedWindows.
                hidden.Show(this);
            }

            _uiHiddenWindows.Clear();
        }

        DiagnosticsHub.Record("ui-controls", visible ? "Controls shown." : "All controls hidden.", new
        {
            visible,
            tabStripFound = tabStrip is not null,
            hiddenWindows = _uiHiddenWindows.Count,
        });
    }

    /// <summary>Opens the inventory window and waits for its roots (built synchronously when it opens).</summary>
    private async Task<InventoryViewModel?> OpenInventoryViewModelAsync()
    {
        OpenInventoryWindow();
        var inventory = _inventoryWindow?.ViewModel;
        for (var attempt = 0; inventory is not null && inventory.Roots.Count == 0 && attempt < 40; attempt++)
        {
            await Task.Delay(50).ConfigureAwait(true);
        }

        return inventory;
    }

    /// <summary>menu_attachment_self.xml "Show in inventory": select the worn item in the inventory tree.</summary>
    private async Task ShowAttachmentInInventoryAsync(Guid attachmentObjectId)
    {
        if (_viewModel?.ResolveAttachmentItem(attachmentObjectId) is not { ItemId: var itemId } || itemId == Guid.Empty)
        {
            return;
        }

        if (await OpenInventoryViewModelAsync().ConfigureAwait(true) is { } inventory)
        {
            var shown = await inventory.ShowItemAsync(itemId).ConfigureAwait(true);
            DiagnosticsHub.Record("world-menu", "Show attachment in inventory.", new { action = "showInInventory", attachmentObjectId, itemId, shown });
        }
    }

    /// <summary>menu_attachment_self.xml Add to/Remove from favorites, mirrored into an open inventory tree.</summary>
    private async Task SetAttachmentFavoriteAsync(Guid attachmentObjectId, bool favorite)
    {
        if (_viewModel?.ResolveAttachmentItem(attachmentObjectId) is not { ItemId: var itemId } || itemId == Guid.Empty)
        {
            return;
        }

        if (await _viewModel.SetItemFavoriteAsync(itemId, favorite).ConfigureAwait(true) is { } confirmed)
        {
            foreach (var window in InventoryWindows)
            {
                window.ViewModel?.ApplyItemFavorite(itemId, confirmed);
            }
        }
    }

    /// <summary>menu_avatar_self.xml "Now wearing..." (COF) and "My Outfits...": a single-folder inventory window.</summary>
    private async Task OpenSystemFolderWindowAsync(int preferredType)
    {
        if (await OpenInventoryViewModelAsync().ConfigureAwait(true) is { } inventory)
        {
            var opened = inventory.OpenSystemFolderWindow(preferredType);
            DiagnosticsHub.Record("world-menu", "Opened a system folder window.", new { action = "systemFolder", preferredType, opened });
        }
    }

    private async Task DeleteScriptsAsync(IReadOnlyList<Guid> objectIds, string objectName)
    {
        var which = objectIds.Count > 1 ? $"the {objectIds.Count} selected objects" : objectName;
        if (await _viewModel!.ConfirmAsync!("Delete scripts", $"Delete all scripts in {which}? They do not go to the Trash and cannot be brought back."))
        {
            await _viewModel.ApplyObjectScriptActionAsync(objectIds, which, ObjectScriptAction.Delete);
        }
    }

    private IReadOnlyList<Guid> _beaconHighlights = [];
    private IReadOnlyList<Guid> _landHighlights = [];

    private async Task<bool> ShowConfirmAsync(string title, string message)
    {
        var window = new ConfirmWindow(title, message);
        return await window.ShowDialog<bool>(DialogOwner);
    }

    private void OnShowAllSendersClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { } viewModel)
        {
            viewModel.NearbyChatShows = 0;
        }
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
            TakeInventoryDrops(_viewerPanelsWindow);
            _viewerPanelsWindow.Closed += (_, _) => _viewerPanelsWindow = null;
            _viewerPanelsWindow.Show(this);
        }
        else
        {
            _viewerPanelsWindow.Activate();
        }

        _viewerPanelsWindow.SelectTab(tab);
    }

    /// <summary>Ctrl+Up and Ctrl+Down go through the lines sent before (LLChatEntry::handleSpecialKey).</summary>
    private void OnRecallSentLineKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Control || e.Key is not (Key.Up or Key.Down) || sender is not TextBox box || _viewModel is null)
        {
            return;
        }

        if (_viewModel.RecallSentLine(e.Key == Key.Up, ReferenceEquals(box, WorldChatComposer)))
        {
            box.CaretIndex = box.Text?.Length ?? 0;
        }

        e.Handled = true;
    }

    private void OnComposerKeyDown(object? sender, KeyEventArgs e)
    {
        // Ctrl+Enter inserts a newline (AcceptsReturn); a plain Enter sends. The window-level tunnel
        // handler normally consumes Enter first, so this is the attach-point fallback.
        if (e.Key != Key.Enter || (e.KeyModifiers & KeyModifiers.Control) != 0)
        {
            return;
        }

        if (_viewModel?.SendCommand.CanExecute(null) == true)
        {
            _viewModel.SendCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>Enter sends the world bar's line; Escape returns keyboard focus to the 3D view.</summary>
    private async void OnWorldChatKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_viewModel is not null)
            {
                _viewModel.WorldChatOpen = false;
            }

            WorldViewport.Focus();
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Enter || e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            return;
        }

        e.Handled = true;
        if (_viewModel is not null)
        {
            await _viewModel.SendWorldChatAsync();
        }
    }

    private async void OnWorldChatSendClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
        {
            await _viewModel.SendWorldChatAsync();
        }
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        _viewModel?.SetWindowActive(ForegroundWindow.Is(this));
        _viewModel?.SetInBackground(false);
        IdleClock.Touch();
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        _viewModel?.SetWindowActive(false);
        ExitMouselook();
        ExitFlycam();
        WorldViewport.CancelObjectGrab();
        _ownKeysDown.Clear();
        _worldMovementKeys.Clear();
        _worldHeldKeys.Clear();
        _heldModifierKeys.Clear();
        _worldCameraKeys.Clear();
        WorldViewport.SetCameraInput(WorldCameraInput.None);
        _jumpHeld = false;
        _jumpAutoFlyGeneration++;
        _downHeld = false;
        _flyHeld = false;
        if (_doubleTapRunActive == true)
        {
            _doubleTapRunActive = false;
            if (_viewModel?.IsRunning == true)
            {
                _ = _viewModel.SetRunningAsync(false);
            }
        }

        _viewModel?.ReleaseMovementHolds();
    }

    private void OnCenterTabsSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var worldVisible = ReferenceEquals(CenterTabs.SelectedItem, WorldTab);
        if (_viewModel is not null)
        {
            _viewModel.IsWorldViewVisible = worldVisible;
        }

        UpdateWorldView();
        if (worldVisible == true)
        {
            // Move focus out of the hidden Chat composer so WASD edits the avatar, not a
            // transcript that is no longer visible. The tab content can realize after this
            // notification, so focus again once layout has attached the viewport; otherwise
            // the first WASD presses after login went to wherever focus was left.
            WorldViewport.Focus();
            Dispatcher.UIThread.Post(() => WorldViewport.Focus(), DispatcherPriority.Loaded);
            return;
        }

        ExitMouselook();
        ExitFlycam();
        ReleaseWorldMovementKeys();
    }

    private void OnWorldViewportLostFocus(object? sender, RoutedEventArgs e)
    {
        ReleaseWorldMovementKeys();
        // A grab has no release edge when the viewport loses focus; end it like LLToolGrabBase::
        // onMouseCaptureLost does.
        WorldViewport.CancelObjectGrab();
    }

    /// <summary>
    /// Right mouse held during an Alt camera drag pushes the avatar forward (LLToolFocus). Releasing
    /// it keeps a keyboard-forward hold alive if one is still pressed.
    /// </summary>
    /// <summary>
    /// menu_edit.xml's world-selection shortcuts: Ctrl+Z/Y undo/redo, Ctrl+Del delete, Ctrl+E edit
    /// and Ctrl+D duplicate. Ctrl+D falls through to Disconnect when nothing is selected.
    /// </summary>
    private bool TryHandleWorldSelectionShortcut(KeyEventArgs e)
    {
        if (_viewModel is null || (e.KeyModifiers & KeyModifiers.Control) == 0)
        {
            return false;
        }

        var roots = WorldViewport.SelectedRootIds;
        if (roots.Count == 0)
        {
            return false;
        }

        var ids = roots.ToArray();
        if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            // menu_viewer.xml: Edit > Unlink (control|shift|L).
            if (e.Key != Key.L)
            {
                return false;
            }

            RunInBackground(async () =>
            {
                if (await _viewModel.MayUnlinkAsync(ids) == false)
                {
                    return;
                }

                foreach (var id in ids)
                {
                    await _viewModel.UnlinkSelectedObjectAsync(id);
                }
            });
            DiagnosticsHub.Record("input", "World unlink shortcut.", new { roots = ids });
            return true;
        }

        if (e.KeyModifiers != KeyModifiers.Control)
        {
            return false;
        }

        switch (e.Key)
        {
            case Key.Z:
                RunInBackground(() => _viewModel.Client?.Objects.UndoAsync(ids, WorldViewport.EditLinkedParts) ?? Task.CompletedTask);
                break;
            case Key.Y:
                RunInBackground(() => _viewModel.Client?.Objects.RedoAsync(ids, WorldViewport.EditLinkedParts) ?? Task.CompletedTask);
                break;
            case Key.Delete:
                RunInBackground(() => _viewModel.DeleteObjectsAsync(ids));
                break;
            case Key.E:
            {
                var selectedId = WorldViewport.SelectedObjectId ?? ids[0];
                _viewModel.RequestObjectEdit(
                    selectedId,
                    _viewModel.ResolveObjectDisplayName(selectedId),
                    ids);
                break;
            }
            case Key.D:
                DuplicateWorldSelection(ids);
                break;
            case Key.L:
                // menu_viewer.xml: Edit > Link (control|L).
                RunInBackground(() => _viewModel.LinkSelectedObjectRootsAsync(ids));
                break;
            default:
                return false;
        }

        DiagnosticsHub.Record("input", "World selection shortcut.", new { key = e.Key.ToString(), roots = ids });
        return true;
    }

    private void DuplicateWorldSelection(IReadOnlyList<Guid> roots)
    {
        if (_viewModel?.Client is not { } client)
        {
            return;
        }

        _ = DuplicateWorldSelectionAsync(client, roots);
    }

    private async Task DuplicateWorldSelectionAsync(
        SecondLifeClient client,
        IReadOnlyList<Guid> roots,
        bool selectCopies = true,
        bool announce = true)
    {
        try
        {
            var copies = await client.Objects.DuplicateObjectsAsync(
                roots,
                System.Numerics.Vector3.Zero,
                selectCopies,
                _viewModel?.SessionToken ?? CancellationToken.None).ConfigureAwait(true);
            DiagnosticsHub.Record("object-duplicate", "Objects duplicated.", new
            {
                roots,
                selectCopies,
                copies = copies.Select(copy => copy.Id).ToArray(),
            });
            if (announce)
            {
                _viewModel?.Announcer.Announce(
                    $"Duplicated {copies.Count} object{(copies.Count == 1 ? string.Empty : "s")}.",
                    AnnouncementPriority.Polite);
            }

            if (selectCopies && copies.Count > 0)
            {
                WorldViewport.SelectObject(copies[0].Id);
                foreach (var copy in copies.Skip(1))
                {
                    WorldViewport.SelectObject(copy.Id, extend: true);
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            DiagnosticsHub.Record("object-duplicate", "Duplicate rejected.", new
            {
                roots,
                error = exception.Message,
            });
            _viewModel?.Announcer.Announce(
                $"Duplicate rejected: {exception.Message}",
                AnnouncementPriority.Assertive);
        }
    }

    /// <summary>
    /// LLManipTranslate's Shift copy: the selection is duplicated at its pre-drag position without
    /// selecting the copies, so the continued drag moves the originals and leaves the copies behind.
    /// A rejected copy is announced and the drag still moves the originals.
    /// </summary>
    private void OnWorldManipulatorCopyRequested(object? sender, WorldViewport.WorldManipulatorCopyRequest request)
    {
        if (_viewModel?.Client is not { } client || request.RootIds.Count == 0)
        {
            return;
        }

        _ = DuplicateWorldSelectionAsync(client, request.RootIds, selectCopies: false, announce: false);
    }

    /// <summary>toggle_voice / voice_follow_key from the middle mouse button (llviewerinput.cpp:907-930).</summary>
    private void OnVoiceKeyRequested(object? sender, WorldViewport.WorldVoiceKeyRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (request.Hold)
        {
            if (request.Down || _viewModel.VoicePttState)
            {
                _viewModel.SetVoicePttState(request.Down);
            }
        }
        else
        {
            _viewModel.ToggleVoicePtt();
        }
    }

    private void OnCameraDragForwardRequested(object? sender, WorldViewport.WorldCameraDragForwardRequest request)
    {
        if (_viewModel is null || _cameraDragForwardHeld == request.Active)
        {
            return;
        }

        _cameraDragForwardHeld = request.Active;
        if (request.Active)
        {
            _viewModel.BeginMovementHold(MovementControls.Forward);
            return;
        }

        _viewModel.EndMovementHold(MovementControls.Forward);
        if (_worldMovementKeys.Values.Any(controls => (controls & MovementControls.Forward) != 0))
        {
            _viewModel.BeginMovementHold(MovementControls.Forward);
        }
    }

    /// <summary>
    /// Starts a held jump: Up stays in the movement controls until the key is released, and after
    /// 0.5 s the avatar takes off when AutomaticFly is on (the default), matching
    /// LLViewerInput::agent_jump's per-frame moveUp(1) plus setFlying(true)
    /// (llviewerinput.cpp:90-115, settings.xml AutomaticFly).
    /// </summary>
    private void BeginHeldJump()
    {
        if (_viewModel is null)
        {
            return;
        }

        _viewModel.BeginJumpHold();
        var generation = ++_jumpAutoFlyGeneration;
        DispatcherTimer.RunOnce(() =>
        {
            if (generation != _jumpAutoFlyGeneration || _jumpHeld == false)
            {
                return;
            }

            if (_viewModel is { IsConnected: true, IsFlying: false, JumpTakesOff: true } viewModel
                && viewModel.FlyCommand.CanExecute(null))
            {
                viewModel.FlyCommand.Execute(null);
                DiagnosticsHub.Record("input", "Held jump engaged automatic fly.", new { });
            }
        }, TimeSpan.FromMilliseconds(500), DispatcherPriority.Default);
    }

    private static bool IsModifierKey(Key key)
    {
        return key is Key.LeftShift or Key.RightShift
            or Key.LeftCtrl or Key.RightCtrl
            or Key.LeftAlt or Key.RightAlt
            or Key.LWin or Key.RWin;
    }

    private static KeyModifiers ModifierMask(Key key)
    {
        return key switch
        {
            Key.LeftShift or Key.RightShift => KeyModifiers.Shift,
            Key.LeftCtrl or Key.RightCtrl => KeyModifiers.Control,
            Key.LeftAlt or Key.RightAlt => KeyModifiers.Alt,
            Key.LWin or Key.RWin => KeyModifiers.Meta,
            _ => KeyModifiers.None,
        };
    }

    private void ApplyModifierTransition(KeyEventArgs e, bool pressed)
    {
        if (pressed)
        {
            _heldModifierKeys.Add(e.Key);
        }
        else
        {
            _heldModifierKeys.Remove(e.Key);
        }
    }

    private KeyModifiers HeldModifierState()
    {
        var modifiers = KeyModifiers.None;
        foreach (var held in _heldModifierKeys)
        {
            modifiers |= ModifierMask(held);
        }

        return modifiers;
    }

    /// <summary>
    /// Re-resolves every held World key against a new modifier mask, the way LLViewerInput rebuilds
    /// held controls from the current mask (llviewerinput.cpp:1878-1951). Releasing Shift while A is
    /// held switches strafe back to turn; pressing Alt while W is held moves it from movement to the
    /// camera; releasing Alt returns it to movement.
    /// </summary>
    private void RebuildWorldHolds(KeyModifiers modifiers)
    {
        if (_viewModel is null)
        {
            return;
        }

        var mouselook = _viewModel.IsMouselook;
        var seated = _viewModel.IsSeated && mouselook == false;
        var shift = (modifiers & KeyModifiers.Shift) != 0;
        var desiredMovement = new Dictionary<Key, MovementControls>();
        var desiredCamera = new Dictionary<Key, WorldCameraInput>();
        var desiredFlycam = new Dictionary<Key, WorldFlycamInput>();
        Key? jumpKey = null;
        Key? downKey = null;
        foreach (var key in _worldHeldKeys)
        {
            if (_flycamMode)
            {
                var flycamInput = WorldKeyboardBindings.FlycamForKey(key, modifiers);
                if (flycamInput != WorldFlycamInput.None)
                {
                    desiredFlycam[key] = flycamInput;
                }

                continue;
            }

            var cameraInput = WorldCameraInput.None;
            if (mouselook == false)
            {
                if (WorldKeyboardBindings.IsRollResetKey(key, modifiers))
                {
                    // roll_reset is one-shot; it fired on the key-down carrying this mask.
                    continue;
                }

                cameraInput = WorldKeyboardBindings.CameraForKey(key, modifiers);
                if (cameraInput == WorldCameraInput.None)
                {
                    cameraInput = WorldKeyboardBindings.RollForKey(key, modifiers);
                }
            }

            if (cameraInput == WorldCameraInput.None && seated)
            {
                cameraInput = WorldKeyboardBindings.SittingCameraForKey(key, modifiers);
            }

            if (cameraInput != WorldCameraInput.None)
            {
                desiredCamera[key] = cameraInput;
                continue;
            }

            if (seated == false && WorldKeyboardBindings.IsCrouchToggleKey(key, modifiers))
            {
                // toggle_down latches on its own key-down; it is not a held control.
                continue;
            }

            if (WorldKeyboardBindings.MovementForKey(key, shift, mouselook) is { } controls)
            {
                desiredMovement[key] = controls;
                continue;
            }

            if (WorldKeyboardBindings.IsJumpKey(key))
            {
                jumpKey ??= key;
                continue;
            }

            if (WorldKeyboardBindings.IsDownKey(key))
            {
                downKey ??= key;
                continue;
            }

            // F/Home toggle flight on key-down; a modifier change must not re-toggle it.
        }

        if (_flycamMode)
        {
            if (_worldMovementKeys.Count > 0)
            {
                _worldMovementKeys.Clear();
                _viewModel.ReleaseMovementHolds();
            }

            if (_worldCameraKeys.Count > 0)
            {
                _worldCameraKeys.Clear();
                WorldViewport.SetCameraInput(WorldCameraInput.None);
            }

            if (_jumpHeld)
            {
                _jumpHeld = false;
                _jumpAutoFlyGeneration++;
                _viewModel.EndJumpHold();
            }

            if (_downHeld)
            {
                _downHeld = false;
                _viewModel.EndMovementHold(MovementControls.Down);
            }

            _flycamKeys.Clear();
            foreach (var pair in desiredFlycam)
            {
                _flycamKeys[pair.Key] = pair.Value;
            }

            ApplyFlycamInput();
            return;
        }

        _worldCameraKeys.Clear();
        foreach (var pair in desiredCamera)
        {
            _worldCameraKeys[pair.Key] = pair.Value;
        }

        ApplyWorldCameraInput();

        var oldMovement = MovementControls.None;
        foreach (var held in _worldMovementKeys.Values)
        {
            oldMovement |= held;
        }

        _worldMovementKeys.Clear();
        foreach (var pair in desiredMovement)
        {
            _worldMovementKeys[pair.Key] = pair.Value;
        }

        var newMovement = MovementControls.None;
        foreach (var controls in desiredMovement.Values)
        {
            newMovement |= controls;
        }

        var released = oldMovement & ~newMovement;
        var pressed = newMovement & ~oldMovement;
        if (released != MovementControls.None)
        {
            _viewModel.EndMovementHold(released);
        }

        if (pressed != MovementControls.None)
        {
            _viewModel.BeginMovementHold(pressed);
        }

        if (_jumpHeld && jumpKey is null)
        {
            _jumpHeld = false;
            _jumpAutoFlyGeneration++;
            _viewModel.EndJumpHold();
        }
        else if (_jumpHeld == false && jumpKey is not null)
        {
            _jumpHeld = true;
            _viewModel.BeginJumpHold();
            // Automatic fly belongs to the original press; a modifier release only resumes the climb.
        }

        if (_downHeld && downKey is null)
        {
            _downHeld = false;
            _viewModel.EndMovementHold(MovementControls.Down);
        }
        else if (_downHeld == false && downKey is not null)
        {
            _downHeld = true;
            _viewModel.BeginMovementHold(MovementControls.Down);
        }
    }

    private void ReleaseWorldMovementKeys()
    {
        var hadHolds = _worldMovementKeys.Count > 0 || _downHeld || _jumpHeld;
        _worldMovementKeys.Clear();
        _worldHeldKeys.Clear();
        _jumpHeld = false;
        _jumpAutoFlyGeneration++;
        _downHeld = false;
        _flyHeld = false;
        if (_doubleTapRunActive == true)
        {
            _doubleTapRunActive = false;
            if (_viewModel?.IsRunning == true)
            {
                _ = _viewModel.SetRunningAsync(false);
            }
        }

        if (_worldCameraKeys.Count > 0)
        {
            _worldCameraKeys.Clear();
            WorldViewport.SetCameraInput(WorldCameraInput.None);
        }

        if (hadHolds)
        {
            _viewModel?.ReleaseMovementHolds();
            SubmitGameControl();
        }
    }

    // ArrowKeysAlwaysMove (llviewerwindow.cpp:3260-3290), for the chat box of the world view
    private bool MovesWhileWriting(KeyEventArgs e)
    {
        return _viewModel?.ArrowKeysAlwaysMove == true
            && ReferenceEquals(e.Source, WorldChatComposer)
            && e.KeyModifiers == KeyModifiers.None
            && e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home;
    }

    private static bool IsTextEntrySource(object? source)
    {
        return source is TextBox or SelectableTextBlock or ComboBox;
    }

    /// <summary>
    /// start_gesture: open the chat entry, pre-filling "/" when the composer is empty so the next token can
    /// be a gesture trigger (llviewerinput.cpp:720-740).
    /// </summary>
    private void StartGestureChat()
    {
        SelectCenterTab("chat");
        Dispatcher.UIThread.Post(() =>
        {
            Composer.Focus();
            if (string.IsNullOrEmpty(Composer.Text))
            {
                Composer.Text = "/";
            }

            Composer.CaretIndex = Composer.Text?.Length ?? 0;
        }, DispatcherPriority.Background);
    }

    /// <summary>Emoji autocomplete on the conversation composer (EP2).</summary>
    public EmojiCompletionController ComposerEmojiCompletion { get; }

    /// <summary>Emoji autocomplete on the nearby chat bar (EP2).</summary>
    public EmojiCompletionController WorldChatEmojiCompletion { get; }

    /// <summary>Gesture trigger autocomplete on the conversation composer while it targets nearby chat.</summary>
    public GestureCompletionController ComposerGestureCompletion { get; }

    /// <summary>Gesture trigger autocomplete on the nearby chat bar.</summary>
    public GestureCompletionController WorldChatGestureCompletion { get; }

    /// <summary>The people list after "@" on the conversation composer.</summary>
    public MentionCompletionController ComposerMentionCompletion { get; }

    /// <summary>The people list after "@" on the nearby chat bar.</summary>
    public MentionCompletionController WorldChatMentionCompletion { get; }

    /// <summary>Turns the mouse wheel over the transcript, for diagnostics.</summary>
    public object WheelOverTranscript(double delta, bool control)
    {
        var offset = Transcript.Wheel(delta, control);
        return new { transcript = _viewModel?.ChatFontSize, composer = Composer.FontSize, worldChat = WorldChatComposer.FontSize, offset };
    }

    internal static void OnGestureCompleted(string trigger) =>
        DiagnosticsHub.Record("gesture-complete", "Gesture trigger completed.", new { trigger });

    internal static void OnEmojiCompleted(EmojiEntry emoji, bool fullCode) =>
        DiagnosticsHub.Record("emoji-complete", "Emoji shortcode completed.", new { emoji.Character, emoji.Name, fullCode });

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (ReadOwnKeyDown(e))
        {
            e.Handled = true;
            return;
        }

        // An open emoji completion list takes its navigation keys before the send/escape handling below.
        if (ComposerEmojiCompletion.HandleKey(e) || WorldChatEmojiCompletion.HandleKey(e))
        {
            e.Handled = true;
            return;
        }

        if (ComposerMentionCompletion.HandleKey(e) || WorldChatMentionCompletion.HandleKey(e))
        {
            e.Handled = true;
            return;
        }

        // The gesture list consumes its navigation keys; Enter fills in the trigger and falls through to send.
        if (ComposerGestureCompletion.HandleKey(e) || WorldChatGestureCompletion.HandleKey(e))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.G && e.KeyModifiers == KeyModifiers.Control)
        {
            // menu_viewer.xml: Communicate > Gestures... (control|G)
            ShowGestures();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.K && e.KeyModifiers == KeyModifiers.Control)
        {
            ShowQuickSwitch();
            e.Handled = true;
            return;
        }

        if (IsModifierKey(e.Key))
        {
            ApplyModifierTransition(e, pressed: true);
            if (ReferenceEquals(CenterTabs.SelectedItem, WorldTab) && IsTextEntrySource(e.Source) == false)
            {
                RebuildWorldHolds(HeldModifierState());
                // Alt alone activates the window menu bar and takes focus from the viewport. In the
                // world Alt is a camera modifier, so consume it (official third-person Alt+WASD).
                e.Handled = e.Key is Key.LeftAlt or Key.RightAlt;
            }

            return;
        }

        // Enter in the multi-line main composer sends; Ctrl+Enter is left to the TextBox so it can
        // insert a newline. This runs in the tunnel phase, before AcceptsReturn sees the key.
        if (e.Key == Key.Enter
            && ReferenceEquals(e.Source, Composer)
            && (e.KeyModifiers & KeyModifiers.Control) == 0)
        {
            if (_viewModel?.SendCommand.CanExecute(null) == true)
            {
                _viewModel.SendCommand.Execute(null);
                e.Handled = true;
            }

            return;
        }

        if (WorldChatComposer.IsFocused && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            // The tunnel handler runs before the bar's own KeyDown; unconditional here so Escape
            // returns focus even when the event source is not the text box (diagnostics key injection).
            // Escape also folds the bar away without sending.
            if (_viewModel is not null)
            {
                _viewModel.WorldChatOpen = false;
            }

            WorldViewport.Focus();
            e.Handled = true;
            return;
        }

        if (ReferenceEquals(CenterTabs.SelectedItem, WorldTab) && (IsTextEntrySource(e.Source) == false || MovesWhileWriting(e)))
        {
            _worldHeldKeys.Add(e.Key);
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && e.Source is not Button)
            {
                // key_bindings.xml start_chat: Enter opens chat entry from the world. The world view
                // keeps its own bottom nearby-chat bar instead of switching away to the Chat tab;
                // the bar stays hidden until this point so it does not cover the 3D view.
                if (_viewModel is not null)
                {
                    _viewModel.WorldChatOpen = true;
                }

                WorldChatComposer.Focus();
                WorldChatComposer.CaretIndex = WorldChatComposer.Text?.Length ?? 0;
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape && _flycamMode)
            {
                ExitFlycam();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape && _viewModel?.IsMouselook == true)
            {
                // Escape leaves mouselook first, as the official AVATAR_ACTION_ESCAPE does.
                ExitMouselook();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape && _viewModel?.IsOnCameraPath == true)
            {
                _viewModel.StopCameraPath();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.F && (e.KeyModifiers & (KeyModifiers.Alt | KeyModifiers.Shift)) == (KeyModifiers.Alt | KeyModifiers.Shift))
            {
                // The official joystick-flycam shortcut (alt|shift|F) toggles the free camera.
                ToggleFlycam();
                e.Handled = true;
                return;
            }

            if (_flycamMode && e.Key == Key.Z && e.KeyModifiers == KeyModifiers.None)
            {
                // key_bindings.xml flycam: Z is toggle_flycam.
                ExitFlycam();
                e.Handled = true;
                return;
            }

            if (_flycamMode && e.Key == Key.Home && e.KeyModifiers == KeyModifiers.None)
            {
                // key_bindings.xml flycam: Home is flycam_unroll, a no-op unless Allow Roll is on (llagentcamera.cpp:3270-3274).
                WorldViewport.Camera?.StartUnroll();
                e.Handled = true;
                return;
            }

            // Gesture keys run after UI/tool handling and before the viewer's key bindings
            // (LLViewerWindow::handleKey -> LLGestureMgr::triggerGesture, llviewerwindow.cpp:3306-3315).
            // A matching active gesture consumes the key; otherwise it falls through normally.
            if (GestureKeyboard.TryGetAssetKey(e.Key, e.KeyModifiers, out var gestureKey, out var gestureMask)
                && _viewModel?.TriggerGestureKey(gestureKey, gestureMask) == true)
            {
                e.Handled = true;
                return;
            }

            if (_viewModel is { LetterKeysStartChat: true, IsMouselook: false } && _flycamMode == false
                && WorldKeyboardBindings.StartsChatLine(e.Key, e.KeyModifiers))
            {
                // LetterKeysFocusChatBar (llviewerwindow.cpp:3325-3345). Not handled: the character itself comes next
                // and goes into the box that has the focus then.
                _worldHeldKeys.Remove(e.Key);
                FocusWorldChat();
                return;
            }

            if (_flycamMode)
            {
                var flyInput = WorldKeyboardBindings.FlycamForKey(e.Key, e.KeyModifiers);
                if (flyInput != WorldFlycamInput.None)
                {
                    if (_flycamKeys.TryAdd(e.Key, flyInput))
                    {
                        ApplyFlycamInput();
                    }

                    e.Handled = true;
                    return;
                }
            }

            if (e.Key == Key.R
                && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)
                && _viewModel is not null)
            {
                // menu_viewer.xml Develop > Render Tests > Wireframe: Ctrl+Shift+R, session-only.
                _viewModel.WorldWireframe = !_viewModel.WorldWireframe;
                e.Handled = true;
                return;
            }

            if ((e.Key == Key.OemPeriod || e.Key == Key.OemComma)
                && (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.Control
                && WorldViewport.CanSelectNextPart)
            {
                // menu_viewer.xml Build > Select Elements: Ctrl+. / Ctrl+, step, with Shift they include.
                var include = (e.KeyModifiers & KeyModifiers.Shift) != 0;
                WorldViewport.SelectNextPart(e.Key == Key.OemPeriod
                    ? include ? WorldSelectNextPartMode.IncludeNext : WorldSelectNextPartMode.Next
                    : include ? WorldSelectNextPartMode.IncludePrevious : WorldSelectNextPartMode.Previous);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.U
                && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)
                && _viewModel is { ShowMain: true })
            {
                // menu_viewer.xml Me > Hide all controls: Ctrl+Shift+U, which also brings them back.
                _ = ToggleUiControlsAsync(confirm: true);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.H
                && e.KeyModifiers == (KeyModifiers.Alt | KeyModifiers.Shift)
                && _viewModel is not null)
            {
                // menu_viewer.xml Me > Show HUD Attachments: Alt+Shift+H, session-only.
                _viewModel.WorldShowHudAttachments = !_viewModel.WorldShowHudAttachments;
                e.Handled = true;
                return;
            }

            if (e.Key == Key.R && e.KeyModifiers == KeyModifiers.Alt && _viewModel is not null)
            {
                _worldHeldKeys.Remove(e.Key);
                if (_viewModel.OpenWorldReply())
                {
                    WorldChatComposer.Focus();
                }

                e.Handled = true;
                return;
            }

            if (e.Key == Key.T
                && e.KeyModifiers == (KeyModifiers.Alt | KeyModifiers.Shift)
                && _viewModel is { IsConnected: true } toucher)
            {
                RunInBackground(toucher.TouchAgainAsync);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.T
                && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Alt)
                && _viewModel is not null)
            {
                // menu_viewer.xml View.HighlightTransparent: Ctrl+Alt+T, session-only.
                _viewModel.WorldHighlightTransparent = !_viewModel.WorldHighlightTransparent;
                e.Handled = true;
                return;
            }

            if (e.Key == Key.P
                && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift)
                && _viewModel is not null)
            {
                // menu_viewer.xml View > Property Lines: Ctrl+Alt+Shift+P, persisted.
                _viewModel.WorldShowPropertyLines = !_viewModel.WorldShowPropertyLines;
                e.Handled = true;
                return;
            }

            if (e.Key == Key.M && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == 0)
            {
                // View.Mouselook's default shortcut (menu_viewer.xml).
                ToggleMouselook();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.H && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == 0)
            {
                // menu_viewer.xml: H focuses the camera on the selection; Shift+H zooms to it.
                var frame = (e.KeyModifiers & KeyModifiers.Shift) != 0;
                if ((frame ? WorldViewport.FrameSelection() : WorldViewport.FocusSelection()))
                {
                    e.Handled = true;
                    return;
                }
            }

            if (TryHandleWorldSelectionShortcut(e))
            {
                e.Handled = true;
                return;
            }

            if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.B)
            {
                // menu_viewer.xml: Build > Options > Grid Options... (control|shift|B).
                OpenGridOptions();
                e.Handled = true;
                return;
            }

            if (e.KeyModifiers == KeyModifiers.Shift && e.Key == Key.G)
            {
                // menu_viewer.xml: Build > Options > Use Selection for Grid (shift|G).
                UseSelectionForGrid();
                e.Handled = true;
                return;
            }

            if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.B)
            {
                // menu_viewer.xml: Tools > Build (control|B) toggles the build/manipulator mode.
                WorldViewport.ManipulatorEnabled = !WorldViewport.ManipulatorEnabled;
                if (WorldViewport.ManipulatorEnabled)
                {
                    WorldViewport.FaceSelectionEnabled = false;
                }

                DiagnosticsHub.Record("viewer", "Build tool toggled.", new
                {
                    enabled = WorldViewport.ManipulatorEnabled,
                    modeIndex = WorldViewport.ManipulatorModeIndex,
                });
                e.Handled = true;
                return;
            }

            if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.G)
            {
                // menu_viewer.xml: Tools > Snap to Grid (G) toggles manipulator snapping.
                WorldViewport.ManipulatorSnapEnabled = !WorldViewport.ManipulatorSnapEnabled;
                DiagnosticsHub.Record("viewer", "Manipulator snapping toggled.", new
                {
                    enabled = WorldViewport.ManipulatorSnapEnabled,
                });
                e.Handled = true;
                return;
            }

            if (e.KeyModifiers == KeyModifiers.Control
                && e.Key is Key.D1 or Key.D2 or Key.D3)
            {
                // menu_viewer.xml: Build > Focus/Move/Edit (control|1..3). The official Create and
                // Land tools have no equivalent in this viewer yet, so control|4/5 stay unbound
                // rather than pretending a tool is active.
                switch (e.Key)
                {
                    case Key.D1:
                        WorldViewport.ManipulatorEnabled = false;
                        WorldViewport.FaceSelectionEnabled = false;
                        break;
                    case Key.D2:
                        WorldViewport.ManipulatorEnabled = true;
                        WorldViewport.ManipulatorModeIndex = 0;
                        WorldViewport.FaceSelectionEnabled = false;
                        break;
                    case Key.D3:
                        if (WorldViewport.SelectedObjectId is { } editId && _viewModel is not null)
                        {
                            _viewModel.RequestObjectEdit(
                                editId,
                                _viewModel.ResolveObjectDisplayName(editId),
                                WorldViewport.SelectedRootIds.ToArray());
                        }
                        break;
                }

                DiagnosticsHub.Record("viewer", "Build tool shortcut.", new
                {
                    key = e.Key.ToString(),
                    manipulator = WorldViewport.ManipulatorEnabled,
                });
                e.Handled = true;
                return;
            }

            if ((e.KeyModifiers & KeyModifiers.Control) != 0
                && (e.KeyModifiers & (KeyModifiers.Alt | KeyModifiers.Shift)) == 0
                && e.Key is Key.D8 or Key.D9 or Key.D0 or Key.NumPad8 or Key.NumPad9 or Key.NumPad0)
            {
                // menu_viewer.xml's Zoom menu: Ctrl+8 zooms out, Ctrl+9 restores the default angle and
                // Ctrl+0 zooms in. The official LLZoomer scales the camera's vertical FOV (not the
                // orbit distance); the menu shortcut works in first person and flycam too.
                switch (e.Key)
                {
                    case Key.D8 or Key.NumPad8:
                        WorldViewport.ZoomFieldOfView(1.2f);
                        break;
                    case Key.D0 or Key.NumPad0:
                        WorldViewport.ZoomFieldOfView(1f / 1.2f);
                        break;
                    default:
                        WorldViewport.ResetFieldOfView();
                        break;
                }

                _viewModel?.RememberViewAngle();

                DiagnosticsHub.Record("viewer", "Camera field of view changed.", new
                {
                    key = e.Key.ToString(),
                    fieldOfViewDegrees = WorldViewport.FieldOfViewDegrees,
                });
                e.Handled = true;
                return;
            }

            if (e.Key == Key.S && e.KeyModifiers == (KeyModifiers.Alt | KeyModifiers.Shift))
            {
                // menu_viewer.xml: Sit/stand (alt|shift|S -> LLSelfToggleSitStand).
                _viewModel?.ExecuteOrExplain(_viewModel.SitStandCommand);

                e.Handled = true;
                return;
            }

            if (e.Key == Key.A && e.KeyModifiers == (KeyModifiers.Alt | KeyModifiers.Shift))
            {
                // menu_viewer.xml: Stop animations (alt|shift|A).
                if (_viewModel is { } stopAnimationsViewModel)
                {
                    RunInBackground(() => stopAnimationsViewModel.StopSelfAnimationsAsync());
                }

                e.Handled = true;
                return;
            }

            if (e.Key == Key.R && e.KeyModifiers == KeyModifiers.Control)
            {
                // menu_viewer.xml: Always run (control|R) toggles the run state.
                if (_viewModel is { IsConnected: true } runViewModel)
                {
                    _ = runViewModel.SetRunningAsync(runViewModel.IsRunning == false);
                }

                e.Handled = true;
                return;
            }

            if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && EnvironmentOfKey(e.Key) is { } environment)
            {
                _viewModel?.ChooseEnvironment(environment);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.H && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
            {
                // menu_viewer.xml: Teleport home (control|shift|H).
                _viewModel?.ExecuteOrExplain(_viewModel.HomeCommand);

                e.Handled = true;
                return;
            }

            // Camera keys come first in third person: Alt+WASD/arrows must not fall through to
            // movement. First person has no Alt camera bindings (key_bindings.xml), so Alt+WASD
            // still moves the avatar and must not be swallowed here.
            var mouselook = _viewModel?.IsMouselook == true;
            if (mouselook == false)
            {
                if (WorldKeyboardBindings.IsRollResetKey(e.Key, e.KeyModifiers))
                {
                    WorldViewport.Camera?.ResetRoll();
                    e.Handled = true;
                    return;
                }

                var cameraInput = WorldKeyboardBindings.CameraForKey(e.Key, e.KeyModifiers);
                if (cameraInput == WorldCameraInput.None)
                {
                    cameraInput = WorldKeyboardBindings.RollForKey(e.Key, e.KeyModifiers);
                }

                if (cameraInput != WorldCameraInput.None)
                {
                    if (_worldCameraKeys.TryAdd(e.Key, cameraInput))
                    {
                        ApplyWorldCameraInput();
                    }

                    e.Handled = true;
                    return;
                }
            }

            if (_viewModel is { IsSeated: true, IsMouselook: false })
            {
                // The official sitting camera: A/D spin around the seated avatar, W/S orbit in/out and
                // E/C pitch it (key_bindings.xml sitting). A script-grabbed control keeps driving the
                // avatar instead (llviewerinput.cpp camera_*_sitting checks rotateGrabbed/forwardGrabbed).
                var sittingInput = WorldKeyboardBindings.SittingCameraForKey(e.Key, e.KeyModifiers);
                if (sittingInput != WorldCameraInput.None && SittingControlGrabbed(e.Key) == false)
                {
                    if (_worldCameraKeys.TryAdd(e.Key, sittingInput))
                    {
                        ApplyWorldCameraInput();
                    }

                    e.Handled = true;
                    return;
                }
            }
            else if (WorldKeyboardBindings.IsCrouchToggleKey(e.Key, e.KeyModifiers))
            {
                // Shift+C is toggle_down (key_bindings.xml first/third person): it toggles the latched
                // crouch, it is not a push-down hold. The sitting toolset maps Shift+C to the camera
                // pitch instead, so this is skipped while seated.
                _ = _viewModel?.ToggleCrouchAsync();
                e.Handled = true;
                return;
            }

            var shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
            if (WorldKeyboardBindings.MovementForKey(e.Key, shift, mouselook) is { } controls)
            {
                // KeyDown repeats while a key is held; only the first event starts the hold. Keys are
                // tracked individually so releasing one of two keys bound to the same control keeps it.
                if (_worldMovementKeys.TryAdd(e.Key, controls))
                {
                    var now = Stopwatch.GetTimestamp();
                    if (_viewModel is { IsConnected: true, IsRunning: false }
                        && controls == _lastMovementTapControls
                        && _lastMovementTapTimestamp != 0
                        && Stopwatch.GetElapsedTime(_lastMovementTapTimestamp, now).TotalSeconds < 0.25)
                    {
                        // Same direction tapped twice quickly: temporary run while the key is held
                        // (llviewerinput.cpp agent_handle_doubletap_run).
                        _doubleTapRunActive = true;
                        _doubleTapRunKey = e.Key;
                        _ = _viewModel.SetRunningAsync(true, temporary: true);
                    }

                    _lastMovementTapControls = controls;
                    _lastMovementTapTimestamp = now;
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
                    BeginHeldJump();
                }

                e.Handled = true;
                return;
            }

            if (WorldKeyboardBindings.IsDownKey(e.Key))
            {
                if (_downHeld == false)
                {
                    _downHeld = true;
                    _viewModel?.BeginMovementHold(MovementControls.Down);
                }

                e.Handled = true;
                return;
            }

            if (WorldKeyboardBindings.IsFlyKey(e.Key))
            {
                if (_flyHeld == false)
                {
                    _flyHeld = true;
                    _viewModel?.ExecuteOrExplain(_viewModel.FlyCommand);
                }

                e.Handled = true;
                return;
            }

            if (WorldKeyboardBindings.IsStopKey(e.Key))
            {
                // Third-person SPACE is stop_moving (key_bindings.xml), not jump. A focused button keeps
                // Space as its activation key so the keyboard-accessible movement D-pad still works.
                if (e.Source is not Button)
                {
                    _viewModel?.ReleaseMovementHolds();
                    e.Handled = true;
                }
            }
        }
    }

    private void OnWindowKeyUp(object? sender, KeyEventArgs e)
    {
        if (ReadOwnKeyUp(e))
        {
            e.Handled = true;
            return;
        }

        if (IsModifierKey(e.Key))
        {
            ApplyModifierTransition(e, pressed: false);
            if (ReferenceEquals(CenterTabs.SelectedItem, WorldTab) && IsTextEntrySource(e.Source) == false)
            {
                RebuildWorldHolds(HeldModifierState());
                e.Handled = e.Key is Key.LeftAlt or Key.RightAlt;
            }

            return;
        }

        _worldHeldKeys.Remove(e.Key);
        // Gesture key releases unblock a WAIT_FLAG_KEY_RELEASE step (LLViewerWindow::handleKeyUp ->
        // LLGestureMgr::triggerGestureRelease, llviewerwindow.cpp:3078-3086); the numpad divide key is
        // key_bindings.xml start_gesture and opens chat with the slash prefix.
        if (IsTextEntrySource(e.Source) == false)
        {
            if (GestureKeyboard.TryGetAssetKey(e.Key, e.KeyModifiers, out var gestureKey, out var gestureMask))
            {
                _viewModel?.ReleaseGestureKey(gestureKey, gestureMask);
            }

            if (ReferenceEquals(CenterTabs.SelectedItem, WorldTab) && e.Key == Key.Divide && e.KeyModifiers == KeyModifiers.None)
            {
                StartGestureChat();
                e.Handled = true;
                return;
            }
        }

        if (_flycamKeys.Remove(e.Key, out _))
        {
            ApplyFlycamInput();
            e.Handled = true;
            return;
        }

        if (_worldCameraKeys.Remove(e.Key))
        {
            ApplyWorldCameraInput();
            e.Handled = true;
            return;
        }

        if (_worldMovementKeys.Remove(e.Key, out var controls))
        {
            var stillHeld = MovementControls.None;
            foreach (var held in _worldMovementKeys.Values)
            {
                stillHeld |= held;
            }

            var release = controls & ~stillHeld;
            if (release != MovementControls.None)
            {
                _viewModel?.EndMovementHold(release);
            }

            // Releasing the key that started a tap-tap run returns the avatar to walking.
            if (_doubleTapRunActive == true && e.Key == _doubleTapRunKey)
            {
                _doubleTapRunActive = false;
                if (_viewModel?.IsRunning == true)
                {
                    _ = _viewModel.SetRunningAsync(false);
                }
            }

            e.Handled = true;
            return;
        }

        if (WorldKeyboardBindings.IsJumpKey(e.Key))
        {
            var wasJumpHeld = _jumpHeld;
            _jumpHeld = false;
            _jumpAutoFlyGeneration++;
            if (wasJumpHeld)
            {
                _viewModel?.EndJumpHold();
                e.Handled = true;
            }

            return;
        }

        if (WorldKeyboardBindings.IsDownKey(e.Key) && _downHeld == true)
        {
            _downHeld = false;
            _viewModel?.EndMovementHold(MovementControls.Down);
            e.Handled = true;
            return;
        }

        if (WorldKeyboardBindings.IsFlyKey(e.Key) && _flyHeld == true)
        {
            _flyHeld = false;
            e.Handled = true;
        }
    }

    private void ApplyWorldCameraInput()
    {
        var input = _cameraControlsInput;
        foreach (var held in _worldCameraKeys.Values)
        {
            input |= held;
        }

        WorldViewport.SetCameraInput(input);
    }

    private void OnMouselookLookRequested(object? sender, WorldViewport.WorldMouselookLookRequest request)
    {
        _viewModel?.LookMouselook(request.DeltaX, request.DeltaY);
    }

    /// <summary>
    /// Toggles first-person mouselook (the official View.Mouselook action, shortcut M). The cursor hides
    /// over the viewport while active.
    /// </summary>
    private void ToggleMouselook()
    {
        var enabled = _viewModel?.IsMouselook != true;
        if (enabled && _flycamMode)
        {
            ExitFlycam();
        }

        if (enabled)
        {
            // Entering first person deselects and hides menus/popups
            // (LLAgentCamera::changeCameraToMouselook).
            WorldViewport.ClearSelection();
            _worldContextMenu?.Close();
            _worldContextMenu = null;
        }

        _viewModel?.SetMouselook(enabled);
        WorldViewport.MouselookMode = _viewModel?.IsMouselook ?? enabled;
    }

    private void ExitMouselook()
    {
        if (_viewModel?.IsMouselook == true)
        {
            _viewModel.SetMouselook(false);
        }

        WorldViewport.MouselookMode = false;
    }

    /// <summary>
    /// True when a script took the control a sitting camera key would otherwise move. The sitting spin
    /// actions send the agent turn when a script grabbed yaw and the move actions send forward/backward
    /// when at-position/at-neg is grabbed, so vehicle drivers keep steering
    /// (llviewerinput.cpp:418-575).
    /// </summary>
    private bool SittingControlGrabbed(Key key)
    {
        if (_viewModel is null)
        {
            return false;
        }

        return key switch
        {
            // CONTROL_YAW_POS_INDEX 8 / CONTROL_YAW_NEG_INDEX 9 (indra_constants.h).
            Key.A or Key.Left or Key.D or Key.Right => _viewModel.IsScriptControlGrabbed(8) || _viewModel.IsScriptControlGrabbed(9),
            // CONTROL_AT_POS_INDEX 0 / CONTROL_AT_NEG_INDEX 1.
            Key.W or Key.Up or Key.S or Key.Down => _viewModel.IsScriptControlGrabbed(0) || _viewModel.IsScriptControlGrabbed(1),
            _ => false,
        };
    }

    /// <summary>
    /// Toggles the free-fly camera (the official joystick-flycam shortcut alt|shift|F). The avatar keeps
    /// its own position and stays visible; W/S move, A/D truck, E/C rise and sink, the arrows yaw and
    /// pitch, Alt adds yaw/pitch, the pointer looks, and Z or Escape returns to third person
    /// (key_bindings.xml flycam).
    /// </summary>
    private void ToggleFlycam()
    {
        if (_flycamMode)
        {
            ExitFlycam();
        }
        else
        {
            EnterFlycam();
        }
    }

    private void EnterFlycam()
    {
        if (_flycamMode)
        {
            return;
        }

        ExitMouselook();
        WorldViewport.Camera?.EnterFlycam();
        _flycamMode = true;
        _flycamKeys.Clear();
        WorldViewport.FlycamMode = true;
        UpdateFlycamOverlay();
    }

    /// <summary>The Game control flycam crosshair and cursor options, applied on entering flycam and on preference changes.</summary>
    private void UpdateFlycamOverlay()
    {
        var bindings = CurrentGamepadBindings();
        FlycamCrosshair.IsVisible = _flycamMode && bindings.FlycamCrosshair;
        WorldViewport.FlycamHideCursor = bindings.FlycamHideCursor;
    }

    private void ExitFlycam()
    {
        if (_flycamMode == false)
        {
            return;
        }

        _flycamMode = false;
        _flycamKeys.Clear();
        WorldViewport.SetFlycamInput(WorldFlycamInput.None);
        WorldViewport.FlycamMode = false;
        FlycamCrosshair.IsVisible = false;
        WorldViewport.Camera?.ExitFlycam();
        WorldViewport.Camera?.FollowAvatar();
    }

    private void ApplyFlycamInput()
    {
        var input = WorldFlycamInput.None;
        foreach (var value in _flycamKeys.Values)
        {
            input |= value;
        }

        WorldViewport.SetFlycamInput(input);
    }

    private void OnFlycamLookRequested(object? sender, WorldViewport.WorldMouselookLookRequest request)
    {
        WorldViewport.Camera?.FlycamLook(request.DeltaX, request.DeltaY);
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

    private bool _isAskingToClose;

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose || _viewModel is null)
        {
            return;
        }

        e.Cancel = true;
        if (e.CloseReason != WindowCloseReason.OSShutdown && await MayCloseUnsavedAsync(_viewModel) == false)
        {
            return;
        }

        await StopFilmAsync();
        ForgetMusicRetries();
        _mediaKeys?.Dispose();
        _parcelMusic.Stop();
        _parcelMusic.Dispose();
        RememberMainWindowPlacement(_viewModel.Settings);
        RememberSidePanels(_viewModel.Settings);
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

    /// <summary>Asks when something could not be saved, such as on a full disk; closing is the only way to lose it.</summary>
    private async Task<bool> MayCloseUnsavedAsync(MainViewModel viewModel)
    {
        if (_isAskingToClose)
        {
            return false;
        }

        _isAskingToClose = true;
        try
        {
            return OwnFiles.Unsaved.Count == 0
                || await viewModel.TrySavingAsync()
                || await ShowConfirmAsync("Close anyway?", $"{MainViewModel.SavingTrouble(OwnFiles.Unsaved, TimeSpan.Zero)} What is not saved is lost when you close the viewer.");
        }
        finally
        {
            _isAskingToClose = false;
        }
    }

    private void OnExitClick(object? sender, EventArgs e)
    {
        Close();
    }

    private void OnParcelIconClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ParcelIconItem icon })
        {
            _viewModel?.ExplainParcelIcon(icon);
        }
    }

    private void OnKeepTryingTeleportClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { } viewModel)
        {
            RunInBackground(() => viewModel.KeepTryingTeleportAsync(MainViewModel.TeleportRetryPause));
        }
    }

    private void OnStopTeleportRetryClick(object? sender, RoutedEventArgs e) => _viewModel?.StopTeleportRetry();

    private async void OnCancelTeleportClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
        {
            await _viewModel.CancelTeleportAsync();
        }
    }

    /// <summary>
    /// Avatar > Take off: rebuilt on open so each clothing entry is enabled only while a layer of that type is worn
    /// (Edit.EnableTakeOff) and Detach all only while something is attached (Self.EnableRemoveAllAttachments).
    /// </summary>
    private void OnTakeOffMenuOpened(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null || ReferenceEquals(e.Source, sender) == false)
        {
            return;
        }

        var items = TakeOffClothesMenu.Items;
        items.Clear();
        foreach (var type in MainViewModel.TakeOffClothingTypes)
        {
            var name = SecondLifeWearableTypes.Name(type);
            var item = new MenuItem
            {
                Header = char.ToUpperInvariant(name[0]) + name[1..],
                Tag = name,
                IsEnabled = _viewModel.CountWornWearables(type) > 0,
            };
            item.Click += OnTakeOffClothingClick;
            items.Add(item);
        }

        var all = new MenuItem { Header = "All clothes", Tag = "all", IsEnabled = _viewModel.HasWornClothing() };
        all.Click += OnTakeOffClothingClick;
        items.Add(all);
        DetachAllMenuItem.IsEnabled = _viewModel.HasWornAttachments;
    }

    private async void OnTakeOffClothingClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string clothing } && _viewModel is not null)
        {
            await _viewModel.TakeOffClothingAsync(clothing);
        }
    }

    private async void OnDetachAllClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
        {
            await _viewModel.DetachAllAttachmentsAsync();
        }
    }

    private void OnBanLinesModeClick(object? sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag } && int.TryParse(tag, out var mode))
        {
            _viewModel?.SetWorldBanLinesMode(mode);
        }
    }

    private void OnRegionClick(object? sender, RoutedEventArgs e)
    {
        OpenAboutLand();
    }

    /// <summary>Opens About Land for the current parcel, reusing an open window.</summary>
    private void OpenAboutLand()
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_viewModel.RlvPermits(RlvViewerFeature.LocationDetails) == false)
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

    private void OnReconnectClick(object? sender, RoutedEventArgs e)
    {
        _ = _viewModel?.ReconnectAsync();
    }

    private void OnStopReconnectingClick(object? sender, RoutedEventArgs e)
    {
        _viewModel?.StopReconnecting();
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
        bool showDecline = true,
        bool trusted = true)
    {
        var window = new OfferWindow(title, heading, message, sender, acceptLabel, declineLabel, showAccept, showDecline, trusted: trusted);
        return await window.ShowDialog<bool>(this);
    }

    private void OnScriptDialogReceived(object? sender, ScriptDialogRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        // Only the newest dialog of an object is shown (llscriptfloater.cpp:453-477)
        foreach (var older in _scriptDialogWindows.Values.Where(open => open.ObjectId == request.ObjectId).ToArray())
        {
            older.CloseBecauseReplaced();
        }

        var window = new ScriptDialogWindow(_viewModel, request);
        _scriptDialogWindows[request.Id] = window;
        window.Closed += (_, _) => _scriptDialogWindows.Remove(request.Id);
        window.Show(this);
    }

    /// <summary>"Close All Dialogs" of the script icons (menu_script_chiclet.xml); questions for permissions are denied, as their window does.</summary>
    private void OnCloseScriptDialogsClick(object? sender, RoutedEventArgs e)
    {
        var dialogs = _scriptDialogWindows.Values.ToArray();
        var questions = _scriptPermissionWindows.Values.ToArray();
        foreach (var dialog in dialogs)
        {
            dialog.CloseBecauseReplaced();
        }

        var waiting = DenyWaitingScriptQuestions();
        foreach (var question in questions)
        {
            question.Close();
        }

        var count = dialogs.Length + questions.Length + waiting;
        DiagnosticsHub.Record("script-dialog", "All script windows closed.", new { dialogs = dialogs.Length, questions = questions.Length + waiting });
        _viewModel?.AddSystemMessage(count switch
        {
            0 => "No script window is open.",
            1 => "Closed 1 script window without an answer.",
            _ => $"Closed {count} script windows without an answer.",
        }, ChatMessageKind.System);
    }

    private void OnScriptDialogClosed(object? sender, Guid requestId)
    {
        if (_scriptDialogWindows.Remove(requestId, out var window))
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

        ShowProfile(_viewModel, request.AgentId, request.Name);
    }

    /// <summary>One window for each person; asking again brings it forward (LLFloaterReg "profile", keyed by the id).</summary>
    private ProfileWindow ShowProfile(MainViewModel viewModel, Guid agentId, string name)
    {
        return OpenItemWindows.Show(this, agentId, () =>
        {
            var window = new ProfileWindow(viewModel, agentId, name);
            TakeInventoryDrops(window);
            return window;
        });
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

    private void OnObjectEditRequested(object? sender, MainViewModel.ObjectEditRequest request)
    {
        if (_viewModel is null || _viewModel.RlvPermitsEditing(request.EffectiveRootIds) == false)
        {
            return;
        }

        // Edit opens the official translate tool: show the build axes and make the edited roots the
        // world selection so the gizmo has a pivot (important when Edit comes from the objects list).
        // The Select Face tool's single selected texture entry drives the Texture tab when present;
        // capture it before the selection reconciliation below can clear it.
        var selectedFace = WorldViewport.SingleSelectedFaceIndex;
        WorldViewport.ManipulatorEnabled = true;
        var editRoots = request.EffectiveRootIds;
        var currentRoots = WorldViewport.SelectedRootIds.ToHashSet();
        if (currentRoots.SetEquals(editRoots) == false)
        {
            WorldViewport.ClearSelection();
            var anchor = request.ObjectId;
            if (WorldViewport.SelectObject(anchor) == false)
            {
                anchor = editRoots.Count > 0 ? editRoots[0] : Guid.Empty;
                WorldViewport.SelectObject(anchor);
            }

            foreach (var rootId in editRoots)
            {
                if (rootId != anchor)
                {
                    WorldViewport.SelectObject(rootId, extend: true);
                }
            }
        }

        // One editor window at a time, like the official build floater: Edit on another selection
        // retargets the open window instead of stacking windows on top of each other.
        if (_objectEditWindow is { } existing)
        {
            existing.UpdateTargets(request.ObjectId, request.Name, request.EffectiveRootIds);
            existing.ApplySelectedFace(selectedFace);
            DiagnosticsHub.Record("object-edit", "Object edit window retargeted.", new
            {
                request.ObjectId,
                request.Name,
                roots = request.EffectiveRootIds,
                selectionRootCount = request.EffectiveRootIds.Count,
            });
            existing.Activate();
            return;
        }

        var window = new ObjectEditWindow(
            _viewModel,
            request.ObjectId,
            request.Name,
            request.EffectiveRootIds);
        TakeInventoryDrops(window);
        window.ApplySelectedFace(selectedFace);
        DiagnosticsHub.Record("object-edit", "Object edit window opened.", new
        {
            request.ObjectId,
            request.Name,
            roots = request.EffectiveRootIds,
            selectionRootCount = request.EffectiveRootIds.Count,
        });
        _objectEditWindow = window;
        if (_viewModel.EditCameraMovement)
        {
            var root = request.EffectiveRootIds.Count > 0 ? request.EffectiveRootIds[0] : request.ObjectId;
            var moved = WorldViewport.LookAtEditedObject(root);
            DiagnosticsHub.Record("edit-camera", moved ? "Moved to the edited object." : "Left where it is.", new { root });
        }

        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_objectEditWindow, window))
            {
                _objectEditWindow = null;

                // Closing the build floater returns to the basic toolset's first tool (the pie tool), so world
                // clicks touch, grab and focus media again instead of driving the manipulator
                // (LLFloaterTools::onClose, llfloatertools.cpp:920-924). The selection itself stays.
                WorldViewport.ManipulatorEnabled = false;
                WorldViewport.FaceSelectionEnabled = false;
                if (_viewModel is { EditCameraMovement: true })
                {
                    WorldViewport.EndEditCamera();
                }
            }

            UpdateAgentEditing();
        };
        window.Show(this);
        UpdateAgentEditing();
    }

    /// <summary>AS1: AGENT_STATE_EDITING follows a visible world selection or the open edit window.</summary>
    private void UpdateAgentEditing() =>
        _viewModel?.SetAgentEditing(WorldViewport.HasSelectedObject || _objectEditWindow is not null);

    /// <summary>
    /// Opens (or focuses) the appearance editor, optionally on the first worn wearable of a type. One editor at a time, like
    /// the official appearance side panel; a second request retargets the open window.
    /// </summary>
    public AppearanceEditorWindow? OpenAppearanceEditor(int? wearableType)
    {
        if (_viewModel is null)
        {
            return null;
        }

        if (_appearanceEditorWindow is not { } window)
        {
            window = new AppearanceEditorWindow(new AppearanceEditorViewModel(_viewModel), _viewModel);
            _appearanceEditorWindow = window;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_appearanceEditorWindow, window))
                {
                    _appearanceEditorWindow = null;
                }
            };
            window.Show(this);
        }
        else
        {
            window.ViewModel?.RefreshCommand.Execute(null);
            window.Activate();
        }

        if (wearableType is { } type)
        {
            window.ViewModel?.SelectType(type);
        }

        DiagnosticsHub.Record("appearance-editor", "Appearance editor opened.", new
        {
            wearableType,
            wearables = window.ViewModel?.Wearables.Count ?? 0,
            selected = window.ViewModel?.SelectedWearable?.Display,
        });
        return window;
    }

    /// <summary>The open appearance editor, if any (diagnostics).</summary>
    public AppearanceEditorWindow? AppearanceEditor => _appearanceEditorWindow;

    /// <summary>
    /// Shows the object/ground context menu for a right click in the world. The official viewer spawns its
    /// object pie menu on right mouse down (LLToolPie::handleRightMouseDown in indra/newview/lltoolpie.cpp);
    /// the viewport raises the request at that point and this method builds the flat equivalent.
    /// </summary>
    private async void OnWorldObjectContextRequested(object? sender, WorldViewport.WorldObjectContextRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        var isAvatar = request.IsAvatar;
        var hasObject = request.ObjectId != Guid.Empty;
        // The land and object pies show the pick sphere; avatar, attachment and HUD menus do not (lltoolpie.cpp:1919,1992).
        if (request.FocusPosition is { } piePosition && isAvatar == false && request.IsAttachment == false)
        {
            _viewModel.ShowVisualContextMenuEffect(piePosition);
        }

        var objectName = hasObject
            ? isAvatar
                ? _viewModel.DisplayNameFor(request.ObjectId, "Resident")
                : _viewModel.ResolveObjectDisplayName(request.ObjectId)
            : string.Empty;
        if (request.IsSelfAttachment && request.AttachmentObjectId != Guid.Empty)
        {
            var attachmentName = _viewModel.ResolveObjectDisplayName(request.AttachmentObjectId);
            if (string.IsNullOrWhiteSpace(attachmentName) == false)
            {
                objectName = attachmentName;
            }
        }
        var interaction = hasObject && isAvatar == false
            ? _viewModel.ResolveObjectInteraction(request.ObjectId)
            : default;
        // The object branch also needs parcel ownership for the Return predicate, so resolve land for
        // both ground and object picks. A ground pick resolves the parcel at the clicked point
        // (LLToolPie::selectParcelAt) rather than the agent's current parcel.
        var land = hasObject == false && request.FocusPosition is { } groundPosition
            ? await _viewModel.ResolveLandInteractionAtAsync(groundPosition).ConfigureAwait(true)
            : _viewModel.ResolveLandInteraction();
        // Multi-object selection (Shift+click): every selected linkset root drives take/delete. A
        // single-selection menu keeps the clicked object's own interaction state.
        var selectedRootIds = request.SelectedRootIds is { Count: > 0 } roots
            ? roots.Where(id => id != Guid.Empty).Distinct().ToArray()
            : hasObject && isAvatar == false
                ? [request.ObjectId]
                : [];
        var selectionRootCount = Math.Max(1, selectedRootIds.Length);
        var multipleRoots = selectionRootCount > 1;
        var canTake = multipleRoots
            ? selectedRootIds.All(id => _viewModel.ResolveObjectInteraction(id).CanTake)
            : interaction.CanTake;
        var canCopy = multipleRoots
            ? selectedRootIds.All(id => _viewModel.ResolveObjectInteraction(id).CanCopy)
            : interaction.CanCopy;
        var canDelete = multipleRoots
            ? selectedRootIds.All(id => _viewModel.ResolveObjectInteraction(id).CanDelete)
            : interaction.CanDelete;
        var canReturn = hasObject && isAvatar == false && request.IsAttachment == false
            && land.OwnedBySelf && interaction.OwnedBySelf == false;
        // menu_object.xml pathfinding entries: RetrieveNavMeshSrc visibility, then the selection gates
        // from LLSelectMgr::selectGetEditableLinksets/selectGetViewableCharacters.
        var pathfindingSelection = hasObject && isAvatar == false && request.IsAttachment == false
            ? _viewModel.ResolvePathfindingSelectionState(
                selectedRootIds.Length > 0 ? selectedRootIds : [request.ObjectId])
            : (Linksets: false, Characters: false);
        var pathfindingEnabled = hasObject
            && isAvatar == false
            && request.IsAttachment == false
            && _viewModel.IsPathfindingEnabled;
        // Round-19 entries: computed only for the menu kind that shows them.
        var isSelfAvatar = hasObject && isAvatar && request.ObjectId == _viewModel.SelfId;
        var isOtherAvatar = hasObject && isAvatar && isSelfAvatar == false;
        var resident = isOtherAvatar ? _viewModel.DescribeForMenu(request.ObjectId) : null;
        var selfMenu = isSelfAvatar || request.IsSelfAttachment;
        var attachmentItem = request.IsSelfAttachment
            ? _viewModel.ResolveAttachmentItem(request.AttachmentObjectId)
            : default;
        var pbrObjectId = request.IsSelfAttachment ? request.AttachmentObjectId : request.ObjectId;
        var pbrMenu = request.IsSelfAttachment
            || (hasObject && isAvatar == false && request.IsAttachment == false && multipleRoots == false)
            ? _viewModel.ResolvePbrMaterialMenuState(pbrObjectId, _viewModel.ResolveObjectFaceCount(pbrObjectId))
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
                : WorldAvatarRenderMode.Normal,
            SaleType: hasObject && isAvatar == false ? interaction.SaleType : ObjectSaleType.NotForSale,
            SalePrice: interaction.SalePrice,
            CanOpen: interaction.CanOpen,
            CanTake: canTake && request.IsAttachment == false && _viewModel.RlvAllowsDeleteOrReturn(selectedRootIds.Length > 0 ? selectedRootIds : [request.ObjectId]),
            CanCopy: canCopy && request.IsAttachment == false && _viewModel.RlvAllowsTakeCopy(selectedRootIds.Length > 0 ? selectedRootIds : [request.ObjectId]),
            CanDelete: canDelete && request.IsAttachment == false && _viewModel.RlvAllowsDeleteOrReturn(selectedRootIds.Length > 0 ? selectedRootIds : [request.ObjectId]),
            CanReturn: canReturn && _viewModel.RlvAllowsDeleteOrReturn([request.ObjectId]),
            OwnedBySelf: interaction.OwnedBySelf,
            CanDerender: hasObject && isAvatar == false && request.IsAttachment == false,
            CanNavigate: hasObject && isAvatar == false && _viewModel.CanNavigateToObject(request.ObjectId),
            IsMuted: resident?.IsBlocked ?? interaction.IsMuted,
            IsFriend: hasObject && isAvatar && _viewModel.IsFriend(request.ObjectId),
            IsSelf: hasObject && isAvatar && request.ObjectId == _viewModel.SelfId,
            IsSeated: hasObject && isAvatar && _viewModel.IsSeated,
            IsFlying: hasObject && isAvatar && _viewModel.IsFlying,
            TakesMoney: interaction.TakesMoney,
            ParticleOwnerId: request.ParticleOwnerId,
            LandLocalId: land.ParcelLocalId,
            LandForSale: land.ForSale,
            LandSalePrice: land.SalePrice,
            LandUsesPassList: land.UsesPassList,
            LandPassPrice: land.PassPrice,
            LandOwnedBySelf: land.OwnedBySelf,
            // object_is_wearable (llviewermenu.cpp): only the owner's world roots, and not while
            // sitting on the selection. Attachments are already worn and stay out of the menu.
            CanWear: hasObject && isAvatar == false && request.IsAttachment == false
                && interaction.OwnedBySelf && interaction.IsSeatedOnSelection == false,
            CanScript: hasObject && isAvatar == false && request.IsAttachment == false
                && interaction.CanScript,
            LuaScripts: _viewModel.LuaScriptsEnabled,
            CanReportObject: hasObject && isAvatar == false && request.IsAttachment == false,
            CanBuild: request.FocusPosition is not null
                && request.IsAttachment == false
                && land.CanBuild,
            SelectionRootCount: selectionRootCount,
            // menu_object.xml Object.Edit / EnableEdit: the official entry is enabled for every valid
            // root selection, including multiple roots and objects without modify rights (the editor
            // opens read-only). Your own worn items are edited relative to their attachment point.
            CanEdit: request.IsSelfAttachment
                ? request.AttachmentObjectId != Guid.Empty
                : hasObject && isAvatar == false && request.IsAttachment == false,
            IsSelfAttachment: request.IsSelfAttachment,
            CanDetach: request.IsSelfAttachment && request.AttachmentObjectId != Guid.Empty
                && _viewModel.RlvAllowsDetaching(request.AttachmentObjectId),
            CanAttachTo: _viewModel.RlvAttachPermit,
            ShowPathfindingLinksets: pathfindingEnabled,
            EnablePathfindingLinksets: pathfindingSelection.Linksets,
            ShowPathfindingCharacters: pathfindingEnabled && pathfindingSelection.Characters,
            EnablePathfindingCharacters: pathfindingSelection.Characters,
            CanSaveBackToContents: hasObject && isAvatar == false && request.IsAttachment == false && multipleRoots == false
                && _viewModel.ResolveFromTaskId(selectedRootIds.Length > 0 ? selectedRootIds[0] : request.ObjectId) != Guid.Empty,
            CanModerate: isOtherAvatar && _viewModel.CanModerateAvatar(request.ObjectId),
            CanGive: resident?.CanGive == true,
            InviteGroups: isOtherAvatar ? _viewModel.ResolveInviteGroups() : null,
            IsOtherAttachment: isOtherAvatar && request.IsAttachment && request.AttachmentObjectId != Guid.Empty,
            HasAttachmentItem: attachmentItem.ItemId != Guid.Empty,
            AttachmentIsFavorite: attachmentItem.Favorite,
            // LLAttachmentEnableDrop: build rights on the agent's parcel and the item already in inventory.
            CanDropAttachment: request.IsSelfAttachment && attachmentItem.ItemId != Guid.Empty && land.CanBuild,
            TakeOffClothing: selfMenu ? _viewModel.ResolveTakeOffClothing() : null,
            HasWornAttachments: selfMenu && _viewModel.HasWornAttachments,
            FilledAttachPoints: selfMenu ? _viewModel.ResolveFilledAttachPoints() : null,
            IsAnimesh: hasObject && isAvatar == false && request.IsAttachment == false
                && _viewModel.ResolveAnimeshRoot(request.ObjectId) != Guid.Empty,
            ShowPbrMaterial: pbrMenu.Show,
            CanEditPbrMaterial: pbrMenu.Enabled,
            CanBuyObjects: _viewModel.RlvAllowsBuying,
            CanPayResidents: _viewModel.RlvAllowsPayingResidents,
            CanMessage: isOtherAvatar == false || _viewModel.RlvAllowsConversation(request.ObjectId),
            CopySourceName: _viewModel.CopySourceName,
            PutBackName: _viewModel.PutBackName,
            EditPermitted: _viewModel.RlvAllowsEditing(request.IsSelfAttachment
                ? [request.AttachmentObjectId]
                : selectedRootIds.Length > 0 ? selectedRootIds : [request.ObjectId])));

        // AI-first observability: the built menu is otherwise only reachable through UI Automation.
        // Agents use this to verify object/ground/sky right-click behaviour from /events.
        DiagnosticsHub.Record("context-menu", "World context menu requested.", new
        {
            objectId = hasObject ? request.ObjectId : (Guid?)null,
            isAvatar,
            isAttachment = request.IsAttachment,
            isSelfAttachment = request.IsSelfAttachment,
            attachmentObjectId = request.AttachmentObjectId != Guid.Empty
                ? request.AttachmentObjectId
                : (Guid?)null,
            selectionRootIds = selectedRootIds,
            selectionRootCount,
            focusPosition = request.FocusPosition is { } focus
                ? new[] { focus.X, focus.Y, focus.Z }
                : null,
            items = FlattenContextMenuEntries(model),
        });

        var menu = new ContextMenu();
        foreach (var control in BuildContextMenuControls(model))
        {
            menu.Items.Add(control);
        }

        _worldContextMenu = menu;
        menu.Open(WorldViewport);

        // Nested entries (Put on > Attach > Head) are flattened depth-first for the event log and
        // the diagnostics action, with the attachment point named so an agent can tell the leaves apart.
        static object[] FlattenContextMenuEntries(IReadOnlyList<WorldContextMenuItem> entries)
        {
            var flat = new List<object>(entries.Count);
            foreach (var entry in entries)
            {
                if (entry.Action == WorldContextMenuAction.Separator)
                {
                    continue;
                }

                flat.Add(new
                {
                    action = entry.Action.ToString(),
                    entry.Label,
                    entry.IsEnabled,
                    attachPoint = entry.AttachPoint?.ToString(),
                    primitive = entry.Primitive?.ToString(),
                });
                if (entry.Children is { Count: > 0 } children)
                {
                    flat.AddRange(FlattenContextMenuEntries(children));
                }
            }

            return [.. flat];
        }

        List<object> BuildContextMenuControls(IReadOnlyList<WorldContextMenuItem> entries)
        {
            var controls = new List<object>(entries.Count);
            foreach (var entry in entries)
            {
                if (entry.Action == WorldContextMenuAction.Separator)
                {
                    controls.Add(new Separator());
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

                if (entry.Children is { Count: > 0 } children)
                {
                    foreach (var child in BuildContextMenuControls(children))
                    {
                        item.Items.Add(child);
                    }
                }
                else
                {
                    item.Click += (_, _) => ExecuteWorldContextAction(sender, request, entry, objectName);
                }

                controls.Add(item);
            }

            return controls;
        }
    }

    /// <summary>
    /// Diagnostics (round 19): runs one avatar/attachment menu entry through the same handler a click uses. The
    /// request carries no surface or camera, so only entries that need neither should be invoked this way.
    /// </summary>
    internal void InvokeAvatarMenuEntryForDiagnostics(Guid avatarId, Guid attachmentObjectId, WorldContextMenuItem entry)
    {
        if (_viewModel is null)
        {
            return;
        }

        var isSelf = avatarId == _viewModel.SelfId;
        var request = new WorldViewport.WorldObjectContextRequest(
            avatarId,
            FocusPosition: null,
            IsAvatar: true,
            IsAttachment: attachmentObjectId != Guid.Empty,
            AttachmentObjectId: attachmentObjectId,
            IsSelfAttachment: isSelf && attachmentObjectId != Guid.Empty);
        ExecuteWorldContextAction(null, request, entry, _viewModel.DisplayNameFor(avatarId, "Resident"));
    }

    /// <summary>Diagnostics: runs one object-menu entry for a world object (no surface, so not Touch or Build).</summary>
    internal void InvokeObjectMenuEntryForDiagnostics(
        Guid objectId,
        WorldContextMenuItem entry,
        System.Numerics.Vector3? point = null,
        System.Numerics.Vector3? camera = null,
        bool onLand = false,
        IReadOnlyList<Guid>? selected = null)
    {
        if (_viewModel is null)
        {
            return;
        }

        var request = new WorldViewport.WorldObjectContextRequest(onLand ? Guid.Empty : objectId, FocusPosition: point, CameraPosition: camera, SelectedRootIds: selected);
        ExecuteWorldContextAction(null, request, entry, _viewModel.ResolveObjectDisplayName(objectId));
    }

    private static IReadOnlyList<Guid> ResolveSelectedRootIds(WorldViewport.WorldObjectContextRequest request)
    {
        if (request.SelectedRootIds is { Count: > 0 } roots)
        {
            return roots.Where(id => id != Guid.Empty).Distinct().ToArray();
        }

        return request.ObjectId == Guid.Empty ? [] : [request.ObjectId];
    }

    private static bool HasMultipleSelectionRoots(WorldViewport.WorldObjectContextRequest request)
    {
        return ResolveSelectedRootIds(request).Count > 1;
    }

    private void ExecuteWorldContextAction(
        object? sender,
        WorldViewport.WorldObjectContextRequest request,
        WorldContextMenuItem entry,
        string objectName)
    {
        if (_viewModel is null)
        {
            return;
        }

        var action = entry.Action;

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
            case WorldContextMenuAction.TouchAttachment:
                // menu_attachment_self.xml "Touch item": the pick is a worn attachment part, whose
                // owner avatar id is request.ObjectId, so the prim id comes from AttachmentObjectId.
                RunInBackground(() => _viewModel.TouchObjectAsync(
                    request.AttachmentObjectId != Guid.Empty ? request.AttachmentObjectId : request.ObjectId,
                    objectName,
                    BuildTouchSurface(request.Surface),
                    announce: false));
                break;
            case WorldContextMenuAction.DetachAttachment:
                if (request.AttachmentObjectId != Guid.Empty)
                {
                    RunInBackground(() => _viewModel.DetachAttachmentAsync(
                        request.AttachmentObjectId,
                        objectName));
                }

                break;
            case WorldContextMenuAction.InspectObject:
                _viewModel.RequestObjectInspect(ResolveSelectedRootIds(request));
                break;
            case WorldContextMenuAction.EditObject when request.IsSelfAttachment:
                _viewModel.RequestObjectEdit(
                    request.AttachmentObjectId,
                    string.IsNullOrWhiteSpace(objectName) ? "worn item" : objectName);
                break;
            case WorldContextMenuAction.EditObject:
            {
                // The clicked root is the anchor whose values the editor shows; every other editable
                // selected root receives the same delta when Apply is pressed.
                var roots = _viewModel.ResolveTransformRootIds(
                    ResolveSelectedRootIds(request),
                    includeParts: WorldViewport.EditLinkedParts);
                if (roots.Count == 0)
                {
                    roots = _viewModel.ResolveTransformRootIds(
                        [request.ObjectId],
                        includeParts: WorldViewport.EditLinkedParts);
                }

                var editTarget = roots.Contains(request.ObjectId)
                    ? request.ObjectId
                    : roots.Count > 0
                        ? roots[0]
                        : request.ObjectId;
                var ordered = roots.Where(id => id != editTarget).Prepend(editTarget).ToArray();
                _viewModel.RequestObjectEdit(
                    editTarget,
                    string.IsNullOrWhiteSpace(objectName) ? "object" : objectName,
                    ordered);
                break;
            }
            case WorldContextMenuAction.Sit:
                SitOnRequestedObject(request, objectName);
                break;
            case WorldContextMenuAction.Pay:
                // The pay dialog is shared: avatars are paid as residents, objects as objects.
                _viewModel.RequestPayAsync(request.ObjectId, objectName, isObject: request.IsAvatar == false);
                break;
            case WorldContextMenuAction.Buy:
                _viewModel.RequestBuyAsync(request.ObjectId, objectName);
                break;
            case WorldContextMenuAction.AboutLand:
                OpenAboutLand();
                break;
            case WorldContextMenuAction.BuyLand:
                RunInBackground(() => _viewModel.BuyCurrentParcelAsync());
                break;
            case WorldContextMenuAction.BuyPass:
                RunInBackground(() => _viewModel.BuyCurrentParcelPassAsync());
                break;
            case WorldContextMenuAction.OpenContents:
                _viewModel.RequestOpenObjectContents(request.ObjectId, objectName);
                break;
            case WorldContextMenuAction.SitHere:
                if (request.ObjectId == Guid.Empty)
                {
                    _viewModel.ExecuteOrExplain(_viewModel.SitGroundCommand);
                }
                else
                {
                    SitOnRequestedObject(request, objectName);
                }

                break;
            case WorldContextMenuAction.StandUp:
                _viewModel.ExecuteOrExplain(_viewModel.StandCommand);
                break;
            case WorldContextMenuAction.Take:
                RunInBackground(() => _viewModel.TakeObjectAsync(request.ObjectId, objectName));
                break;
            case WorldContextMenuAction.TakeCopy:
                RunInBackground(() => _viewModel.TakeObjectCopyAsync(request.ObjectId, objectName));
                break;
            case WorldContextMenuAction.SaveBackToContents:
                RunInBackground(() => _viewModel.SaveObjectBackToContentsAsync(
                    ResolveSelectedRootIds(request) is { Count: > 0 } saveRoots ? saveRoots[0] : request.ObjectId,
                    objectName));
                break;
            case WorldContextMenuAction.SaveToFile:
                RunInBackground(() => SaveObjectsToFileAsync(ResolveSelectedRootIds(request) is { Count: > 0 } fileRoots ? fileRoots : [request.ObjectId]));
                break;
            case WorldContextMenuAction.Particles:
                ShowParticleEditor(request.ObjectId, objectName);
                break;
            case WorldContextMenuAction.TryModel:
                ShowLocalModels(request.ObjectId, objectName);
                break;
            case WorldContextMenuAction.TakeCombined:
                RunInBackground(() => _viewModel.TakeObjectsAsync(
                    ResolveSelectedRootIds(request),
                    copy: false,
                    separate: false));
                break;
            case WorldContextMenuAction.TakeCopyCombined:
                RunInBackground(() => _viewModel.TakeObjectsAsync(
                    ResolveSelectedRootIds(request),
                    copy: true,
                    separate: false));
                break;
            case WorldContextMenuAction.TakeSeparate:
                RunInBackground(() => _viewModel.TakeObjectsAsync(
                    ResolveSelectedRootIds(request),
                    copy: false,
                    separate: true));
                break;
            case WorldContextMenuAction.TakeCopySeparate:
                RunInBackground(() => _viewModel.TakeObjectsAsync(
                    ResolveSelectedRootIds(request),
                    copy: true,
                    separate: true));
                break;
            case WorldContextMenuAction.Delete:
                if (HasMultipleSelectionRoots(request))
                {
                    RunInBackground(() => _viewModel.DeleteObjectsAsync(ResolveSelectedRootIds(request)));
                }
                else
                {
                    RunInBackground(() => _viewModel.DeleteObjectAsync(request.ObjectId, objectName));
                }

                break;
            case WorldContextMenuAction.Return:
                if (HasMultipleSelectionRoots(request))
                {
                    RunInBackground(() => _viewModel.ReturnObjectsAsync(ResolveSelectedRootIds(request)));
                }
                else
                {
                    RunInBackground(() => _viewModel.ReturnObjectAsync(request.ObjectId, objectName));
                }

                break;
            case WorldContextMenuAction.MuteObject:
                RunInBackground(() => _viewModel.MuteObjectAsync(request.ObjectId, objectName));
                break;
            case WorldContextMenuAction.UnmuteObject:
                RunInBackground(() => _viewModel.UnmuteObjectAsync(request.ObjectId, objectName));
                break;
            case WorldContextMenuAction.AttachObject when entry.AttachPoint is { } attachPoint:
                // menu_object.xml Put on > Wear/Add/Attach: ObjectAttach carries the chosen point and
                // the ATTACHMENT_ADD flag (ObjectsClient.AttachAsync mirrors LLSelectMgr::sendAttach).
                _ = _viewModel.AttachObjectAsync(
                    request.ObjectId,
                    attachPoint,
                    entry.AddToExisting);
                break;
            case WorldContextMenuAction.ResetScripts:
                RunInBackground(() => _viewModel.ApplyObjectScriptActionAsync(
                    ResolveSelectedRootIds(request),
                    objectName,
                    ObjectScriptAction.Reset));
                break;
            case WorldContextMenuAction.DeleteScripts:
                RunInBackground(() => DeleteScriptsAsync(ResolveSelectedRootIds(request), objectName));
                break;
            case WorldContextMenuAction.StartScripts:
                RunInBackground(() => _viewModel.ApplyObjectScriptActionAsync(
                    ResolveSelectedRootIds(request),
                    objectName,
                    ObjectScriptAction.Start));
                break;
            case WorldContextMenuAction.StopScripts:
                RunInBackground(() => _viewModel.ApplyObjectScriptActionAsync(
                    ResolveSelectedRootIds(request),
                    objectName,
                    ObjectScriptAction.Stop));
                break;
            case WorldContextMenuAction.CompileScriptsMono
                or WorldContextMenuAction.CompileScriptsLsl
                or WorldContextMenuAction.CompileScriptsLslLuau
                or WorldContextMenuAction.CompileScriptsLua:
                var compileAction = entry.Action switch
                {
                    WorldContextMenuAction.CompileScriptsMono => ObjectScriptAction.CompileMono,
                    WorldContextMenuAction.CompileScriptsLslLuau => ObjectScriptAction.CompileLslLuau,
                    WorldContextMenuAction.CompileScriptsLua => ObjectScriptAction.CompileLua,
                    _ => ObjectScriptAction.CompileLsl,
                };
                RunInBackground(() => _viewModel.ApplyObjectScriptActionAsync(
                    ResolveSelectedRootIds(request),
                    objectName,
                    compileAction));
                break;
            case WorldContextMenuAction.ReportObject:
                _ = ShowAbuseReportAsync(
                    request.ObjectId,
                    string.IsNullOrWhiteSpace(objectName) ? "object" : objectName,
                    isObject: true);
                break;
            case WorldContextMenuAction.CreatePrimitive when entry.Primitive is { } primitive:
                // menu_land.xml/menu_object.xml Build: ObjectAdd at the clicked surface point.
                RunInBackground(() => _viewModel.CreatePrimitiveAsync(request.FocusPosition, primitive));
                break;
            case WorldContextMenuAction.PutBack:
                RunInBackground(_viewModel.PutBackAsync);
                break;
            case WorldContextMenuAction.RememberForCopies:
                _viewModel.TellAboutCopies(_viewModel.RememberForCopies(ResolveSelectedRootIds(request), objectName));
                break;
            case WorldContextMenuAction.PlaceCopies or WorldContextMenuAction.PlaceCopiesTurned when request.FocusPosition is { } place:
                RunInBackground(async () => _viewModel.TellAboutCopies(await _viewModel.PlaceCopiesAsync(
                    place, request.CameraPosition, request.ObjectId, action == WorldContextMenuAction.PlaceCopiesTurned)));
                break;
            case WorldContextMenuAction.Derender:
                // Local-only hide of the clicked object and its observed linkset family.
                _viewModel.DerenderObject(request.ObjectId);
                break;
            case WorldContextMenuAction.DerenderAlways:
                _viewModel.DerenderObject(request.ObjectId, always: true);
                break;
            case WorldContextMenuAction.ShowInRegionObjects:
                ShowObjectsWindow()?.FilterTo(objectName);
                break;
            case WorldContextMenuAction.ShowInPathfindingLinksets:
                ShowPathfindingWindow(
                    PathfindingWindowMode.Linksets,
                    ResolveSelectedRootIds(request));
                break;
            case WorldContextMenuAction.ShowInPathfindingCharacters:
                ShowPathfindingWindow(
                    PathfindingWindowMode.Characters,
                    ResolveSelectedRootIds(request));
                break;
            case WorldContextMenuAction.ShowOnMap:
                _viewModel.FocusObjectOnMap(request.ObjectId, objectName);
                break;
            case WorldContextMenuAction.TeleportToObject:
                RunInBackground(() => _viewModel.TeleportToObjectAsync(request.ObjectId, objectName));
                break;
            case WorldContextMenuAction.WornList:
                _viewModel.RequestWornList(request.ObjectId, objectName);
                break;
            case WorldContextMenuAction.TurnToward:
                RunInBackground(() => _viewModel.TurnTowardResidentAsync(request.ObjectId, objectName));
                break;
            case WorldContextMenuAction.ZoomIn:
                if (request.FocusPosition is { } focus)
                {
                    // The pie menu's Zoom In uses the same object framing as the Zoom click action.
                    WorldViewport.FrameObjectAt(request.ObjectId, focus);
                }

                break;
            case WorldContextMenuAction.Properties:
                _viewModel.RequestObjectProperties(request.ObjectId, objectName);
                break;
            case WorldContextMenuAction.Profile:
                _viewModel.RequestResidentProfile(request.ObjectId, objectName);
                break;
            case WorldContextMenuAction.InstantMessage:
                _viewModel.OpenDirectMessage(request.ObjectId, objectName);
                break;
            case WorldContextMenuAction.AddFriend:
                RunInBackground(() => _viewModel.OfferFriendshipAsync(request.ObjectId, objectName));
                break;
            case WorldContextMenuAction.Block:
                RunInBackground(() => _viewModel.BlockResidentAsync(request.ObjectId, objectName));
                break;
            case WorldContextMenuAction.Unblock:
                RunInBackground(() => _viewModel.UnblockResidentAsync(request.ObjectId, objectName));
                break;
            case WorldContextMenuAction.GiveItem:
                RunInBackground(() => ResidentMenu.GiveAsync(_viewModel, this, request.ObjectId, objectName));
                break;
            case WorldContextMenuAction.BlockParticleOwner:
                // LLMuteParticle adds the mute without a confirmation dialog and opens the blocked
                // list; our mute list window is available from View → Mute list.
                var particleOwnerName = _viewModel.DisplayNameFor(request.ParticleOwnerId, "Resident");
                RunInBackground(() => _viewModel.BlockResidentAsync(
                    request.ParticleOwnerId,
                    particleOwnerName,
                    confirm: false));
                break;
            case WorldContextMenuAction.Report:
                _ = ShowAbuseReportAsync(request.ObjectId, objectName);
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
            case WorldContextMenuAction.ResetSkeleton:
                _ = _viewModel.ResetAvatarSkeletonAsync(request.ObjectId, resetAnimations: false);
                break;
            case WorldContextMenuAction.EditShape:
                OpenAppearanceEditor(SecondLifeWearableTypes.Shape);
                break;
            case WorldContextMenuAction.EditOutfit:
                OpenAppearanceEditor(null);
                break;
            case WorldContextMenuAction.ResetSkeletonAndAnimations:
                _ = _viewModel.ResetAvatarSkeletonAsync(request.ObjectId, resetAnimations: true);
                break;
            case WorldContextMenuAction.ReloadAvatar:
                _viewModel.ReloadAvatar(request.ObjectId);
                break;
            case WorldContextMenuAction.ReloadObjectTextures:
                RunInBackground(() => _viewModel.ReloadObjectTexturesAsync(request.ObjectId));
                break;
            case WorldContextMenuAction.DumpAvatarXml:
                DumpAvatarXml(request.ObjectId);
                break;
            case WorldContextMenuAction.SitStand:
                _viewModel.ExecuteOrExplain(_viewModel.SitStandCommand);
                break;
            case WorldContextMenuAction.FlyLand:
                _viewModel.ExecuteOrExplain(_viewModel.FlyCommand);
                break;
            case WorldContextMenuAction.StopAnimations:
                RunInBackground(() => _viewModel.StopSelfAnimationsAsync());
                break;
            case WorldContextMenuAction.EditPbrMaterial:
                // Object.EditGLTFMaterial: the official live material editor on the selection; here the
                // Edit window opens (or retargets) on the clicked object with its PBR tab selected.
                var materialTarget = request.IsSelfAttachment ? request.AttachmentObjectId : request.ObjectId;
                _viewModel.RequestObjectEdit(
                    materialTarget,
                    string.IsNullOrWhiteSpace(objectName) ? "object" : objectName,
                    [materialTarget]);
                _objectEditWindow?.SelectPbrTab();
                break;
            case WorldContextMenuAction.InviteToGroup:
                RunInBackground(() => _viewModel.InviteResidentToGroupAsync(entry.TargetId, entry.Label, request.ObjectId, objectName));
                break;
            case WorldContextMenuAction.FreezeAvatar:
                RunInBackground(() => _viewModel.FreezeAvatarAsync(request.ObjectId, objectName));
                break;
            case WorldContextMenuAction.EjectAvatar:
                RunInBackground(() => _viewModel.EjectAvatarAsync(request.ObjectId, objectName));
                break;
            case WorldContextMenuAction.RenderExceptions:
                _viewModel.ShowAvatarRenderSettingsCommand.Execute(null);
                break;
            case WorldContextMenuAction.AttachmentProperties:
            {
                var attachmentName = _viewModel.ResolveObjectDisplayName(request.AttachmentObjectId);
                _viewModel.RequestObjectProperties(
                    request.AttachmentObjectId,
                    string.IsNullOrWhiteSpace(attachmentName) ? "attachment" : attachmentName);
                break;
            }
            case WorldContextMenuAction.ShowAttachmentInInventory:
                RunInBackground(() => ShowAttachmentInInventoryAsync(request.AttachmentObjectId));
                break;
            case WorldContextMenuAction.AddAttachmentFavorite:
            case WorldContextMenuAction.RemoveAttachmentFavorite:
                RunInBackground(() => SetAttachmentFavoriteAsync(
                    request.AttachmentObjectId,
                    action == WorldContextMenuAction.AddAttachmentFavorite));
                break;
            case WorldContextMenuAction.DropAttachment:
                RunInBackground(() => _viewModel.DropAttachmentAsync(request.AttachmentObjectId, objectName));
                break;
            case WorldContextMenuAction.NowWearing:
                RunInBackground(() => OpenSystemFolderWindowAsync(MainViewModel.CurrentOutfitFolderType));
                break;
            case WorldContextMenuAction.MyOutfits:
                ShowOutfits();
                break;
            case WorldContextMenuAction.HoverHeight:
                // floater_edit_hover_height: the hover slider lives in the world view options panel.
                WorldViewMenuButton.IsChecked = true;
                HoverHeightSlider.Focus();
                break;
            case WorldContextMenuAction.TakeOffClothing when entry.Tag is { } clothing:
                RunInBackground(() => _viewModel.TakeOffClothingAsync(clothing));
                break;
            case WorldContextMenuAction.DetachAll:
                RunInBackground(() => _viewModel.DetachAllAttachmentsAsync());
                break;
            case WorldContextMenuAction.ResetObjectSkeleton:
                _viewModel.ResetAnimeshSkeleton(request.ObjectId);
                break;
            case WorldContextMenuAction.DetachFromPoint when entry.AttachPoint is { } detachPoint:
                RunInBackground(() => _viewModel.DetachFromPointAsync(detachPoint));
                break;
        }
    }

    /// <summary>
    /// menu_object.xml "Show in linksets"/"Show in characters" and the World menu: opens or focuses the pathfinding
    /// list with these objects chosen.
    /// </summary>
    private void ShowPathfindingWindow(
        PathfindingWindowMode mode,
        IReadOnlyList<Guid> selectedIds)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (OwnedWindows.OfType<PathfindingWindow>().FirstOrDefault(window => window.Mode == mode) is { } existing)
        {
            existing.Choose(selectedIds);
            return;
        }

        new PathfindingWindow(_viewModel, mode, selectedIds).Show(this);
    }

    private void OnPathfindingObjectsMenuClick(object? sender, RoutedEventArgs e) => ShowPathfindingWindow(PathfindingWindowMode.Linksets, []);

    private void OnPathfindingCharactersMenuClick(object? sender, RoutedEventArgs e) => ShowPathfindingWindow(PathfindingWindowMode.Characters, []);

    /// <summary>
    /// menu_avatar_*.xml "Dump XML": LLVOAvatar::dumpArchetypeXML writes a genepool XML file to the
    /// logs directory. Our dump carries the received visual-parameter bytes and texture-entry faces.
    /// </summary>
    private void DumpAvatarXml(Guid avatarId)
    {
        if (_viewModel is null)
        {
            return;
        }

        var dump = _viewModel.DumpAvatarXml(avatarId, writeFile: true);
        if (dump?.Path is { } path)
        {
            _viewModel.Announcer.Announce($"Avatar XML written to {path}", AnnouncementPriority.Polite);
        }
        else
        {
            _viewModel.Announcer.Announce("Avatar XML dump failed.", AnnouncementPriority.Assertive);
        }
    }

    /// <summary>
    /// Sits on the clicked object using the hit point converted to the prim's local frame, matching
    /// handle_object_sit's pick.mObjectOffset. This is what lets any volume prim offer Sit here.
    /// </summary>
    private void SitOnRequestedObject(WorldViewport.WorldObjectContextRequest request, string objectName)
    {
        if (_viewModel is null)
        {
            return;
        }

        var offset = request.FocusPosition is { } focus
            ? _viewModel.ResolveObjectSitOffset(request.ObjectId, focus, request.CameraPosition, request.CameraAt)
            : Vector3.Zero;
        RunInBackground(() => _viewModel.SitOnObjectAsync(request.ObjectId, objectName, offset));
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

    /// <summary>
    /// A left press began the viewer grab tool on a physical or touchable object (or Ctrl grabbed any
    /// object). The session streams the pointer through Begin/Update/End; the release is also the touch
    /// that the object's scripts receive, so a plain click on a scripted object now runs its touch handler
    /// without going through the context menu.
    /// </summary>
    private void OnWorldObjectGrabStarted(object? sender, WorldViewport.WorldObjectGrabStart request)
    {
        if (_viewModel is null || request.ObjectId == Guid.Empty)
        {
            return;
        }

        var surface = BuildTouchSurface(request.Surface);
        RunInBackground(() => _viewModel.BeginObjectGrabAsync(request.ObjectId, surface, request.Spin));
    }

    /// <summary>
    /// The stretch gizmo released a corner drag: scale every selected root about the fixed opposite
    /// corner, then keep or roll back the preview. A rejected scale is announced and snapped back.
    /// </summary>
    private void OnWorldManipulatorScaleRequested(object? sender, WorldViewport.WorldManipulatorScaleRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        RunInBackground(async () =>
        {
            var outcome = await _viewModel.ApplyObjectScaleDeltaAsync(
                request.AnchorId,
                request.RootIds,
                request.Factor,
                request.OppositeCorner,
                request.AttachmentFrames);
            WorldViewport.SetManipulatorCommitResult(outcome.Success, outcome.Error);
            if (outcome.Success == false)
            {
                _viewModel.Announcer.Announce(
                    $"Stretch rejected: {outcome.Error}",
                    AnnouncementPriority.Assertive);
            }
        });
    }

    /// <summary>
    /// The stretch gizmo released a face drag: grow or shrink one local axis of every selected root,
    /// keeping the opposite face fixed, then keep or roll back the preview.
    /// </summary>
    private void OnWorldManipulatorFaceScaleRequested(object? sender, WorldViewport.WorldManipulatorFaceScaleRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        RunInBackground(async () =>
        {
            var outcome = await _viewModel.ApplyObjectFaceScaleDeltaAsync(
                request.AnchorId,
                request.RootIds,
                request.Axis,
                request.DeltaMeters,
                request.BothSides,
                request.AttachmentFrames);
            WorldViewport.SetManipulatorCommitResult(outcome.Success, outcome.Error);
            if (outcome.Success == false)
            {
                _viewModel.Announcer.Announce(
                    $"Stretch rejected: {outcome.Error}",
                    AnnouncementPriority.Assertive);
            }
        });
    }

    /// <summary>
    /// The rotate gizmo released a drag: orbit and rotate every selected root about the shared pivot,
    /// then keep or roll back the preview. A rejected rotation is announced and the objects snap back.
    /// </summary>
    private void OnWorldManipulatorRotateRequested(object? sender, WorldViewport.WorldManipulatorRotateRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        RunInBackground(async () =>
        {
            var outcome = await _viewModel.ApplyObjectRotationDeltaAsync(
                request.AnchorId,
                request.RootIds,
                request.Delta,
                request.Pivot,
                request.AttachmentFrames);
            WorldViewport.SetManipulatorCommitResult(outcome.Success, outcome.Error);
            if (outcome.Success == false)
            {
                _viewModel.Announcer.Announce(
                    $"Rotate rejected: {outcome.Error}",
                    AnnouncementPriority.Assertive);
            }
        });
    }

    /// <summary>
    /// The move gizmo released a drag: commit the region-space delta through the same group
    /// transform path as the Edit window, then tell the viewport whether to keep or roll back its
    /// local preview. A rejected move is announced and the objects snap back.
    /// </summary>
    private void OnWorldManipulatorMoveRequested(object? sender, WorldViewport.WorldManipulatorMoveRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        RunInBackground(async () =>
        {
            var outcome = await _viewModel.ApplyObjectTranslationDeltaAsync(
                request.AnchorId,
                request.RootIds,
                request.Delta,
                request.AttachmentFrames);
            WorldViewport.SetManipulatorCommitResult(outcome.Success, outcome.Error);
            if (outcome.Success == false)
            {
                _viewModel.Announcer.Announce(
                    $"Move rejected: {outcome.Error}",
                    AnnouncementPriority.Assertive);
            }
        });
    }

    /// <summary>
    /// A plain click resolved an object click action (final_click_action): Sit sits on the object, Pay
    /// opens the pay flow when it takes money, Buy starts the purchase confirmation, Open asks for the
    /// contents window when the object allows it and Zoom focuses the camera at the click point. Touch
    /// and the unimplemented Play/OpenMedia actions never reach here (they fall through to the
    /// grab/touch path).
    /// </summary>
    /// <summary>
    /// Shows the object/land tooltip at the pointer from the viewport's hover target, like
    /// LLToolPie::handleToolTip. The tooltip closes when the hover clears (pointer exit, mouselook)
    /// or the resolved text is empty.
    /// </summary>
    private void OnWorldHoverChanged(WorldViewport.WorldHoverChangedRequest hover)
    {
        var text = _viewModel?.UpdateHoverTip(hover.ObjectId, hover.IsLand, hover.Position, hover.IsHovering);
        if (DiagnosticsHub.IsEnabled == true)
        {
            // Hover changes fire on every pointer target change; skip the payload allocation when
            // diagnostics are off.
            DiagnosticsHub.Record("hover", "Shell hover tooltip.", new
            {
                hover.ObjectId,
                hover.IsLand,
                hover.IsHovering,
                hasText = string.IsNullOrWhiteSpace(text) == false,
            });
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            _activeHoverTip = null;
            _hoverTipRefreshTimer.Stop();
            HoverTipOverlay.IsVisible = false;
            return;
        }

        _activeHoverTip = hover;
        ShowHoverTip(text, hover.Pointer);
        if (_hoverTipRefreshTimer.IsEnabled == false)
        {
            _hoverTipRefreshTimer.Start();
        }
    }

    /// <summary>
    /// Places the click-through tooltip below and right of the cursor, clamped inside the viewport
    /// so a tip near an edge stays readable.
    /// </summary>
    private void ShowHoverTip(string text, Point pointer)
    {
        HoverTipText.Text = text;
        HoverTipOverlay.IsVisible = true;
        HoverTipOverlay.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = HoverTipOverlay.DesiredSize;
        var left = Math.Max(4, Math.Min(pointer.X + 16, WorldViewport.Bounds.Width - size.Width - 4));
        var top = Math.Max(4, Math.Min(pointer.Y + 18, WorldViewport.Bounds.Height - size.Height - 4));
        Canvas.SetLeft(HoverTipOverlay, left);
        Canvas.SetTop(HoverTipOverlay, top);
    }

    /// <summary>
    /// Re-resolves the open hover tooltip so late object properties or owner names replace the
    /// initial placeholder while the pointer is stationary.
    /// </summary>
    private void RefreshHoverTip()
    {
        if (_activeHoverTip is not { IsHovering: true } hover)
        {
            _hoverTipRefreshTimer.Stop();
            return;
        }

        var text = _viewModel?.UpdateHoverTip(hover.ObjectId, hover.IsLand, hover.Position, true);
        if (string.IsNullOrWhiteSpace(text))
        {
            _activeHoverTip = null;
            _hoverTipRefreshTimer.Stop();
            HoverTipOverlay.IsVisible = false;
            return;
        }

        ShowHoverTip(text, hover.Pointer);
    }

    /// <summary>
    /// A double click resolved walk_to/teleport_to (the official Move preferences double-click action):
    /// walk via the client autopilot or teleport within the region to the clicked point.
    /// </summary>
    private void OnWorldNavigateRequested(object? sender, WorldViewport.WorldNavigateRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        // walkToClickedLocation and teleportToClickedLocation both show the pie sphere (lltoolpie.cpp:636,685).
        _viewModel.ShowVisualContextMenuEffect(request.Position);
        if (request.Teleport)
        {
            RunInBackground(() => _viewModel.TeleportToWorldPointAsync(request.Position));
        }
        else
        {
            RunInBackground(() => _viewModel.WalkToWorldPointAsync(request.Position));
        }
    }

    /// <summary>The open notification well, for diagnostics.</summary>
    public NotificationsWindow? NotificationsWindowInstance { get; private set; }

    private void OnNotificationsMenuClick(object? sender, RoutedEventArgs e) => OpenNotifications();

    /// <summary>LLFloaterNotificationsTabbed::onStartUpToastClick: the startup toast opens the well.</summary>
    private void OnStartupToastPressed(object? sender, PointerPressedEventArgs e)
    {
        _viewModel?.DismissStartupToast();
        OpenNotifications();
    }

    /// <summary>LLFloaterNotificationsTabbed, single instance.</summary>
    public void OpenNotifications()
    {
        if (_viewModel is null)
        {
            return;
        }

        if (NotificationsWindowInstance is { } open)
        {
            open.Activate();
            return;
        }

        var window = new NotificationsWindow(_viewModel.Notifications);
        window.Closed += (_, _) => NotificationsWindowInstance = null;
        NotificationsWindowInstance = window;
        window.Show(this);
    }

    /// <summary>The open inventory window, for diagnostics.</summary>
    public InventoryWindow? InventoryWindowInstance => _inventoryWindow;

    /// <summary>IN5: drag-over acceptance for inventory rows over the world view (true copy, false move, null refuse).</summary>
    private bool? EvaluateWorldInventoryDrag(WorldViewport.WorldInventoryDragPick pick)
    {
        if (DraggedInventory is not { ActiveDragRows: { Count: > 0 } rows } inventory)
        {
            return null;
        }

        var target = inventory.ResolveWorldDropTarget(pick.ObjectId, pick.Face, pick.IsHud, pick.IsLand);
        var plan = inventory.PlanWorldDrop(rows, target, WorldDropModifiersFrom(pick.Modifiers));
        return plan.CanDrop
            ? plan.Acceptance is WorldDropAcceptance.YesCopySingle or WorldDropAcceptance.YesCopyMulti
            : null;
    }

    private void OnWorldInventoryDropped(object? sender, WorldViewport.WorldInventoryDragPick pick)
    {
        if (DraggedInventory is not { ActiveDragRows: { Count: > 0 } rows } inventory)
        {
            return;
        }

        var target = inventory.ResolveWorldDropTarget(pick.ObjectId, pick.Face, pick.IsHud, pick.IsLand);
        var dropped = rows.ToArray();
        RunInBackground(() => inventory.DropOnWorldAsync(dropped, target, pick.Hit, pick.Camera, WorldDropModifiersFrom(pick.Modifiers)));
    }

    private static WorldDropModifiers WorldDropModifiersFrom(KeyModifiers modifiers)
    {
        return new WorldDropModifiers(
            (modifiers & KeyModifiers.Control) != 0,
            (modifiers & KeyModifiers.Shift) != 0,
            (modifiers & KeyModifiers.Alt) != 0);
    }

    public void OpenInventoryWindow() => OnInventoryRequested(this, EventArgs.Empty);

    /// <summary>Closes the windows a restriction that just arrived takes away.</summary>
    private void OnRlvFeaturesRevoked(object? sender, IReadOnlyList<RlvViewerFeature> features)
    {
        var closed = new List<string>();
        void CloseWindow(Window? window, string name)
        {
            if (window is not null)
            {
                window.Close();
                closed.Add(name);
            }
        }

        foreach (var feature in features)
        {
            switch (feature)
            {
                case RlvViewerFeature.Inventory:
                    foreach (var another in _moreInventoryWindows.ToArray())
                    {
                        another.Close();
                    }

                    CloseWindow(_inventoryWindow, "inventory");
                    CloseWindow(OwnedWindows.OfType<OutfitsWindow>().FirstOrDefault(), "outfits");
                    break;
                case RlvViewerFeature.WorldMap:
                    CloseWindow(_mapWindow, "map");
                    break;
                case RlvViewerFeature.LocationDetails:
                    CloseWindow(_aboutLandWindow, "aboutLand");
                    CloseWindow(_regionDetailsWindow, "regionDetails");
                    break;
                case RlvViewerFeature.Build:
                    CloseWindow(_objectEditWindow, "build");
                    CloseWindow(_beaconsWindow, "beacons");
                    break;
                case RlvViewerFeature.Environment:
                    CloseWindow(_personalLightingWindow, "personalLighting");
                    CloseWindow(_myEnvironmentsWindow, "myEnvironments");
                    CloseWindow(_environmentEditorWindow, "environmentEditor");
                    CloseWindow(_dayCycleEditorWindow, "dayCycleEditor");
                    break;
            }
        }

        if (closed.Count != 0)
        {
            DiagnosticsHub.Record("rlv", "Windows closed by an RLV restriction.", new { closed });
        }
    }

    private void OnInventoryRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null || _viewModel.RlvPermits(RlvViewerFeature.Inventory) == false)
        {
            return;
        }

        if (_inventoryWindow is not null)
        {
            _inventoryWindow.Activate();
            return;
        }

        _inventoryWindow = NewInventoryWindow(_viewModel);
        _inventoryWindow.Show(this);
    }

    /// <summary>LLPanelMainInventory::newWindow: a second inventory window, with its own folders open, filter and selection.</summary>
    public void OpenAnotherInventoryWindow()
    {
        if (_inventoryWindow is null || _viewModel is null)
        {
            OpenInventoryWindow();
            return;
        }

        if (_viewModel.RlvPermits(RlvViewerFeature.Inventory) == false)
        {
            return;
        }

        const int Step = 40;
        var last = _moreInventoryWindows.LastOrDefault() ?? _inventoryWindow;
        var window = NewInventoryWindow(_viewModel);
        window.Title = $"Inventory ({_moreInventoryWindows.Count + 2})";
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = last.Position + new PixelVector(Step, Step);
        _moreInventoryWindows.Add(window);
        window.Show(this);
    }

    /// <summary>Every open inventory window, the first one first.</summary>
    public IReadOnlyList<InventoryWindow> InventoryWindows => _inventoryWindow is null ? [] : [_inventoryWindow, .. _moreInventoryWindows];

    private InventoryWindow NewInventoryWindow(MainViewModel viewModel)
    {
        var window = new InventoryWindow(viewModel);
        window.Closed += (_, _) =>
        {
            _moreInventoryWindows.Remove(window);
            if (ReferenceEquals(_inventoryWindow, window))
            {
                // Another open one takes its place, for everything that shows something in "the" inventory.
                _inventoryWindow = _moreInventoryWindows.FirstOrDefault();
                if (_inventoryWindow is not null)
                {
                    _moreInventoryWindows.Remove(_inventoryWindow);
                    _inventoryWindow.Title = "Inventory";
                }
            }
        };
        return window;
    }

    /// <summary>The inventory window whose rows are being dragged now.</summary>
    private InventoryViewModel? DraggedInventory =>
        InventoryWindows.Select(static window => window.ViewModel).FirstOrDefault(static inventory => inventory?.ActiveDragRows is { Count: > 0 });

    private void OnMapRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null || _viewModel.RlvPermits(RlvViewerFeature.WorldMap) == false)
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
        if (_viewModel is null || _viewModel.RlvPermits(RlvViewerFeature.WorldMap) == false)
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

    private void OnObjectsRequested(object? sender, EventArgs e) => ShowObjectsWindow();

    internal ObjectsWindow? ShowObjectsWindow()
    {
        if (_viewModel is null)
        {
            return null;
        }

        if (_objectsWindow is not null)
        {
            _objectsWindow.Activate();
            return _objectsWindow;
        }

        _objectsWindow = new ObjectsWindow(_viewModel);
        _objectsWindow.Closed += (_, _) => _objectsWindow = null;
        _objectsWindow.Show(this);
        return _objectsWindow;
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

        var friends = _viewModel.Friends.Select(static friend => friend.AgentId).ToHashSet();
        var picker = _viewModel.CreateResidentPicker(new ResidentPickerRequest("Add friend", "Choose whom to offer friendship.", "Next") { Maximum = 1, Excluded = friends });
        if (await new ResidentPickerWindow(picker).ShowDialog<ResidentPickerResult?>(this) is { Residents: [var resident] })
        {
            var name = resident.Name;
            var reason = await RequestPrompts.AskReasonAsync(
                this,
                "Add friend",
                $"Message to {name} (optional)",
                "Would you like to be friends?");
            if (reason is not null)
            {
                await _viewModel.OfferFriendshipAsync(resident.AgentId, name, reason);
            }
        }
    }

    private void OnConversationLogRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_conversationLogWindow is not null)
        {
            _conversationLogWindow.Activate();
            return;
        }

        _conversationLogWindow = new ConversationLogWindow(_viewModel);
        _conversationLogWindow.Closed += (_, _) => _conversationLogWindow = null;
        _conversationLogWindow.Show(this);
    }

    private void OnTeleportHistoryRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_teleportHistoryWindow is not null)
        {
            _teleportHistoryWindow.Activate();
            return;
        }

        _teleportHistoryWindow = new TeleportHistoryWindow(_viewModel);
        _teleportHistoryWindow.Closed += (_, _) => _teleportHistoryWindow = null;
        _teleportHistoryWindow.Show(this);
    }

    /// <summary>Applies auto-replace to a chat input after a typed space (only typed text, never paste, as upstream).</summary>
    internal void OnChatTextInput(object? sender, TextInputEventArgs e)
    {
        if (_viewModel is null || sender is not TextBox box || e.Text is not { Length: > 0 } typed || typed[^1] != ' ')
        {
            return;
        }

        var text = box.Text ?? string.Empty;
        var caret = box.CaretIndex;
        if (_viewModel.TryAutoReplace(text, caret, out var start, out var length, out var replacement) == false)
        {
            return;
        }

        box.Text = string.Concat(text.AsSpan(0, start), replacement, text.AsSpan(start + length));
        box.CaretIndex = caret + replacement.Length - length;
    }

    /// <summary>The appearance editor's customize camera: frame a subpart, or (null) return to the default camera.</summary>
    private void OnCustomizeCameraRequested(object? sender, SecondLifeSubpartCamera? camera)
    {
        if (camera is null)
        {
            if (WorldViewport.LastCustomizeCamera is not null)
            {
                WorldViewport.EndCustomizeCamera();
            }

            return;
        }

        if (_viewModel is { AppearanceCameraMovement: false })
        {
            return;
        }

        // The avatar may not have a skinned pose yet right after opening; one retry after the next layout pass.
        if (WorldViewport.FocusCustomizeCamera(camera) == false)
        {
            Dispatcher.UIThread.Post(() => WorldViewport.FocusCustomizeCamera(camera), DispatcherPriority.Background);
        }
    }

    private DefaultPermissionsWindow? _defaultPermissionsWindow;

    /// <summary>The open default permissions window, for diagnostics.</summary>
    public DefaultPermissionsWindow? DefaultPermissions => _defaultPermissionsWindow;

    /// <summary>The open Grid Options window (LLFloaterBuildOptions), for diagnostics.</summary>
    public GridOptionsWindow? GridOptions { get; private set; }

    private void OnGridOptionsMenuClick(object? sender, RoutedEventArgs e) => OpenGridOptions();

    private void OnUseSelectionForGridClick(object? sender, RoutedEventArgs e) => UseSelectionForGrid();

    public void OpenGridOptions()
    {
        if (GridOptions is { } open)
        {
            open.Activate();
            return;
        }

        var window = new GridOptionsWindow { DataContext = DataContext };
        window.Closed += (_, _) => GridOptions = null;
        GridOptions = window;
        window.Show(this);
    }

    /// <summary>Tools.UseSelectionForGrid: the selection's box becomes the reference grid.</summary>
    public bool UseSelectionForGrid()
    {
        var used = WorldViewport.UseSelectionForGrid();
        DiagnosticsHub.Record("viewer", used ? "Selection used for the grid." : "Use selection for grid needs a selection.", new
        {
            used,
            mode = WorldViewport.GridMode.ToString(),
        });
        return used;
    }

    private void OnDefaultPermissionsMenuClick(object? sender, RoutedEventArgs e) => _viewModel?.RequestDefaultPermissions();

    private void OnDefaultPermissionsRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_defaultPermissionsWindow is not null)
        {
            _defaultPermissionsWindow.Activate();
            return;
        }

        _defaultPermissionsWindow = new DefaultPermissionsWindow(new DefaultPermissionsViewModel(_viewModel));
        _defaultPermissionsWindow.Closed += (_, _) => _defaultPermissionsWindow = null;
        _defaultPermissionsWindow.Show(this);
    }

    private void OnAutoReplaceRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_autoReplaceWindow is not null)
        {
            _autoReplaceWindow.Activate();
            return;
        }

        _autoReplaceWindow = new AutoReplaceWindow(_viewModel);
        _autoReplaceWindow.Closed += (_, _) => _autoReplaceWindow = null;
        _autoReplaceWindow.Show(this);
    }

    /// <summary>The open emoji picker, for diagnostics.</summary>
    public EmojiPickerWindow? EmojiPicker => _emojiPickerWindow;

    /// <summary>The languages to translate the typed message into, before it is sent.</summary>
    private void OnTranslateDraftMenuOpening(object? sender, EventArgs e)
    {
        if (sender is not MenuFlyout menu || _viewModel is not { } viewModel)
        {
            return;
        }

        var isWorldBar = ReferenceEquals(menu.Target, TranslateWorldChatButton);
        if (viewModel.DraftConversation(isWorldBar) is not { } conversation)
        {
            return;
        }

        menu.Items.Clear();
        if (viewModel.UntranslatedDraft(isWorldBar).Length > 0)
        {
            var restore = new MenuItem { Header = "Put back what I wrote" };
            restore.Click += (_, _) => viewModel.RestoreUntranslatedDraft(isWorldBar);
            menu.Items.Add(restore);
            menu.Items.Add(new Separator());
        }

        foreach (var (code, name) in MainViewModel.OrderDraftLanguages(conversation.SpokenLanguage, conversation.DraftLanguage))
        {
            var isSpoken = conversation.SpokenLanguage.Length > 0 && ChatTranslator.IsSameLanguage(code, conversation.SpokenLanguage);
            var item = new MenuItem { Header = isSpoken ? $"{name} (written here)" : name };
            item.Click += async (_, _) =>
            {
                await viewModel.TranslateDraftAsync(code, isWorldBar);
                var box = isWorldBar ? WorldChatComposer : Composer;
                box.Focus();
                box.CaretIndex = box.Text?.Length ?? 0;
            };
            menu.Items.Add(item);
        }
    }

    private void OnChatEmojiClick(object? sender, RoutedEventArgs e) => _viewModel?.RequestEmojiPicker("chat");

    private void OnWorldChatEmojiClick(object? sender, RoutedEventArgs e) => _viewModel?.RequestEmojiPicker("world");

    private void OnEmojiPickerRequested(object? sender, string target)
    {
        if (_viewModel is not { } viewModel)
        {
            return;
        }

        _emojiPickerWindow?.Close();
        var box = target == "world" ? WorldChatComposer : Composer;
        var picker = new EmojiPickerWindow(text => InsertAtCaret(box, text), viewModel.EmojiUsage, viewModel.SaveEmojiUsage);
        picker.Closed += (_, _) =>
        {
            if (_emojiPickerWindow == picker)
            {
                _emojiPickerWindow = null;
            }

            box.Focus();
        };
        _emojiPickerWindow = picker;
        picker.Show(this);
    }

    /// <summary>Replaces the selection (or inserts at the caret) with <paramref name="text"/>.</summary>
    internal static void InsertAtCaret(TextBox box, string text)
    {
        var current = box.Text ?? string.Empty;
        var start = Math.Clamp(Math.Min(box.SelectionStart, box.SelectionEnd), 0, current.Length);
        var end = Math.Clamp(Math.Max(box.SelectionStart, box.SelectionEnd), start, current.Length);
        if (box.CaretIndex == 0 && start == 0 && end == 0)
        {
            // A composer never focused has its caret at 0; append instead.
            start = end = current.Length;
        }

        box.Text = string.Concat(current.AsSpan(0, start), text, current.AsSpan(end));
        box.CaretIndex = start + text.Length;
        box.SelectionStart = box.SelectionEnd = box.CaretIndex;
    }

    private void OnPerformanceRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_performanceWindow is not null)
        {
            _performanceWindow.Activate();
            return;
        }

        _performanceWindow = new PerformanceWindow(_viewModel, () => Viewport);
        _performanceWindow.Closed += (_, _) => _performanceWindow = null;
        _performanceWindow.Show(this);
    }

    private void OnLagMeterRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_lagMeterWindow is not null)
        {
            _lagMeterWindow.Activate();
            return;
        }

        _lagMeterWindow = new LagMeterWindow(_viewModel, () => Viewport, () => ForegroundWindow.IsOfThisProgram() ?? (IsActive || OwnedWindows.Any(window => window.IsActive)));
        _lagMeterWindow.Closed += (_, _) => _lagMeterWindow = null;
        _lagMeterWindow.Show(this);
    }

    /// <summary>
    /// Each queue run has its own progress window, as LLFloaterReg gives each run a fresh key; here it takes the place of the
    /// ones that are finished, which would pile up.
    /// </summary>
    private void OnScriptQueueStarted(object? sender, ScriptQueueViewModel queue)
    {
        foreach (var finished in OwnedWindows.OfType<ScriptQueueWindow>().Where(static window => window.Queue is { Done: true }).ToArray())
        {
            finished.Close();
        }

        new ScriptQueueWindow(queue).Show(this);
    }

    private void OnRegionDetailsMenuClick(object? sender, RoutedEventArgs e) => ShowRegionDetails();

    private void OnWindowSizeMenuClick(object? sender, RoutedEventArgs e) => new WindowSizeWindow(this).ShowDialog(this);

    private void OnDisplayNameMenuClick(object? sender, RoutedEventArgs e) => ShowDisplayNameWindow();

    /// <summary>Opens (or focuses) the Change display name window (DN1); null when not connected.</summary>
    public DisplayNameWindow? ShowDisplayNameWindow()
    {
        if (DataContext is not MainViewModel { IsConnected: true } viewModel)
        {
            return null;
        }

        var existing = OwnedWindows.OfType<DisplayNameWindow>().FirstOrDefault();
        if (existing is not null)
        {
            existing.Activate();
            return existing;
        }

        var window = new DisplayNameWindow(viewModel);
        window.Show(this);
        return window;
    }

    private void OnDebugSettingsMenuClick(object? sender, RoutedEventArgs e) => ShowDebugSettings();

    private void OnRlvWindowMenuClick(object? sender, RoutedEventArgs e) => ShowRlvWindow();

    /// <summary>Opens (or focuses) the RLV restrictions window.</summary>
    public RlvWindow? ShowRlvWindow()
    {
        if (_viewModel is null)
        {
            return null;
        }

        var existing = OwnedWindows.OfType<RlvWindow>().FirstOrDefault();
        if (existing is not null)
        {
            existing.Activate();
            return existing;
        }

        var model = new RlvWindowViewModel(_viewModel);
        _viewModel.RlvWindowModel = model;
        var window = new RlvWindow(model);
        window.Closed += (_, _) => _viewModel.RlvWindowModel = null;
        window.Show(this);
        return window;
    }

    /// <summary>
    /// Opens the fixed sky/water editor (EV2). One editor at a time, like the single-instance upstream floater: the
    /// edit snapshot of the local environment belongs to it, so a second request closes the first (restoring) first.
    /// </summary>
    public FixedEnvironmentEditorWindow? ShowEnvironmentEditor(SettingsEditorKind kind, InventoryItem? item, InventorySource source, ObjectItemTarget? inObject = null)
    {
        if (_viewModel is null)
        {
            return null;
        }

        if (_environmentEditorWindow is { } open)
        {
            if (open.Editor is { } current && current.Kind == kind && current.Item?.Id == item?.Id)
            {
                open.Activate();
                return open;
            }

            open.Close();
        }

        _dayCycleEditorWindow?.Close();
        if (_environmentEditorWindow is not null || _dayCycleEditorWindow is not null)
        {
            // It asks about its changes first, and both would show their sky at once
            return null;
        }

        var window = new FixedEnvironmentEditorWindow(new FixedEnvironmentEditorViewModel(_viewModel, kind, item, source, inObject));
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_environmentEditorWindow, window))
            {
                _environmentEditorWindow = null;
            }
        };
        _environmentEditorWindow = window;
        window.Show(this);
        return window;
    }

    /// <summary>Opens the day cycle editor (EV3); it shares the edit snapshot, so any other environment editor closes.</summary>
    public DayCycleEditorWindow? ShowDayCycleEditor(InventoryItem? item, InventorySource source, ObjectItemTarget? inObject = null)
    {
        if (_viewModel is null)
        {
            return null;
        }

        if (_dayCycleEditorWindow is { } open)
        {
            if (open.Editor?.Item?.Id == item?.Id)
            {
                open.Activate();
                return open;
            }

            open.Close();
        }

        _environmentEditorWindow?.Close();
        if (_environmentEditorWindow is not null || _dayCycleEditorWindow is not null)
        {
            return null;
        }

        var window = new DayCycleEditorWindow(new DayCycleEditorViewModel(_viewModel, item, source, inObject));
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_dayCycleEditorWindow, window))
            {
                _dayCycleEditorWindow = null;
            }
        };
        _dayCycleEditorWindow = window;
        window.Show(this);
        return window;
    }

    /// <summary>
    /// The quick graphics pulldown (llpanelpresetspulldown.cpp:75-110): every preset, the active one checked, then
    /// Save and Delete. Rebuilt when the submenu opens, so the directory is read only then.
    /// </summary>
    private void OnGraphicsPresetsMenuOpened(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } model || sender is not MenuItem menu || e.Source != menu)
        {
            return;
        }

        var active = model.ActiveGraphicsPreset;
        var names = model.GraphicsPresets.Names();
        var items = new List<Control>();
        foreach (var name in names)
        {
            var item = new MenuItem { Header = name, ToggleType = MenuItemToggleType.Radio, IsChecked = name == active };
            item.Click += (_, _) => model.LoadGraphicsPreset(name);
            items.Add(item);
        }

        items.Add(new Separator());
        var save = new MenuItem { Header = "_Save preset…" };
        save.Click += async (_, _) =>
        {
            var name = await new TextPromptWindow("Save graphics preset", "Preset name", active.Length > 0 && active != GraphicsPresetStore.DefaultName ? active : string.Empty)
                .ShowDialog<string?>(this);
            if (string.IsNullOrWhiteSpace(name) == false && model.SaveGraphicsPreset(name) == false)
            {
                // DefaultPresetNotSaved / PresetNotSaved notifications.
                model.Announcer.Announce(
                    GraphicsPresetStore.IsDefault(name) ? "The Default preset cannot be overwritten." : $"Preset \"{name.Trim()}\" was not saved.",
                    AnnouncementPriority.Assertive);
            }
        };
        items.Add(save);
        var delete = new MenuItem { Header = "_Delete preset", IsEnabled = names.Count > 1 };
        foreach (var name in names.Skip(1))
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) => model.DeleteGraphicsPreset(name);
            delete.Items.Add(item);
        }

        items.Add(delete);
        // The XAML placeholder lives in Items (it gives the item its submenu arrow), so ItemsSource would throw.
        menu.Items.Clear();
        foreach (var control in items)
        {
            menu.Items.Add(control);
        }
    }

    /// <summary>Opens (or focuses) the Debug settings editor (DS1).</summary>
    public DebugSettingsWindow? ShowDebugSettings()
    {
        if (_viewModel is null)
        {
            return null;
        }

        if (_debugSettingsWindow is { } open)
        {
            open.Activate();
            return open;
        }

        _debugSettingsWindow = new DebugSettingsWindow(new DebugSettingsViewModel(_viewModel));
        _debugSettingsWindow.Closed += (_, _) => _debugSettingsWindow = null;
        _debugSettingsWindow.Show(this);
        return _debugSettingsWindow;
    }

    /// <summary>The client area in device pixels (LLWindowWin32::getSize uses the client rect).</summary>
    public (int Width, int Height) ClientPixelSize
    {
        get
        {
            var scale = RenderScaling;
            return ((int)Math.Round(ClientSize.Width * scale), (int)Math.Round(ClientSize.Height * scale));
        }
    }

    /// <summary>
    /// LLViewerWindow::movieSize (llviewerwindow.cpp:5191-5200): sets the client area to this many device pixels. A
    /// maximized or full-screen window is restored first so the size can apply. Like LLWindow::setMinSize, the window's
    /// minimum size wins; returns the pixel size actually requested after that clamp. The OS applies it asynchronously.
    /// </summary>
    public (int Width, int Height) SetClientPixelSize(int width, int height)
    {
        var scale = RenderScaling;
        var target = (
            Width: Math.Max(width, (int)Math.Ceiling(MinWidth * scale)),
            Height: Math.Max(height, (int)Math.Ceiling(MinHeight * scale)));
        if (width <= 0 || height <= 0 || ClientPixelSize == target)
        {
            return target;
        }

        if (WindowState != WindowState.Normal)
        {
            WindowState = WindowState.Normal;
        }

        // Window.Width/Height are the client size in DIPs and drive the platform resize; assigning ClientSize from a
        // subclass only updated the cached value.
        Width = target.Width / scale;
        Height = target.Height / scale;
        return target;
    }

    /// <summary>Opens read-only Region details (RI1), or refreshes and focuses the open window.</summary>
    public RegionDetailsWindow? ShowRegionDetails()
    {
        if (_viewModel is null || _viewModel.RlvPermits(RlvViewerFeature.LocationDetails) == false)
        {
            return null;
        }

        if (_regionDetailsWindow is { } open)
        {
            _ = open.Details?.RefreshAsync();
            open.Activate();
            return open;
        }

        _regionDetailsWindow = new RegionDetailsWindow(new RegionDetailsViewModel(_viewModel));
        _regionDetailsWindow.Closed += (_, _) => _regionDetailsWindow = null;
        _regionDetailsWindow.Show(this);
        return _regionDetailsWindow;
    }

    /// <summary>Opens Object Weights (OW1) for these roots, or points the open one at them.</summary>
    public void ShowObjectWeights(IReadOnlyList<Guid> rootIds)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_objectWeightsWindow?.Weights is { } open)
        {
            open.SetRoots(rootIds);
            _objectWeightsWindow.Activate();
            return;
        }

        var weights = new ObjectWeightsViewModel(
            _viewModel,
            rootIds,
            () => WorldViewport?.ReadProjection() ?? (WorldCamera.DefaultFieldOfView, 1280, 720));
        _objectWeightsWindow = new ObjectWeightsWindow(weights);
        _objectWeightsWindow.Closed += (_, _) => _objectWeightsWindow = null;
        _objectWeightsWindow.Show(this);
    }

    private void OnMyEnvironmentsRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_myEnvironmentsWindow is not null)
        {
            _myEnvironmentsWindow.Activate();
            return;
        }

        _myEnvironmentsWindow = new MyEnvironmentsWindow(new MyEnvironmentsViewModel(_viewModel));
        _myEnvironmentsWindow.Closed += (_, _) => _myEnvironmentsWindow = null;
        _myEnvironmentsWindow.Show(this);
    }

    private void OnExperiencesRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_experiencesWindow is not null)
        {
            _experiencesWindow.Activate();
            return;
        }

        _experiencesWindow = new ExperiencesWindow(_viewModel);
        _experiencesWindow.Closed += (_, _) => _experiencesWindow = null;
        _experiencesWindow.Show(this);
    }

    private void OnExperienceProfileRequested(object? sender, Guid experienceId)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_experienceProfileWindows.TryGetValue(experienceId, out var existing))
        {
            existing.Activate();
            return;
        }

        var window = new ExperienceProfileWindow(_viewModel, experienceId);
        _experienceProfileWindows[experienceId] = window;
        window.Closed += (_, _) => _experienceProfileWindows.Remove(experienceId);
        window.Show(this);
    }

    private void OnStatisticsRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_statisticsWindow is not null)
        {
            _statisticsWindow.Activate();
            return;
        }

        _statisticsWindow = new StatisticsWindow(_viewModel, () => Viewport);
        _statisticsWindow.Closed += (_, _) => _statisticsWindow = null;
        _statisticsWindow.Show(this);
    }

    private void OnPersonalLightingRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_personalLightingWindow is not null)
        {
            _personalLightingWindow.Activate();
            return;
        }

        _personalLightingWindow = new PersonalLightingWindow(_viewModel);
        _personalLightingWindow.Closed += (_, _) => _personalLightingWindow = null;
        _personalLightingWindow.Show(this);
    }

    private void OnAvatarRenderSettingsRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_avatarRenderSettingsWindow is not null)
        {
            _avatarRenderSettingsWindow.Activate();
            return;
        }

        _avatarRenderSettingsWindow = new AvatarRenderSettingsWindow(_viewModel);
        _avatarRenderSettingsWindow.Closed += (_, _) => _avatarRenderSettingsWindow = null;
        _avatarRenderSettingsWindow.Show(this);
    }

    private void OnScriptInfoRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_scriptInfoWindow is not null)
        {
            _scriptInfoWindow.Activate();
            return;
        }

        _scriptInfoWindow = new ScriptInfoWindow(_viewModel);
        _scriptInfoWindow.Closed += (_, _) => _scriptInfoWindow = null;
        _scriptInfoWindow.Show(this);
    }

    private void OnBumpsRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_bumpsWindow is not null)
        {
            _bumpsWindow.Activate();
            return;
        }

        _bumpsWindow = new BumpsWindow(_viewModel);
        _bumpsWindow.Closed += (_, _) => _bumpsWindow = null;
        _bumpsWindow.Show(this);
    }

    private void OnWornListRequested(object? sender, (Guid AgentId, string Name) person)
    {
        if (_viewModel is not { } model)
        {
            return;
        }

        var window = OwnedWindows.OfType<WornListWindow>().FirstOrDefault();
        if (window is null)
        {
            window = new WornListWindow(model);
            window.Show(this);
        }

        window.Activate();
        _ = window.ShowAsync(person.AgentId, person.Name);
    }

    private void OnObjectInspectRequested(object? sender, IReadOnlyList<Guid> rootIds)
    {
        if (_viewModel is null)
        {
            return;
        }

        // One details window, retargeted like the build floater.
        if (_objectInspectWindow is { } existing)
        {
            existing.Retarget(rootIds);
            existing.Activate();
            return;
        }

        _objectInspectWindow = new ObjectInspectWindow(_viewModel, rootIds);
        _objectInspectWindow.Closed += (_, _) => _objectInspectWindow = null;
        _objectInspectWindow.EditPartsRequested += (_, rows) =>
        {
            WorldViewport.EditLinkedParts = true;
            _viewModel.RequestObjectEdit(rows[0].ObjectId, rows[0].Name, rows.Select(static row => row.ObjectId).ToArray());
        };
        _objectInspectWindow.Show(this);
    }

    private void OnRegionRestartWarned(object? sender, RegionRestartWarning warning)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_regionRestartWindow is not null)
        {
            _regionRestartWindow.Refresh();
        }
        else
        {
            _regionRestartWindow = new RegionRestartWindow(_viewModel);
            _regionRestartWindow.Closed += (_, _) =>
            {
                _regionRestartWindow = null;
                DiagnosticsHub.Record("region-restart", "Region restart window closed.", null);
            };
            _regionRestartWindow.Show(this);
            DiagnosticsHub.Record("region-restart", "Region restart window opened.", new { active = IsActive });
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

    private void OnScriptDebugRequested(object? sender, ScriptDebugRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (request.Activate)
        {
            _viewModel.ScriptDebug.Select(request.ObjectId);
        }

        if (_scriptDebugWindow is not null)
        {
            if (request.Activate)
            {
                _scriptDebugWindow.Activate();
            }

            return;
        }

        // A new error opens the window without stealing focus (LLFloaterScriptDebug::addOutputWindow, EXT-8040).
        _scriptDebugWindow = new ScriptDebugWindow(_viewModel.ScriptDebug) { ShowActivated = request.Activate };
        _scriptDebugWindow.Closed += (_, _) => _scriptDebugWindow = null;
        _scriptDebugWindow.Show(this);
    }

    private void OnSnapshotRequested(object? sender, EventArgs e)
    {
        if (_snapshotWindow is not null)
        {
            _snapshotWindow.Activate();
            return;
        }

        CenterTabs.SelectedItem = WorldTab; // Only a view that is showing renders
        UpdateLayout(); // The picture is as large as the view, which has no size before
        _snapshotWindow = new SnapshotWindow(() => Viewport, _viewModel!);
        _snapshotWindow.Closed += (_, _) => _snapshotWindow = null;
        _snapshotWindow.Show(this);
    }

    private void OnBeaconsRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_beaconsWindow is not null)
        {
            _beaconsWindow.Activate();
            return;
        }

        _beaconsWindow = new BeaconsWindow(_viewModel);
        _beaconsWindow.Closed += (_, _) => _beaconsWindow = null;
        _beaconsWindow.Show(this);
    }

    private void OnBulkUploadFilesClick(object? sender, RoutedEventArgs e) => _viewModel?.RequestBulkUpload(folder: false);

    private void OnBulkUploadFolderClick(object? sender, RoutedEventArgs e) => _viewModel?.RequestBulkUpload(folder: true);

    /// <summary>
    /// LLFileUploadBulk / LLFileUploadBulkFolder: pick files (all types, then filtered by extension) or a folder whose
    /// files are collected recursively off the UI thread, then show the confirmation.
    /// </summary>
    private async void OnBulkUploadRequested(object? sender, MainViewModel.BulkUploadRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        try
        {
            IReadOnlyList<string> files;
            string? directory = null;
            if (request.Folder)
            {
                var folders = await StorageProvider.OpenFolderPickerAsync(new global::Avalonia.Platform.Storage.FolderPickerOpenOptions { Title = "Choose a folder to upload", AllowMultiple = false });
                directory = folders.Count == 0 ? null : folders[0].TryGetLocalPath();
                if (directory is null)
                {
                    return;
                }

                var root = directory;
                files = await Task.Run(() => BulkUploadPlanner.CollectFilesRecursive(root));
            }
            else
            {
                var picked = await StorageProvider.OpenFilePickerAsync(new global::Avalonia.Platform.Storage.FilePickerOpenOptions
                {
                    Title = "Choose files to upload",
                    AllowMultiple = true,
                    FileTypeFilter =
                    [
                        new global::Avalonia.Platform.Storage.FilePickerFileType("Images, sounds, animations and materials")
                        {
                            Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.tga", "*.j2c", "*.j2k", "*.jp2", "*.wav", "*.ogg", "*.anim", "*.gltf", "*.glb"],
                        },
                        FilePickerFileTypes.All,
                    ],
                });
                files = picked.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray();
                if (files.Count == 0)
                {
                    return;
                }
            }

            ShowBulkUploadWindow(files, directory);
        }
        catch (Exception exception)
        {
            DiagnosticsHub.Record("upload", "Bulk upload pick failed.", new { error = exception.Message });
        }
    }

    internal BulkUploadWindow? ShowBulkUploadWindow(IReadOnlyList<string> files, string? directory)
    {
        if (_viewModel is null)
        {
            return null;
        }

        _bulkUploadWindow?.Close();
        var viewModel = new BulkUploadViewModel(_viewModel, files, directory);
        var window = new BulkUploadWindow(viewModel);
        _bulkUploadWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_bulkUploadWindow, window))
            {
                _bulkUploadWindow = null;
            }
        };
        window.Show(this);
        return window;
    }

    internal BulkUploadWindow? BulkUploadWindowInstance => _bulkUploadWindow;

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

    private CreateGroupWindow? _createGroupWindow;

    private void OnCreateGroupRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_createGroupWindow is not null)
        {
            _createGroupWindow.Activate();
            return;
        }

        _createGroupWindow = new CreateGroupWindow(_viewModel);
        _createGroupWindow.Closed += (_, _) => _createGroupWindow = null;
        _createGroupWindow.Show(this);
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
        TakeInventoryDrops(window);
        _groupWindows[request.GroupId] = window;
        window.Closed += (_, _) => _groupWindows.Remove(request.GroupId);
        window.Show(this);
    }

    /// <summary>
    /// The viewer's buy flow: read the object's live sale type/price (the observed properties can be
    /// stale), confirm the purchase, then send ObjectBuy through the session and report the balance.
    /// </summary>
    private void OnBuyRequested(object? sender, MainViewModel.BuyRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        EnqueueInteraction(async () =>
        {
            var sale = await _viewModel.GetObjectSaleInfoAsync(request.ObjectId);
            if (sale is not { } info || info.SaleType == ObjectSaleType.NotForSale)
            {
                _viewModel.Announcer.Announce(
                    $"{request.ObjectName} is not for sale.",
                    AnnouncementPriority.Polite);
                return;
            }

            var model = _viewModel;
            var window = new BuyWindow(new BuyWindowRequest(
                request.ObjectName,
                info.SaleType,
                info.SalePrice,
                info.NextOwnerMask,
                model.Balance,
                token => model.FindObjectOwnerNameAsync(request.ObjectId, token),
                token => model.FindBuyContentsAsync(request.ObjectId, token)));
            var confirmed = await window.ShowDialog<bool>(DialogOwner);
            DiagnosticsHub.Record("buy", confirmed ? "Buying was confirmed." : "Buying was cancelled.", new { request.ObjectId, type = info.SaleType.ToString(), price = info.SalePrice });
            if (confirmed)
            {
                await _viewModel.BuyObjectAsync(request.ObjectId, request.ObjectName, info.SaleType, info.SalePrice);
            }
        });
    }

    /// <summary>
    /// The Open click action / context entry: show the object's task inventory in the contents window
    /// (the official "openobject" floater). The view model already applied allowOpen before raising
    /// this; opening again re-targets an existing window instead of stacking a second one.
    /// </summary>
    private void OnObjectContentsRequested(object? sender, MainViewModel.ObjectContentsRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        DiagnosticsHub.Record("object", "Object contents window requested.", new
        {
            objectId = request.ObjectId,
            objectName = request.ObjectName,
        });
        if (_objectContentsWindow is not null)
        {
            _objectContentsWindow.Activate();
            _objectContentsWindow.ShowObject(request.ObjectId, request.ObjectName);
            return;
        }

        _objectContentsWindow = new ObjectContentsWindow(_viewModel, request.ObjectId, request.ObjectName);
        TakeInventoryDrops(_objectContentsWindow);
        _objectContentsWindow.Closed += (_, _) => _objectContentsWindow = null;
        _objectContentsWindow.Show(this);
    }

    private void OnPayRequested(object? sender, MainViewModel.PayRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }
        EnqueueInteraction(async () =>
        {
            var viewModel = _viewModel;
            var window = new PayWindow(new PayWindowRequest(
                request.TargetName,
                viewModel.Balance,
                request.SuggestedAmount,
                viewModel.PayConfirmAbove,
                MessageAllowed: request.IsObject || viewModel.RlvAllowsMessaging(request.TargetId),
                AskOwner: request.IsObject ? token => viewModel.FindObjectOwnerNameAsync(request.TargetId, token) : null,
                AskPrices: request.IsObject ? token => viewModel.GetPayChoicesAsync(request.TargetId, token) : null));
            var result = await window.ShowDialog<PayWindowResult?>(this);
            if (result is not null)
            {
                // The official viewer names the object in the payment
                await viewModel.PayAsync(request, result.Amount, request.IsObject ? request.TargetName : result.Description);
            }
        });
    }

    private readonly List<OfferWindow> _offerToasts = [];

    /// <summary>The open offer toasts, for diagnostics.</summary>
    public IReadOnlyList<OfferWindow> OfferToasts => _offerToasts;

    /// <summary>
    /// Shows an offer as a non-modal toast (LLToastNotifyPanel). Closing it unanswered stores the offer in the
    /// notification well's System list (LLScreenChannel::storeToast) instead of declining it.
    /// </summary>
    public OfferWindow? ShowOfferToast(PendingOffer offer, bool storeWhenClosed = true)
    {
        if (_viewModel is { IsDoNotDisturb: true } busyModel)
        {
            // LLAgent::setDoNotDisturb mutes the toast channels; LLDoNotDisturbNotificationStorage keeps the offer and
            // shows it again when Do Not Disturb ends. Meanwhile it waits in the notification well. Offers that already
            // have a well row of their own (group invitations) are not held: the row answers them.
            if (storeWhenClosed)
            {
                _heldOfferToasts.Add((offer, busyModel.Notifications.AddPendingOffer(offer)));
            }

            return null;
        }

        var window = new OfferWindow(offer);
        window.ClosedUnanswered += (_, pending) =>
        {
            if (storeWhenClosed && _viewModel is { } model)
            {
                model.Notifications.AddPendingOffer(pending);
                model.Announcer.Announce($"{pending.Heading}: kept in Notifications.", AnnouncementPriority.Polite);
            }
        };
        window.Closed += (_, _) => _offerToasts.Remove(window);
        _offerToasts.Add(window);
        window.Show(this);
        return window;
    }

    private readonly List<(PendingOffer Offer, NotificationHistoryEntry? Stored)> _heldOfferToasts = [];

    /// <summary>Offer toasts held back while Do Not Disturb is on.</summary>
    public int HeldOfferToastCount => _heldOfferToasts.Count;

    /// <summary>Held offer toasts still unanswered come back when Do Not Disturb ends (updateNotifications).</summary>
    private void OnDoNotDisturbEnded(object? sender, EventArgs e)
    {
        if (_heldOfferToasts.Count == 0 || _viewModel is not { } model)
        {
            return;
        }

        var held = _heldOfferToasts.ToArray();
        _heldOfferToasts.Clear();
        foreach (var (offer, stored) in held)
        {
            if (offer.IsAnswered)
            {
                continue;
            }

            if (stored is not null)
            {
                // Remove the row without declining: the toast takes over until it is answered or closed again.
                model.Notifications.System.Remove(stored);
            }

            ShowOfferToast(offer);
        }
    }

    private void ReportOfferError(Exception exception)
    {
        _viewModel?.Announcer.Announce($"The offer could not be answered: {exception.Message}", AnnouncementPriority.Assertive);
    }

    // LLEventNotifier::update's EventNotification
    private void OnEventReminderDue(object? sender, EventReminder reminder)
    {
        if (_viewModel is not { } model)
        {
            return;
        }

        var hasBegun = reminder.Starts <= TrueTime.UtcNow;
        var pending = new PendingOffer(
            "EventNotification",
            "Event reminder",
            hasBegun ? $"{reminder.Name} has begun" : $"{reminder.Name} starts soon",
            $"{(hasBegun ? "It began" : "It starts")} at {reminder.Starts.LocalDateTime:t} your time.",
            $"{reminder.Date} Second Life time",
            choice => choice == OfferChoice.Accept ? model.TeleportToEventAsync(reminder.EventId) : Task.CompletedTask)
        {
            AcceptLabel = "Teleport",
            DeclineLabel = "Dismiss",
            OnError = exception => model.Announcer.Announce($"The teleport to the event failed: {ErrorText.Describe(exception)}", AnnouncementPriority.Assertive),
        };
        ShowOfferToast(pending);
    }

    private void OnFriendshipOfferReceived(object? sender, FriendshipOfferEvent offer)
    {
        if (_viewModel is not { } model)
        {
            return;
        }

        var pending = new PendingOffer(
            "OfferFriendship",
            "Friendship offer",
            $"{offer.SenderName} wants to be your friend",
            string.IsNullOrWhiteSpace(offer.Text) ? "No message was included." : offer.Text,
            offer.IsOffline ? "This offer was delivered offline." : string.Empty,
            async choice =>
            {
                await model.RespondToFriendshipOfferAsync(offer, accept: choice == OfferChoice.Accept);
                if (choice == OfferChoice.Block)
                {
                    await model.BlockResidentAsync(offer.SenderId, offer.SenderName, confirm: false);
                }
            })
        {
            ShowBlock = true,
            OnError = ReportOfferError,
        };
        Dispatcher.UIThread.Post(() => ShowOfferToast(pending));
    }

    private void OnGroupInvitationReceived(object? sender, GroupInvitationEvent invitation)
    {
        if (_viewModel is null)
        {
            return;
        }

        var model = _viewModel;
        var payable = invitation.Fee > 0;
        var message = (string.IsNullOrWhiteSpace(invitation.Text) ? "You are invited to join a group." : invitation.Text)
            + (payable
                ? $"\n\nJoining costs L${invitation.Fee}. Paid group invitations cannot be accepted by this viewer; decline and join through the official viewer if you want to pay."
                : "\n\nJoining is free.");
        var pending = new PendingOffer(
            "JoinGroup",
            "Group invitation",
            $"{invitation.SenderName} invites you to a group",
            message,
            string.Empty,
            choice => model.RespondToGroupInvitationAsync(invitation, choice == OfferChoice.Accept))
        {
            ShowAccept = !payable,
            AcceptLabel = "Join group",
            OnError = ReportOfferError,
        };
        Dispatcher.UIThread.Post(() =>
        {
            // Answered from the notification well already.
            if (model.Notifications.IsInvitationPending(invitation) == false)
            {
                return;
            }

            // The invitation already waits in the Invitations list, so a closed toast stores nothing more; joining or
            // declining there closes the toast.
            var toast = ShowOfferToast(pending, storeWhenClosed: false);
            if (toast is null)
            {
                return;
            }

            void OnInvitationsChanged(object? s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
            {
                if (model.Notifications.IsInvitationPending(invitation) == false)
                {
                    toast.Close();
                }
            }

            model.Notifications.GroupInvitations.CollectionChanged += OnInvitationsChanged;
            toast.Closed += (_, _) => model.Notifications.GroupInvitations.CollectionChanged -= OnInvitationsChanged;
        });
    }

    private void OnInventoryOfferReceived(object? sender, InventoryOfferEvent offer)
    {
        if (_viewModel is null)
        {
            return;
        }

        var model = _viewModel;
        var pending = new PendingOffer(
            "UserGiveItem",
            "Inventory offer",
            $"{offer.SenderName} offers you an item",
            string.IsNullOrWhiteSpace(offer.Text) ? "An inventory item was offered." : offer.Text,
            model.DescribeOffered(offer),
            choice => model.RespondToInventoryOfferAsync(offer, choice is OfferChoice.Accept or OfferChoice.AcceptAndOpen, open: choice == OfferChoice.AcceptAndOpen))
        {
            OpenLabel = MainViewModel.CanOpenOffered(offer.AssetType) ? "Accept and open" : null,
            AcceptLabel = "Accept into inventory",
            OnError = ReportOfferError,
        };
        Dispatcher.UIThread.Post(() => ShowOfferToast(pending));
    }

    private void OnCallingCardOfferReceived(object? sender, CallingCardOfferedEvent offer)
    {
        if (_viewModel is null)
        {
            return;
        }

        var model = _viewModel;
        var name = string.IsNullOrWhiteSpace(offer.SourceName) ? "A resident" : offer.SourceName;
        var pending = new PendingOffer(
            "OfferCallingCard",
            "Calling card",
            $"{name} offers you a calling card",
            "Accepting adds the calling card to your inventory.",
            string.Empty,
            choice => model.RespondToCallingCardAsync(offer, choice == OfferChoice.Accept))
        {
            AcceptLabel = "Accept calling card",
            OnError = ReportOfferError,
        };
        Dispatcher.UIThread.Post(() => ShowOfferToast(pending));
    }

    private void OnConferenceInvitationReceived(object? sender, ConferenceInvitationEvent invitation)
    {
        if (_viewModel is null)
        {
            return;
        }

        var model = _viewModel;
        var pending = new PendingOffer(
            "ConferenceInvite",
            "Conference invitation",
            $"{invitation.SenderName} invites you to a conference",
            string.IsNullOrWhiteSpace(invitation.InitialText) ? "Join the conference chat?" : invitation.InitialText,
            string.Empty,
            choice => choice == OfferChoice.Accept
                ? model.AcceptConferenceInvitationAsync(invitation)
                : model.DeclineConferenceInvitationAsync(invitation))
        {
            AcceptLabel = "Join conference",
            OnError = ReportOfferError,
        };
        Dispatcher.UIThread.Post(() => ShowOfferToast(pending));
    }

    private void OnTeleportOfferReceived(object? sender, TeleportMessageEvent offer)
    {
        if (_viewModel is null)
        {
            return;
        }

        var model = _viewModel;
        PendingOffer pending;
        if (offer.Kind == TeleportMessageKind.Request)
        {
            pending = new PendingOffer(
                "TeleportRequest",
                "Teleport request",
                $"{offer.SenderName} wants to teleport to you",
                string.IsNullOrWhiteSpace(offer.Text) ? "No message was included." : offer.Text,
                string.Empty,
                async choice =>
                {
                    switch (choice)
                    {
                        case OfferChoice.Block:
                            await model.BlockResidentAsync(offer.SenderId, offer.SenderName, confirm: false);
                            break;
                        case OfferChoice.Accept:
                            await model.OfferTeleportToAsync(offer.SenderId, offer.SenderName, "Here is the teleport you requested.");
                            break;
                        default:
                            model.AddSystemNotice($"Teleport request from {offer.SenderName} declined.", ChatMessageKind.System);
                            break;
                    }
                })
            {
                AcceptLabel = "Send teleport offer",
                ShowBlock = true,
                OnError = ReportOfferError,
            };
        }
        else
        {
            var destination = offer.RegionPosition is { } position
                ? $"Destination: {position.X:0}, {position.Y:0}, {position.Z:0}."
                : string.Empty;
            pending = new PendingOffer(
                "TeleportOffered",
                "Teleport offer",
                $"{offer.SenderName} offers you a teleport",
                string.IsNullOrWhiteSpace(offer.Text) ? destination : $"{offer.Text}\n\n{destination}",
                offer.RequiresMaturityIncrease ? "This destination requires raising your maturity preference." : string.Empty,
                async choice =>
                {
                    if (choice == OfferChoice.Accept)
                    {
                        await model.AcceptTeleportOfferAsync(offer);
                        return;
                    }

                    await model.DeclineTeleportOfferAsync(offer);
                    if (choice == OfferChoice.Block)
                    {
                        await model.BlockResidentAsync(offer.SenderId, offer.SenderName, confirm: false);
                    }
                })
            {
                AcceptLabel = "Teleport now",
                ShowBlock = true,
                OnError = ReportOfferError,
            };
        }

        Dispatcher.UIThread.Post(() => ShowOfferToast(pending));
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

    /// <summary>
    /// Another account signed in. What is open belongs to the one before, and a button such as Save description in its
    /// profile would act for the new one. An editor with unsaved text asks first.
    /// </summary>
    private void OnAccountChanged(object? sender, EventArgs e)
    {
        if (Application.Current?.ApplicationLifetime is not global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
        {
            return;
        }

        foreach (var window in desktop.Windows.Where(window => window != this && window is not PreferencesWindow).ToArray())
        {
            window.Close();
        }
    }

    private void OnRetryGraphicsClick(object? sender, RoutedEventArgs e) => WorldViewport.RetryGraphics();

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
        EnqueueInteraction(() => OpenRequestedPageAsync(
            request.Url,
            "Open a web page for an object?",
            $"The object \"{Plain(request.ObjectName)}\" wants to open this page.",
            request.Message));
    }

    private void OnUrlFloaterReceived(object? sender, UrlFloaterRequestedEvent request)
    {
        EnqueueInteraction(() => OpenRequestedPageAsync(
            request.Url,
            "Open a web page for the region?",
            "The region you are in wants to open this page.",
            string.Empty));
    }

    private void OnMediaOpenClicked(object? sender, RoutedEventArgs e)
    {
        if (_viewModel?.FocusedMedia is { HasUrl: true } media)
        {
            DiagnosticsHub.Record("prim-media", "Media URL opened in the browser.", new { media.ObjectId, media.Face, media.Url });
            RunInBackground(() => OpenClickedPageAsync(media.Url, "This is the page of the media on an object."));
        }
    }

    private async void OnMediaCopyClicked(object? sender, RoutedEventArgs e)
    {
        if (_viewModel?.FocusedMedia is { HasUrl: true } media && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(media.Url);
            _viewModel.Announcer.Announce("Media address copied.", AnnouncementPriority.Polite);
        }
    }

    private void OnMediaCloseClicked(object? sender, RoutedEventArgs e)
    {
        _viewModel?.ClearMediaFocus();
        WorldViewport.Focus();
    }

}
