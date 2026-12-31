using System.Net.Sockets;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Udp;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private static readonly TimeSpan s_tickInterval = TimeSpan.FromMilliseconds(100);
        private static readonly TimeSpan s_startupTimeout = TimeSpan.FromSeconds(55);
        private static readonly TimeSpan s_logoutTimeout = TimeSpan.FromSeconds(6);
        private static readonly TimeSpan s_pingInterval = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan s_idleTimeout = CircuitHealth.LongestSilence;
        private const int ChatLimit = 32;
        private const int StartupChatLimit = 32;

        /// <summary>
        /// Owner-say lines starting with <c>@</c> (RLV commands from worn attachments) are held apart, up to this many,
        /// so a burst of them at login is not cut to the general limit; RLV viewers keep every one (rlvhandler.cpp).
        /// </summary>
        private const int StartupCommandLimit = 512;

        private readonly SessionServices _services;
        private readonly SceneTracker _scene;
        private readonly DisplayNameController _names;
        internal GroupAdministration GroupAdministration { get; }
        private readonly ClientEventHub _events;
        private readonly bool _receiveNearbyChat;
        private readonly Func<Guid, bool> _isChatMuted;
        private readonly Channel<Input> _inbox = Channel.CreateUnbounded<Input>(new UnboundedChannelOptions { SingleReader = true });
        private int _inboxPending;

        /// <summary>
        /// Inputs queued for the session reader. A large value during a region load means the packet
        /// reader is falling behind the simulator and the queue is holding reference-type datagram
        /// buffers; /memory reports it so that backlog is not mistaken for a scene leak.
        /// </summary>
        public int InboxPending => Volatile.Read(ref _inboxPending);

        private bool WriteInbox(Input input)
        {
            if (_inbox.Writer.TryWrite(input) == false)
            {
                return false;
            }

            Interlocked.Increment(ref _inboxPending);
            return true;
        }
        private readonly Channel<Output> _outbox = Channel.CreateBounded<Output>(
            new BoundedChannelOptions(256)
            {
                SingleReader = true,
                SingleWriter = true,
            });
        private readonly CancellationTokenSource _stop = new();
        private readonly TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private ReliableCircuit _circuit = new();
        private readonly MovementController _motion;
        private readonly ChatInFlight _chatInFlight = new();
        private readonly Queue<NearbyChatEvent> _startupChat = new();
        private readonly HashSet<byte> _pingsInFlight = [];
        private readonly CancellationToken _connectCancellation;
        private readonly long _started;

        private IDatagramTransport? _transport;
        private LoginData? _login;
        private LiveInventoryFolders? _personalFolders;
        private LiveInventoryFolders? _libraryFolders;
        private readonly int _throttleBandwidthKbps;

        /// <summary>The accepted login, including the inventory root and standard folders; null before login.</summary>
        internal LoginData? CurrentLogin => _login;

        /// <summary>ObjectUpdateCached probes restored from the persistent object cache.</summary>
        internal long ObjectCacheHits => Objects.ObjectCacheHits;

        internal (int Regions, int Rows) ObjectCacheInMemory => (_services.ObjectCache as ObjectDiskCache)?.InMemory ?? default;

        internal int ObjectCacheRowsWithObjects => (_services.ObjectCache as ObjectDiskCache)?.RowsWithObjects ?? 0;

        internal (long Fills, long LostRows) ObjectCacheRefilled => (_services.ObjectCache as ObjectDiskCache)?.Refilled ?? default;

        /// <summary>ObjectUpdateCached probes that required a simulator request.</summary>
        internal long ObjectCacheMisses => Objects.ObjectCacheMisses;

        /// <summary>ObjectUpdateCached rows probed by the simulator this session.</summary>
        internal long CachedRowsReceived => Objects.CachedRowsReceived;

        /// <summary>Inbound object-property messages the client does not apply yet.</summary>
        internal UnhandledObjectMessages UnhandledMessages => Objects.UnhandledMessages;
        private ConnectionStage _stage = ConnectionStage.Authenticating;
        private uint? _useCircuit;
        private uint? _handshake;
        private string _regionName = string.Empty;
        private SimRegionHandshake? _regionHandshake;
        private ulong _regionFlags;
        private uint _regionObjectCapacity;
        private byte _regionSimAccess;
        private float _regionWaterHeight;
        private float _regionBillableFactor;
        private Guid _regionId;
        private uint? _movementRequest;
        private StrongBox<Movement>? _arrivedAt;
        private bool _circuitConfirmed;
        private bool _handshakeConfirmed;
        private bool _movementRequestAcknowledged;
        private bool _movementRequestExpired;
        private long _datagramsReceived;
        private long _malformedDatagrams;
        private long _duplicateDatagrams;
        private long _explicitAckDatagrams;
        private long _pingDatagrams;
        private long _alertDatagrams;
        private long _otherDatagrams;
        private long _invalidHandshakes;
        private long _invalidMovementReplies;
        private long _mismatchedMovementReplies;
        private long _invalidLogoutReplies;
        private bool _ready;
        private bool _everReady;
        private int _regionCircuitGeneration;
        private TimeSpan _regionReadyDeadline;
        private bool _closing;
        private bool _logoutReply;
        private LogoutOutcome? _outcome;
        private TimeSpan _logoutDeadline;
        private TimeSpan _nextPing;
        private static readonly TimeSpan s_circuitHealthInterval = TimeSpan.FromMilliseconds(250);
        private TimeSpan? _circuitHealthPublishedAt;
        private CircuitHealth _circuitHealth = new(null, 0, 0, 0);

        /// <summary>The latest circuit health snapshot (refreshed at 4 Hz by the session tick).</summary>
        internal CircuitHealth GetCircuitHealth() => Volatile.Read(ref _circuitHealth);

        // Traffic of circuits that have closed (replaced agent circuits, closed neighbour links), so the totals in
        // CircuitHealth never decrease. Neighbour links close on their own threads, hence Interlocked.
        private long _retiredPacketsIn;
        private long _retiredPacketsOut;
        private long _retiredBytesIn;
        private long _retiredBytesOut;

        private void RetireCircuitTraffic(long packetsIn, long packetsOut, long bytesIn, long bytesOut)
        {
            Interlocked.Add(ref _retiredPacketsIn, packetsIn);
            Interlocked.Add(ref _retiredPacketsOut, packetsOut);
            Interlocked.Add(ref _retiredBytesIn, bytesIn);
            Interlocked.Add(ref _retiredBytesOut, bytesOut);
        }

        private long SumNeighbors(Func<NeighborRegionLink, long> read)
        {
            long total = 0;
            foreach (var link in _neighbors.Values)
            {
                total += read(link);
            }

            return total;
        }
        private TimeSpan _lastPingReply;
        private long _refusedSends;
        private byte _pingId;

        private int _tickQueued;
        private int _sendPumpStarted;
        private int _promoting;
        private int _disconnectQueued;
        private int _queuedChat;
        private int _typing;

        /// <summary>
        /// Where the region said the avatar is. Kept as an object of its own: a struct of another library inside this class
        /// makes the runtime compile at each start what was compiled ahead (docs/android-todo.md, PH35).
        /// </summary>
        private Movement? ArrivedAt
        {
            get => _arrivedAt?.Value;
            set => _arrivedAt = value is { } movement ? new StrongBox<Movement>(movement) : null;
        }

        public ClientSession(
            SessionServices services,
            ClientEventHub events,
            bool receiveNearbyChat,
            string username,
            LoginCredential credential,
            string start,
            Func<Guid, bool> isChatMuted,
            CancellationToken cancellationToken)
        {
            _services = services;
            _nameCache = services.Names ?? new NameCache(services.Time);
            _maximumNeighborRegions = Math.Clamp(services.MaximumNeighborRegions, 0, 32);
            _throttleBandwidthKbps = Math.Clamp(services.ThrottleBandwidthKbps, 50, 10000);
            _scene = new SceneTracker(() => _login?.Agent ?? Guid.Empty, update => events.TryWrite(update));
            _names = new DisplayNameController(this);
            Objects = new ObjectController(() => _login!, () => _activeGroup?.GroupId ?? Guid.Empty, _stop.Token, services.Time, QueueObjectPacketAsync,
                (region, kind, body, reliable, token) => QueuePacketToRegionAsync(region, kind, body, reliable, token),
                update => events.TryWrite(update),
                async (id, ct) => (ObjectPhysicsSnapshot?)await ReadObjectPhysicsAsync(id, ct).ConfigureAwait(false),
                GetTrashId,
                group => _groupMemberships.TryGetValue(group, out var membership) ? membership.GroupPowers : 0,
                id => _objectAnimations.TryRemove(id, out _),
                services.ObjectCache,
                avatarLocalId: () => _avatarLocalId);
            Objects.CachedObjectRestored = RestoreCachedMaterialOverride;
            Objects.ReadPhysicsOfParts = GetObjectPhysicsResultsAsync;
            Objects.OwnAttachmentRemoved = OnOwnAttachmentRemoved;
            GroupAdministration = new GroupAdministration(() => _login!, () => GetRegionContext().Token, QueueGroupCommandAsync, QueueGroupPacketAsync,
                update => events.TryWrite(update), GetKnownGroupMemberIds);
            _events = events;
            _receiveNearbyChat = receiveNearbyChat;
            _isChatMuted = isChatMuted;
            _accountName = username.Trim().Replace('.', ' ').Replace('_', ' ');
            if (!_accountName.Contains(' '))
            {
                _accountName += " Resident";
            }

            _connectCancellation = cancellationToken;
            _started = services.Time.GetTimestamp();
            _scriptPermissions = new ScriptPromptStore<(Guid, Guid), ScriptPermissionRequest>(
                "ScriptPermission",
                services.Time,
                () => Now,
                (id, code) => events.TryWrite(new ScriptPermissionRequestClosedEvent(id, code)),
                code => events.TryWrite(new ScriptPermissionDiagnosticEvent(code)));
            _scriptDialogs = new ScriptPromptStore<(Guid, int), ScriptDialogRequest>(
                "ScriptDialog",
                services.Time,
                () => Now,
                (id, code) => events.TryWrite(new ScriptDialogRequestClosedEvent(id, code)),
                code => events.TryWrite(new ScriptDialogDiagnosticEvent(code)),
                // The viewer stacks dialogs from the same object and channel; it does not replace the older one.
                supersedeExisting: false);
            _directoryPeople = new QuietReplyAccumulator<Guid, SimDirPerson>(services.Time);
            _directoryGroups = new QuietReplyAccumulator<Guid, SimDirGroup>(services.Time);
            _directoryPlaces = new QuietReplyAccumulator<Guid, SimDirPlace>(services.Time);
            _directoryEvents = new QuietReplyAccumulator<Guid, SimDirEvent>(services.Time);
            _directoryClassifieds = new QuietReplyAccumulator<Guid, SimDirClassified>(services.Time);
            _legacyPickerSearches = new QuietReplyAccumulator<Guid, SimAvatarPickerName>(services.Time);
            _placesQueries = new QuietReplyAccumulator<Guid, SimPlaceRow>(services.Time);
            _motion = new MovementController(this);

            Finished = Task.Run(() => RunAsync(username, credential, start));
        }

        private CancellationToken _stopToken => _stop.Token;
        private TimeSpan Now => _services.Time.GetElapsedTime(_started);

        public Task Connected => _connected.Task;
        public Task<LogoutOutcome> Finished { get; }

        public Task QueueMotionAsync(MotionCommand command, MovementControls controls, TimeSpan? duration, bool enabled, CancellationToken token)
        {
            return _motion.QueueMotionAsync(command, controls, duration, enabled, token);
        }

        /// <summary>Whether the agent is in flight mode, as the movement controller last set it.</summary>
        internal bool IsAgentFlying()
        {
            return _motion.Flying;
        }

        internal Task TurnTowardAsync(Vector3 direction, CancellationToken token)
        {
            if (direction.LengthSquared() < 0.000001f
                || float.IsFinite(direction.X) == false
                || float.IsFinite(direction.Y) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(direction), direction, "A finite horizontal direction is required.");
            }

            if (_ready == false || _closing == true)
            {
                throw new InvalidOperationException("Turning requires a ready session.");
            }

            return _motion.QueueTurnToAsync(direction, token);
        }

        /// <summary>
        /// Mouselook facing: sets the body yaw and look pitch (radians) and sends one AgentUpdate.
        /// </summary>
        internal Task SetLookAsync(float yaw, float pitch, CancellationToken token)
        {
            if (float.IsFinite(yaw) == false || float.IsFinite(pitch) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(yaw), "A finite look direction is required.");
            }

            if (_ready == false || _closing == true)
            {
                throw new InvalidOperationException("Setting the look direction requires a ready session.");
            }

            return _motion.QueueSetLookAsync(yaw, pitch, token);
        }

        /// <summary>
        /// Turns the body by a yaw delta, keeping pitch, and sends one AgentUpdate. LLAgent::yaw ignores the
        /// rotation while a script holds either yaw control (llagent.cpp:1524-1530,3502-3506).
        /// </summary>
        internal Task YawAsync(float deltaYaw, CancellationToken token)
        {
            if (float.IsFinite(deltaYaw) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(deltaYaw), "A finite yaw delta is required.");
            }

            if (_ready == false || _closing == true)
            {
                throw new InvalidOperationException("Turning requires a ready session.");
            }

            return _motion.QueueYawAsync(deltaYaw, token);
        }

        /// <summary>Scales the held turn and look rates (0-1 of 90 degrees/s); analog input sets its deflection.</summary>
        internal void SetTurnRates(float yaw, float pitch)
        {
            static float Rate(float value, string name) => float.IsFinite(value)
                ? Math.Clamp(value, 0f, 2f)
                : throw new ArgumentOutOfRangeException(name, "A finite rate is required.");
            _motion.SetTurnRates(Rate(yaw, nameof(yaw)), Rate(pitch, nameof(pitch)));
        }

        /// <summary>Sets or clears the AgentUpdate MOUSELOOK control flag (AGENT_CONTROL_MOUSELOOK).</summary>
        internal Task SetMouselookAsync(bool enabled, CancellationToken token)
        {
            if (_ready == false || _closing == true)
            {
                throw new InvalidOperationException("Setting mouselook requires a ready session.");
            }

            return _motion.QueueSetMouselookAsync(enabled, token);
        }

        /// <summary>
        /// Sets or clears the AgentUpdate AWAY control flag (AGENT_CONTROL_AWAY) and starts/stops the away
        /// animation, as LLAgent::setAFK/clearAFK do. Other viewers derive the "(Away)" tag and the slump
        /// pose from the signaled animation, not from the control flag alone.
        /// </summary>
        internal async Task SetAwayAsync(bool enabled, CancellationToken token)
        {
            if (_ready == false || _closing == true)
            {
                throw new InvalidOperationException("Setting away requires a ready session.");
            }

            await SendAnimationRequestAsync(s_awayAnimation, enabled, token).ConfigureAwait(false);
            await _motion.QueueSetAwayAsync(enabled, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Sends one AgentUpdate carrying the script-grabbed left-click control: AGENT_CONTROL_ML_LBUTTON_DOWN/UP
        /// in mouselook, AGENT_CONTROL_LBUTTON_DOWN/UP otherwise (llviewerinput.cpp:931-967, lltoolcomp.cpp:748-756).
        /// The caller decides when a script grabbed the button; the flag is ephemeral and lasts one update.
        /// </summary>
        internal Task SetMouseButtonAsync(bool down, CancellationToken token)
        {
            if (_ready == false || _closing == true)
            {
                throw new InvalidOperationException("Sending a script click requires a ready session.");
            }

            return _motion.QueueSetMouseButtonAsync(down, token);
        }

        /// <summary>
        /// Latches the crouch (the viewer's Shift+C toggle_down): while crouched the AgentUpdate holds the
        /// up-negative control, cleared by jumping or flying (LLAgent::isCrouching, llagent.cpp:355-358).
        /// </summary>
        internal Task SetCrouchAsync(bool enabled, CancellationToken token)
        {
            if (_ready == false || _closing == true)
            {
                throw new InvalidOperationException("Setting crouch requires a ready session.");
            }

            return _motion.QueueSetCrouchAsync(enabled, token);
        }

        internal Task WalkToGlobalAsync(Vector3 globalPosition, CancellationToken token)
        {
            if (float.IsFinite(globalPosition.X) == false
                || float.IsFinite(globalPosition.Y) == false
                || float.IsFinite(globalPosition.Z) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(globalPosition), globalPosition, "A finite grid-global position is required.");
            }

            if (_ready == false || _closing == true)
            {
                throw new InvalidOperationException("Walking requires a ready session.");
            }

            return _motion.QueueWalkToAsync(globalPosition, token);
        }

        internal Task SetAgentStateAsync(byte state, byte flags, CancellationToken token, byte stateMask = 0xFF, byte flagsMask = 0xFF)
        {
            return _motion.SetRenderStateAsync(state, flags, token, stateMask, flagsMask);
        }

        /// <summary>The draw distance currently sent in AgentUpdate.Far (viewer RenderFarClip, default 256 m).</summary>
        internal float DrawDistance => _motion.DrawDistance;

        internal Task SetDrawDistanceAsync(float meters, CancellationToken token)
        {
            return _motion.SetDrawDistanceAsync(SecondLifeClient.ValidateDrawDistance(meters), token);
        }

        /// <summary>Re-sends AgentThrottle with caller-supplied per-channel rates in Kbps.</summary>
        public Task SetThrottleAsync(IReadOnlyList<float> ratesKbps, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(ratesKbps);
            if (_login is not { } login)
            {
                throw new InvalidOperationException("Throttle requires a connected session.");
            }

            return QueueObjectPacketAsync(MessageId.AgentThrottle, SimMessages.Throttle(login.CircuitCode, login.Agent, login.Session, ratesKbps), token);
        }

        public void RequestDisconnect()
        {
            if (Interlocked.Exchange(ref _disconnectQueued, 1) == 0)
            {
                WriteInbox(new Disconnect());
            }
        }

        /// <summary>Sends the viewer's empty typing-state row, suppressing a repeat of the current state.</summary>
        public async Task SendTypingAsync(bool typing, bool animate, CancellationToken cancellationToken)
        {
            var desired = typing == true ? 1 : 0;
            if (Interlocked.Exchange(ref _typing, desired) == desired)
            {
                return;
            }

            if (typing)
            {
                Volatile.Write(ref _typingAnimated, animate);
            }

            await SendChatAsync(string.Empty, (NearbyChatKind)(typing == true ? 4 : 5), Guid.Empty, false, 0, cancellationToken).ConfigureAwait(false);
            if (_ready == true && _closing == false)
            {
                // LLAgent::startTyping/stopTyping set AGENT_STATE_TYPING, carried by the next AgentUpdate;
                // queue the state change so the send runs on the session loop like every other motion send.
                await _motion.QueueTypingStateAsync(typing, cancellationToken).ConfigureAwait(false);
            }
        }

        public Task SendChatAsync(string text, NearbyChatKind kind, Guid target, bool conference, int channel, CancellationToken cancellationToken)
        {
            return SendChatAsync(text, kind, target, conference, channel, false, cancellationToken);
        }

        public Task SendChatAsync(string text, NearbyChatKind kind, Guid target, bool conference, int channel, bool offline, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _queuedChat) > ChatLimit)
            {
                Interlocked.Decrement(ref _queuedChat);
                throw new InvalidOperationException("The chat queue is full.");
            }

            var request = new SendChat(text, kind, target, conference, channel, cancellationToken, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)) { Offline = offline };
            if (!WriteInbox(request))
            {
                Interlocked.Decrement(ref _queuedChat);
                throw new InvalidOperationException("The session has closed.");
            }

            return request.Completion.Task.WaitAsync(cancellationToken);
        }

        private async Task<LogoutOutcome> RunAsync(string username, LoginCredential credential, string start)
        {
            using var cancellation = _connectCancellation.Register(() => WriteInbox(new CancelConnect()));

            Publish(ConnectionStage.Authenticating);
            var token = _stopToken;
            _ = RunTimerAsync(token);
            if (!_connectCancellation.IsCancellationRequested)
            {
                _ = Task.Run(() => LoginAsync(username, credential, start, token));
            }

            try
            {
                while (_outcome is null)
                {
                    var input = await _inbox.Reader.ReadAsync().ConfigureAwait(false);
                    Interlocked.Decrement(ref _inboxPending);
                    try
                    {
                        Handle(input);
                        DrainOutput();
                    }
                    catch (Exception error) when (error is not OperationCanceledException && _outcome is null)
                    {
                        // A bug in one handler must end the session visibly (connect callers get a
                        // ConnectionException) instead of unwinding the loop and leaving them waiting forever.
                        if (Environment.GetEnvironmentVariable("LIBFOPSLOP_TRACE_EXCEPTIONS") == "1")
                        {
                            Console.Error.WriteLine($"[session fault] {input.GetType().Name}: {error}");
                        }

                        Fail("SessionFault", canLogout: false);
                    }
                }
            }
            finally
            {
                CloseAllNeighbors("SessionClosed");
                CloseCapabilities();
                _inbox.Writer.TryComplete();
                _outbox.Writer.TryComplete();
                await _stop.CancelAsync().ConfigureAwait(false);
                _motion.CancelApproach();
                _transport?.Dispose();
                foreach (var departed in _departedRegions)
                {
                    departed.Transport?.Dispose();
                    if (departed.Link is { } departedLink)
                    {
                        await departedLink.DisposeAsync().ConfigureAwait(false);
                    }
                }

                _stop.Dispose();

                while (_inbox.Reader.TryRead(out var pending))
                {
                    Interlocked.Decrement(ref _inboxPending);
                    if (pending is SendChat chat)
                    {
                        Interlocked.Decrement(ref _queuedChat);
                        chat.Completion.TrySetException(new InvalidOperationException("The session has closed."));
                    }
                    else if (pending is NamePost name)
                    {
                        name.Completion.TrySetResult(new(DisplayNameChangeOutcome.NotAvailable));
                    }
                    else if (pending is GroupCommand group)
                    {
                        group.Sent.TrySetException(new GroupException("GroupSessionClosed"));
                    }
                    else if (pending is ChangeMotion motion)
                    {
                        _motion.RejectClosed(motion);
                    }
                    else if (pending is ScriptPermissionAnswer answer)
                    {
                        Interlocked.Decrement(ref _queuedObjectCommands);
                        answer.Completion.TrySetException(new ScriptPermissionException("ScriptPermissionSessionClosed"));
                    }
                    else if (pending is ScriptDialogAnswer dialog)
                    {
                        Interlocked.Decrement(ref _queuedObjectCommands);
                        dialog.Completion.TrySetException(new ScriptDialogException("ScriptDialogSessionClosed"));
                    }
                    else if (pending is MoneyBalanceQuery money)
                    {
                        Interlocked.Decrement(ref _queuedObjectCommands);
                        money.Completion.TrySetException(new MoneyException("MoneyBalanceSessionClosed"));
                    }
                    else if (pending is LocalTeleportRequest teleport)
                    {
                        Interlocked.Decrement(ref _queuedObjectCommands);
                        teleport.Completion.TrySetException(new LocalTeleportException("LocalTeleportSessionClosed"));
                    }
                }

                _pendingLocalTeleport?.Completion.TrySetException(new LocalTeleportException("LocalTeleportSessionClosed"));
                _pendingLocalTeleport = null;
                _scriptPermissions.Clear();
                _scriptDialogs.Clear();
                _connected.TrySetException(new ConnectionException(_stage, "SessionClosed"));
                Publish(ConnectionStage.Closed);
            }

            var outcome = _outcome.Value;
            _events.TryWrite(new LogoutEvent(outcome) { Circuit = ObserveCircuit() });
            return outcome;
        }

        private void Handle(Input input)
        {
            switch (input)
            {
                case LoggedIn result when !_closing:
                    _login = result.Login;
                    _personalFolders = result.Login.Inventory is { } personal ? new LiveInventoryFolders(personal, () => _events.TryWrite(new InventoryFolderListChangedEvent())) : null;
                    _libraryFolders = result.Login.Library is { } library ? new LiveInventoryFolders(library) : null;
                    MultifactorHash = result.Login.MultifactorHash;
                    SeedBuddies(result.Login);
                    if (_services.Hub is { } hub)
                    {
                        hub.Unrouted = (datagram, source) => WriteInbox(new UnroutedDatagram(datagram, source));
                    }

                    Publish(ConnectionStage.LoginAccepted);
                    var token = _stopToken;
                    _ = Task.Run(() => GrantSeedAsync(result.Login, token));
                    break;
                case SeedGranted seed when !_closing:
                    _capabilities = seed.Capabilities;
                    if (seed.SavedAgentPreferences is { } saved)
                    {
                        // LLVOAvatarSelf::setHoverIfRegionEnabled and LLFloaterPermsDefault::sendInitialPerms read the
                        // saved settings when a region's capabilities arrive.
                        ApplySavedAgentPreferences(saved);
                    }

                    var initialSeed = _useCircuit is null;
                    if (initialSeed == true)
                    {
                        Publish(ConnectionStage.SeedGranted);
                    }

                    if (_capabilities is { } grants)
                    {
                        _events.TryWrite(new CapabilitiesGrantedEvent(grants.Names));
                    }

                    if (initialSeed == true)
                    {
                        OpenCircuit();
                    }
                    else if (_ready == true && ArrivedAt is { } movement)
                    {
                        // A promoted region's seed may arrive after its circuit is already ready.
                        var isLate = _regionContext is null;
                        StartCapabilities(movement);
                        if (isLate == true)
                        {
                            InitializeOutfit();
                        }
                    }

                    break;
                case NetworkFailed failure when !_closing:
                    Fail(failure);
                    break;
                case NetworkFailed failure when _closing:
                    ReportFailure(failure);
                    _outcome = _logoutReply ? LogoutOutcome.PeerConfirmed : LogoutOutcome.TransportClosed;
                    break;
                case CancelConnect when !_ready && !_closing:
                    _connected.TrySetCanceled(_connectCancellation);
                    BeginLogout();
                    break;
                case Disconnect:
                    _connected.TrySetException(new ConnectionException(_stage, "DisconnectedDuringStartup"));
                    BeginLogout();
                    break;
                case UnroutedDatagram unrouted when _closing == false && _login is not null:
                    ObserveUnroutedDatagram(unrouted.Datagram, unrouted.Source);
                    break;
                case SendRaw raw when _closing == false:
                    try
                    {
                        _circuit.Send(raw.Kind, raw.Body, raw.Reliable, raw.ZeroCode, Now);
                        DrainOutput();
                        raw.Completion.TrySetResult();
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        raw.Completion.TrySetException(error);
                    }

                    break;
                case SendRawToNeighbor raw when _closing == false:
                    try
                    {
                        if (_neighbors.TryGetValue(raw.RegionHandle, out var neighbor) == false)
                        {
                            throw new InvalidOperationException("The neighbour region is not connected.");
                        }

                        neighbor.Send(raw.Kind, raw.Body, raw.Reliable);
                        raw.Completion.TrySetResult();
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        raw.Completion.TrySetException(error);
                    }

                    break;
                case DepartedLinkClosed departedLink:
                    CloseDepartedLink(departedLink);
                    break;
                case NeighborPacket neighbor when TryObserveDepartedLink(neighbor) == true:
                    break;
                case NeighborQueueMessage departedQueue when IsDepartedLink(departedQueue.RegionHandle) == true:
                    // What a region the agent teleported away from still queues is no longer about this agent.
                    CloseDepartedOnGoodbye(departedQueue);
                    break;
                case NeighborPacket neighbor when _closing == false && _login is { } neighborLogin:
                    ObserveRegionChange(neighbor.Packet, neighborLogin);
                    ObserveRemoteTeleport(neighbor.Packet, neighborLogin);
                    HandleNeighborPayload(neighbor.Packet, neighbor.RegionHandle, neighborLogin);
                    break;
                case GroupEjectionConfirmed ejection when _closing == false:
                    ApplyGroupMembershipEnded(ejection.Group);
                    break;
                case NeighborQueueMessage neighborQueue when _closing == false && _login is { } neighborQueueLogin:
                    HandleNeighborQueueMessage(neighborQueue.RegionHandle, neighborQueue.Message, neighborQueueLogin);
                    break;
                case Incoming incoming:
                    try
                    {
                        HandlePacket(incoming.Datagram, incoming.Transport);
                    }
                    finally
                    {
                        incoming.Window.Release();
                    }
                    break;
                case AddressChanged change:
                    PretendAddressChange(change);
                    break;
                case SeedChecked check:
                    ObserveSeedCheck(check);
                    break;
                case ClockTick:
                    Interlocked.Exchange(ref _tickQueued, 0);
                    Tick();
                    break;
                case SendChat chat:
                    Interlocked.Decrement(ref _queuedChat);
                    HandleChat(chat);
                    break;
                case GroupCommand group:
                    HandleGroupCommand(group);
                    break;
                case ObjectCommand objects:
                    HandleObjectCommand(objects);
                    break;
                case ScriptPermissionAnswer answer:
                    HandleScriptPermissionAnswer(answer);
                    break;
                case ScriptDialogAnswer dialog:
                    HandleScriptDialogAnswer(dialog);
                    break;
                case MutesKnown:
                    ReleaseHeldQuestions();
                    break;
                case NeighborsClosedByLimit closedByLimit:
                    ForgetNeighborsClosedByLimit(closedByLimit.Closed);
                    break;
                case NeighborsWantedAgain:
                    ReopenNeighbors();
                    break;
                case ScriptDialogReopen reopen:
                    HandleScriptDialogReopen(reopen);
                    break;
                case MoneyBalanceQuery money:
                    HandleMoneyBalanceQuery(money);
                    break;
                case LocalTeleportRequest teleport:
                    HandleLocalTeleportRequest(teleport);
                    break;
                case CancelLocalTeleport cancelTeleport:
                    CancelPendingLocalTeleport(cancelTeleport.Id);
                    break;
                case ChangeMotion motion:
                    _motion.Handle(motion);
                    break;
                case HoverInitialized hover when !_closing:
                    _events.TryWrite(hover.Outcome);
                    break;
                case OutputFlushed:
                    _outcome = LogoutOutcome.PeerConfirmed;
                    break;
                default:
                    HandleCapabilityInput(input);
                    break;
            }
        }

        private void OpenCircuit()
        {
            if (_login is not { } login)
            {
                return;
            }

            try
            {
                Volatile.Write(ref _transport, _services.OpenTransport(login.Simulator));
            }
            catch (Exception error) when (error is SocketException or IOException)
            {
                Fail(new NetworkFailed("CircuitOpenFailed", false, SocketError: (error as SocketException)?.SocketErrorCode));
                return;
            }

            var transport = _transport;
            var token = _stopToken;
            _ = ReceiveAsync(transport, token);
            if (Interlocked.Exchange(ref _sendPumpStarted, 1) == 0)
            {
                _ = SendAsync(token);
            }

            _useCircuit = _circuit.Send(MessageId.UseCircuitCode, SimMessages.UseCircuit(login.CircuitCode, login.Agent, login.Session), true, false, Now);
        }

        private void HandlePacket(byte[] datagram, IDatagramTransport transport)
        {
            if (_login is not { } login || _outcome is not null)
            {
                return;
            }

            // A promoted link replaces the transport; the old simulator is only heard out until it says goodbye.
            if (ReferenceEquals(transport, _transport) == false)
            {
                HandleDepartedDatagram(datagram, transport, login);
                return;
            }

            _datagramsReceived++;
            var fresh = _circuit.Receive(datagram, out var packet, out var duplicate);
            if (fresh)
            {
                // Any traffic from this simulator proves the circuit is alive, even mid-teleport when pings pause.
                _lastPingReply = Now;
            }
            if (fresh)
            {
                CountPacket(packet.Message);
                ObservePresence(packet.Message);
                if (packet.Message == MessageId.CloseCircuit && packet.Body.Length == 0)
                {
                    if (_closing)
                    {
                        if (!_logoutReply)
                        {
                            _outcome = LogoutOutcome.TransportClosed;
                        }
                    }
                    else
                    {
                        Fail("PeerClosedCircuit", false);
                    }

                    return;
                }

                if (_closing)
                {
                    if (!_logoutReply && packet.Message == MessageId.LogoutReply)
                    {
                        if (!SimMessages.TryReadLogoutReply(packet.Body, out var logoutAgent, out var logoutSession, out var logoutItems))
                        {
                            _invalidLogoutReplies++;
                            return;
                        }

                        _logoutReply = true;
                        _events.TryWrite(new LogoutReplyReceivedEvent(logoutAgent, logoutSession, logoutAgent == login.Agent && logoutSession == login.Session, logoutItems));
                        _circuit.FlushAcks();
                        DrainOutput();
                        if (!_outbox.Writer.TryWrite(new Output(null)))
                        {
                            _outcome = LogoutOutcome.PeerConfirmed;
                        }
                    }

                    return;
                }
            }
            else if (duplicate)
            {
                _duplicateDatagrams++;
            }
            else
            {
                _malformedDatagrams++;
            }

            if (_closing)
            {
                return;
            }

            // Appended ACKs can advance startup even on a retransmitted payload.
            ObserveAcks();
            if (fresh)
            {
                HandlePayload(packet, login);
            }

            AdvanceStartup(login);
        }

        private void CountPacket(MessageId message)
        {
            switch (message)
            {
                case MessageId.PacketAck:
                    _explicitAckDatagrams++;
                    break;
                case MessageId.StartPingCheck:
                case MessageId.CompletePingCheck:
                    _pingDatagrams++;
                    break;
                case MessageId.AlertMessage:
                case MessageId.AgentAlertMessage:
                case MessageId.KickUser:
                    _alertDatagrams++;
                    break;
                case MessageId.RegionHandshake:
                case MessageId.AgentMovementComplete:
                case MessageId.LogoutReply:
                    break;
                default:
                    _otherDatagrams++;
                    break;
            }
        }

        private void ObserveAcks()
        {
            ObserveAnnouncement();
            // Guarded: RemoveWhere with a capturing lambda allocates a closure and delegate per packet.
            if (_objectPackets.Count > 0)
            {
                _objectPackets.RemoveWhere(sequence => _circuit.IsPending(sequence) == false);
            }

            if (!_circuitConfirmed && _useCircuit is uint use && !_circuit.IsPending(use))
            {
                _circuitConfirmed = true;
                _lastPingReply = Now;
                NoteCircuitConfirmed();
                Publish(ConnectionStage.CircuitEstablished);
            }

            if (!_handshakeConfirmed && _handshake is uint handshake && !_circuit.IsPending(handshake))
            {
                _handshakeConfirmed = true;
                Publish(ConnectionStage.RegionHandshakeAcknowledged);
            }

            var acknowledgedChat = _chatInFlight.Count == 0 ? 0 : _chatInFlight.RemoveWhere(sequence => !_circuit.IsPending(sequence));
            if (acknowledgedChat > 0)
            {
                _events.TryWrite(new ChatAcknowledgedEvent(acknowledgedChat));
            }

            if (!_movementRequestExpired && _movementRequest is uint request && !_circuit.IsPending(request))
            {
                _movementRequestAcknowledged = true;
            }
        }

        private void HandlePayload(Packet packet, LoginData login)
        {
            if (ClientTraceSwitches.Packets)
            {
                Console.Error.WriteLine($"[packet] {packet.Message} {packet.Body.Length}");
            }

            switch (packet.Message)
            {
                case MessageId.RegionHandshake when _handshake is null:
                    if (SimMessages.TryReadHandshake(packet.Body, out SimRegionHandshake handshake) == false)
                    {
                        _invalidHandshakes++;
                        break;
                    }

                    _regionHandshake = handshake;
                    _supportsServerBake = handshake.SupportsServerBake;
                    _regionName = handshake.SimName;
                    _regionFlags = handshake.RegionFlagsExtended ?? handshake.RegionFlags;
                    _regionSimAccess = handshake.SimAccess;
                    _regionWaterHeight = handshake.WaterHeight;
                    _regionBillableFactor = handshake.BillableFactor;
                    _regionId = handshake.RegionId;
                    Publish(ConnectionStage.RegionHandshakeReceived);
                    var hasObjectCache = _services.ObjectCache?.HasEntries(login.RegionHandle, handshake.CacheId) == true;
                    _offeredObjectCache = hasObjectCache;
                    _handshake = _circuit.Send(
                        MessageId.RegionHandshakeReply,
                        SimMessages.HandshakeReply(login.Agent, login.Session, hasObjectCache),
                        true,
                        true,
                        Now);
                    break;
                case MessageId.AgentMovementComplete when _movementRequest is not null && ArrivedAt is null:
                    if (!SimMessages.TryReadMovement(packet.Body, out var movement))
                    {
                        _invalidMovementReplies++;
                    }
                    else if (movement.RegionHandle != login.RegionHandle)
                    {
                        // The viewer force-disconnects when AgentMovementComplete names an unknown region.
                        Fail("MovementRegionUnknown");
                    }
                    else if (movement.Agent != login.Agent || movement.Session != login.Session)
                    {
                        _mismatchedMovementReplies++;
                    }
                    else
                    {
                        ArrivedAt = movement;
                        _channelVersion = SimMessages.ReadMovementChannelVersion(packet.Body);
                        _avatarPosition = movement.Position;
                        Volatile.Write(ref _avatarMotion, null);
                        Publish(ConnectionStage.MovementConfirmed);
                        if (_teleportArrivalEffectPending == true)
                        {
                            _teleportArrivalEffectPending = false;
                            QueueTeleportArrivalEffect(movement.Position, login.RegionHandle);
                        }
                    }

                    break;
                case MessageId.CompletePingCheck when packet.Body.Length == 1 && _circuitConfirmed:
                    if (_pingsInFlight.Remove(packet.Body[0]))
                    {
                        _lastPingReply = Now;
                        _circuit.CompletePing(packet.Body[0], Now);
                    }

                    break;
                case MessageId.ChatFromSimulator when _receiveNearbyChat && ArrivedAt is not null:
                    PublishChat(packet.Body);
                    break;
                case MessageId.LayerData when _circuitConfirmed == true && _closing == false:
                    PublishTerrainPatches(packet.Body, login.RegionHandle);
                    break;
                case MessageId.ObjectUpdate when _circuitConfirmed:
                {
                    // Decode once, outside the object controller's lock, and share the rows with every observer.
                    var rows = ObjectUpdateRows.Decode(packet, login.RegionHandle);
                    Objects.Observe(packet, login.RegionHandle, rows);
                    ApplyPostponedAttachedSounds();
                    _scene.Observe(packet, login.RegionHandle, rows);
                    ObserveAvatar(packet, login);
                    ObserveAttachmentObjects(packet, login, rows);
                    break;
                }
                case MessageId.ImprovedTerseObjectUpdate when _circuitConfirmed:
                {
                    var rows = ObjectUpdateRows.Decode(packet, login.RegionHandle);
                    Objects.Observe(packet, login.RegionHandle, rows);
                    ApplyPostponedAttachedSounds();
                    _scene.Observe(packet, login.RegionHandle, rows);
                    ObserveAvatar(packet, login);
                    break;
                }
                case MessageId.ObjectUpdateCompressed when _circuitConfirmed:
                {
                    var rows = ObjectUpdateRows.Decode(packet, login.RegionHandle);
                    Objects.Observe(packet, login.RegionHandle, rows);
                    ApplyPostponedAttachedSounds();
                    _scene.Observe(packet, login.RegionHandle, rows);
                    ObserveAttachmentObjects(packet, login, rows);
                    break;
                }
                case MessageId.ObjectUpdateCached when _circuitConfirmed == true:
                    Objects.Observe(packet, login.RegionHandle);
                    ApplyPostponedAttachedSounds();
                    break;
                case MessageId.ObjectImage when _circuitConfirmed == true:
                    // Script-driven llSetTexture/llSetLinkTexture face changes are broadcast back as
                    // ObjectImage rows; apply them like a full update that carries a new texture entry.
                    Objects.Observe(packet, login.RegionHandle);
                    break;
                case MessageId.ObjectExtraParams when _circuitConfirmed == true:
                    // Script-driven extra-parameter changes (flexible, light, light image, sculpt, extended mesh,
                    // reflection probe, render material) arrive standalone; apply them like the viewer does.
                    Objects.Observe(packet, login.RegionHandle);
                    break;
                case MessageId.ObjectMaterial or MessageId.ObjectShape when _circuitConfirmed == true:
                    // Not applied yet; count them so /status can show why a prim's runtime shape/material never
                    // changes instead of requiring a packet trace.
                    Objects.CountUnhandled(packet.Message);
                    break;
                case MessageId.NameValuePair or MessageId.RemoveNameValuePair when _circuitConfirmed == true:
                    ObserveNameValueMessage(packet);
                    break;
                case MessageId.KillObject when _circuitConfirmed && _closing == false:
                    ForgetMaterialOverrides(packet, login.RegionHandle);
                    Objects.Observe(packet, login.RegionHandle);
                    _scene.Observe(packet, login.RegionHandle);
                    ObserveKilledAttachmentObjects(packet, login);
                    break;
                case MessageId.AvatarAnimation when _circuitConfirmed == true && _closing == false:
                    Interlocked.Increment(ref _avatarAnimationRawPackets);
                    ObserveAvatarAnimations(packet, login, login.RegionHandle);
                    break;
                case MessageId.TransferInfo or MessageId.TransferPacket or MessageId.TransferAbort when _ready == true && _closing == false:
                    ObserveInventoryAssetTransfer(packet);
                    ObserveEstateAssetTransfer(packet);
                    break;
                case MessageId.MapBlockReply when _ready == true && _closing == false:
                    ObserveMapRegions(packet);
                    break;
                case MessageId.MoneyBalanceReply when _circuitConfirmed == true && _closing == false:
                    ObserveMoneyBalance(packet);
                    break;
                case MessageId.ScriptQuestion when _circuitConfirmed == true && _closing == false:
                    ObserveScriptQuestion(packet, login.RegionHandle);
                    break;
                case MessageId.ScriptDialog when _circuitConfirmed == true && _closing == false:
                    ObserveScriptDialog(packet, login.RegionHandle);
                    break;
                case MessageId.ScriptControlChange when _circuitConfirmed == true && _closing == false:
                    ObserveScriptControlChanges(packet);
                    break;
                case MessageId.TeleportLocal when _ready == true && _closing == false:
                    ObserveLocalTeleport(packet);
                    break;
                case MessageId.EstateCovenantReply when _ready == true && _closing == false:
                    ObserveEstateCovenant(packet);
                    break;
                case MessageId.DirPeopleReply or MessageId.DirGroupsReply or MessageId.DirPlacesReply or MessageId.DirEventsReply or MessageId.DirClassifiedReply when _ready == true && _closing == false:
                    ObserveDirectoryReply(packet, login);
                    break;
                case MessageId.PlacesReply when _ready == true && _closing == false:
                    ObservePlacesReply(packet);
                    break;
                case MessageId.LandStatReply when _ready == true && _closing == false:
                    ObserveLandStatReply(packet);
                    break;
                case MessageId.OfferCallingCard when _ready == true && _closing == false:
                    ObserveCallingCardOffer(packet, login.RegionHandle);
                    break;
                case MessageId.AcceptCallingCard or MessageId.DeclineCallingCard when _ready == true && _closing == false:
                    if (SimMessages.TryReadCallingCardResponse(packet.Body, out var cardTransaction) == true)
                    {
                        _events.TryWrite(new CallingCardResponseEvent(cardTransaction, packet.Message == MessageId.AcceptCallingCard));
                    }

                    break;
                case MessageId.AvatarGroupsReply when _ready == true && _closing == false:
                    ObserveAvatarGroups(packet, login);
                    break;
                case MessageId.AvatarPropertiesReply when _ready == true && _closing == false:
                    ObserveLegacyAvatarProfile(packet, login);
                    break;
                case MessageId.EconomyData or MessageId.TelehubInfo or MessageId.FeatureDisabled or MessageId.RegionIDAndHandleReply or MessageId.MapItemReply when _circuitConfirmed == true:
                    ObserveRegionExtras(packet, login);
                    break;
                case MessageId.UUIDNameReply when _circuitConfirmed == true:
                    ObserveAgentNames(packet);
                    break;
                case MessageId.AvatarPickerReply when _ready == true && _closing == false:
                    ObserveLegacyPickerReply(packet);
                    break;
                case MessageId.UUIDGroupNameReply when _circuitConfirmed == true:
                    ObserveGroupNames(packet);
                    break;
                case MessageId.EventInfoReply when _ready == true && _closing == false:
                    ObserveEventInfo(packet, login);
                    break;
                case MessageId.LoadURL when _circuitConfirmed == true:
                    ObserveLoadUrl(packet);
                    break;
                case MessageId.InitiateDownload when _circuitConfirmed == true:
                    ObserveInitiateDownload(packet);
                    break;
                case MessageId.ImageNotInDatabase when _circuitConfirmed == true:
                    ObserveImageNotInDatabase(packet);
                    break;
                case MessageId.HealthMessage or MessageId.MeanCollisionAlert or MessageId.ViewerFrozenMessage when _circuitConfirmed == true:
                    ObserveSimAlerts(packet);
                    break;
                case MessageId.AssetUploadComplete when _circuitConfirmed == true:
                    if (SimMessages.TryReadAssetUploadComplete(packet.Body, out var uploadedId, out var uploadedType, out var uploaded) == true)
                    {
                        ObserveLegacyAssetUploadComplete(uploadedId, uploadedType, uploaded);
                        _events.TryWrite(new AssetUploadCompletedEvent(uploadedId, uploadedType, uploaded));
                    }

                    break;
                case MessageId.Error when _circuitConfirmed == true:
                    if (SimMessages.TryReadError(packet.Body, login.Agent, out var simulatorError) == true)
                    {
                        _events.TryWrite(new SimulatorErrorEvent(simulatorError.Code, simulatorError.Token, simulatorError.Id, simulatorError.System, simulatorError.Message, simulatorError.Data));
                    }

                    break;
                case MessageId.TeleportProgress or MessageId.ScriptTeleportRequest when _ready == true && _closing == false:
                    ObserveTeleportExtras(packet, login);
                    break;
                case MessageId.TeleportFailed when _ready == true && _closing == false:
                    ObserveLocalTeleportFailure(packet);
                    ObserveRemoteTeleport(packet, login);
                    break;
                case MessageId.AvatarSitResponse when _ready == true && _closing == false:
                    if (SimMessages.TryReadSitResponse(packet.Body, out var sit) == true)
                    {
                        ObserveAvatarSitResponse(sit, login);
                    }

                    break;
                case MessageId.ParcelProperties or MessageId.ParcelDwellReply or MessageId.ParcelAccessListReply or MessageId.ParcelInfoReply when _circuitConfirmed == true:
                    ObserveParcels(packet, login.RegionHandle);
                    break;
                case MessageId.ParcelOverlay when _circuitConfirmed == true:
                    ObserveParcelOverlay(packet, login.RegionHandle);
                    break;
                case MessageId.ParcelMediaUpdate or MessageId.ParcelMediaCommandMessage or MessageId.ParcelObjectOwnersReply or MessageId.ForceObjectSelect when _circuitConfirmed == true:
                    ObserveParcels(packet, login.RegionHandle);
                    break;
                case MessageId.MuteListUpdate or MessageId.UseCachedMuteList when _circuitConfirmed == true:
                    ObserveMuteListNotifications(packet);
                    break;
                case MessageId.ReplyTaskInventory when _circuitConfirmed == true && _closing == false:
                    ObserveReplyTaskInventory(packet);
                    break;
                case MessageId.RegionInfo or MessageId.SimStats or MessageId.SimulatorViewerTimeMessage when _circuitConfirmed == true:
                    ObserveRegionDiagnostics(packet);
                    break;
                case MessageId.ObjectAnimation when _circuitConfirmed == true:
                    ObserveObjectAnimation(packet);
                    break;
                case MessageId.SoundTrigger or MessageId.AttachedSound or MessageId.AttachedSoundGainChange or MessageId.PreloadSound when _circuitConfirmed == true:
                    ObserveSounds(packet);
                    break;
                case MessageId.ViewerEffect when _circuitConfirmed == true && _closing == false:
                    ObserveViewerEffects(packet, login.RegionHandle);
                    break;
                case MessageId.CoarseLocationUpdate when _circuitConfirmed == true:
                    ObserveCoarseLocations(packet, login.RegionHandle);
                    break;
                case MessageId.ObjectPropertiesFamily when _circuitConfirmed == true:
                    ObserveObjectPropertiesFamily(packet);
                    break;
                case MessageId.AvatarClassifiedReply or MessageId.PickInfoReply or MessageId.ClassifiedInfoReply when _circuitConfirmed == true:
                    ObserveAvatarProperties(packet);
                    break;
                case MessageId.GenericMessage when _circuitConfirmed == true:
                    ObserveGenericMessage(packet);
                    break;
                case MessageId.EstateOwnerMessage when _circuitConfirmed == true:
                    ObserveEstateOwnerMessage(packet, login.RegionHandle);
                    break;
                case MessageId.GenericStreamingMessage when _circuitConfirmed == true:
                    ObserveGenericStreamingMessage(packet, login.RegionHandle);
                    break;
                case MessageId.PayPriceReply when _ready == true && _closing == false:
                    ObservePayPrice(packet);
                    break;
                case MessageId.SetFollowCamProperties or MessageId.ClearFollowCamProperties or MessageId.CameraConstraint when _ready == true && _closing == false:
                    ObserveCameraProperties(packet);
                    break;
                case MessageId.SendXferPacket or MessageId.AbortXfer or MessageId.RequestXfer or MessageId.ConfirmXferPacket when _ready == true && _closing == false:
                    ObserveXfer(packet);
                    break;
                case MessageId.EnableSimulator or MessageId.DisableSimulator when _login is not null && _closing == false:
                    ObserveRegionTransition(packet);
                    break;
                case MessageId.CrossedRegion or MessageId.TeleportFinish or MessageId.TeleportStart or MessageId.TeleportCancel when _ready == true && _closing == false:
                    ObserveRegionChange(packet, login);
                    break;
                case MessageId.ObjectProperties when _ready == true && _closing == false:
                    Objects.Observe(packet, login.RegionHandle);
                    break;
                case MessageId.AlertMessage or MessageId.AgentAlertMessage when _circuitConfirmed == true && _closing == false:
                    if (SimMessages.TryReadAlert(packet, login.Agent, out var alert) == true)
                    {
                        Objects.NoteAlert(alert.Message);
                        _events.TryWrite(new SimulatorAlertEvent(alert.Message, alert.Modal, alert.AgentOnly,
                            Array.AsReadOnly(alert.Information.Select(info => new SimulatorAlertInfo(info.Name, info.ExtraParameters) { Parameters = info.Parameters }).ToArray())));
                    }

                    break;
                case MessageId.KickUser when _closing == false:
                    if (SimMessages.TryReadKickUser(packet.Body, out var kick) == true)
                    {
                        _events.TryWrite(new SimulatorKickEvent(kick.Reason));
                        Fail("KickedBySimulator");
                    }

                    break;
                case MessageId.AvatarAppearance when _circuitConfirmed && _closing == false:
                    ObserveAvatarAppearance(packet, login.Agent);
                    break;
                case MessageId.SaveAssetIntoInventory or MessageId.RemoveInventoryFolder or MessageId.RemoveInventoryObjects or MessageId.DerezContainer when _ready == true && _closing == false:
                    ObserveInventoryNotifications(packet, login);
                    break;
                case MessageId.MoveInventoryItem when _ready == true && _closing == false:
                    ObserveInventoryMoves(packet, login.Agent);
                    break;
                case MessageId.RemoveInventoryItem when _ready == true && _closing == false:
                    PublishInventoryRemovals(packet, login.Agent, login.Session);
                    break;
                case MessageId.UpdateCreateInventoryItem or MessageId.BulkUpdateInventory when _ready == true && _closing == false:
                    ObserveInventoryCopies(packet, login.Agent);
                    break;
                case MessageId.DeRezAck when _ready == true && _closing == false:
                    ObserveObjectDerezAck(packet);
                    break;
                case MessageId.OnlineNotification or MessageId.OfflineNotification or MessageId.TerminateFriendship or MessageId.ChangeUserRights or MessageId.FindAgent when _ready && !_closing:
                    ObserveFriendshipPacket(packet);
                    break;
                case MessageId.ImprovedInstantMessage when _ready && !_closing:
                    PublishInstantMessage(packet.Body, login.Agent, login.RegionHandle);
                    break;
                case MessageId.AgentGroupDataUpdate when _ready && !_closing:
                    ObserveGroupDataUpdate(packet, login.Agent);
                    break;
                case MessageId.AgentDropGroup when _ready && !_closing:
                    ObserveGroupDrop(packet, login.Agent);
                    break;
                case MessageId.AgentDataUpdate or MessageId.GroupTitlesReply or MessageId.GroupRoleDataReply or MessageId.GroupMembersReply or MessageId.CreateGroupReply or MessageId.JoinGroupReply or MessageId.LeaveGroupReply when _ready && !_closing:
                    HandleGroupPacket(packet, login.Agent);
                    break;
                case MessageId.GroupAccountSummaryReply or MessageId.GroupAccountDetailsReply or MessageId.GroupAccountTransactionsReply when _ready && !_closing:
                    ObserveGroupAccount(packet);
                    break;
                case MessageId.GroupProfileReply or MessageId.GroupRoleMembersReply or MessageId.EjectGroupMemberReply or MessageId.GroupNoticesListReply when _ready && !_closing:
                    GroupAdministration.HandleReply(packet, login.Agent);
                    break;
            }
        }

        private void AdvanceStartup(LoginData login)
        {
            if (!_circuitConfirmed || _ready || Volatile.Read(ref _promoting) != 0)
            {
                return;
            }

            // The viewer sends movement on the circuit ACK, not on receipt of the handshake.
            if (_movementRequest is null)
            {
                _movementRequest = _circuit.Send(MessageId.CompleteAgentMovement, SimMessages.MovementRequest(login.CircuitCode, login.Agent, login.Session), true, false, Now);
                Publish(ConnectionStage.MovementRequested);
            }

            if (ArrivedAt is not { } movement)
            {
                return;
            }

            if (_connectCancellation.IsCancellationRequested)
            {
                _connected.TrySetCanceled(_connectCancellation);
                BeginLogout();
                return;
            }

            _motion.InitializeAvatar(login, movement);
            // The viewer requests its full group/agent data and current balance once region entry completes.
            _circuit.Send(MessageId.AgentDataUpdateRequest, SimMessages.Logout(login.Agent, login.Session), true, false, Now);
            // The viewer doubles the reliable retry budget for the status-bar balance request (llstatusbar.cpp:450-452).
            _circuit.Send(MessageId.MoneyBalanceRequest, SimMessages.RequestMoneyBalance(login.Agent, login.Session), true, true, Now, maxRetries: 6);
            _circuit.Send(MessageId.AgentIsNowWearing, SimMessages.AgentIsNowWearing(login.Agent, login.Session), true, true, Now);
            DrainOutput();
            if (_outcome is not null)
            {
                return;
            }

            var initialEntry = _everReady == false;
            _ready = true;
            _everReady = true;
            // Effect rows issued while no region could take them go out now (ViewerEffectsClient.SendHeldRows).
            RegionReady?.Invoke(this);
            if (initialEntry == true && _avatarPosition is { } entryPosition)
            {
                // LLAgent's login spiral (llstartup.cpp:1916). The official skips the account's very
                // first login because the avatar is not visible yet; a session has no such history.
                QueueLoginEffect(entryPosition, login.RegionHandle);
            }
            RestoreKnownNeighbors();
            Publish(ConnectionStage.RegionEntered);
            _events.TryWrite(new RegionEnteredEvent(_regionName, login.RegionHandle) { Flags = _regionFlags });
            if (_avatarPosition is { } position)
            {
                _events.TryWrite(new AvatarPositionEvent(login.RegionHandle, position));
            }
            StartCapabilities(movement);
            // Covers a mute list that finished loading before the region context existed.
            TryAutoRequestOfflineMessages();
            InitializeOutfit();
            // The viewer requests its stored mute list once during startup and retries once after a region change
            // while the list is still degraded (llstartup.cpp:1982; llmutelist.cpp:1067-1075).
            if (Interlocked.CompareExchange(ref _muteListRequested, 0, 0) == 0)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await RequestServerMuteListAsync(_stopToken).ConfigureAwait(false);
                    }
                    catch (Exception error) when (error is ObjectException or OperationCanceledException)
                    {
                    }
                });
            }
            else
            {
                _ = Task.Run(RetryMuteListAfterRegionChangeAsync);
            }
            while (_startupChat.TryDequeue(out var chat))
            {
                if (IsMuted(chat.SourceId, chat.SenderName, ObjectMuteFlags.DontMuteTextChat) == false
                    && IsMuted(chat.OwnerId, null, ObjectMuteFlags.DontMuteTextChat) == false)
                {
                    _events.TryWrite(chat);
                }
            }

            _connected.TrySetResult();
        }

        private void PublishTerrainPatches(ReadOnlySpan<byte> body, ulong regionHandle)
        {
            if (SimMessages.TryReadWindLayer(body, out var velocityX, out var velocityY) == true)
            {
                _events.TryWrite(new RegionWindReceivedEvent(regionHandle, velocityX, velocityY));
                return;
            }

            if (SimMessages.TryReadTerrainPatches(body, out var patches) == false)
            {
                return;
            }

            foreach (var patch in patches)
            {
                _events.TryWrite(new TerrainPatchReceivedEvent(
                    regionHandle,
                    patch.LayerType,
                    patch.PatchX,
                    patch.PatchY,
                    patch.Size,
                    patch.Heights));
            }
        }

        private void PublishChat(byte[] body)
        {
            if (!SimMessages.TryReadChat(body, out var chat) || chat.Audible != (byte)ChatAudibility.Fully)
            {
                return;
            }

            // The viewer suppresses muted objects outright, but a muted agent whose legacy last name is Linden still
            // speaks (LLMuteList::isLinden, llviewermessage.cpp:2410-2418).
            var objectSource = chat.SourceType == (byte)ChatSource.Object;
            var muted = IsMuted(chat.SourceId, chat.SenderName, ObjectMuteFlags.DontMuteTextChat) == true
                || IsMuted(chat.OwnerId, null, ObjectMuteFlags.DontMuteTextChat) == true;
            var linden = objectSource == false && LindenNames.IsLinden(chat.SenderName);
            if (muted == true && (objectSource == true || linden == false))
            {
                return;
            }

            if (chat.ChatType is 4 or 5)
            {
                _events.TryWrite(new NearbyChatTypingEvent(chat.SourceId, chat.ChatType == 4));
                return;
            }

            var update = new NearbyChatEvent(
                chat.SenderName,
                chat.SourceId,
                chat.OwnerId,
                (ChatSource)chat.SourceType,
                (NearbyChatKind)chat.ChatType,
                (ChatAudibility)chat.Audible,
                chat.Text,
                chat.Position);
            if (_ready)
            {
                _events.TryWrite(update);
                return;
            }

            if (IsStartupCommand(update) == true ? CountStartupCommands() >= StartupCommandLimit : _startupChat.Count - CountStartupCommands() >= StartupChatLimit)
            {
                DropOldestStartupLine(IsStartupCommand(update));
            }

            _startupChat.Enqueue(update);
        }

        private static bool IsStartupCommand(NearbyChatEvent chat)
        {
            return chat.Kind == NearbyChatKind.Owner && chat.Text.StartsWith('@');
        }

        private int CountStartupCommands()
        {
            return _startupChat.Count(IsStartupCommand);
        }

        /// <summary>Drops the oldest held line of the same kind (command or ordinary chat), keeping the order of the rest.</summary>
        private void DropOldestStartupLine(bool command)
        {
            var dropped = false;
            var kept = new Queue<NearbyChatEvent>(_startupChat.Count);
            foreach (var chat in _startupChat)
            {
                if (dropped == false && IsStartupCommand(chat) == command)
                {
                    dropped = true;
                    continue;
                }

                kept.Enqueue(chat);
            }

            _startupChat.Clear();
            foreach (var chat in kept)
            {
                _startupChat.Enqueue(chat);
            }
        }

        private static readonly Guid TalkAnimation = new("5c682a95-6da4-a463-0bf6-0f5b7be129d1");
        private static readonly Guid WhisperAnimation = new("7693f268-06c7-ea71-fa21-2b30d6533f8f");
        private static readonly Guid ShoutAnimation = new("6bd01860-4ebd-127a-bb3d-d1427e8e0c42");
        private bool _typingAnimated = true;
        private volatile bool _animatesSpeech = true;

        internal bool AnimatesSpeech { set => _animatesSpeech = value; }

        private static readonly Guid TypingAnimation = new("c541c47f-e0c0-058b-ad1a-d6ae3a4584d9");

        private void HandleChat(SendChat request)
        {
            if (request.Token.IsCancellationRequested)
            {
                request.Completion.TrySetCanceled(request.Token);
                return;
            }

            if (!_ready || _closing || _login is not { } login)
            {
                request.Completion.TrySetException(new InvalidOperationException("Chat requires a ready session."));
                return;
            }

            if (_chatInFlight.Count >= ChatLimit)
            {
                request.Completion.TrySetException(new InvalidOperationException("Too many chat messages are awaiting simulator ACKs."));
                return;
            }

            Guid animation = Guid.Empty;
            var animate = true;
            if (request.Target == Guid.Empty && request.Conference == false && request.Channel == 0)
            {
                animation = request.Kind switch
                {
                    NearbyChatKind.Normal when _animatesSpeech => TalkAnimation,
                    NearbyChatKind.Whisper when _animatesSpeech => WhisperAnimation,
                    NearbyChatKind.Shout when _animatesSpeech => ShoutAnimation,
                    (NearbyChatKind)4 or (NearbyChatKind)5 when Volatile.Read(ref _typingAnimated) => TypingAnimation,
                    _ => Guid.Empty,
                };
                animate = request.Kind != (NearbyChatKind)5;
            }

            if (animation != Guid.Empty)
            {
                // The nearby-chat UI starts the talk/whisper/shout or typing animation before sending the row
                // (llfloaterimnearbychat.cpp:813-832, llagent.cpp:2167-2206).
                _objectPackets.Add(_circuit.Send(MessageId.AgentAnimation, SimMessages.SetAnimation(login.Agent, login.Session, animation, animate), true, false, Now));
            }

            var sequence = request.Target == Guid.Empty
                ? request.Channel < 0
                    // ChatFromViewer cannot carry a negative channel. The chat bar sends ScriptDialogReply instead,
                    // addressed to the agent with button index zero (llfloaterimnearbychat.cpp:975-990).
                    ? _circuit.Send(
                        MessageId.ScriptDialogReply,
                        SimMessages.ReplyScriptDialog(login.Agent, login.Session, login.Agent, request.Channel, 0, ClampScriptDialogLabel(request.Text)),
                        true,
                        true,
                        Now)
                    : _circuit.Send(MessageId.ChatFromViewer, SimMessages.Chat(login.Agent, login.Session, request.Text, (byte)request.Kind, request.Channel), true, true, Now)
                : SendInstantMessage(request, login);
            if (sequence is null)
            {
                return;
            }

            _chatInFlight.Add(sequence.Value, request);
            request.Completion.TrySetResult();
        }

        /// <summary>
        /// ScriptDialogReply.ButtonLabel is a Variable 1 field. The viewer clamps longer input to 255 bytes including
        /// the terminator (lltemplatemessagebuilder.cpp:252-264); this keeps the same limit and never splits a
        /// multi-byte UTF-8 sequence.
        /// </summary>
        private static string ClampScriptDialogLabel(string text)
        {
            const int MaximumBytes = byte.MaxValue - 1;
            var bytes = Encoding.UTF8.GetBytes(text);
            if (bytes.Length <= MaximumBytes)
            {
                return text;
            }

            var length = MaximumBytes;
            while (length > 0 && (bytes[length] & 0xC0) == 0x80)
            {
                length--;
            }

            return Encoding.UTF8.GetString(bytes, 0, length);
        }

        private void Tick()
        {
            var now = Now;
            _scriptPermissions.Expire();
            _scriptDialogs.Expire();
            if (_heldQuestions.Count > 0 && now - _questionsHeldSince >= s_longestQuestionHold)
            {
                ReleaseHeldQuestions();
            }

            TickDisplayNames(now);
            TickOutfit(now);
            TickFriendTracking(now);
            if (_closing && now >= _logoutDeadline)
            {
                _outcome = _logoutReply ? LogoutOutcome.PeerConfirmed : LogoutOutcome.TimedOut;
                return;
            }

            if (!_closing && !_ready && _everReady == true && now >= _regionReadyDeadline)
            {
                Fail("RegionPromotionTimeout");
                return;
            }

            if (!_closing && !_ready && _everReady == false && now >= s_startupTimeout)
            {
                var code = (_circuitConfirmed, ArrivedAt, _handshakeConfirmed) switch
                {
                    (true, null, _) => "MovementConfirmationTimeout",
                    (true, _, false) => "RegionHandshakeTimeout",
                    (false, _, _) when _useCircuit is not null => "CircuitAckTimeout",
                    _ => "StartupTimeout",
                };

                Fail(code);
                return;
            }

            _circuit.Tick(now);
            TickDepartedRegions(now);
            TickForgottenRegions(now);
            if (_circuitHealthPublishedAt is not { } publishedAt || now - publishedAt >= s_circuitHealthInterval)
            {
                // Published as one immutable snapshot (4 Hz) so callers on other threads never read torn values.
                _circuitHealthPublishedAt = now;
                var ping = _circuit.PingDelay(now);
                Volatile.Write(ref _circuitHealth, new CircuitHealth(
                    ping?.TotalMilliseconds,
                    _circuit.PingDelayAveraged(now).TotalMilliseconds,
                    _circuit.PacketsIn,
                    _circuit.PacketsLost,
                    _retiredPacketsIn + _circuit.TotalPacketsIn + SumNeighbors(static link => link.Traffic.PacketsIn),
                    _retiredPacketsOut + _circuit.PacketsOut + SumNeighbors(static link => link.Traffic.PacketsOut),
                    _retiredBytesIn + _circuit.BytesIn + SumNeighbors(static link => link.Traffic.BytesIn),
                    _retiredBytesOut + _circuit.BytesOut + SumNeighbors(static link => link.Traffic.BytesOut),
                    // Nobody needs to hear of the pause that a teleport makes
                    _ready && Volatile.Read(ref _teleportPending) == 0 ? RegionSilence(now) : TimeSpan.Zero,
                    Interlocked.Read(ref _refusedSends)));
            }

            while (_circuit.TryGetExpired(out var sequence))
            {
                HandleExpired(sequence);
            }

            if (!_circuitConfirmed || _closing || _login is not { } login)
            {
                return;
            }

            ExpireAnnouncedTeleport();

            // A pending teleport legitimately stops simulator pings until the handoff completes.
            if (Volatile.Read(ref _teleportPending) == 0 && now - _lastPingReply >= s_idleTimeout)
            {
                Fail("HeartbeatTimeout");
                return;
            }

            if (WatchAddress(now))
            {
                return;
            }

            if (now >= _nextPing)
            {
                _pingId = unchecked((byte)(_pingId + 1));
                _pingsInFlight.Remove(unchecked((byte)(_pingId - 3)));
                _pingsInFlight.Add(_pingId);
                _circuit.Ping(_pingId, now);
                _nextPing = now + s_pingInterval;
            }

            if (_ready && ArrivedAt is { } movement)
            {
                _motion.Tick(login, movement, now);
            }

            if (_ready)
            {
                PumpGameControl(now);
            }
        }

        private void HandleExpired(uint sequence)
        {
            if (_closing)
            {
                return;
            }

            if (sequence == _useCircuit)
            {
                Fail("CircuitAckTimeout");
            }
            else if (sequence == _handshake)
            {
                Fail("RegionHandshakeAckTimeout");
            }
            else if (sequence == _movementRequest)
            {
                _movementRequestExpired = true;
                if (ArrivedAt is null)
                {
                    Fail("MovementRequestAckTimeout");
                }
            }
            else if (sequence == _announcement)
            {
                // Said again as long as the silence lasts
                _announcement = null;
            }
            else if (_chatInFlight.Remove(sequence, out var line))
            {
                _events.TryWrite(line is null
                    ? new ChatDeliveryUnconfirmedEvent()
                    : new ChatDeliveryUnconfirmedEvent(line.Text, line.Kind, line.Target, line.Conference, line.Channel));
            }
            else if (_objectPackets.Remove(sequence) == true)
            {
                _events.TryWrite(new ObjectOperationUnconfirmedEvent("Send", null, "ObjectPacketAckTimeout"));
            }
        }

        private void BeginLogout()
        {
            if (_closing)
            {
                return;
            }

            _closing = true;
            CloseCapabilities();
            if (_transport is null && _login is not null)
            {
                // The grid has made a session. Left alone it stays for minutes, and may refuse the next sign-in.
                OpenCircuit();
                if (_outcome is not null)
                {
                    return;
                }
            }

            if (_transport is null || _login is not { } login)
            {
                _outcome = _login is null ? LogoutOutcome.NotConnected : LogoutOutcome.TransportClosed;
                return;
            }

            Publish(ConnectionStage.Disconnecting);
            var now = Now;
            _logoutDeadline = now + s_logoutTimeout;
            _circuit.Send(MessageId.LogoutRequest, SimMessages.Logout(login.Agent, login.Session), true, false, now);
        }

        private void Fail(string code, bool canLogout = true)
        {
            Fail(new NetworkFailed(code, canLogout));
        }

        private void Fail(NetworkFailed failure)
        {
            ReportFailure(failure);
            _connected.TrySetException(new ConnectionException(_stage, failure.Code, failure.Cause));
            if (failure.CanLogout)
            {
                BeginLogout();
                return;
            }

            _outcome = _login is null ? LogoutOutcome.NotConnected : LogoutOutcome.TransportClosed;
        }

        private void ReportFailure(NetworkFailed failure)
        {
            _events.TryWrite(new ConnectionFailureEvent(_stage, failure.Code)
            {
                HttpStatus = failure.HttpStatus,
                HttpRequestError = failure.RequestError,
                SocketError = failure.SocketError,
                Circuit = ObserveCircuit(),
            });
        }

        private CircuitObservations? ObserveCircuit()
        {
            if (_useCircuit is null)
            {
                return null;
            }

            return new CircuitObservations(
                _datagramsReceived,
                _circuitConfirmed,
                _handshake.HasValue,
                _handshakeConfirmed,
                _movementRequestAcknowledged,
                ArrivedAt.HasValue,
                _invalidHandshakes,
                _invalidMovementReplies,
                _mismatchedMovementReplies,
                _invalidLogoutReplies)
            {
                MalformedDatagrams = _malformedDatagrams,
                DuplicateDatagrams = _duplicateDatagrams,
                ExplicitAckDatagrams = _explicitAckDatagrams,
                PingDatagrams = _pingDatagrams,
                AlertDatagrams = _alertDatagrams,
                OtherDatagrams = _otherDatagrams,
            };
        }

        private void DrainOutput()
        {
            while (_outcome is null && _circuit.TryDequeue(out var datagram))
            {
                // Bind each datagram to the transport of the circuit that produced it: after a promotion swaps
                // circuits, packets the old circuit already queued must still reach the old simulator.
                if (!_outbox.Writer.TryWrite(new Output(datagram, _transport)))
                {
                    Fail("CircuitSendQueueFull", false);
                }
            }
        }

        private void Publish(ConnectionStage stage)
        {
            _stage = stage;
            _events.TryWrite(new ConnectionEvent(stage));
        }

        /// <summary>The login's mfa_hash; empty when the grid sent none.</summary>
        public string MultifactorHash { get; private set; } = string.Empty;

        private async Task LoginAsync(string username, LoginCredential credential, string start, CancellationToken token)
        {
            try
            {
                var login = await _services.Login(username, credential, start, token).ConfigureAwait(false);
                if (login.ClockOffset is { } offset)
                {
                    TrueTime.Learn(offset);
                }

                WriteInbox(new LoggedIn(login));
            }
            catch (GridException error)
            {
                WriteInbox(new NetworkFailed(error.Code.ToString(), true, error.HttpStatus, error.RequestError) { Cause = error });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }

        private async Task GrantSeedAsync(LoginData login, CancellationToken token, string? promotedKind = null)
        {
            try
            {
                var saved = LoadAgentPreferences(login.Agent);
                if (saved is null && promotedKind is null && _services.AgentPreferencesStore is not null)
                {
                    // A viewer with no saved settings still has the settings.xml defaults and posts them on the
                    // first region. A later region must not reset in-session values when the store has no record.
                    saved = AgentPreferences.ViewerDefaults;
                }

                if (_services.CapabilitiesHttp is { } http)
                {
                    var attempts = promotedKind is null ? MaximumSignInSeedAttempts : MaximumSeedAttempts;
                    var caps = await DiscoverCapabilitiesAsync(http, login, attempts, token).ConfigureAwait(false);
                    if (caps is null)
                    {
                        // The agent moved on to another region, or signed out, while this one's seed was being retried.
                        return;
                    }

                    WriteInbox(new SeedGranted(caps, saved));
                }
                else
                {
                    await _services.GrantSeed(login, token).ConfigureAwait(false);
                    WriteInbox(new SeedGranted(null, saved));
                }
            }
            catch (GridException error) when (promotedKind is not null)
            {
                // The viewer reports a failed capability seed for the new region instead of logging out.
                _events.TryWrite(new RegionTransitionFailedEvent(promotedKind, "RegionTransitionSeedFailed"));
                _events.TryWrite(new CapabilityRefreshFailedEvent(error.Code.ToString(), error.HttpStatus));
            }
            catch (GridException error)
            {
                WriteInbox(new NetworkFailed(error.Code.ToString(), true, error.HttpStatus, error.RequestError) { Cause = error });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }

        // LLViewerRegionImpl::requestBaseCapabilitiesCoro asks again after every failure, up to MAX_CAP_REQUEST_ATTEMPTS
        // (llviewerregion.cpp:99,297-371). The pause between attempts stands in for the retry policy of its HTTP layer.
        private const int MaximumSeedAttempts = 30;
        // Signing in gives up earlier (MAX_SEED_CAP_ATTEMPTS_BEFORE_ABORT, llstartup.cpp:328,1586-1614).
        private const int MaximumSignInSeedAttempts = 5;
        private static readonly TimeSpan s_seedRetryDelay = TimeSpan.FromMilliseconds(500);
        private static readonly TimeSpan s_maximumSeedRetryDelay = TimeSpan.FromSeconds(8);

        /// <summary>
        /// The seed request of the first region, or one the agent has just been handed to. A single failure used to end
        /// signing in (Ahern answered 404, live, 2026-12-26), and to leave a later region
        /// without capabilities for good: no event queue, so no neighbour regions and no further crossing, and every
        /// capability request failing (seen live on an Ahern to Dore crossing whose request ended with "the response
        /// ended prematurely"). Each failed attempt publishes <see cref="CapabilityRefreshFailedEvent"/>; the last one
        /// throws. Null when the agent has left the region meanwhile.
        /// </summary>
        private async Task<RegionCapabilities?> DiscoverCapabilitiesAsync(GridHttp http, LoginData login, int maximumAttempts, CancellationToken token)
        {
            var generation = Interlocked.Read(ref _capabilityGeneration);
            var delay = s_seedRetryDelay;
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var caps = await http.DiscoverCapabilitiesAsync(login, _services.AdditionalCapabilities, token).ConfigureAwait(false);
                    return Interlocked.Read(ref _capabilityGeneration) == generation ? caps : null;
                }
                catch (GridException error) when (attempt < maximumAttempts && error.Code != GridErrorCode.InvalidSeedEndpoint)
                {
                    _events.TryWrite(new CapabilityRefreshFailedEvent(error.Code.ToString(), error.HttpStatus) { NextAttempt = attempt + 1 });
                }

                await Task.Delay(delay, _services.Time, token).ConfigureAwait(false);
                if (Interlocked.Read(ref _capabilityGeneration) != generation || _closing == true)
                {
                    return null;
                }

                delay = delay + delay < s_maximumSeedRetryDelay ? delay + delay : s_maximumSeedRetryDelay;
            }
        }

        private async Task RunTimerAsync(CancellationToken token)
        {
            using var timer = new PeriodicTimer(s_tickInterval, _services.Time);
            try
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    if (Interlocked.Exchange(ref _tickQueued, 1) == 0)
                    {
                        WriteInbox(new ClockTick());
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }

        /// <summary>
        /// Datagrams one receive loop may have queued for the session loop. The loop used to wait for each
        /// datagram to be handled before reading the next (a TaskCompletionSource and two thread-pool hops per
        /// packet); a small window keeps the same bounded backpressure while bursts are read back to back.
        /// </summary>
        private const int ReceiveWindow = 32;

        private async Task ReceiveAsync(IDatagramTransport transport, CancellationToken token)
        {
            // Not disposed: queued datagrams may still release it after this loop ends, and SemaphoreSlim holds no
            // unmanaged state unless AvailableWaitHandle is used.
            var window = new SemaphoreSlim(ReceiveWindow, ReceiveWindow);
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await window.WaitAsync(token).ConfigureAwait(false);
                    var datagram = await transport.ReceiveAsync(token).ConfigureAwait(false);
                    if (!WriteInbox(new Incoming(datagram, transport, window)))
                    {
                        return;
                    }
                }
            }
            catch (Exception error) when (IsTransportError(error))
            {
                // A promotion disposes the previous transport; its receive loop ending is expected.
                if (!token.IsCancellationRequested && ReferenceEquals(transport, Volatile.Read(ref _transport)))
                {
                    WriteInbox(new NetworkFailed("CircuitReceiveFailed", false, SocketError: (error as SocketException)?.SocketErrorCode));
                }
            }
        }

        private async Task SendAsync(CancellationToken token)
        {
            try
            {
                await foreach (var output in _outbox.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    if (output.Retire is { } retired)
                    {
                        // Everything queued for a promoted-away transport has been sent; it can close now.
                        retired.Dispose();
                        continue;
                    }

                    if (output.Datagram is null)
                    {
                        WriteInbox(new OutputFlushed());
                        return;
                    }

                    var current = Volatile.Read(ref _transport);
                    var transport = output.Transport ?? current;
                    if (transport is null)
                    {
                        continue;
                    }

                    if (ReferenceEquals(transport, current) == false)
                    {
                        // A late packet for the previous simulator is best effort: its failure must not fail
                        // the session that already moved to the new circuit.
                        try
                        {
                            await transport.SendAsync(output.Datagram, token).ConfigureAwait(false);
                        }
                        catch (Exception error) when (IsTransportError(error) && token.IsCancellationRequested == false)
                        {
                        }

                        continue;
                    }

                    try
                    {
                        await transport.SendAsync(output.Datagram, token).ConfigureAwait(false);
                    }
                    catch (SocketException) when (Volatile.Read(ref _everReady) && token.IsCancellationRequested == false)
                    {
                        // Windows refuses to send for the moments without Wi-Fi. The packet is lost like any other
                        // (send_packet, llmessage/net.cpp:336); only a long silence of the simulator ends the session.
                        Interlocked.Increment(ref _refusedSends);
                    }
                }
            }
            catch (Exception error) when (IsTransportError(error))
            {
                if (!token.IsCancellationRequested)
                {
                    WriteInbox(new NetworkFailed("CircuitSendFailed", false, SocketError: (error as SocketException)?.SocketErrorCode));
                }
            }
        }

        private static bool IsTransportError(Exception error)
        {
            return error is SocketException or IOException or ObjectDisposedException or OperationCanceledException;
        }

        private abstract record Input;
        private sealed record LoggedIn(LoginData Login) : Input;
        private sealed record SeedGranted(RegionCapabilities? Capabilities, AgentPreferences? SavedAgentPreferences) : Input;
        private sealed record NetworkFailed(string Code, bool CanLogout, int? HttpStatus = null, HttpRequestError? RequestError = null, SocketError? SocketError = null) : Input
        {
            public GridException? Cause { get; init; }
        }

        private sealed record CancelConnect : Input;
        private sealed record Disconnect : Input;
        private sealed record Incoming(byte[] Datagram, IDatagramTransport Transport, SemaphoreSlim Window) : Input;
        private sealed record UnroutedDatagram(byte[] Datagram, System.Net.IPEndPoint Source) : Input;
        private sealed record SendRaw(MessageId Kind, byte[] Body, bool Reliable, bool ZeroCode, TaskCompletionSource Completion) : Input;
        private sealed record SendRawToNeighbor(ulong RegionHandle, MessageId Kind, byte[] Body, bool Reliable, bool ZeroCode, TaskCompletionSource Completion) : Input;
        private sealed record ClockTick : Input;
        private sealed record AddressChanged(bool Reopen, bool Look) : Input;
        private sealed record SeedChecked(RegionContext Context, bool IsGone) : Input;
        /// <summary>Unacknowledged chat by packet sequence, with the line where it is one.</summary>
        private sealed class ChatInFlight : Dictionary<uint, SendChat?>
        {
            public void Add(uint sequence) => this[sequence] = null;

            public int RemoveWhere(Func<uint, bool> isDone)
            {
                var removed = 0;
                foreach (var sequence in Keys)
                {
                    // Removing while going through is allowed for this type
                    removed += isDone(sequence) && Remove(sequence) ? 1 : 0;
                }

                return removed;
            }
        }

        private sealed record SendChat(string Text, NearbyChatKind Kind, Guid Target, bool Conference, int Channel, CancellationToken Token, TaskCompletionSource Completion) : Input
        {
            public bool Offline { get; init; }
        }
        private sealed record ChangeMotion(MotionCommand Command, MovementControls Controls, TimeSpan? Duration, bool Enabled, CancellationToken Token, TaskCompletionSource Completion) : Input
        {
            public System.Numerics.Vector3 Target { get; init; }
            public System.Numerics.Quaternion TargetRotation { get; init; }
            public bool GlobalTarget { get; init; }
            // A sit approach target in this region's frame (0 = the agent's region): a seat across a border.
            public ulong TargetRegionHandle { get; init; }
            public IReadOnlySet<uint> SeatLocalIds { get; init; } = new HashSet<uint>();
            public CancellationToken ApproachOwner { get; init; }
            public byte State { get; init; }
            public byte Flags { get; init; }
            // Which State / Flags bits an UpdateState writes; the rest keep their latched values.
            public byte StateMask { get; init; } = 0xFF;
            public byte FlagsMask { get; init; } = 0xFF;
            public float DrawDistance { get; init; }
            public float LookYaw { get; init; }
            public float LookPitch { get; init; }
            public float YawDelta { get; init; }
            public bool MouseLookEnabled { get; init; }
            public bool TypingEnabled { get; init; }
            public bool AwayEnabled { get; init; }
            public bool CrouchEnabled { get; init; }
            public bool MouseButtonDown { get; init; }
        }
        private sealed record OutputFlushed : Input;
        /// <summary>
        /// One outbox entry: a datagram bound to the transport whose circuit produced it, the flush marker
        /// (null datagram), or a transport to dispose once everything queued before it has been sent.
        /// </summary>
        private sealed record Output(byte[]? Datagram, IDatagramTransport? Transport = null, IDatagramTransport? Retire = null);

        /// <summary>Disposes a replaced transport after the packets already queued for it have gone out.</summary>
        private void RetireTransport(IDatagramTransport? transport)
        {
            if (transport is not null && _outbox.Writer.TryWrite(new Output(null, null, transport)) == false)
            {
                transport.Dispose();
            }
        }
    }
}
