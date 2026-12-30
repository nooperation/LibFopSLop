using System.Net;
using System.Numerics;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Udp;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>A CrossedRegion or TeleportFinish destination is replacing the active region.</summary>
    public sealed record RegionTransitionStartedEvent(string Kind, ulong RegionHandle, IPEndPoint Simulator, Vector3 Position, Vector3 LookAt) : ClientEvent;

    public sealed record RegionTransitionFailedEvent(string Kind, string Code) : ClientEvent;

    public sealed record RemoteTeleportStartedEvent(uint TeleportFlags) : ClientEvent;

    internal sealed partial class ClientSession
    {
        // Diagnostics only: how many region handoffs this session has started, and when the last one began.
        private int _regionChanges;
        private long _regionChangeTimestamp;

        /// <summary>Racy by design (read from any thread): a snapshot for crash reports and status displays.</summary>
        internal SessionStateDiagnostics GetStateDiagnostics()
        {
            var changed = Volatile.Read(ref _regionChangeTimestamp);
            return new SessionStateDiagnostics(
                Active: Finished.IsCompleted == false,
                Connected: Connected.IsCompletedSuccessfully,
                Ready: _ready,
                EverReady: _everReady,
                Closing: _closing,
                RegionHandle: _login?.RegionHandle ?? 0,
                NeighborRegions: _neighbors.Count,
                TeleportPending: Volatile.Read(ref _teleportPending) != 0,
                TeleportMoving: _teleportMoving,
                RegionChanges: _regionChanges,
                SecondsSinceRegionChange: changed == 0 ? null : System.Diagnostics.Stopwatch.GetElapsedTime(changed).TotalSeconds);
        }

        /// <summary>
        /// Moves the session to another simulator: swappable transport and circuit, new seed, scene reset, then the
        /// ordinary startup path re-runs the handshake, movement and capability seeding for the new region.
        /// </summary>
        private async Task PromoteRegionAsync(string kind, SimulatorEndpoint simulator, string seedCapability, Vector3 position, Vector3 lookAt)
        {
            if (Interlocked.Exchange(ref _promoting, 1) != 0)
            {
                _events.TryWrite(new RegionTransitionFailedEvent(kind, "RegionTransitionInProgress"));
                return;
            }

            try
            {
                if (_login is not { } previous)
                {
                    _events.TryWrite(new RegionTransitionFailedEvent(kind, "RegionTransitionNotConnected"));
                    return;
                }

                if (Uri.TryCreate(seedCapability, UriKind.Absolute, out var seed) == false || seed.Scheme != Uri.UriSchemeHttps)
                {
                    _events.TryWrite(new RegionTransitionFailedEvent(kind, "RegionTransitionSeedInvalid"));
                    return;
                }

                IDatagramTransport transport;
                try
                {
                    transport = _services.OpenTransport(simulator.EndPoint);
                }
                catch (Exception error) when (error is System.Net.Sockets.SocketException or IOException)
                {
                    _events.TryWrite(new RegionTransitionFailedEvent(kind, "RegionTransitionOpenFailed"));
                    return;
                }

                // A region next to the destination stays a child: its queue keeps being polled from the reopened link
                // (the viewer's LLEventPoll survives the change, lleventpoll.cpp:200-207), and that first child request
                // acknowledges the transition batch. Any other region's queue is abandoned here, so acknowledge the
                // transition batch with one last request; otherwise the simulator redelivers it when the agent
                // next enters the region (a phantom second crossing).
                var previousStaysChild = _maximumNeighborRegions > 0 && RegionGridDistance(previous.RegionHandle, simulator.RegionHandle) == 1;
                if (previousStaysChild == false)
                {
                    AcknowledgeRegionEventQueue();
                }

                if (ClientTraceSwitches.Packets)
                {
                    Console.Error.WriteLine($"[promote] {kind} to={simulator.RegionHandle:x} endpoint={simulator.EndPoint}");
                }

                _events.TryWrite(new RegionTransitionStartedEvent(kind, simulator.RegionHandle, simulator.EndPoint, position, lookAt));
                _ready = false;
                _regionChanges++;
                Volatile.Write(ref _regionChangeTimestamp, System.Diagnostics.Stopwatch.GetTimestamp());
                _regionReadyDeadline = Now + s_startupTimeout;
                _closing = false;

                // The destination region normally ran as a child agent until this promotion, so its
                // ExtEnvironment document was already fetched through the child seed. Keep that document
                // as the active environment so the renderer can start the border sky/water transition
                // immediately instead of waiting for the agent capability round trip.
                var destinationEnvironment = _neighbors.TryGetValue(simulator.RegionHandle, out var destinationLink)
                    ? destinationLink.RegionEnvironment
                    : null;

                // The old region's capability scope, event queue and neighbour links end here; the new region
                // seeds its own from its announcement, as LLViewerRegion::setSeedCapability does. The viewer keeps
                // those regions alive as children, so their seeds and queue positions are kept for the reopened
                // links, and a destination that was already a child resumes its queue where the child poll stopped.
                RememberNeighborSeeds(previous, previousStaysChild ? _regionContext?.Grants : null, _regionContext?.LastBatchId);
                _resumedEventQueue = _knownNeighborSeeds.TryRemove(simulator.RegionHandle, out var destinationSeed)
                    && destinationSeed.Grants?.Find("EventQueueGet") is { } resumedQueue
                    && destinationSeed.Ack is { } resumedAck
                        ? (resumedQueue, resumedAck)
                        : null;
                CloseCapabilities();
                BeginPromotedRegionCapabilities();
                var destinationHandle = simulator.RegionHandle;
                ObjectController.DepartedObject[] departedObjects = [];
                if (previousStaysChild)
                {
                    // LLWorld keeps every LLViewerRegion that is still in range when the agent region changes
                    // (llworld.cpp:144-176): children next to the destination keep their circuits, capabilities and
                    // queues. Closing and reopening them made each simulator start a new circuit and resend its whole
                    // region. The destination's child link closes because the agent circuit takes over that simulator.
                    CloseNeighborsExcept(handle => handle != destinationHandle && RegionGridDistance(handle, destinationHandle) == 1, "RegionChanged");
                    _scene.RetainRegions(destinationHandle, handle => RegionGridDistance(handle, destinationHandle) <= 1);
                }
                else
                {
                    SetNeighborsAside();
                    _scene.Reset(destinationHandle);
                }

                if (previousStaysChild)
                {
                    // A walking crossing keeps every region (LLViewerRegion and its objects survive the agent region
                    // change). The destination simulator does not resend objects its child agent already received, so
                    // clearing them lost the whole new region until each object changed. Only circuit-scoped tables reset.
                    Objects.ResetCircuitScopedState();
                    Objects.RetainRegions(handle => RegionGridDistance(handle, destinationHandle) <= 1);
                }
                else
                {
                    // Only a simulator that was offered the object cache keeps count of what this client holds.
                    departedObjects = _offeredObjectCache ? Objects.CopyRegionObjects(previous.RegionHandle) : [];
                    Objects.Reset();
                }

                _offeredObjectCache = false;
                ResetRegionScopedSessionState();
                ReturnToDepartedRegions(destinationHandle, previous);
                _activeEnvironment = destinationEnvironment;

                // The region being left becomes a neighbor of the destination. The destination
                // simulator does not reliably announce it, so cache its root endpoint for the
                // neighbor restore that runs when the new region is ready.
                _knownNeighborEndpoints[previous.RegionHandle] = new SimulatorEndpoint(previous.RegionHandle, previous.Simulator);
                if (string.IsNullOrWhiteSpace(_regionName) == false)
                {
                    _knownNeighborNames[previous.RegionHandle] = (_regionName, _regionFlags);
                }

                var next = new LoginData(previous.Agent, previous.Session, previous.CircuitCode, simulator.EndPoint, simulator.RegionHandle, seed)
                {
                    SecureSession = previous.SecureSession,
                    AppearanceService = previous.AppearanceService,
                    AppearanceServiceStatus = previous.AppearanceServiceStatus,
                    AppearanceServiceHost = previous.AppearanceServiceHost,
                    ResponseFields = previous.ResponseFields,
                    Inventory = previous.Inventory,
                    Library = previous.Library,
                    LibraryOwnerId = previous.LibraryOwnerId,
                    Benefits = previous.Benefits,
                    Gestures = previous.Gestures,
                    EventCategories = previous.EventCategories,
                    EventNotifications = previous.EventNotifications,
                    ClassifiedCategories = previous.ClassifiedCategories,
                    Buddies = previous.Buddies,
                    ClockOffset = previous.ClockOffset,
                    AgentAccessMax = previous.AgentAccessMax,
                    AgentRegionAccess = previous.AgentRegionAccess,
                };

                var stale = _transport;
                _login = next;
                RetireCircuitTraffic(_circuit.TotalPacketsIn, _circuit.PacketsOut, _circuit.BytesIn, _circuit.BytesOut);
                var staleCircuit = _circuit;
                _circuit = new ReliableCircuit();
                Volatile.Write(ref _transport, transport);
                _useCircuit = null;
                _handshake = null;
                _handshakeConfirmed = false;
                _circuitConfirmed = false;
                _movementRequest = null;
                ArrivedAt = null;
                _movementRequestAcknowledged = false;
                _movementRequestExpired = false;
                _regionName = string.Empty;
                _regionFlags = 0;
                _regionObjectCapacity = 0;
                _regionSimAccess = 0;
                _regionWaterHeight = 0;
                _regionBillableFactor = 0;
                _regionHandshake = null;
                _regionId = Guid.Empty;
                _supportsServerBake = false;
                _avatarParentId = 0;
                _avatarSequence = null;
                _avatarLocalId = 0;
                _avatarPosition = position;
                Volatile.Write(ref _avatarMotion, null);

                _ = ReceiveAsync(transport, _stopToken);
                if (previousStaysChild || stale is null)
                {
                    RetireTransport(stale);
                }
                else
                {
                    KeepDepartedRegion(previous.RegionHandle, stale, staleCircuit, departedObjects);
                }

                // There is no way back to the old region, so this is repeated until _regionReadyDeadline decides
                _useCircuit = _circuit.Send(MessageId.UseCircuitCode, SimMessages.UseCircuit(next.CircuitCode, next.Agent, next.Session), true, false, Now, maxRetries: 30);
                DrainOutput();

                // The seed is independent of the circuit handshake, matching the viewer's setSeedCapability call.
                _ = Task.Run(() => GrantSeedAsync(next, _stopToken, kind));
                _ = lookAt;
                await Task.CompletedTask.ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Exchange(ref _promoting, 0);
            }
        }

        /// <summary>
        /// Packet sequences and local IDs are circuit-scoped. Keep old workflow completions from matching
        /// packets on the new circuit, and discard prompts whose objects belonged to the old region.
        /// </summary>
        private void ResetRegionScopedSessionState()
        {
            // The active ExtEnvironment document belonged to the region being left. A promotion that
            // captured the destination region's child document restores it right after this reset.
            _activeEnvironment = null;
            Interlocked.Increment(ref _regionCircuitGeneration);
            _chatInFlight.Clear();
            _pingsInFlight.Clear();
            _objectPackets.Clear();
            _pingId = 0;
            _nextPing = Now;
            _lastTeleportSequence = null;
            _latestSelfAppearance = -1;
            _acceptedOutfitVersion = null;
            _scriptPermissions.Clear();
            _scriptDialogs.Clear();

            // AvatarAnimation and attachment tracking compare LLUDP packet sequences. A new circuit
            // restarts those sequences, so keeping the old region's values would discard new updates.
            _avatarAnimationPackets.Clear();
            _avatarAnimationStates.Clear();
            _selfAnimationState = null;
            _animationLimitReported = false;
            _attachmentObjects.Clear();
            _attachmentAnimationSources.Clear();
            _attachmentAnimationSequences.Clear();
            _objectAnimations.Clear();

            var localTeleport = _pendingLocalTeleport;
            _pendingLocalTeleport = null;
            if (localTeleport?.Token.IsCancellationRequested == false)
            {
                localTeleport.Completion.TrySetException(new LocalTeleportException("LocalTeleportRegionChanged"));
            }
        }

        private void ObserveRegionChange(Packet packet, LoginData login)
        {
            switch (packet.Message)
            {
                case MessageId.CrossedRegion:
                    if (SimMessages.TryReadCrossedRegion(packet.Body, out var crossed) == true)
                    {
                        ObserveCrossedRegionLlsd(crossed, login);
                    }

                    break;
                case MessageId.TeleportStart:
                    ObserveRemoteTeleport(packet, login);
                    break;
                case MessageId.TeleportCancel:
                    _teleportMoving = false;
                    break;
                case MessageId.TeleportFinish:
                    if (SimMessages.TryReadTeleportFinish(packet.Body, out var finish) == true)
                    {
                        ObserveTeleportFinishLlsd(finish, login);
                    }

                    break;
            }
        }

        /// <summary>Applies TeleportFinish from either the UDP form or its EventQueueGet LLSD form.</summary>
        internal void ObserveTeleportFinishLlsd(SimTeleportFinish finish, LoginData login)
        {
            if (finish.AgentId != login.Agent)
            {
                return;
            }

            _teleportMoving = false;
            if (ClientTraceSwitches.Packets)
            {
                Console.Error.WriteLine($"[teleport finish] from={login.RegionHandle:x} to={finish.Simulator.RegionHandle:x} promoting={Volatile.Read(ref _promoting)}");
            }

            // Queue the arrival spiral for the new region's movement confirmation; the departure spiral
            // would have to go through the old circuit before promotion and is not emitted yet.
            _teleportArrivalEffectPending = true;
            _ = PromoteRegionAsync("TeleportFinish", finish.Simulator, finish.SeedCapability, _avatarPosition ?? Vector3.Zero, Vector3.Zero);
        }

        /// <summary>Applies CrossedRegion from either the UDP form or its EventQueueGet LLSD form.</summary>
        internal void ObserveCrossedRegionLlsd(SimCrossedRegion crossed, LoginData login)
        {
            if (crossed.AgentId != login.Agent || crossed.SessionId != login.Session)
            {
                return;
            }

            if (ClientTraceSwitches.Packets)
            {
                var position = FormattableString.Invariant($"{crossed.Position.X:0},{crossed.Position.Y:0},{crossed.Position.Z:0}");
                Console.Error.WriteLine($"[crossed] from={login.RegionHandle:x} to={crossed.Simulator.RegionHandle:x} position={position} promoting={Volatile.Read(ref _promoting)}");
            }

            _ = PromoteRegionAsync("CrossedRegion", crossed.Simulator, crossed.SeedCapability, crossed.Position, crossed.LookAt);
        }
    }
}
