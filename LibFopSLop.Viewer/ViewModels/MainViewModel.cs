using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Numerics;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    public enum SessionState
    {
        Disconnected,
        Connecting,
        Connected,
        Disconnecting,
    }

    /// <summary>Owns the session, the conversation list, and the main window's state.</summary>
    public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
    {
        private readonly ViewerSettings _settings;
        private readonly SlSessionService _session = new();
        private readonly DispatcherTimer _worldTimer;

        /// <summary>
        /// Audio listener, source gains, footsteps and channel ranking at 20 Hz: the official engine updates every frame
        /// (<c>LLAudioEngine::idle</c>), and the 1 s world tick queued footfalls for up to a second and let pan lag.
        /// </summary>
        private readonly DispatcherTimer _audioTimer;
        private readonly DispatcherTimer _lodScanTimer;
        private readonly DispatcherTimer _avatarAnimationTimer;
        private DispatcherTimer? _fixtureEditTimer;

        /// <summary>
        /// True while the offline world fixture drives the scene. The fixture has no login, so the
        /// avatar animation tick would otherwise skip posing entirely; enabling it lets agents test
        /// poses, look-at and animation code without connecting.
        /// </summary>
        private bool _renderFixtureActive;
        private readonly ConversationViewModel _nearbyConversation;

        private CancellationTokenSource? _connectCancellation;
        private CancellationTokenSource _sessionLifetime = new();
        private SessionState _state = SessionState.Disconnected;
        private long _lastWorldTickMilliseconds;
        private long _worldUpdateMilliseconds;
        private long _worldLodMilliseconds;
        private long _worldMeshLodMilliseconds;
        private long _worldTextureDemandMilliseconds;
        private long _worldTerrainTextureMilliseconds;
        private long _worldMissingTextureMilliseconds;
        private long _worldWornRetryMilliseconds;
        private long _lastAnimationTickMilliseconds;
        private long _animationTickTotalTicks;
        private long _lastAnimationTickAllocatedBytes;
        private long _lastWorldTickAllocatedBytes;
        private long _lastLodScanAllocatedBytes;
        private long _lastRadarTickAllocatedBytes;
        private long _lastInactivePoseTimestamp;
        private long _worldTickCount;
        private long _animationTickCount;
        private long _lastClientEventMilliseconds;
        private long _clientEventMilliseconds;
        private long _clientEventCount;
        // Per-object-update cost attribution (decode / scene apply / asset queue), accumulated for
        // /status timers since the last resetPerformance. Microseconds keep sub-millisecond updates
        // measurable; averages are computed on read.
        private long _objectUpdateCount;
        private long _objectDecodeMicroseconds;
        private long _objectDecodeAllocatedBytes;
        private long _objectApplyMicroseconds;
        private long _objectApplyAllocatedBytes;
        private long _objectAssetQueueMicroseconds;
        private long _objectAssetQueueAllocatedBytes;
        // The single most expensive asset-queue update in the window, with object attribution, so a
        // burst hidden by the average can be identified (avatar baked-texture fetches vs prim faces).
        private long _objectAssetQueueMaxAllocatedBytes;
        private long _objectAssetQueueMaxMicroseconds;
        private Guid _objectAssetQueueMaxObjectId;
        private uint _objectAssetQueueMaxLocalId;
        private string _objectAssetQueueMaxShape = string.Empty;
        private int _objectAssetQueueMaxFaces;
        private bool _isWorldSettling;
        private bool _nextRegionEntryIsTeleport;
        private string _worldSettlingText = "Loading region…";
        private long _worldSettlingStartedTimestamp;
        private long _worldSettlingStableTimestamp;
        private int _worldSettlingObjectCount = -1;
        private int _worldSettlingKnownObjects;
        private long _worldSettlingStaticRevision;
        private DispatcherTimer? _worldSettlingTimer;
        private bool _keepChatOpenAfterDisconnect;
        private Protocol.Wire.SimParcelProperties? _currentParcel;
        private static readonly bool s_testDisconnectEnabled =
            ViewerTestHooks.Enabled == true
            && string.Equals(Environment.GetEnvironmentVariable("LIBFOPSLOP_VIEWER_TEST_DISCONNECT"), "1", StringComparison.Ordinal);
        private ConversationViewModel? _selectedConversation;
        private string _inputText = string.Empty;
        private string _selfName = "Not signed in";
        private string _selfLegacyName = string.Empty;
        private string _selfDisplayName = string.Empty;
        private string _selfUsername = string.Empty;
        private string _regionName = "No region";
        private string _positionText = string.Empty;
        private string _parcelName = "No parcel";
        private string _parcelSummary = string.Empty;
        private string _connectionStatus = "Disconnected";
        /// <summary>The status before the first sign-in.</summary>
        public const string ReadyText = "Ready to sign in.";

        private string _statusDetail = ReadyText;
        private int? _balance;
        private bool _isWindowActive = true;
        private bool _isTranscriptFindVisible;
        private volatile bool _disposed;
        private LastLocation? _lastLocation;
        private DateTimeOffset _lastParcelRefresh = DateTimeOffset.MinValue;
        private DateTimeOffset _parcelRetryNotBefore = DateTimeOffset.MinValue;
        private bool _parcelRefreshInFlight;
        private Guid _selfId = Guid.Empty;

        public MainViewModel(ViewerSettings settings, AnnouncementService announcer)
        {
            _settings = settings;
            _chatLinkNames = new ChatLinkNameSource(this);
            WatchTrash();
            _liteModeApplied = settings.WorldLiteMode;
            _ultraLiteApplied = settings.WorldLiteMode && settings.WorldUltraLite;
            _lipSyncEnabled = settings.LipSyncEnabled;
            WorldMeshBuilder.RenderVolumeLodFactor = (float)settings.WorldVolumeLodBias;
            _worldGeometryAssets.FinerMeshBytes = () => WorldUltraLite ? s_ultraLiteFinerMeshBytes : 0;
            RenderCamera.Preset = (WorldCameraPreset)Math.Clamp(settings.CameraPreset, 0, 2);
            ApplySavedCameraView();
            ApplyViewingPreferences();
            ApplyGridTimes();
            ApplySoundOutput();
            Announcer = announcer;
            Login = new LoginViewModel(settings)
            {
                ForgetAccountRequested = ForgetAccount,
                ConnectRequested = HandleConnectAsync,
                CancelRequested = CancelConnect,
                WorldChosen = (hudOnly, lite, ultraLite) =>
                {
                    WorldHudOnly = hudOnly;
                    WorldLiteMode = lite;
                    WorldUltraLite = ultraLite;
                },
            };

            _nearbyConversation = new ConversationViewModel(ConversationKind.Nearby, Guid.Empty, "Nearby")
            {
                IsSelected = true,
                ShownSenders = (ShownSenders)Math.Clamp(_settings.NearbyChatShows, 0, 2),
            };
            Conversations = new ObservableCollection<ConversationViewModel> { _nearbyConversation };
            _nearbyConversation.PropertyChanged += OnConversationPropertyChanged;
            Conversations.CollectionChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(HasUnreadConversations));
                OnPropertyChanged(nameof(UnreadForTaskbar));
            };
            _selectedConversation = _nearbyConversation;

            SendCommand = new AsyncRelayCommand(SendCurrentAsync, () => CanSend, ReportError);
            DisconnectCommand = new AsyncRelayCommand(DisconnectAsync, () => State == SessionState.Connected, ReportError);
            NextChatCommand = new RelayCommand(() => StepChat(1));
            PreviousChatCommand = new RelayCommand(() => StepChat(-1));
            NextUnreadCommand = new RelayCommand(SelectNextUnread, () => Conversations.Any(conversation => conversation.HasUnread));
            MarkAllReadCommand = new RelayCommand(MarkAllRead, () => HasUnreadConversations);
            FocusComposerCommand = new RelayCommand(() => FocusComposerRequested?.Invoke(this, EventArgs.Empty), () => State == SessionState.Connected);
            ShowTranscriptFindCommand = new RelayCommand(ShowTranscriptFind);
            ShowShortcutsCommand = new RelayCommand(() => ShortcutsRequested?.Invoke(this, EventArgs.Empty));
            ShowPreferencesCommand = new RelayCommand(() => PreferencesRequested?.Invoke(this, EventArgs.Empty));
            ShowAboutCommand = new RelayCommand(() => AboutRequested?.Invoke(this, EventArgs.Empty));
            CopyTranscriptCommand = new RelayCommand(CopySelectedTranscript);
            ReopenChatCommand = new RelayCommand(ReopenClosedChat, () => State == SessionState.Connected && _closedChats.Count > 0);
            CloseConversationCommand = new RelayCommand(CloseSelectedConversation, () => SelectedConversation is { Kind: not ConversationKind.Nearby });
            ShowInventoryCommand = new RelayCommand(() => InventoryRequested?.Invoke(this, EventArgs.Empty), () => State == SessionState.Connected);
            ShowMapCommand = new RelayCommand(() => MapRequested?.Invoke(this, EventArgs.Empty), () => State == SessionState.Connected);
            ShowObjectsCommand = new RelayCommand(() => ObjectsRequested?.Invoke(this, EventArgs.Empty), () => State == SessionState.Connected);
            ShowAttachmentsCommand = new RelayCommand(() => AttachmentsRequested?.Invoke(this, EventArgs.Empty), () => State == SessionState.Connected);
            ShowSelfProfileCommand = new RelayCommand(() => RequestResidentProfile(SelfId, SelfLegacyName), () => State == SessionState.Connected);
            ShowSearchCommand = new RelayCommand(() => SearchRequested?.Invoke(this, EventArgs.Empty), () => State == SessionState.Connected);
            ShowUploadCommand = new RelayCommand(() => UploadRequested?.Invoke(this, EventArgs.Empty), () => State == SessionState.Connected);
            AddFriendCommand = new RelayCommand(() => AddFriendRequested?.Invoke(this, EventArgs.Empty), () => State == SessionState.Connected);
            ClearNearbyFilterCommand = new RelayCommand(() => NearbyFilter = string.Empty);
            ShowMutesCommand = new RelayCommand(() => MutesRequested?.Invoke(this, EventArgs.Empty), () => State == SessionState.Connected);
            ShowConversationLogCommand = new RelayCommand(RequestConversationLog);
            ShowTeleportHistoryCommand = new RelayCommand(RequestTeleportHistory);
            TeleportBackCommand = new AsyncRelayCommand(TeleportBackAsync, () => CanTeleportBack, ReportError);
            CreateLandmarkCommand = new RelayCommand(() => _ = CreateLandmarkHereAsync());
            ShowBumpsCommand = new RelayCommand(RequestBumps);
            ShowScriptInfoCommand = new RelayCommand(RequestScriptInfo);
            ShowAvatarRenderSettingsCommand = new RelayCommand(RequestAvatarRenderSettings);
            ShowPersonalLightingCommand = new RelayCommand(RequestPersonalLighting);
            ShowLagMeterCommand = new RelayCommand(RequestLagMeter);
            ShowStatisticsCommand = new RelayCommand(RequestStatistics);
            ShowExperiencesCommand = new RelayCommand(RequestExperiences);
            ShowMyEnvironmentsCommand = new RelayCommand(RequestMyEnvironments);
            ShowPerformanceCommand = new RelayCommand(() => PerformanceRequested?.Invoke(this, EventArgs.Empty));
            ShowAutoReplaceCommand = new RelayCommand(RequestAutoReplace);
            ShowBeaconsCommand = new RelayCommand(() => BeaconsRequested?.Invoke(this, EventArgs.Empty), () => State == SessionState.Connected);
            SnapshotToDiskCommand = new RelayCommand(() => SnapshotToDiskRequested?.Invoke(this, EventArgs.Empty), () => State == SessionState.Connected);
            ShowSnapshotCommand = new RelayCommand(() => SnapshotRequested?.Invoke(this, EventArgs.Empty), () => State == SessionState.Connected);
            ExitCommand = new RelayCommand(() => ExitRequested?.Invoke(this, EventArgs.Empty));
            SimulateDisconnectCommand = new RelayCommand(SimulateDisconnect, () => s_testDisconnectEnabled && IsConnected);

            _session.ClientEventReceived += OnClientEvent;
            _session.SubscriptionFaulted += OnSubscriptionFaulted;
            // Demand upgrades re-decode a distant texture at a higher resolution; publish the replacement
            // so the viewport's next texture sweep uploads it.
            _worldTextureAssets.TextureUpgraded += OnTextureUpgraded;
            RenderScene.LinkSorter = (rootId, children) => Client?.Objects.SortByLink(rootId, children) ?? children;
            RenderScene.TexturePayloadReleased += _worldTextureAssets.NotePayloadReleased;

            // Avalonia 12's DispatcherTimer defaults to Background, below Input and Render. A
            // streaming region posts thousands of events, so these timers must outrank that work
            // or avatar animation, LOD refresh and texture retry sweeps stop entirely.
            _audioTimer = new DispatcherTimer(DispatcherPriority.Default) { Interval = s_audioPace };
            _audioTimer.Tick += (_, _) =>
            {
                var audioStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                UpdateAudio();
                var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(audioStarted).Ticks;
                Interlocked.Exchange(ref _audioUpdateTicks, elapsed);
                if (elapsed > Interlocked.Read(ref _audioUpdateMaxTicks))
                {
                    Interlocked.Exchange(ref _audioUpdateMaxTicks, elapsed);
                }
            };
            FriendFilter = new RosterFilter<FriendViewModel>(Friends, static friend => $"{friend.FormattedName} {friend.Name}", static apply => Dispatcher.UIThread.Post(apply));
            LoadPeopleLists();
            GroupFilter = new RosterFilter<GroupViewModel>(Groups, static group => group.Name, static apply => Dispatcher.UIThread.Post(apply));
            _worldTimer = new DispatcherTimer(DispatcherPriority.Default) { Interval = TimeSpan.FromSeconds(1) };
            _worldTimer.Tick += (_, _) =>
            {
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                var allocatedStart = GC.GetAllocatedBytesForCurrentThread();
                try
                {
                    var stepStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                    UpdateWorldState();
                    // The Beacons window categories rescan the observed set once per tick; this is
                    // a no-op unless the window has a category enabled.
                    RefreshCategoryBeacons();
                    Interlocked.Exchange(ref _worldUpdateMilliseconds, (long)System.Diagnostics.Stopwatch.GetElapsedTime(stepStarted).TotalMilliseconds);
                    // Only schedules the sliced scan; the scan itself records worldLodMs when a
                    // complete pass finishes on the 100 ms timer.
                    TickWorldRest();
                    RefreshRenderObjectLods();
                    // Jelly-doll set: no-op while the complexity limit is 0 or the scene is unchanged.
                    RefreshJellyAvatars();
                    // Develop avatar draw info: no-op while the toggle is off.
                    RefreshAvatarDrawInfo();
                    TickTeleportHistory();
                    TickEventReminders();
                    TickTimers();
                    TickGroupTags();
                    TickPlaceSettings();
                    TickFloods();
                    TickClock();
                    TickQuietHours();
                    TickDrafts();
                    TickPowerSource();
                    TickDataLimit();
                    TickSaveData();
                    TickTimedBlocks();
                    TickLastSeen();
                    TickRegionWatch();
                    TickRestartEscape();
                    UpdateTracking();
                    TickAvatarRenderInfo();
                    RefreshHoverHeightAvailability();
                    if (_session.Client is { } worldClient)
                    {
                        RefreshEnvironmentLighting();
                        stepStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                        RefreshTerrainTextures(worldClient);
                        Interlocked.Exchange(ref _worldTerrainTextureMilliseconds, (long)System.Diagnostics.Stopwatch.GetElapsedTime(stepStarted).TotalMilliseconds);
                        stepStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                        if (IsWorldResting == false)
                        {
                            RefreshMissingTextures(worldClient);
                        }

                        Interlocked.Exchange(ref _worldMissingTextureMilliseconds, (long)System.Diagnostics.Stopwatch.GetElapsedTime(stepStarted).TotalMilliseconds);
                        stepStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                        if (IsWorldResting == false)
                        {
                            RetryMissingWornGeometry(worldClient);
                            RetryLostAssets(worldClient);
                            QueueDeferredHudAssets(worldClient);
                        }

                        Interlocked.Exchange(ref _worldWornRetryMilliseconds, (long)System.Diagnostics.Stopwatch.GetElapsedTime(stepStarted).TotalMilliseconds);
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref _lastWorldTickAllocatedBytes, GC.GetAllocatedBytesForCurrentThread() - allocatedStart);
                    Interlocked.Exchange(ref _lastWorldTickMilliseconds, (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                    Interlocked.Increment(ref _worldTickCount);
                }
            };

            // The projected-LOD/texture-demand scan is sliced across this timer; each 100 ms tick
            // spends at most ~4 ms so a busy region's 30–45 ms pass never lands as one world-tick
            // hitch while a complete pass still finishes about once a second.
            _lodScanTimer = new DispatcherTimer(DispatcherPriority.Default) { Interval = s_lodScanPace };
            _lodScanTimer.Tick += (_, _) =>
            {
                var allocatedStart = GC.GetAllocatedBytesForCurrentThread();
                RefreshDressedAvatars();
                AdvanceWorldWake();
                AdvanceRenderObjectLodScan();
                Interlocked.Exchange(ref _lastLodScanAllocatedBytes, GC.GetAllocatedBytesForCurrentThread() - allocatedStart);
            };

            // Body posing runs independently; camera tracking is sampled on presentation frames.
            // The UI timer is only a lightweight pump: it gates visibility/pause, captures the
            // avatar forest and signals a dedicated worker thread. The heavy per-avatar posing
            // runs off the UI thread so it no longer competes with frame scheduling or input.
            _avatarAnimationTimer = new DispatcherTimer(DispatcherPriority.Default) { Interval = s_animationPace };
            _avatarAnimationTimer.Tick += (_, _) => PumpAvatarAnimationTick();

            // Region environment transitions run only while a blend is active; the official viewer
            // republishes the blended sky/water uniforms every frame for the transition span
            // (LLEnvironment::update), so 15 Hz keeps the 5 s border fade visually smooth.
            _environmentTransitionTimer = new DispatcherTimer(DispatcherPriority.Default) { Interval = TimeSpan.FromMilliseconds(66) };
            _environmentTransitionTimer.Tick += (_, _) => RefreshEnvironmentLighting();

            _radarTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(2) };
            _radarTimer.Tick += (_, _) =>
            {
                var allocatedStart = GC.GetAllocatedBytesForCurrentThread();
                RefreshRadar();
                Interlocked.Exchange(ref _lastRadarTickAllocatedBytes, GC.GetAllocatedBytesForCurrentThread() - allocatedStart);
            };
            InitializeGroupRosterSync();

            InitializeMovementCommands();
            InitializeLocalMap();
            StartAvatarAnimationWorker();
            InitializeRenderFixtureIfRequested();
            ApplyTextureDecodeBudget();
        }

        public AnnouncementService Announcer { get; }

        public TextureImageService Textures { get; } = new();

        public InventoryCacheService InventoryCache { get; } = new(ViewerPaths.RootDirectory);

        public ItemTextCache ItemTexts { get; } = new();

        public SecondLifeClient? Client => _session.Client;

        /// <summary>An item's or folder's thumbnail was set or removed (object id, is folder, new thumbnail or null).</summary>
        public event Action<Guid, bool, Guid?>? InventoryThumbnailChanged;

        internal void RaiseInventoryThumbnailChanged(Guid objectId, bool isFolder, Guid? thumbnailId) =>
            InventoryThumbnailChanged?.Invoke(objectId, isFolder, thumbnailId);

        public CancellationToken SessionToken => _sessionLifetime.Token;

        public Guid SelfId => _selfId;
        public string SelfLegacyName => _selfLegacyName;

        internal object TimerDiagnostics => new
        {
            worldTickMs = Interlocked.Read(ref _lastWorldTickMilliseconds),
            worldUpdateMs = Interlocked.Read(ref _worldUpdateMilliseconds),
            worldLodMs = Interlocked.Read(ref _worldLodMilliseconds),
            worldMeshLodMs = Interlocked.Read(ref _worldMeshLodMilliseconds),
            worldTextureDemandMs = Interlocked.Read(ref _worldTextureDemandMilliseconds),
            worldTerrainTextureMs = Interlocked.Read(ref _worldTerrainTextureMilliseconds),
            worldMissingTextureMs = Interlocked.Read(ref _worldMissingTextureMilliseconds),
            worldWornRetryMs = Interlocked.Read(ref _worldWornRetryMilliseconds),
            animationTickMs = Interlocked.Read(ref _lastAnimationTickMilliseconds),
            // Cumulative animation tick time; difference two readings (with animationTicks) for an average.
            animationTickTotalMs = Math.Round(Interlocked.Read(ref _animationTickTotalTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency, 1),
            animationTickAllocatedBytes = Interlocked.Read(ref _lastAnimationTickAllocatedBytes),
            animationPumpMs = Interlocked.Read(ref _animationPumpMilliseconds),
            animationPumpAllocatedBytes = Interlocked.Read(ref _animationPumpAllocatedBytes),
            animationDroppedTicks = Interlocked.Read(ref _animationDroppedTicks),
            animationStatesDeferred = Interlocked.Read(ref _animationStatesDeferred),
            worldTickAllocatedBytes = Interlocked.Read(ref _lastWorldTickAllocatedBytes),
            lodScanAllocatedBytes = Interlocked.Read(ref _lastLodScanAllocatedBytes),
            radarTickAllocatedBytes = Interlocked.Read(ref _lastRadarTickAllocatedBytes),
            animationPrepMs = Interlocked.Read(ref _animationPrepMilliseconds),
            animationAvatarMs = Interlocked.Read(ref _animationAvatarMilliseconds),
            animationJellySkipped = Volatile.Read(ref _animationJellySkipped),
            animationCardSkipped = Volatile.Read(ref _animationCardSkipped),
            animationLiteMorphSkips = Volatile.Read(ref _animationLiteMorphSkips),
            animationPublishMs = Interlocked.Read(ref _animationPublishMilliseconds),
            // Cumulative since start: difference two readings for each stage's share and the avatars posed a tick.
            animationStageTotalMs = new
            {
                prep = Math.Round(Interlocked.Read(ref _animationPrepTicksTotal) * 1000.0 / System.Diagnostics.Stopwatch.Frequency, 1),
                avatars = Math.Round(Interlocked.Read(ref _animationAvatarTicksTotal) * 1000.0 / System.Diagnostics.Stopwatch.Frequency, 1),
                publish = Math.Round(Interlocked.Read(ref _animationPublishTicksTotal) * 1000.0 / System.Diagnostics.Stopwatch.Frequency, 1),
            },
            animationPosedAvatars = Interlocked.Read(ref _animationPosedAvatarsTotal),
            animationAttachmentChildRefreshes = Interlocked.Read(ref _attachmentFrameChildRefreshes),
            animationAttachmentFramesCopied = Interlocked.Read(ref _attachmentFramesCopied),
            animationWornListChanges = Interlocked.Read(ref _avatarForestCapture),
            animationPrepAllocatedBytes = Interlocked.Read(ref _animationPrepAllocatedBytes),
            animationAvatarAllocatedBytes = Interlocked.Read(ref _animationAvatarAllocatedBytes),
            animationPublishAllocatedBytes = Interlocked.Read(ref _animationPublishAllocatedBytes),
            animationSamplesAllocatedBytes = Interlocked.Read(ref _animationSamplesAllocatedBytes),
            animationPoseAllocatedBytes = Interlocked.Read(ref _animationPoseAllocatedBytes),
            animationAttachmentAllocatedBytes = Interlocked.Read(ref _animationAttachmentAllocatedBytes),
            animationPhysicsAllocatedBytes = Interlocked.Read(ref _animationPhysicsAllocatedBytes),
            animationAnimeshAllocatedBytes = Interlocked.Read(ref _animationAnimeshAllocatedBytes),
            worldTicks = Interlocked.Read(ref _worldTickCount),
            animationTicks = Interlocked.Read(ref _animationTickCount),
            lastEventMs = Interlocked.Read(ref _lastClientEventMilliseconds),
            eventMs = Interlocked.Read(ref _clientEventMilliseconds),
            eventCount = Interlocked.Read(ref _clientEventCount),
            isWorldSettling = IsWorldSettling,
            worldViewVisible = IsWorldViewVisible,
            worldRest = WorldRestDiagnostics,
            windowActive = IsViewerWindowActive,
            avatarAnimationPaused = PauseAvatarAnimation,
            objectUpdates = Interlocked.Read(ref _objectUpdateCount),
            objectDecodeMs = AverageObjectUpdateMetric(_objectDecodeMicroseconds, 1000.0),
            objectDecodeAllocatedBytes = AverageObjectUpdateMetric(_objectDecodeAllocatedBytes, 1.0),
            objectApplyMs = AverageObjectUpdateMetric(_objectApplyMicroseconds, 1000.0),
            objectApplyAllocatedBytes = AverageObjectUpdateMetric(_objectApplyAllocatedBytes, 1.0),
            objectAssetQueueMs = AverageObjectUpdateMetric(_objectAssetQueueMicroseconds, 1000.0),
            objectAssetQueueAllocatedBytes = AverageObjectUpdateMetric(_objectAssetQueueAllocatedBytes, 1.0),
            objectAssetQueueMaxMs = Math.Round(Interlocked.Read(ref _objectAssetQueueMaxMicroseconds) / 1000.0, 4),
            objectAssetQueueMaxAllocatedBytes = Interlocked.Read(ref _objectAssetQueueMaxAllocatedBytes),
            objectAssetQueueMaxObjectId = _objectAssetQueueMaxObjectId == Guid.Empty ? (Guid?)null : _objectAssetQueueMaxObjectId,
            objectAssetQueueMaxLocalId = _objectAssetQueueMaxLocalId,
            objectAssetQueueMaxShape = _objectAssetQueueMaxShape,
            objectAssetQueueMaxFaces = _objectAssetQueueMaxFaces,
        };

        /// <summary>
        /// Clears the object-update attribution window. Called by the diagnostics resetPerformance action
        /// so a login flood or teleport can be measured from a fresh baseline.
        /// </summary>
        public void ResetObjectUpdateMetrics()
        {
            Interlocked.Exchange(ref _objectUpdateCount, 0);
            Interlocked.Exchange(ref _objectDecodeMicroseconds, 0);
            Interlocked.Exchange(ref _objectDecodeAllocatedBytes, 0);
            Interlocked.Exchange(ref _objectApplyMicroseconds, 0);
            Interlocked.Exchange(ref _objectApplyAllocatedBytes, 0);
            Interlocked.Exchange(ref _objectAssetQueueMicroseconds, 0);
            Interlocked.Exchange(ref _objectAssetQueueAllocatedBytes, 0);
            Interlocked.Exchange(ref _objectAssetQueueMaxAllocatedBytes, 0);
            Interlocked.Exchange(ref _objectAssetQueueMaxMicroseconds, 0);
            _objectAssetQueueMaxObjectId = Guid.Empty;
            _objectAssetQueueMaxLocalId = 0;
            _objectAssetQueueMaxShape = string.Empty;
            _objectAssetQueueMaxFaces = 0;
        }

        private double AverageObjectUpdateMetric(long total, double divisor)
        {
            var count = Interlocked.Read(ref _objectUpdateCount);
            return count > 0 ? Math.Round(Interlocked.Read(ref total) / (double)count / divisor, 4) : 0;
        }

        public LoginViewModel Login { get; }

        public ObservableCollection<ConversationViewModel> Conversations { get; }

        public ViewerSettings Settings => _settings;

        public AsyncRelayCommand SendCommand { get; }
        public AsyncRelayCommand DisconnectCommand { get; }
        public RelayCommand SimulateDisconnectCommand { get; }
        public RelayCommand NextUnreadCommand { get; }

        /// <summary>Goes through the chats in the order of the list, from the last to the first again (LLTabContainer::selectNextTab).</summary>
        public RelayCommand NextChatCommand { get; }

        public RelayCommand PreviousChatCommand { get; }
        public RelayCommand MarkAllReadCommand { get; }
        public RelayCommand FocusComposerCommand { get; }
        public RelayCommand ShowTranscriptFindCommand { get; }
        public RelayCommand ShowShortcutsCommand { get; }
        public RelayCommand ShowPreferencesCommand { get; }
        public RelayCommand ShowAboutCommand { get; }
        public RelayCommand CopyTranscriptCommand { get; }
        public RelayCommand CloseConversationCommand { get; }

        /// <summary>Opens the chat closed last again, with its lines.</summary>
        public RelayCommand ReopenChatCommand { get; }
        public RelayCommand ShowInventoryCommand { get; }
        public RelayCommand ShowMapCommand { get; }
        public RelayCommand ShowObjectsCommand { get; }
        public RelayCommand ShowAttachmentsCommand { get; }
        public RelayCommand ShowSelfProfileCommand { get; }
        public RelayCommand ShowSearchCommand { get; }
        public RelayCommand ShowUploadCommand { get; }
        public RelayCommand AddFriendCommand { get; }
        public RelayCommand ShowMutesCommand { get; }

        public RelayCommand ShowConversationLogCommand { get; }

        public RelayCommand ShowTeleportHistoryCommand { get; }
        public AsyncRelayCommand TeleportBackCommand { get; }
        public RelayCommand CreateLandmarkCommand { get; }
        public RelayCommand ShowBumpsCommand { get; }
        public RelayCommand ShowScriptInfoCommand { get; }
        public RelayCommand ShowAvatarRenderSettingsCommand { get; }
        public RelayCommand ShowPersonalLightingCommand { get; }
        public RelayCommand ShowLagMeterCommand { get; }

        public RelayCommand ShowStatisticsCommand { get; }

        public RelayCommand ShowExperiencesCommand { get; }

        public RelayCommand ShowMyEnvironmentsCommand { get; }

        /// <summary>World > Performance: frame rate, auto-tune and avatar render times.</summary>
        public RelayCommand ShowPerformanceCommand { get; }
        public RelayCommand ShowAutoReplaceCommand { get; }
        public RelayCommand ShowBeaconsCommand { get; }

        /// <summary>File > Snapshot: render the 3D view at a chosen size and save it to disk.</summary>
        public RelayCommand ShowSnapshotCommand { get; }
        public RelayCommand SnapshotToDiskCommand { get; }
        public RelayCommand ExitCommand { get; }

        public event EventHandler? FocusComposerRequested;
        public event EventHandler? TranscriptFindRequested;
        public event EventHandler? InventoryRequested;
        public event EventHandler? MapRequested;
        public event EventHandler? ObjectsRequested;
        /// <summary>Pathfinding/debug beacons to show in the world view; an empty list clears them.</summary>
        public event EventHandler<IReadOnlyList<WorldDebugBeacon>>? DebugBeaconsRequested;
        /// <summary>Beacons generated by the Beacons window's object categories.</summary>
        public event EventHandler<IReadOnlyList<WorldDebugBeacon>>? CategoryBeaconsRequested;
        public event EventHandler? AttachmentsRequested;
        public event EventHandler<LandmarkTarget>? MapFocusRequested;
        public event EventHandler? SearchRequested;
        public event EventHandler? UploadRequested;
        public event EventHandler? AddFriendRequested;
        public event EventHandler? MutesRequested;
        public event EventHandler? BeaconsRequested;

        public event EventHandler? SnapshotRequested;
        public event EventHandler? SnapshotToDiskRequested;
        public event EventHandler? ExitRequested;
        public event EventHandler? PreferencesApplied;
        public event EventHandler? ShortcutsRequested;
        public event EventHandler? PreferencesRequested;
        public event EventHandler? AboutRequested;
        public event EventHandler<string>? TranscriptCopied;
        public event EventHandler<string>? DisconnectedNoticeRequested;

        /// <summary>Opens or focuses the world map on a landmark target.</summary>
        public void RequestMapFocus(LandmarkTarget target)
        {
            ArgumentNullException.ThrowIfNull(target);
            MapFocusRequested?.Invoke(this, target);
        }

        /// <summary>Shows the supplied debug beacons in the world view; an empty list clears them.</summary>
        public void RequestDebugBeacons(IReadOnlyList<WorldDebugBeacon> beacons)
        {
            DebugBeaconsRequested?.Invoke(this, beacons);
        }

        /// <summary>Beacons on what the Find objects window lists; none takes them away.</summary>
        public event EventHandler<IReadOnlyList<WorldDebugBeacon>>? FoundObjectBeaconsRequested;

        public event EventHandler<(Guid ObjectId, Vector3 Position)>? ZoomToObjectRequested;

        public void MarkFoundObjects(IReadOnlyList<WorldDebugBeacon> beacons) => FoundObjectBeaconsRequested?.Invoke(this, beacons);

        public void ZoomToObject(Guid objectId, Vector3 position) => ZoomToObjectRequested?.Invoke(this, (objectId, position));

        /// <summary>Opens or focuses the Beacons floater-style window.</summary>
        public void RequestBeaconsWindow()
        {
            BeaconsRequested?.Invoke(this, EventArgs.Empty);
        }

        public SessionState State
        {
            get => _state;
            private set
            {
                if (SetProperty(ref _state, value))
                {
                    Volatile.Write(ref _crashStateTimestamp, System.Diagnostics.Stopwatch.GetTimestamp());
                    CrashReporter.Breadcrumb("session", $"State {value}.");
                    OnPropertyChanged(nameof(IsConnected));
                    RefreshParcelIcons();
                    OnPropertyChanged(nameof(IsDisconnected));
                    OnPropertyChanged(nameof(IsConnecting));
                    OnPropertyChanged(nameof(IsDisconnecting));
                    OnPropertyChanged(nameof(ShowLogin));
                    OnPropertyChanged(nameof(ShowMain));
                    OnPropertyChanged(nameof(ShowMainToolbar));
                    OnPropertyChanged(nameof(ShowReconnectBar));
                    if (value != SessionState.Connected)
                    {
                        HideTeleportStrip();
                    }

                    OnPropertyChanged(nameof(WindowTitle));
                    OnPropertyChanged(nameof(CanSend));
                    OnPropertyChanged(nameof(SelfSummary));
                    OnPropertyChanged(nameof(RegionSummary));
                    RefreshCommandStates();
                }
            }
        }

        public bool IsConnected => State == SessionState.Connected;
        public bool IsDisconnected => State == SessionState.Disconnected;
        public bool IsConnecting => State == SessionState.Connecting;
        public bool IsDisconnecting => State == SessionState.Disconnecting;

        /// <summary>
        /// Set by <c>MainWindow</c> when the centre tab changes. The 30 Hz avatar pose tick pauses while
        /// the World tab is hidden because nothing consumes the skin frame; the next tick after returning
        /// re-poses every avatar from the live animation clock.
        /// </summary>
        public bool IsWorldViewVisible
        {
            get => _isWorldViewVisible;
            set
            {
                _isWorldViewVisible = value;
                TickWorldRest();
            }
        }

        private volatile bool _isWorldViewVisible = true;

        /// <summary>
        /// Set by <c>MainWindow</c> on activation changes. While the window is inactive the viewport
        /// presents at 4 FPS, so the pose tick is capped at 5 Hz instead of running at 30 Hz.
        /// </summary>
        public bool IsViewerWindowActive
        {
            get => _isViewerWindowActive;
            set => _isViewerWindowActive = value;
        }

        private volatile bool _isViewerWindowActive = true;

        /// <summary>
        /// Diagnostics switch for A/B testing frame pacing with and without avatar posing. The
        /// <c>avatarAnimation</c> input action sets this; normal sessions leave it false.
        /// </summary>
        public bool PauseAvatarAnimation
        {
            get => _pauseAvatarAnimation;
            set => _pauseAvatarAnimation = value;
        }

        private volatile bool _pauseAvatarAnimation;

        /// <summary>
        /// Diagnostics switch for A/B testing the .anm joint-constraint solver. Disabling it leaves
        /// constrained animations on their keyframe curves, so an agent can capture the same pose
        /// with and without the chains. The <c>constraintsEnabled</c> input action sets this;
        /// normal sessions leave it true.
        /// </summary>
        public bool ConstraintSolvingEnabled
        {
            get => _constraintSolvingEnabled;
            set => _constraintSolvingEnabled = value;
        }

        private volatile bool _constraintSolvingEnabled = true;

        /// <summary>True after an unexpected disconnect when the reader chose to keep the transcript open.</summary>
        public bool KeepChatOpenAfterDisconnect
        {
            get => _keepChatOpenAfterDisconnect;
            private set
            {
                if (SetProperty(ref _keepChatOpenAfterDisconnect, value))
                {
                    OnPropertyChanged(nameof(ShowLogin));
                    OnPropertyChanged(nameof(ShowMain));
                    OnPropertyChanged(nameof(ShowMainToolbar));
                    OnPropertyChanged(nameof(ShowReconnectBar));
                }
            }
        }

        public bool ShowReconnectBar => IsDisconnected && KeepChatOpenAfterDisconnect;
        public bool ShowLogin => State == SessionState.Disconnected && KeepChatOpenAfterDisconnect == false;
        public bool ShowMain => State != SessionState.Disconnected || KeepChatOpenAfterDisconnect;
        public bool ShowTestDisconnect => s_testDisconnectEnabled;

        /// <summary>
        /// Debug-only hook used by the GUI smoke test to exercise the unexpected-disconnect window
        /// and the keep-chat-open path without tearing down the machine's network.
        /// </summary>
        private void SimulateDisconnect()
        {
            if (s_testDisconnectEnabled == false || State != SessionState.Connected)
            {
                return;
            }

            LoseConnection();
        }

        /// <summary>What a lost connection does, for the smoke test and diagnostics.</summary>
        internal void LoseConnection()
        {
            _ = HandleForcedDisconnectAsync("The connection to the region closed (test).");
        }

        /// <summary>Keeps the current transcript visible after an unexpected disconnect.</summary>
        public void KeepChatOpen()
        {
            KeepChatOpenAfterDisconnect = true;
        }

        /// <summary>Leaves the kept transcript and shows the sign-in form again.</summary>
        public void SignInAgain()
        {
            StopReconnecting();
            KeepChatOpenAfterDisconnect = false;
            StatusDetail = "Signed out. Sign in to reconnect.";
        }

        public bool IsTranscriptFindVisible
        {
            get => _isTranscriptFindVisible;
            private set => SetProperty(ref _isTranscriptFindVisible, value);
        }

        private void ShowTranscriptFind()
        {
            IsTranscriptFindVisible = true;
            TranscriptFindRequested?.Invoke(this, EventArgs.Empty);
        }

        public void HideTranscriptFind()
        {
            IsTranscriptFindVisible = false;
        }

        public bool IsWindowActive
        {
            get => _isWindowActive;
            private set => SetProperty(ref _isWindowActive, value);
        }

        public string SelfName
        {
            get => _selfName;
            private set
            {
                if (SetProperty(ref _selfName, value))
                {
                    OnPropertyChanged(nameof(WindowTitle));
                    OnPropertyChanged(nameof(SelfSummary));
                }
            }
        }

        public string SelfUsername
        {
            get => _selfUsername;
            private set => SetProperty(ref _selfUsername, value);
        }

        public string SelfSummary => IsConnected ? SelfName : "Not signed in";

        public string RegionName
        {
            get => _regionName;
            private set
            {
                if (SetProperty(ref _regionName, value))
                {
                    OnPropertyChanged(nameof(WindowTitle));
                    OnPropertyChanged(nameof(RegionSummary));
                }
            }
        }

        public string RegionSummary => IsConnected ? RlvLocationText(RegionName) : "No region";

        /// <summary>True while a newly entered region is still streaming in; the world view shows a settling cover.</summary>
        public bool IsWorldSettling
        {
            get => _isWorldSettling;
            private set
            {
                if (SetProperty(ref _isWorldSettling, value) == true)
                {
                    // The settling cover hides the world while the region streams in; give the
                    // coalesced object flush a larger slice so login does not crawl at 8 ms / 40 ms.
                    _session.ObjectFlushBudgetMilliseconds = value ? 24 : 8;
                    _worldTextureAssets.IsSettling = value;
                    SetWorldSettlingTimer(value);
                }
            }
        }

        public string WorldSettlingText
        {
            get => _worldSettlingText;
            private set => SetProperty(ref _worldSettlingText, value);
        }

        public string PositionText
        {
            get => _positionText.Length == 0 ? _positionText : RlvLocationText(_positionText);
            private set => SetProperty(ref _positionText, value);
        }

        public string ParcelName
        {
            get => _parcelName;
            private set
            {
                if (SetProperty(ref _parcelName, value))
                {
                    OnPropertyChanged(nameof(ParcelSummaryText));
                }
            }
        }

        public string ParcelSummary
        {
            get => _parcelSummary;
            private set
            {
                if (SetProperty(ref _parcelSummary, value))
                {
                    OnPropertyChanged(nameof(ParcelSummaryText));
                }
            }
        }

        public string ParcelSummaryText => RlvLocationText(string.IsNullOrEmpty(ParcelSummary) ? ParcelName : $"{ParcelName} · {ParcelSummary}");

        public string ConnectionStatus
        {
            get => _connectionStatus;
            private set => SetProperty(ref _connectionStatus, value);
        }

        public string StatusDetail
        {
            get => _statusDetail;
            private set => SetProperty(ref _statusDetail, value);
        }

        public int? Balance
        {
            get => _balance;
            private set
            {
                var previous = _balance;
                if (SetProperty(ref _balance, value))
                {
                    if (previous is { } old && value is { } current)
                    {
                        NoteBalanceChange(current - old);
                    }

                    OnPropertyChanged(nameof(BalanceText));
                    OnPropertyChanged(nameof(ShownBalanceText));
                }
            }
        }

        private string _musicTitle = string.Empty;

        public string BalanceText => Balance is { } balance ? $"L${balance:N0}" : "L$—";

        /// <summary>The balance as the main window shows it: covered when the user hides it.</summary>
        public string ShownBalanceText => HidesBalance ? "L$ hidden" : BalanceText;

        /// <summary>ObscureBalanceInStatusBar (llstatusbar.cpp:656): for screens that others can see.</summary>
        public bool HidesBalance
        {
            get => _settings.HideBalance;
            set
            {
                if (_settings.HideBalance == value)
                {
                    return;
                }

                _settings.HideBalance = value;
                _settings.Save();
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShownBalanceText));
            }
        }

        /// <summary>The most recently read parcel, including its music URL and media settings.</summary>
        public Protocol.Wire.SimParcelProperties? CurrentParcel
        {
            get => _currentParcel;
            private set
            {
                if (SetProperty(ref _currentParcel, value))
                {
                    OnPropertyChanged(nameof(ParcelMusicText));
                    OnPropertyChanged(nameof(HasParcelMusic));
                    RefreshParcelIcons();
                }
            }
        }

        public bool HasParcelMusic => CurrentParcel is { MusicUrl.Length: > 0 };

        /// <summary>Applies an About Land save to the current parcel chip and music controls.</summary>
        public void ApplyCurrentParcel(Protocol.Wire.SimParcelProperties parcel)
        {
            if (CurrentParcel is { } current && current.LocalId != parcel.LocalId)
            {
                return;
            }

            CurrentParcel = parcel;
            ParcelName = string.IsNullOrWhiteSpace(parcel.Name) ? "Unnamed parcel" : parcel.Name;
            ParcelSummary = $"{parcel.Area:N0} m²";
        }

        /// <summary>Re-reads the money balance from the grid, as the official balance chip does.</summary>
        public async Task RefreshBalanceFromServerAsync()
        {
            if (State != SessionState.Connected || _session.Client is not { } client)
            {
                return;
            }

            await RefreshBalanceAsync(client, _sessionLifetime.Token).ConfigureAwait(true);
            Announcer.Announce(
                Balance is null ? "The balance could not be refreshed." : HidesBalance ? "Balance refreshed." : $"Balance is {BalanceText}.",
                Balance is null ? AnnouncementPriority.Assertive : AnnouncementPriority.Polite);
        }

        /// <summary>The song the playing parcel music names, or empty.</summary>
        public string MusicTitle
        {
            get => _musicTitle;
            set
            {
                if (SetProperty(ref _musicTitle, value))
                {
                    OnPropertyChanged(nameof(HasMusicTitle));
                }
            }
        }

        /// <summary>The songs the parcel music named.</summary>
        public SongHistory Songs { get; } = new();

        /// <summary>When the resident signed in; coming back after a lost connection keeps it.</summary>
        public DateTimeOffset SignedInAt { get; private set; }

        /// <summary>When this account was signed in here before this time; null when that is not known.</summary>
        public DateTimeOffset? LastSignedOutAt { get; private set; }

        private void NoteSignedOut()
        {
            StoreDrafts();
            if (_selfId != Guid.Empty)
            {
                _settings.LastSignedOut[_selfId] = TrueTime.UtcNow;
                NoteFlyingAtSignOut();
                _settings.Save();
            }
        }

        public bool HasMusicTitle => MusicTitle.Length > 0;

        public string ParcelMusicText => CurrentParcel is { MusicUrl.Length: > 0 }
            ? $"Parcel music: {CurrentParcel.MusicUrl}"
            : "This parcel has no music stream.";

        /// <summary>Whether the taskbar button has the number of unread messages, buttons and the progress of uploads.</summary>
        public bool ShowsTaskbarState => _settings.ShowTaskbarState;

        /// <summary>
        /// Messages nobody has seen, also those in the open chat while another window was in front. Nearby chat counts only
        /// where it names the user: it never rests in a busy place.
        /// </summary>
        public int UnreadForTaskbar => Conversations.Sum(static chat => chat.Kind == ConversationKind.Nearby
            ? chat.HasUnreadMention || chat.HasMissedMention ? 1 : 0
            : chat.UnreadCount + chat.MissedCount);

        private double? _longWorkProgress;

        /// <summary>How far the uploads are, from 0 to 1; null without any.</summary>
        public double? LongWorkProgress { get => _longWorkProgress; internal set => SetProperty(ref _longWorkProgress, value); }

        /// <summary>"(3) " while three messages are unread, so the taskbar button shows it.</summary>
        private string UnreadTitlePrefix =>
            Conversations.Sum(conversation => conversation.UnreadCount) is var unread and > 0 ? $"({unread}) " : string.Empty;

        public string WindowTitle => State switch
        {
            SessionState.Connected => $"{UnreadTitlePrefix}{SelfName} in {RlvLocationText(RegionName)} — FopSLop Viewer",
            SessionState.Connecting => "Connecting — FopSLop Viewer",
            SessionState.Disconnecting => "Signing out — FopSLop Viewer",
            _ => "FopSLop Viewer — Second Life text client",
        };

        public ConversationViewModel? SelectedConversation
        {
            get => _selectedConversation;
            set
            {
                if (ReferenceEquals(_selectedConversation, value))
                {
                    return;
                }

                if (_selectedConversation is not null)
                {
                    _selectedConversation.IsSelected = false;
                    _selectedConversation.Draft = InputText;
                }

                _selectedConversation = value;
                OnPropertyChanged();
                if (value is not null)
                {
                    value.MarkActive();
                    SetInputWithoutTyping(value.Draft);
                    OnPropertyChanged(nameof(InputLabel));
                    OnPropertyChanged(nameof(ConversationHeader));
                    OnPropertyChanged(nameof(TranscriptName));
                }

                CloseConversationCommand.RaiseCanExecuteChanged();
            }
        }

        public string InputText
        {
            get => _inputText;
            set
            {
                if (!SetProperty(ref _inputText, value))
                {
                    return;
                }

                OnPropertyChanged(nameof(CanSend));
                SendCommand.RaiseCanExecuteChanged();
                QueueTypingSignal(value);
                NoteDraftChanged();
            }
        }

        public string InputLabel => SelectedConversation?.InputLabel ?? "Message";
        public string ConversationHeader => SelectedConversation?.ShownTitle ?? "No conversation";
        public string TranscriptName => SelectedConversation?.TranscriptName ?? "Chat transcript";
        public bool CanSend => IsConnected && !string.IsNullOrWhiteSpace(InputText) && SelectedConversation?.IsSilenced != true;
        public bool HasUnreadConversations => Conversations.Any(conversation => conversation.HasUnread);

        public double UiFontSize => Math.Round(14 * _settings.EffectiveUiScale);

        /// <summary>Another text size was chosen in Windows, and not here.</summary>
        internal void NoteTextSize()
        {
            OnPropertyChanged(nameof(UiFontSize));
            OnPropertyChanged(nameof(ChatFontSize));
            OnPropertyChanged(nameof(WorldChatFontSize));
        }

        /// <summary>The size of the transcript and the boxes chat is typed in.</summary>
        public double ChatFontSize => _settings.ChatFontSize > 0 ? _settings.ChatFontSize : UiFontSize;

        /// <summary>The size of the chat bar over the world, which is small unless a chat size is chosen.</summary>
        public double WorldChatFontSize => _settings.ChatFontSize > 0 ? _settings.ChatFontSize : 12;

        /// <summary>Makes chat text one step larger or smaller (Ctrl and the mouse wheel over a transcript).</summary>
        public void StepChatFontSize(int direction)
        {
            var size = Math.Clamp(ChatFontSize + Math.Sign(direction), ViewerSettings.MinimumChatFontSize, ViewerSettings.MaximumChatFontSize);
            if (size == ChatFontSize)
            {
                return;
            }

            _settings.ChatFontSize = size;
            _settings.Save();
            OnPropertyChanged(nameof(ChatFontSize));
            OnPropertyChanged(nameof(WorldChatFontSize));
        }
        public double WindowWidth => _settings.WindowWidth;
        public double WindowHeight => _settings.WindowHeight;

        public string UnreadSummary
        {
            get
            {
                var unread = Conversations.Where(conversation => conversation.HasUnread).ToArray();
                if (unread.Length == 0)
                {
                    return "No unread conversations.";
                }

                return $"{unread.Sum(conversation => conversation.UnreadCount)} unread in {string.Join(", ", unread.Select(conversation => conversation.Title))}.";
            }
        }

        public void SetWindowActive(bool active)
        {
            IsWindowActive = active;
            if (active)
            {
                SelectedConversation?.MarkSeen();
            }
        }

        /// <summary>
        /// Shows the settling cover for a region entry. The renderer keeps building meshes and
        /// uploading textures behind it but stops drawing the world, so loading is not competing
        /// with a full scene draw on the same thread and GPU.
        /// </summary>
        private void BeginWorldSettling()
        {
            if (IsTextOnly)
            {
                return;
            }

            _worldSettlingStartedTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            _worldSettlingStableTimestamp = _worldSettlingStartedTimestamp;
            _worldSettlingObjectCount = -1;
            _worldSettlingKnownObjects = 0;
            RenderScene.ShownStaticRevision = -1;
            WorldSettlingText = $"Entering {RegionName}…";
            IsWorldSettling = true;
        }

        /// <summary>How long the cover stays at most when the region keeps sending.</summary>
        public TimeSpan LongestWorldSettling { get; set; } = TimeSpan.FromSeconds(25);

        /// <summary>The user would rather watch the region come in than wait for it.</summary>
        public void EndWorldSettling() => IsWorldSettling = false;

        private void SetWorldSettlingTimer(bool isSettling)
        {
            if (isSettling == false)
            {
                _worldSettlingTimer?.Stop();
                return;
            }

            if (_worldSettlingTimer is null)
            {
                _worldSettlingTimer = new DispatcherTimer(DispatcherPriority.Default) { Interval = WorldSettling.Pace };
                _worldSettlingTimer.Tick += (_, _) => UpdateWorldSettling();
            }

            _worldSettlingTimer.Start();
        }

        private void UpdateWorldSettling()
        {
            if (_isWorldSettling == false)
            {
                return;
            }

            if (IsConnected == false)
            {
                IsWorldSettling = false;
                return;
            }

            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            var objects = RenderScene.ObjectCount;
            if (objects != _worldSettlingObjectCount)
            {
                _worldSettlingObjectCount = objects;
                _worldSettlingStaticRevision = RenderScene.StaticRevision;
                _worldSettlingStableTimestamp = now;
            }

            WorldSettlingText = $"Entering {RegionName}… {objects:N0} objects";
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(_worldSettlingStartedTimestamp, now);
            var quiet = System.Diagnostics.Stopwatch.GetElapsedTime(_worldSettlingStableTimestamp, now);
            // Some of those kept are not for the scene, or went meanwhile
            var isBuiltFromMemory = _worldSettlingKnownObjects > 0
                && objects >= _worldSettlingKnownObjects / 2
                && RenderScene.ShownStaticRevision >= _worldSettlingStaticRevision;
            if (WorldSettling.IsOver(elapsed, quiet, LongestWorldSettling, isBuiltFromMemory))
            {
                IsWorldSettling = false;
            }
        }

        private async Task HandleConnectAsync(LoginRequest request)
        {
            if (State != SessionState.Disconnected)
            {
                return;
            }

            SaveLoginSettings(request);
            var isConnected = await ConnectCoreAsync(
                request.AccountName,
                ViewerTestHooks.FindFormCredential(request.Password) ?? LoginCredential.FromPassword(request.Password),
                request.StartLocation,
                interactive: true,
                mayAsk: true).ConfigureAwait(true);
            if (isConnected)
            {
                // Only now: a mistyped name is no account
                KeepAccount(request.AccountName);
            }
        }

        /// <summary>
        /// Connects with a precomputed credential. Used by automation and live tests; the login form
        /// uses <see cref="HandleConnectAsync"/> instead. Never displayed or persisted.
        /// </summary>
        public async Task<bool> ConnectWithCredentialAsync(string accountName, LoginCredential credential, string startLocation)
        {
            if (State != SessionState.Disconnected)
            {
                return false;
            }

            return await ConnectCoreAsync(accountName, credential, startLocation, interactive: false).ConfigureAwait(true);
        }

        private async Task<bool> ConnectCoreAsync(
            string accountName,
            LoginCredential credential,
            string startLocation,
            bool interactive,
            bool mayAsk = false)
        {
            RegisterCrashReportIdentity(accountName);
            State = SessionState.Connecting;
            ConnectionStatus = "Connecting";
            StatusDetail = $"Signing in as {accountName}…";
            // Known before the first textures are asked for
            _ = CheckConnectionCostAsync();
            if (interactive == true)
            {
                Login.BeginConnecting();
            }

            Announcer.ClearUrgent();
            _lossReason = null;
            Announcer.Announce($"Connecting to Second Life as {accountName}.", AnnouncementPriority.Polite);

            _connectCancellation = new CancellationTokenSource();
            _sessionLifetime = new CancellationTokenSource();
            _signInEvents.Clear();
            // Not after signing in: the first land has come by then, and it is not sent twice
            _terrainPatchCache.Clear();
            _terrainCacheOrder.Clear();
            try
            {
                var initialDrawDistance = SimulatorDrawDistance;
                // The previous account's file must not receive rows from this login.
                SuspendNotificationStore();
                startLocation = RlvLoginStartLocation(accountName, startLocation);
                await SignInAsync(accountName, mayAsk, answers => _session.ConnectAsync(
                    accountName,
                    credential,
                    startLocation,
                    NeighborRegionLimit,
                    _connectCancellation.Token,
                    _settings.NetworkBandwidthKbps,
                    initialDrawDistance,
                    answers)).ConfigureAwait(true);

                _selfId = _session.SelfId;
                NoteAccount(_selfId);
                NoteOtherPort();
                RememberSignIn(accountName, credential);
                SuspendNotificationStore();
                Notifications.Clear();
                SelfUsername = accountName;
                _selfLegacyName = accountName.Contains(' ', StringComparison.Ordinal)
                    ? accountName
                    : $"{accountName} Resident";
                _selfDisplayName = string.Empty;
                UpdateSelfName();

                // Before the first line of chat: what is saved goes into the folder of this account
                _settings.PathAccountName = _selfLegacyName;
                InventoryCache.ConfigureAccount(_selfLegacyName);
                if (interactive || SignedInAt == default)
                {
                    SignedInAt = TrueTime.UtcNow;
                    LastSignedOutAt = _settings.LastSignedOut.TryGetValue(_selfId, out var signedOut) ? signedOut : null;
                }

                State = SessionState.Connected;
                ApplyTalkAnimation();
                BeginGesturePrefetch();
                BeginLostItemSearch();
                ConfigureRlv();
                FlyAgain(startLocation);
                OpenPinnedChats();
                ReopenLastChats();
                NameAllChats();
                RestoreDrafts();
                SendInitialDefaultPermissions();
                _ = SendScriptLanguageAsync();
                _agentEditingSent = false;
                ResetRenderInfoAccountant();
                ResetScriptedCamera();
                ResetDoNotDisturb();
                _lastChatterId = Guid.Empty;
                _lastChatTimestamp = 0;
                _lookAtFocusActive = false;
                _localLookAtType = 0;
                if (_settings.HideGroupTitle)
                {
                    _ = SendHideGroupTitleAsync();
                }

                if (initialDrawDistance != SimulatorDrawDistance)
                {
                    _ = UpdateSimulatorDrawDistanceAsync();
                }
                ConnectionStatus = "Connected";
                StatusDetail = "Signed in.";
                BeginGroupRosterSync();

                AddSystemMessage(SelfWelcomeText(), ChatMessageKind.System);
                CheckClock(_session.Client?.Agent.ClockOffset);
                _worldTimer.Start();
                _audioTimer.Start();
                _lodScanTimer.Start();
                _avatarAnimationTimer.Start();
                _radarTimer.Start();
                if (IsWorldSettling == false)
                {
                    BeginWorldSettling();
                }
                UpdateWorldState();
                CompactTextOnlyMemory();
                RefreshRenderCamera();
                RefreshRenderObjects();
                Announcer.Announce($"Signed in as {SelfName}. You are in {RegionName}.", AnnouncementPriority.Polite);
                // Per-account files resolve through PathAccountName, so they load only once it is set.
                _ = LoadNearbyLogHistoryAsync();
                _ = LoadConversationLogAsync();
                _ = LoadTeleportHistoryAsync();
                _ = LoadAnimationOverridesAsync();
                _ = LoadMoneyLogAsync();
                _ = LoadLastSeenAsync();
                LoadKeptMessages();
                LoadNotes();
                LoadItemNotes();
                TellNotesAboutRegion(RegionName);
                LoadEventReminders();
                _ = LoadPersistentNotificationsAsync();
                _ = InitializeSessionAsync(_sessionLifetime.Token);
                _ = SyncInventoryCacheAsync(_selfId, _sessionLifetime.Token);
                HandleSignInEvents();

                if (interactive && !_settings.RememberPassword)
                {
                    Login.ClearSecret();
                }

                return true;
            }
            catch (OperationCanceledException exception)
            {
                _connectFailure = exception;
                State = SessionState.Disconnected;
                ConnectionStatus = "Disconnected";
                StatusDetail = "Sign-in cancelled.";
                Announcer.Announce("Sign-in cancelled.", AnnouncementPriority.Polite);
                return false;
            }
            catch (Exception exception)
            {
                _connectFailure = exception;
                await Task.Run(InternetAccess.Look).ConfigureAwait(true);
                State = SessionState.Disconnected;
                ConnectionStatus = "Disconnected";
                var message = ErrorText.Describe(exception);
                StatusDetail = message;
                Announcer.Announce(message, AnnouncementPriority.Assertive);
                if (interactive == true)
                {
                    throw;
                }

                return false;
            }
            finally
            {
                _connectCancellation?.Dispose();
                _connectCancellation = null;
            }
        }

        private void CancelConnect()
        {
            _connectCancellation?.Cancel();
        }

        /// <summary>The Sign out command's work, awaitable for diagnostics.</summary>
        internal Task SignOutAsync() => DisconnectAsync();

        private Task DisconnectAsync() => DisconnectAsync(null);

        /// <param name="reason">Why the viewer signs out by itself; the chats stay and a notice offers to sign in again. Null when the user did it.</param>
        /// <param name="leaving">The logout, when it is under way already.</param>
        /// <param name="mayReturn">No notice when the viewer signs in again by itself.</param>
        private async Task DisconnectAsync(string? reason, Task<LogoutOutcome>? leaving = null, bool mayReturn = false)
        {
            if (State != SessionState.Connected)
            {
                return;
            }

            if (reason is null)
            {
                ForgetSignIn();
            }
            else
            {
                AddSystemMessage(reason, ChatMessageKind.System);
            }

            State = SessionState.Disconnecting;
            ConnectionStatus = "Signing out";
            StatusDetail = "Requesting logout…";
            Announcer.Announce("Signing out of Second Life.", AnnouncementPriority.Polite);
            try
            {
                // Leave voice first (at most 3 s): the break to each voice server needs the region capabilities.
                if (leaving is null)
                {
                    await DisposeVoiceAsync();
                }

                var outcome = await (leaving ?? _session.DisconnectAsync(_sessionLifetime.Token));
                if (leaving is not null)
                {
                    await DisposeVoiceAsync();
                }

                StatusDetail = outcome switch
                {
                    LogoutOutcome.PeerConfirmed => "Signed out; the region confirmed the logout.",
                    LogoutOutcome.TimedOut => "Signed out; the region did not confirm before the timeout.",
                    LogoutOutcome.TransportClosed => "Signed out; the connection closed.",
                    _ => "Signed out.",
                };
            }
            catch (Exception exception)
            {
                StatusDetail = ErrorText.Describe(exception);
            }
            finally
            {
                EndSessionState(reason ?? "Signed out.", preserveChat: reason is not null);
                Announcer.Announce("You are signed out.", AnnouncementPriority.Polite);
            }

            if (reason is not null && (mayReturn && ReconnectAutomatically && CanReconnect) == false)
            {
                DisconnectedNoticeRequested?.Invoke(this, reason);
            }
        }

        private void EndSessionState(string detail, bool preserveChat = false)
        {
            _pendingScriptDialogs.Clear();
            _pendingScriptPermissions.Clear();
            ForgetFavoritePlaces();
            ForgetAnimationOverrides();
            ForgetMoneyLog();
            ForgetLastSeen();
            ForgetKeptMessages();
            ForgetNotes();
            ForgetItemNotes();
            _quietHours.Reset();
            // The next session starts at the keyboard, whatever the last one ended with
            IsAway = false;
            _awaySummary = null;
            _scriptCount.Forget();
            ForgetRegionWatch();
            ForgetRestartEscape();
            SetHoldsStill(false);
            ForgetEventReminders();
            ForgetGroupTagPlace();
            ForgetPlaceSettingsPlace();
            if (preserveChat == false)
            {
                _recentPeople.Clear();
                _visitors.Clear();
            }

            _worldTimer.Stop();
            _audioTimer.Stop();
            _lodScanTimer.Stop();
            _avatarAnimationTimer.Stop();
            _environmentTransitionTimer.Stop();
            _radarTimer.Stop();
            _environmentTransitionTimer.Stop();
            lock (_avatarStateLock)
            {
                _avatarSessionEpoch++;
                RenderScene.Clear();
                _sceneLocalIds.RetainRegions(static _ => false);
            }
            ClearCategoryBeacons();
            RenderBanLines = null;
            _hoverFamilyCache.Clear();
            _hoverFamilyRequests.Clear();
            _hoverResolvedNames.Clear();
            _hoverNameRequests.Clear();
            _lastHoverTip = null;
            lock (_avatarStateLock)
            {
                _avatarLookAt.Clear();
                _avatarHeadMotions.Clear();
                _avatarEyeMotions.Clear();
                _avatarLookAtFadeOuts.Clear();
                _avatarCloudState.Clear();
                _avatarTexturesEverLoaded.Clear();
                _avatarCloudFirstSeen.Clear();
                ClearAvatarLoadState();
            }
            // RenderScene.Clear() dropped the synthetic cloud texture with the other assets.
            _cloudParticleTextureApplied = false;
            _renderRegionHandle = 0;
            _pendingHistoryArrival = null;
            Collisions.Clear();
            _audio.Clear();
            _objectSounds.Clear();
            _soundJournal.Clear();
            _typingAvatars.Clear();
            ResetUiSoundState();
            lock (_footstepGate)
            {
                _pendingFootsteps.Clear();
            }
            // Environment documents are per session/region; a later login to the same region must
            // fetch its own instead of keeping the previous session's sky frozen.
            _environmentSettings = null;
            _regionEnvironmentSettings = null;
            _parcelEnvironmentSettings = null;
            ClearLocalEnvironmentState();
            _lastSimStats = null;
            _parcelEnvironmentId = null;
            _parcelEnvironmentRequestId = 0;
            _pushedEnvironment = null;
            _environmentPushGeneration++;
            _environmentRegionHandle = 0;
            _environmentRequestHandle = 0;
            _environmentTransitionFrom = null;
            _lastEnvironmentPosition = double.NaN;
            _lastEnvironmentTrack = -1;
            RenderEnvironmentLighting = null;
            _terrainMaterialsByRegion.Clear();
            _renderMaterialCache.Clear();
            _sharedFaceMaterials.Clear();
            _peerRiggedLods.Clear();
            _wornGeometryRetries.Clear();
            _assetRetries.ClearScene();
            _worldGeometryAssets.DropWaiting();
            ForgetFarAvatars();
            _hasRenderObjectLodScan = false;
            _renderObjectLodScanRequested = false;
            _renderObjectLodScanActive = false;
            _renderObjectLodScanScene = null;
            _renderObjectLodScanCursor = 0;
            _renderObjectLodScanObjects.Clear();
            _farObjectSleep.Clear();
            _textureDemandPositions.Clear();
            _textureDemandPositionsGeneration = -1;
            _missingTextureScanCursor = 0;
            _missingTextureScanGeneration = -1;
            lock (_avatarStateLock)
            {
                _avatarAppearanceMaterials.Clear();
                _avatarAppearanceProportions.Clear();
                _avatarAppearanceParameters.Clear();
                _avatarAppearanceGeometry.Clear();
                _avatarBodyPalettes.Clear();
                _avatarPhysicsGeometryPending.Clear();
                _avatarAppearanceOptions.Clear();
                _avatarAnimationPlaybacks.Clear();
                _avatarAnimationSignals.Clear();
                lock (_deferredAnimationGate)
                {
                    _deferredAnimationStates.Clear();
                    _deferredAvatarStateActions.Clear();
                }
                _avatarAnimationRequestSequences.Clear();
                _avatarAnimationPending.Clear();
                _avatarAnimationNextAttempt.Clear();
                _avatarAnimationInFlight.Clear();
                _avatarLocomotion.Clear();
                _avatarMotionSamples.Clear();
            }
            _heldMovementControls = MovementControls.None;
            StopResidentPursuitSilently();
            EndGroupRosterSync();
            ResetRoster();
            _sessionLifetime.Cancel();
            _sessionLifetime.Dispose();
            _sessionLifetime = new CancellationTokenSource();
            KeepChatOpenAfterDisconnect = preserveChat;
            ConnectionSilenceText = string.Empty;
            State = SessionState.Disconnected;
            ConnectionStatus = "Disconnected";
            StatusDetail = detail;
            SelfName = "Not signed in";
            _selfLegacyName = string.Empty;
            _selfDisplayName = string.Empty;
            SelfUsername = string.Empty;
            NoteSignedOut();
            _editorLink?.Stop();
            IsFlying = false;
            _recentScriptMenus.Clear();
            WorldChatLines.Clear();
            _lastMessageFrom = Guid.Empty;
            _selfId = Guid.Empty;
            ReleaseAvatarPoses();
            ClearLocalModels();
            StopCameraPath();
            ShownPeople = ShownPeople.Everybody;
            _poseStore = null;
            RegionName = "No region";
            PositionText = string.Empty;
            ParcelName = "No parcel";
            ParcelSummary = string.Empty;
            CurrentParcel = null;
            Balance = null;
            _lastLocation = null;
            _lastParcelRefresh = DateTimeOffset.MinValue;
            Login.EndConnecting();
            if (_settings.RememberPassword == false)
            {
                Login.ClearSecret();
            }
        }

        private async Task SyncInventoryCacheAsync(Guid agentId, CancellationToken token)
        {
            var client = _session.Client;
            if (client is null || agentId == Guid.Empty)
            {
                return;
            }

            try
            {
                await InventoryCache.SyncAllAsync(client, agentId, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine($"Inventory cache sync failed: {exception}");
            }
        }

        private async Task InitializeSessionAsync(CancellationToken token)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            await ResolveOwnNameAsync(client, token).ConfigureAwait(true);
            await RefreshBalanceAsync(client, token).ConfigureAwait(true);
            await InitializeRosterAsync(client, token).ConfigureAwait(true);
        }

        private async Task ResolveOwnNameAsync(SecondLifeClient client, CancellationToken token)
        {
            if (_selfId == Guid.Empty)
            {
                return;
            }

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var name = await client.Names.GetAsync(_selfId, timeout.Token).ConfigureAwait(true);
                if (!string.IsNullOrWhiteSpace(name.DisplayName) && name.DisplayName != "??")
                {
                    _selfDisplayName = name.DisplayName;
                    if (string.IsNullOrWhiteSpace(name.Username) == false)
                    {
                        SelfUsername = name.Username;
                        var legacy = ViewerNameFormatter.LegacyFromUsername(name.Username);
                        if (legacy.Length > 0)
                        {
                            _selfLegacyName = legacy;
                        }
                    }

                    UpdateSelfName();
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !token.IsCancellationRequested)
            {
                // Display names are cosmetic; keep the login name when the lookup is unavailable.
            }
        }

        /// <summary>Asks for the balance again after something was paid.</summary>
        public void RefreshBalance()
        {
            if (_session.Client is { } client)
            {
                _ = RefreshBalanceAsync(client, _sessionLifetime.Token);
            }
        }

        private async Task RefreshBalanceAsync(SecondLifeClient client, CancellationToken token)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                var balance = await client.Money.GetBalanceAsync(timeout.Token).ConfigureAwait(true);
                Balance = balance.Amount;
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !token.IsCancellationRequested)
            {
                StatusDetail = $"Balance unavailable: {ErrorText.Describe(exception)}";
            }
        }

        private void UpdateWorldState()
        {
            if (State != SessionState.Connected || _session.Client is not { } client)
            {
                return;
            }

            try
            {
                var region = client.Regions.Current;
                if (region is not null && region.Name != RegionName)
                {
                    RegionName = region.Name;
                    StatusDetail = $"Entered {region.Name}.";
                    ForceParcelRefresh();
                }

                var location = client.Avatar.Location;
                if (location is null)
                {
                    return;
                }

                if (_environmentSettings is null)
                {
                    // RegionEntered can be delivered while the client session's Connected task is
                    // still completing, so the first environment request may fail; retry on the
                    // world tick until the region's document installs. The request guard keeps a
                    // terminal "capability not granted" result from retrying.
                    RefreshRenderEnvironmentRegion(client, location.RegionHandle);
                }

                PositionText = FormattableString.Invariant(
                    $"{location.Position.X:0}, {location.Position.Y:0}, {location.Position.Z:0}");
                var cell = new LastLocation(location.RegionHandle, (int)(location.Position.X / 4), (int)(location.Position.Y / 4));
                UpdateMapProjection();
                if ((_lastLocation is null
                    || _lastLocation.Value.RegionHandle != cell.RegionHandle
                    || _lastLocation.Value.CellX != cell.CellX
                    || _lastLocation.Value.CellY != cell.CellY
                    || TrueTime.UtcNow - _lastParcelRefresh > TimeSpan.FromSeconds(30))
                    && TrueTime.UtcNow >= _parcelRetryNotBefore
                    && client.Regions.HasCapabilities() == true
                    // At a border the position runs past the edge until the next region takes over.
                    && location.Position is { X: >= 0 and < 256, Y: >= 0 and < 256 })
                {
                    _lastLocation = cell;
                    _ = RefreshParcelAsync(client, location, _sessionLifetime.Token);
                }
            }
            catch (InvalidOperationException)
            {
                // The session closed between the state check and the read.
            }
        }

        private void ForceParcelRefresh()
        {
            _lastLocation = null;
        }

        private async Task RefreshParcelAsync(SecondLifeClient client, AvatarLocation location, CancellationToken token)
        {
            if (_parcelRefreshInFlight)
            {
                return;
            }

            _parcelRefreshInFlight = true;
            _lastParcelRefresh = TrueTime.UtcNow;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                var parcel = await client.Parcels.GetParcelAtAsync(location.Position, timeout.Token).ConfigureAwait(true);
                ParcelName = string.IsNullOrWhiteSpace(parcel.Name) ? "Unnamed parcel" : parcel.Name;
                ParcelSummary = $"{parcel.Area:N0} m²";
                CurrentParcel = parcel;
                OnParcelChangedForTeleportHistory(location.RegionHandle);
                if (parcel.IsGroupOwned && parcel.GroupId != Guid.Empty)
                {
                    _ = ResolveGroupOwnerAsync(client, parcel.GroupId, token);
                }
                else if (parcel.OwnerId != Guid.Empty)
                {
                    _ = ResolveParcelOwnerAsync(client, parcel.OwnerId, token);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !token.IsCancellationRequested)
            {
                StatusDetail = $"Parcel information unavailable: {ErrorText.Describe(exception)}";
                // Retry soon instead of waiting for the next cell change or the 30 s refresh: a request sent while a
                // teleport is switching circuits can go unanswered and leave the previous region's parcel showing.
                _lastLocation = null;
                _parcelRetryNotBefore = TrueTime.UtcNow + TimeSpan.FromSeconds(3);
                DiagnosticsHub.Record("parcel", "Agent parcel refresh failed.", new
                {
                    location.RegionHandle,
                    error = exception.GetType().Name,
                    exception.Message,
                });
            }
            finally
            {
                _parcelRefreshInFlight = false;
            }
        }

        private async Task ResolveParcelOwnerAsync(SecondLifeClient client, Guid ownerId, CancellationToken token)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var name = await client.Names.ResolveAgentNameAsync(ownerId, timeout.Token).ConfigureAwait(true);
                ParcelSummary = $"{ParcelSummary} · owned by {name.FullName}";
            }
            catch (Exception)
            {
            }
        }

        private async Task ResolveGroupOwnerAsync(SecondLifeClient client, Guid groupId, CancellationToken token)
        {
            try
            {
                var name = client.Names.FindCachedGroupName(groupId)
                    ?? await client.Names.ResolveGroupNameAsync(groupId, token).ConfigureAwait(true);
                ParcelSummary = $"{ParcelSummary} · group owned by {name.Name}";
            }
            catch (Exception)
            {
            }
        }

        private void SaveLoginSettings(LoginRequest request)
        {
            _settings.AccountName = Login.RememberAccount ? request.AccountName : string.Empty;
            if (Login.IsStartOnce == false)
            {
                _settings.StartLocation = request.StartLocation;
            }

            _settings.RememberAccount = Login.RememberAccount;
            _settings.RememberPassword = Login.RememberPassword && CredentialProtector.IsAvailable;
            _settings.ProtectedPassword = _settings.RememberPassword
                ? CredentialProtector.Protect(request.Password)
                : null;
            if (Login.RememberAccount == false)
            {
                _settings.ProtectedMultifactorHashes.Remove(AccountKey(request.AccountName));
            }

            if (Login.RememberPassword && _settings.ProtectedPassword is null)
            {
                _settings.RememberPassword = false;
                Login.RememberPassword = false;
            }

            _settings.Save();
        }

        /// <summary>Puts an account that signed in at the head of the saved ones, or takes it out when it is not to be remembered.</summary>
        private void KeepAccount(string accountName)
        {
            _settings.SavedAccounts.RemoveAll(account => SavedAccount.IsSame(account.Name, accountName));
            if (_settings.RememberAccount)
            {
                _settings.SavedAccounts.Insert(0, new SavedAccount(accountName, _settings.ProtectedPassword));
            }

            _settings.Save();
            Login.RefreshSavedAccounts();
        }

        private void ForgetAccount(string accountName)
        {
            _settings.SavedAccounts.RemoveAll(account => SavedAccount.IsSame(account.Name, accountName));
            _settings.ProtectedMultifactorHashes.Remove(AccountKey(accountName));
            _multifactorHashes.Remove(accountName);
            if (SavedAccount.IsSame(_settings.AccountName, accountName))
            {
                _settings.AccountName = string.Empty;
                _settings.ProtectedPassword = null;
            }

            _settings.Save();
            StartPlaces.Forget(StartPlaces.Directory(accountName));
            DiagnosticsHub.Record("sign-in", "Saved account forgotten.", new { left = _settings.SavedAccounts.Count });
        }

        private string SelfWelcomeText()
        {
            var region = _session.Client?.Regions.Current?.Name ?? "the start location";
            return $"You are signed in as {SelfName} in {region}.";
        }

        private void SetInputWithoutTyping(string text)
        {
            if (SetProperty(ref _inputText, text, nameof(InputText)))
            {
                SendCommand.RaiseCanExecuteChanged();
            }
        }

        private void SelectNextUnread()
        {
            if (Conversations.Count < 2)
            {
                return;
            }

            var start = SelectedConversation is null ? 0 : Conversations.IndexOf(SelectedConversation);
            for (var offset = 1; offset <= Conversations.Count; offset++)
            {
                var candidate = Conversations[(start + offset) % Conversations.Count];
                if (candidate.HasUnread == true)
                {
                    GoToChat(candidate);
                    return;
                }
            }
        }

        private void StepChat(int step)
        {
            if (Conversations.Count == 0)
            {
                return;
            }

            var current = SelectedConversation is null ? -1 : Conversations.IndexOf(SelectedConversation);
            GoToChat(Conversations[ListStep.From(current, step, Conversations.Count)]);
        }

        private void GoToChat(ConversationViewModel conversation)
        {
            SelectedConversation = conversation;
            FocusComposerRequested?.Invoke(this, EventArgs.Empty);
            Announcer.Announce($"{conversation.Title}.", AnnouncementPriority.Polite);
        }

        private void CopySelectedTranscript()
        {
            var conversation = SelectedConversation;
            if (conversation is null)
            {
                return;
            }

            var text = string.Join(Environment.NewLine, conversation.Messages.Select(message => message.CopyText));
            if (string.IsNullOrEmpty(text))
            {
                TranscriptCopied?.Invoke(this, $"No messages in {conversation.Title}.");
                return;
            }

            // The window owns the clipboard; this event carries the payload.
            CopyTranscriptRequested?.Invoke(this, text);
        }

        private void CloseSelectedConversation()
        {
            if (SelectedConversation is { } conversation)
            {
                CloseOrLeave(conversation);
            }
        }

        private void CloseConversation(ConversationViewModel? conversation)
        {
            if (conversation is null || conversation.Kind == ConversationKind.Nearby)
            {
                return;
            }

            Conversations.Remove(conversation);
            NoteChatClosed(conversation);
            conversation.PropertyChanged -= OnConversationPropertyChanged;
            if (ReferenceEquals(SelectedConversation, conversation) || SelectedConversation is null)
            {
                SelectedConversation = _nearbyConversation;
            }

            Announcer.Announce($"{conversation.Title} closed.", AnnouncementPriority.Polite);
            OnPropertyChanged(nameof(UnreadSummary));
            OnPropertyChanged(nameof(HasUnreadConversations));
            NextUnreadCommand.RaiseCanExecuteChanged();
            MarkAllReadCommand.RaiseCanExecuteChanged();
        }

        /// <summary>The instant messages there is nothing left to do with: read, nothing typed, not pinned and not in a window of their own.</summary>
        public IReadOnlyList<ConversationViewModel> FinishedMessages(ConversationViewModel? except) =>
            [.. Conversations.Where(chat => chat.Kind == ConversationKind.Direct && ReferenceEquals(chat, except) == false && chat.HasUnread == false
                && string.IsNullOrWhiteSpace(chat.Draft) && chat.IsPinned == false && chat.IsReadInOwnWindow == false)];

        public async Task<int> CloseFinishedMessagesAsync(ConversationViewModel? except)
        {
            var finished = FinishedMessages(except);
            foreach (var chat in finished)
            {
                await LeaveConversationAsync(chat).ConfigureAwait(true);
            }

            DiagnosticsHub.Record("chat", "Read instant messages closed.", new { count = finished.Count });
            return finished.Count;
        }

        /// <summary>Takes the unread count off every chat without opening it.</summary>
        public void MarkAllRead()
        {
            foreach (var conversation in Conversations.Where(static conversation => conversation.HasUnread).ToArray())
            {
                conversation.MarkRead();
            }
        }

        public event EventHandler<string>? CopyTranscriptRequested;

        private void RefreshCommandStates()
        {
            SendCommand.RaiseCanExecuteChanged();
            DisconnectCommand.RaiseCanExecuteChanged();
            FocusComposerCommand.RaiseCanExecuteChanged();
            CloseConversationCommand.RaiseCanExecuteChanged();
            ShowInventoryCommand.RaiseCanExecuteChanged();
            TeleportBackCommand.RaiseCanExecuteChanged();
            ShowMapCommand.RaiseCanExecuteChanged();
            ShowObjectsCommand.RaiseCanExecuteChanged();
            ReopenChatCommand.RaiseCanExecuteChanged();
            ShowAttachmentsCommand.RaiseCanExecuteChanged();
            ShowSelfProfileCommand.RaiseCanExecuteChanged();
            ShowSearchCommand.RaiseCanExecuteChanged();
            ShowUploadCommand.RaiseCanExecuteChanged();
            AddFriendCommand.RaiseCanExecuteChanged();
            ShowMutesCommand.RaiseCanExecuteChanged();
            ShowBeaconsCommand.RaiseCanExecuteChanged();
            ShowSnapshotCommand.RaiseCanExecuteChanged();
            SnapshotToDiskCommand.RaiseCanExecuteChanged();
            RefreshMovementCommandStates();
        }

        private void OnConversationPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(ConversationViewModel.UnreadCount) or nameof(ConversationViewModel.HasUnreadMention)
                or nameof(ConversationViewModel.MissedCount) or nameof(ConversationViewModel.HasMissedMention))
            {
                OnPropertyChanged(nameof(UnreadForTaskbar));
            }

            if (e.PropertyName is nameof(ConversationViewModel.UnreadCount)
                or nameof(ConversationViewModel.TabHeader)
                or nameof(ConversationViewModel.HasUnread))
            {
                OnPropertyChanged(nameof(UnreadSummary));
                OnPropertyChanged(nameof(WindowTitle));
                OnPropertyChanged(nameof(HasUnreadConversations));
                NextUnreadCommand.RaiseCanExecuteChanged();
                MarkAllReadCommand.RaiseCanExecuteChanged();
            }
        }

        private void OnSubscriptionFaulted(object? sender, string message)
        {
            StatusDetail = $"An event stream stopped: {message}";
            Announcer.Announce($"A connection event stream stopped. Some updates may be missing. {message}", AnnouncementPriority.Assertive);
        }

        public async Task PayAsync(PayRequest request, int amount, string description)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var balance = request.IsObject
                    ? await client.Money.PayObjectAsync(request.TargetId, amount, description, _sessionLifetime.Token).ConfigureAwait(true)
                    : await client.Money.GiveAsync(request.TargetId, amount, description, _sessionLifetime.Token).ConfigureAwait(true);
                Balance = balance.Amount;
                var text = balance.Success
                    ? $"Paid L${amount:N0} to {request.TargetName}."
                    : $"The payment to {request.TargetName} was not confirmed.";
                AddSystemMessage(text, balance.Success ? ChatMessageKind.Notice : ChatMessageKind.Error);
                Announcer.Announce(text, balance.Success ? AnnouncementPriority.Polite : AnnouncementPriority.Assertive);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public ViewerNameFormat NameFormat => _settings.NameFormat;

        public event EventHandler? NameFormatChanged;

        public string FormatResidentName(string legacyName, string? username, string? displayName)
        {
            return ViewerNameFormatter.Format(legacyName, username, displayName, _settings.NameFormat);
        }

        public async Task<IReadOnlyDictionary<Guid, AvatarDisplayName>> GetDisplayNamesAsync(
            IReadOnlyList<Guid> agentIds,
            CancellationToken token)
        {
            var client = _session.Client;
            var result = new Dictionary<Guid, AvatarDisplayName>();
            if (client is null || agentIds.Count == 0)
            {
                return result;
            }

            foreach (var batch in agentIds.Distinct().Chunk(100))
            {
                var names = await client.Names.GetManyAsync(batch, token).ConfigureAwait(true);
                foreach (var name in names)
                {
                    result[name.AgentId] = name;
                }
            }

            return result;
        }

        /// <summary>
        /// Resolves legacy and display names for creators, owners, and other resident IDs shown in
        /// item windows. IDs that cannot be resolved are omitted so callers can fall back to the UUID.
        /// </summary>
        public async Task<IReadOnlyDictionary<Guid, string>> ResolveResidentNamesAsync(
            IReadOnlyCollection<Guid> agentIds,
            CancellationToken token)
        {
            var result = new Dictionary<Guid, string>();
            var ids = agentIds.Where(id => id != Guid.Empty).Distinct().ToArray();
            var client = _session.Client;
            if (client is null || ids.Length == 0)
            {
                return result;
            }

            IReadOnlyDictionary<Guid, AvatarDisplayName> displayNames = new Dictionary<Guid, AvatarDisplayName>();
            try
            {
                displayNames = await GetDisplayNamesAsync(ids, token).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Legacy names are still useful when the display-name service is unavailable.
            }

            try
            {
                var names = await client.Names.ResolveAgentNamesAsync(ids, token).ConfigureAwait(true);
                foreach (var name in names)
                {
                    if (string.IsNullOrWhiteSpace(name.FullName))
                    {
                        continue;
                    }

                    var display = displayNames.GetValueOrDefault(name.AgentId);
                    result[name.AgentId] = FormatResidentName(name.FullName, display?.Username, display?.DisplayName);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
            }

            return result;
        }

        public void RefreshNameFormatting()
        {
            foreach (var friend in Friends)
            {
                friend.RefreshNameFormat();
            }

            foreach (var avatar in NearbyAvatars)
            {
                avatar.RefreshNameFormat();
            }

            UpdateSelfName();
            SortFriends();
            NameAllChats();
            NameFormatChanged?.Invoke(this, EventArgs.Empty);
        }

        private void UpdateSelfName()
        {
            RegisterCrashReportIdentity();
            SelfName = ViewerNameFormatter.Format(_selfLegacyName, SelfUsername, _selfDisplayName, _settings.NameFormat);
        }

        public void ApplyPreferences()
        {
            _settings.Save();
            Announcer.ApplySettings(_settings);
            OnPropertyChanged(nameof(ReadsAloud));
            ApplyGridTimes();
            ApplyViewingPreferences();
            ApplyChatAlerts();
            ApplyChatFilter();
            ApplyWorldChatLines();
            ApplyReopenChats();
            ApplyKeepDrafts();
            NotifySoundPreferences();
            NotifyVoicePreferences();
            OnPropertyChanged(nameof(UiFontSize));
            OnPropertyChanged(nameof(CurrentWorldFrameRateCap));
            OnPropertyChanged(nameof(ChatFontSize));
            OnPropertyChanged(nameof(WorldChatFontSize));
            OnPropertyChanged(nameof(WorldQualityAuto));
            OnPropertyChanged(nameof(WorldVolumeLodBias));
            OnPropertyChanged(nameof(WorldShowNameTags));
            OnPropertyChanged(nameof(WorldBriefNameTags));
            OnPropertyChanged(nameof(WorldNameTagDistance));
            OnPropertyChanged(nameof(WorldUseChatBubbles));
            OnPropertyChanged(nameof(AutoReplaceEnabled));
            RefreshChatBubbleDirectory();
            ApplyDoNotDisturbResponse();
            ApplyRlvPreference();
            ApplyTalkAnimation();
            OnPropertyChanged(nameof(HidesBalance));
            OnPropertyChanged(nameof(ShownBalanceText));
            OnPropertyChanged(nameof(UsesMediaKeys));
            OnPropertyChanged(nameof(ShowsTaskbarState));
            ApplySoundOutput();
            _ = CheckConnectionCostAsync();
            if (IsConnected && _settings.LogChat != (_conversationLogPath is not null))
            {
                // Logging was switched on or off: start or stop the conversation log with it.
                _ = LoadConversationLogAsync();
            }

            OnPropertyChanged(nameof(ConversationLogEnabled));
            OnPropertyChanged(nameof(WorldTonemap));
            OnPropertyChanged(nameof(WorldCasSharpness));
            OnPropertyChanged(nameof(WorldAntiAliasing));
            OnPropertyChanged(nameof(ColorVisionMode));
            OnPropertyChanged(nameof(ColorVisionStrength));
            OnPropertyChanged(nameof(WorldDepthOfField));
            OnPropertyChanged(nameof(WorldScreenSpaceReflections));
            OnPropertyChanged(nameof(WorldAvatarImpostors));
            OnPropertyChanged(nameof(WorldAvatarMaxComplexity));
            OnPropertyChanged(nameof(WorldAvatarMaxAttachmentArea));
            OnPropertyChanged(nameof(WorldAvatarComplexityMode));
            OnPropertyChanged(nameof(ColorizeJellyDolls));
            OnPropertyChanged(nameof(AvatarRenderModes));
            _jellyScanKey = InvalidJellyScanKey;
            RefreshJellyAvatars();
            RefreshNameFormatting();
            if (_session.Client is { } client)
            {
                client.MaximumNeighborRegions = NeighborRegionLimit;
                OnPropertyChanged(nameof(NearbyRegionsSummary));
                UpdateMapProjection();
            }

            PreferencesApplied?.Invoke(this, EventArgs.Empty);
            Announcer.Announce("Preferences saved.", AnnouncementPriority.Polite);
        }

        private void ReportError(Exception exception)
        {
            if (exception is RemoteTeleportException { Code: RemoteTeleportException.Cancelled } or RemoteTeleportException { RefusedRating: not null })
            {
                // The user called it off, and the cancelled event has said so; a refused rating has its own question
                return;
            }

            var message = ErrorText.Describe(exception);
            StatusDetail = message;
            if (exception is not RlvRestrictedException)
            {
                // A refusal by RLV has its own notice (OnRlvActionBlocked)
                AddSystemMessage(message, ChatMessageKind.Error);
            }

            Announcer.Announce(message, AnnouncementPriority.Assertive);
        }

        /// <summary>Adds a viewer notice to the nearby transcript for dialog and menu actions.</summary>
        public void AddSystemNotice(string text, ChatMessageKind kind = ChatMessageKind.Notice)
        {
            if (IsConnected == false)
            {
                // The sign-in form covers the chat
                StatusDetail = text;
            }

            AddSystemMessage(text, kind);
        }

        internal void AddSystemMessage(string text, ChatMessageKind kind, string senderName = "System", bool overWorld = true)
        {
            var message = ChatMessage.Create(
                TrueTime.Now,
                Guid.Empty,
                senderName,
                text,
                kind,
                isOwn: false,
                _settings,
                contextName: null);
            _nearbyConversation.AddMessage(message, markUnread: false, isActive: true);
            if (overWorld == true)
            {
                ShowOverWorld(_nearbyConversation, message);
            }

            CheckChatAlert(message);
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed == true)
            {
                return;
            }

            _disposed = true;
            NoteSignedOut();
            _editorLink?.Stop();
            _worldTextureAssets.TextureUpgraded -= OnTextureUpgraded;
            TextureColors.Shared.Flush();
            RenderScene.TexturePayloadReleased -= _worldTextureAssets.NotePayloadReleased;
            _fixtureEditTimer?.Stop();
            _worldTimer.Stop();
            _audioTimer.Stop();
            _audio.Dispose();
            _lodScanTimer.Stop();
            _avatarAnimationTimer.Stop();
            _environmentTransitionTimer.Stop();
            _radarTimer.Stop();
            _groupRosterSyncTimer.Stop();
            StopAvatarAnimationWorker();
            lock (_avatarStateLock)
            {
                _avatarSessionEpoch++;
                RenderScene.Clear();
                _sceneLocalIds.RetainRegions(static _ => false);
            }
            ClearCategoryBeacons();
            _session.ClientEventReceived -= OnClientEvent;
            _session.SubscriptionFaulted -= OnSubscriptionFaulted;
            _connectCancellation?.Cancel();
            _connectCancellation?.Dispose();
            // Cancelled but not disposed: the teardown below is awaited, and a frame or timer callback that still
            // runs meanwhile reads _sessionLifetime.Token, which throws on a disposed source and took the process
            // down on window close (UpdateAgentLookAt). A source without a timer or wait handle holds nothing to free.
            _sessionLifetime.Cancel();
            // Voice first: its logout break needs the session's capabilities.
            await DisposeVoiceAsync().ConfigureAwait(false);
            await _session.TeardownAsync().ConfigureAwait(false);
            Announcer.Dispose();
        }

        private readonly record struct LastLocation(ulong RegionHandle, int CellX, int CellY);
    }
}
