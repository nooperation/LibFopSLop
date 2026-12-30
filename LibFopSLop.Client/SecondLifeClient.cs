using System.Net;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Udp;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed class SecondLifeClient : IAsyncDisposable
    {
        private readonly Lock _gate = new();
        private readonly ClientEventHub _events = new();

        private readonly SessionServices _services;
        private readonly GridHttp? _http;
        private readonly Task _namesLoaded;
        private readonly bool _receiveNearbyChat;
        private bool? _autoAcceptConferenceInvitations;
        private bool? _autoFetchConferenceHistory;
        private int _throttleBandwidthKbps = SimMessages.DefaultThrottleKbps;
        private ClientSession? _session;
        private Task? _disposal;

        public AppearanceClient Appearance { get; }
        public AnimationsClient Animations { get; }
        public MapClient Map { get; }
        public MoneyClient Money { get; }
        public AvatarClient Avatar { get; }
        public CapabilitiesClient Capabilities { get; }
        public FeaturesClient Features { get; }
        public ChatClient Chat { get; }
        public FriendsClient Friends { get; }
        public GestureClient Gestures { get; }
        public GroupsClient Groups { get; }
        public InventoryClient Inventory { get; }
        public MovementClient Movement { get; }
        public GameControlClient GameControl { get; }
        public VoiceClient Voice { get; }
        public NamesClient Names { get; }
        public ObjectsClient Objects { get; }

        /// <summary>Saves own objects as data and builds them again.</summary>
        public Blueprints.BlueprintsClient Blueprints { get; }
        public ScriptsClient Scripts { get; }
        public SoundClient Sounds { get; }
        public ViewerEffectsClient Effects { get; }
        public TeleportClient Teleport { get; }
        public UploadsClient Uploads { get; }
        public DiagnosticsClient Diagnostics { get; }
        public ParcelClient Parcels { get; }
        public EnvironmentClient Environment { get; }
        public RegionsClient Regions { get; }
        public CameraClient Camera { get; }
        public AgentClient Agent { get; }
        public DirectoryClient Directory { get; }
        public CallingCardsClient CallingCards { get; }
        public ExperiencesClient Experiences { get; }
        public XferClient Xfers { get; }
        public MarketplaceClient Marketplace { get; }

        /// <summary>RestrainedLove (RLV) command handling; off until <see cref="RlvClient.Enabled"/> is set.</summary>
        public RlvClient Rlv { get; }

        internal bool DisplayNamesEnabled => _services.EnableDisplayNames;

        /// <summary>The effective disk-cache configuration, or null when persistent caching is disabled.</summary>
        public AssetCacheOptions? AssetCache => _services.AssetCache?.Options;

        /// <summary>Removes persisted asset bytes. In-flight downloads can populate the cache again.</summary>
        public Task ClearAssetCacheAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            return _services.AssetCache?.ClearAsync(cancellationToken) ?? Task.CompletedTask;
        }

        /// <summary>Removes the persisted bytes of these assets, so that the next request for each downloads it again.</summary>
        public Task ForgetAssetsAsync(ViewerAssetType type, IEnumerable<Guid> assetIds, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(assetIds);
            ThrowIfDisposed();
            return _services.AssetCache is not { } cache
                ? Task.CompletedTask
                : Task.Run(
                    () =>
                    {
                        foreach (var assetId in assetIds)
                        {
                            cache.Remove(type, assetId);
                        }
                    },
                    cancellationToken);
        }

        internal Task<byte[]> GetCachedAssetAsync(ViewerAssetType type, Guid assetId, Func<CancellationToken, Task<byte[]>> download, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return _services.AssetCache?.GetOrDownloadAsync(type, assetId, download, token) ?? download(token);
        }

        /// <summary>True when the login response advertised the server-baked avatar texture service.</summary>
        public bool HasAppearanceService => GetConnectedSession().CurrentLogin?.AppearanceService is not null;

        /// <summary>The top-level login response field names; useful for diagnosing missing grid features.</summary>
        public IReadOnlyList<string> LoginResponseFields => GetConnectedSession().CurrentLogin?.ResponseFields ?? Array.Empty<string>();

        public string GetAppearanceServiceStatus()
        {
            return GetConnectedSession().CurrentLogin?.AppearanceServiceStatus ?? "absent";
        }

        public string? GetAppearanceServiceHost()
        {
            return GetConnectedSession().CurrentLogin?.AppearanceServiceHost;
        }

        private int _maximumNeighborRegions = 8;

        /// <summary>
        /// The SOCKS 5 proxy for the UDP traffic of the next connection. Web requests have <see cref="NetworkProxy"/>; voice
        /// always goes directly.
        /// </summary>
        public SocksProxy? Proxy { get; set; }

        /// <summary>
        /// The local port the simulators send to. Not the one asked for in the constructor when that was taken; 0 without a
        /// socket of its own.
        /// </summary>
        public int LocalUdpPort { get; }

        /// <summary>
        /// Maximum neighbouring simulator circuits that may stay open for child-region avatar and
        /// object updates. Zero keeps only the agent's current region. Changes apply live.
        /// </summary>
        public int MaximumNeighborRegions
        {
            get => _maximumNeighborRegions;
            set
            {
                var clamped = Math.Clamp(value, 0, 32);
                _maximumNeighborRegions = clamped;
                lock (_gate)
                {
                    _session?.SetMaximumNeighborRegions(clamped);
                }
            }
        }

        /// <summary>
        /// For a client that shows no world: the object cache keeps the objects of a region in its file only, and in
        /// memory what a simulator may ask for (<see cref="ObjectDiskCache.KeepsIndexOnly"/>). Changes apply live.
        /// </summary>
        public bool ObjectCacheKeepsIndexOnly
        {
            get => _services.ObjectCache is ObjectDiskCache { KeepsIndexOnly: true };
            set
            {
                if (_services.ObjectCache is ObjectDiskCache cache)
                {
                    cache.KeepsIndexOnly = value;
                }
            }
        }

        /// <summary>
        /// Total simulator bandwidth requested with AgentThrottle, in Kbps. The default channel shares
        /// (Resend, Land, Wind, Cloud, Task, Texture, Asset) scale proportionally. Applies at the next connect.
        /// </summary>
        public int ThrottleBandwidthKbps
        {
            get => _throttleBandwidthKbps;
            set => _throttleBandwidthKbps = Math.Clamp(value, 50, 10000);
        }

        /// <summary>Draw distance in metres sent in the first AgentUpdate on the next connect.</summary>
        public float InitialDrawDistance
        {
            get => _initialDrawDistance;
            set => _initialDrawDistance = ValidateDrawDistance(value);
        }

        private float _initialDrawDistance = 256f;

        internal static float ValidateDrawDistance(float meters)
        {
            if (!float.IsFinite(meters) || meters <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(meters), meters, "A positive draw distance is required.");
            }

            return meters;
        }

        /// <summary>
        /// When enabled, a text-conference invitation from a non-muted sender is accepted automatically, matching
        /// LLViewerChatterBoxInvitation's accept POST (llimview.cpp:4358-4440). Off by default so callers can keep
        /// using the explicit <see cref="ChatClient.AcceptConferenceAsync"/> flow.
        /// </summary>
        public bool AutoAcceptConferenceInvitations
        {
            get => _autoAcceptConferenceInvitations ?? _services.AutoAcceptConferenceInvitations;
            set => _autoAcceptConferenceInvitations = value;
        }

        /// <summary>
        /// When enabled (the viewer's FetchGroupChatHistory default), a conference start reply carrying
        /// session_info triggers a fetch-history POST and a <see cref="ConferenceHistoryReceivedEvent"/>.
        /// </summary>
        public bool AutoFetchConferenceHistory
        {
            get => _autoFetchConferenceHistory ?? _services.AutoFetchConferenceHistory;
            set => _autoFetchConferenceHistory = value;
        }

        public SecondLifeClient(bool receiveNearbyChat = true) : this(receiveNearbyChat, enableDisplayNames: false)
        {
        }

        public SecondLifeClient(bool receiveNearbyChat, bool enableDisplayNames, bool receiveSimulatorEvents = false,
            IEnumerable<string>? additionalCapabilities = null, IAgentPreferencesStore? agentPreferencesStore = null, AssetCacheOptions? assetCacheOptions = null,
            ObjectCacheOptions? objectCacheOptions = null, int localUdpPort = 0, string? nameCachePath = null,
            string? muteCacheDirectory = null) : this(
                CreateServices(enableDisplayNames, receiveSimulatorEvents, additionalCapabilities, agentPreferencesStore, assetCacheOptions, objectCacheOptions, localUdpPort, nameCachePath, muteCacheDirectory),
                receiveNearbyChat, ownsHttp: true)
        {
        }

        /// <summary>
        /// Inputs queued for the session reader. A large value during a region load means the reader is
        /// behind the simulator and the queue itself is retaining datagram buffers.
        /// </summary>
        public int InboxPending
        {
            get
            {
                lock (_gate)
                {
                    return _session?.InboxPending ?? 0;
                }
            }
        }

        internal ClientSession GetConnectedSession()
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposal is not null, this);
                if (_session is null || _session.Connected.IsCompletedSuccessfully == false || _session.Finished.IsCompleted)
                {
                    throw new InvalidOperationException("This operation requires a connected session.");
                }

                return _session;
            }
        }

        /// <summary>The current session in any state (connecting, between regions, closing), or null.</summary>
        internal ClientSession? GetActiveSessionOrNull()
        {
            lock (_gate)
            {
                return _disposal is null ? _session : null;
            }
        }

        /// <summary>
        /// The session, also while it is still signing in. The first region's events reach their readers a moment before
        /// <see cref="ClientSession.Connected"/> is set, and what they ask of the session's own tables is known by then.
        /// </summary>
        internal ClientSession GetStartedSession()
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposal is not null, this);
                return _session is { } session && session.Finished.IsCompleted == false
                    ? session
                    : throw new InvalidOperationException("This operation requires a connected session.");
            }
        }

        internal ClientSession? GetConnectedSessionOrNull()
        {
            lock (_gate)
            {
                return _disposal is null && _session is { } session
                    && session.Connected.IsCompletedSuccessfully && session.Finished.IsCompleted == false
                    ? session : null;
            }
        }

        internal void ThrowIfDisposed()
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposal is not null, this);
            }
        }

        internal SecondLifeClient(SessionServices services) : this(services, receiveNearbyChat: true, ownsHttp: false)
        {
        }

        private SecondLifeClient(SessionServices services, bool receiveNearbyChat, bool ownsHttp)
        {
            _services = services.AssetCacheOptions is { Enabled: true } options
                ? services with { AssetCache = new AssetDiskCache(options, diagnostic => _events.TryWrite(diagnostic)) }
                : services;
            _http = ownsHttp ? services.CapabilitiesHttp : null;
            _namesLoaded = _services.Names is { } names ? Task.Run(names.Load) : Task.CompletedTask;
            LocalUdpPort = services.Hub?.LocalEndPoint.Port ?? 0;
            _receiveNearbyChat = receiveNearbyChat;
            _maximumNeighborRegions = Math.Clamp(services.MaximumNeighborRegions, 0, 32);
            Appearance = new AppearanceClient(this);
            Animations = new AnimationsClient(this);
            Map = new MapClient(this);
            Money = new MoneyClient(this);
            Avatar = new AvatarClient(this);
            Capabilities = new CapabilitiesClient(this);
            Features = new FeaturesClient(this);
            Chat = new ChatClient(this);
            Friends = new FriendsClient(this);
            Gestures = new GestureClient(this);
            Groups = new GroupsClient(this);
            Inventory = new InventoryClient(this);
            Movement = new MovementClient(this);
            GameControl = new GameControlClient(this);
            Voice = new VoiceClient(this);
            Names = new NamesClient(this);
            Objects = new ObjectsClient(this);
            Blueprints = new Blueprints.BlueprintsClient(this);
            Scripts = new ScriptsClient(this);
            Sounds = new SoundClient(this);
            Effects = new ViewerEffectsClient(this);
            Teleport = new TeleportClient(this);
            Uploads = new UploadsClient(this);
            Diagnostics = new DiagnosticsClient(this);
            Parcels = new ParcelClient(this);
            Environment = new EnvironmentClient(this);
            Regions = new RegionsClient(this);
            Camera = new CameraClient(this);
            Agent = new AgentClient(this);
            Directory = new DirectoryClient(this);
            CallingCards = new CallingCardsClient(this);
            Experiences = new ExperiencesClient(this);
            Xfers = new XferClient(this);
            Marketplace = new MarketplaceClient(this);
            Rlv = new RlvClient(this);
        }

        private static SessionServices CreateServices(bool enableDisplayNames, bool receiveSimulatorEvents, IEnumerable<string>? additionalCapabilities, IAgentPreferencesStore? agentPreferencesStore, AssetCacheOptions? assetCacheOptions, ObjectCacheOptions? objectCacheOptions, int localUdpPort, string? nameCachePath, string? muteCacheDirectory)
        {
            var cacheOptions = assetCacheOptions ?? new AssetCacheOptions();
            if (cacheOptions.Enabled)
            {
                cacheOptions = cacheOptions.Normalize();
            }
            var requested = additionalCapabilities?.ToArray();
            var http = new GridHttp();
            // One unconnected socket for every simulator so neighbour and teleport destinations can reach the agent.
            var hub = new DatagramHub(localUdpPort);
            // The viewer announces the UDP listen port on every capability request so uploads bind to the agent.
            http.UdpListenPort = hub.LocalEndPoint.Port;
            var objectCache = objectCacheOptions is { Enabled: true } && string.IsNullOrWhiteSpace(objectCacheOptions.Directory) == false
                ? new ObjectDiskCache(objectCacheOptions)
                : null;
            return new SessionServices(
                http.LoginAsync,
                http.GrantSeedAsync,
                hub.Open,
                TrueTime.Provider,
                http,
                enableDisplayNames,
                receiveSimulatorEvents,
                requested,
                hub,
                muteCacheDirectory ?? Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "LibFopSLop", "mute"),
                AutoFetchConferenceHistory: true,
                HoldQuestionsUntilMutesAreKnown: true,
                AgentPreferencesStore: agentPreferencesStore,
                AssetCacheOptions: cacheOptions,
                ObjectCache: objectCache,
                Names: new NameCache(TrueTime.Provider, nameCachePath));
        }

        /// <summary>Completes only after the simulator confirms initial region entry.</summary>
        public Task ConnectAsync(string username, string password, string start = "last", CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(password);
            cancellationToken.ThrowIfCancellationRequested();
            return ConnectAsync(username, LoginCredential.FromPassword(password), start, cancellationToken);
        }

        /// <summary>The proof of an answered multi-factor challenge from this session's login; empty when none was needed.</summary>
        public string MultifactorHash
        {
            get
            {
                lock (_gate)
                {
                    return _session?.MultifactorHash ?? string.Empty;
                }
            }
        }

        /// <summary>Connects using a precomputed credential and completes after initial region entry.</summary>
        public Task ConnectAsync(string username, LoginCredential credential, string start = "last", CancellationToken cancellationToken = default)
        {
            return ConnectAsync(username, credential, start, LoginAnswers.None, cancellationToken);
        }

        /// <summary>
        /// Connects with answers to the grid's questions. A question ends an attempt with a <see cref="ConnectionException"/>
        /// whose inner <see cref="GridException"/> has the code <see cref="GridErrorCode.MfaRequired"/>,
        /// <see cref="GridErrorCode.TermsRequired"/> or <see cref="GridErrorCode.CriticalMessageRequired"/> and the text to show.
        /// </summary>
        public Task ConnectAsync(string username, LoginCredential credential, string start, LoginAnswers answers, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(answers);
            ArgumentException.ThrowIfNullOrWhiteSpace(username);
            ArgumentNullException.ThrowIfNull(credential);
            ArgumentException.ThrowIfNullOrWhiteSpace(start);
            cancellationToken.ThrowIfCancellationRequested();

            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposal is not null, this);
                if (_session is not null && !_session.Finished.IsCompleted)
                {
                    throw new InvalidOperationException("A session is already active or closing.");
                }

                var login = _services.CapabilitiesHttp is { } http && ReferenceEquals(answers, LoginAnswers.None) == false
                    ? (name, secret, location, token) => http.LoginAsync(name, secret, location, answers, token)
                    : _services.Login;
                _session = new ClientSession(
                    _services with
                    {
                        Login = _services.Hub is { } hub ? LoginThroughProxy(login, hub, Proxy) : login,
                        AutoAcceptConferenceInvitations = _autoAcceptConferenceInvitations ?? _services.AutoAcceptConferenceInvitations,
                        AutoFetchConferenceHistory = _autoFetchConferenceHistory ?? _services.AutoFetchConferenceHistory,
                        MaximumNeighborRegions = _maximumNeighborRegions,
                        ThrottleBandwidthKbps = _throttleBandwidthKbps,
                        InitialDrawDistance = _initialDrawDistance,
                    },
                    _events, _receiveNearbyChat, username, credential, start, Chat.ContainsMuted, cancellationToken);
                Gestures.ResetForSession();
                _session.KnownGesture = Gestures.FindParsed;
                _session.AutoResponsePermitted = Rlv.PermitsAutoResponse;
                _session.SessionInvitationPermitted = Rlv.PermitsSessionInvitation;
                _session.WearNewClothingPermitted = Rlv.PermitsWearNewClothingAsync;
                _session.RegionReady = Effects.SendHeldRows;
                return _session.Connected;
            }
        }

        // The proxy comes first: without it the region that the login names could not be reached
        private static Func<string, LoginCredential, string, CancellationToken, Task<LoginData>> LoginThroughProxy(
            Func<string, LoginCredential, string, CancellationToken, Task<LoginData>> login,
            DatagramHub hub,
            SocksProxy? proxy)
        {
            return async (name, secret, location, token) =>
            {
                hub.UseRelay(proxy is null ? null : await SocksRelay.ConnectAsync(proxy, token).ConfigureAwait(false));
                return await login(name, secret, location, token).ConfigureAwait(false);
            };
        }

        internal ClientSession GetActiveSession()
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposal is not null, this);
                if (_session is null || _session.Finished.IsCompleted)
                {
                    throw new InvalidOperationException("No active session.");
                }

                return _session;
            }
        }

        /// <summary>Initiates logout. Cancellation stops waiting, not the bounded cleanup.</summary>
        public Task<LogoutOutcome> DisconnectAsync(CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (_session is null)
                {
                    return Task.FromResult(LogoutOutcome.NotConnected);
                }

                _session.RequestDisconnect();
                return _session.Finished.WaitAsync(cancellationToken);
            }
        }

        /// <summary>A single-consumer stream. The oldest buffered events may be dropped if the consumer falls behind.</summary>
        public IAsyncEnumerable<ClientEvent> ReadEventsAsync(CancellationToken cancellationToken = default)
        {
            return _events.Reader.ReadAllAsync(cancellationToken);
        }

        /// <summary>Subscribes immediately to future events assignable to T. A slow subscription ends with an error rather than silently losing events.</summary>
        public EventSubscription<T> Subscribe<T>(int capacity = 512) where T : ClientEvent
        {
            return _events.Subscribe<T>(capacity);
        }

        public ValueTask DisposeAsync()
        {
            lock (_gate)
            {
                _disposal ??= DisposeCoreAsync(_session);
                return new ValueTask(_disposal);
            }
        }

        private async Task DisposeCoreAsync(ClientSession? session)
        {
            Rlv.Stop();
            if (session is not null)
            {
                session.RequestDisconnect();
                await session.Finished.ConfigureAwait(false);
            }

            await _namesLoaded.ConfigureAwait(false);
            _services.Names?.Save();
            _http?.Dispose();
            if (_http is not null && _services.ObjectCache is IDisposable objectCache)
            {
                objectCache.Dispose();
            }
            _services.AssetCache?.Dispose();
            _services.Hub?.Dispose();
            _events.TryComplete();
        }
    }

    internal sealed record SessionServices(
        Func<string, LoginCredential, string, CancellationToken, Task<LoginData>> Login,
        Func<LoginData, CancellationToken, Task> GrantSeed,
        Func<IPEndPoint, IDatagramTransport> OpenTransport,
        TimeProvider Time,
        GridHttp? CapabilitiesHttp = null,
        bool EnableDisplayNames = false,
        bool ReceiveSimulatorEvents = false,
        IReadOnlyList<string>? AdditionalCapabilities = null,
        DatagramHub? Hub = null,
        string? MuteCacheDirectory = null,
        string DisplayNameLanguage = "en",
        bool AutoAcceptConferenceInvitations = false,
        bool AutoFetchConferenceHistory = false,
        int MaximumNeighborRegions = 8,
        int ThrottleBandwidthKbps = SimMessages.DefaultThrottleKbps,
        IAgentPreferencesStore? AgentPreferencesStore = null,
        AssetCacheOptions? AssetCacheOptions = null,
        AssetDiskCache? AssetCache = null,
        IObjectCacheStore? ObjectCache = null,
        float InitialDrawDistance = 256f,
        NameCache? Names = null,
        bool HoldQuestionsUntilMutesAreKnown = false);
}
