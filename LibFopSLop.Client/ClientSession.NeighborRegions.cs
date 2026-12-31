using System.Collections.Concurrent;
using System.Net;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Udp;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const int DefaultMaximumNeighborLinks = 8;
        private readonly ConcurrentDictionary<ulong, NeighborRegionLink> _neighbors = new();
        private readonly ConcurrentDictionary<ulong, SimulatorEndpoint> _pendingNeighbors = new();

        // Endpoints survive a region change so a region this avatar has already visited can reopen its
        // child circuits. Simulators do not always repeat EnableSimulator after the avatar returns.
        private readonly ConcurrentDictionary<ulong, SimulatorEndpoint> _knownNeighborEndpoints = new();

        /// <summary>
        /// Child seeds (and last event-queue acks) kept across region changes. The viewer never drops a neighbouring
        /// LLViewerRegion on teleport or crossing, so its seed and event poll keep running (llworld.cpp:144-176
        /// reuses an alive region; llviewerregion.cpp:3371-3391 treats a repeated seed as a duplicate). The simulator
        /// therefore does not send EstablishAgentCommunication again for a region the agent already has as a child,
        /// and a reopened link has to reuse the seed it had.
        /// </summary>
        private readonly ConcurrentDictionary<ulong, KnownNeighborSeed> _knownNeighborSeeds = new();

        private sealed record KnownNeighborSeed(Uri Seed, RegionCapabilities? Grants, LlsdXml.Value? Ack);
        private readonly ConcurrentDictionary<ulong, (string Name, ulong Flags)> _knownNeighborNames = new();
        private int _maximumNeighborRegions = DefaultMaximumNeighborLinks;

        /// <summary>The active region identity, or null before entry.</summary>
        public CurrentRegion? CurrentRegion
        {
            get
            {
                if (_login is not { } login || _ready == false)
                {
                    return null;
                }

                return new CurrentRegion(login.RegionHandle, _regionName, _regionFlags)
                {
                    RegionId = _regionId,
                    ObjectCapacity = _regionObjectCapacity,
                    SimAccess = _regionSimAccess,
                    WaterHeight = _regionWaterHeight,
                    BillableFactor = _regionBillableFactor,
                };
            }
        }

        /// <summary>Announced neighbour regions, keyed by region handle.</summary>
        public IReadOnlyList<ulong> NeighborRegions => _neighbors.Keys.ToArray();

        internal void SetMaximumNeighborRegions(int limit)
        {
            var wasOff = _maximumNeighborRegions == 0;
            _maximumNeighborRegions = Math.Clamp(limit, 0, 32);

            // Keep the links closest to the agent's region and drop the farthest ones first.
            var current = _login?.RegionHandle ?? 0;
            var ordered = _neighbors.Keys
                .OrderBy(handle => RegionGridDistance(current, handle))
                .ToArray();
            var closed = new List<ClosedByLimit>();
            foreach (var handle in ordered.Skip(_maximumNeighborRegions))
            {
                if (_neighbors.TryGetValue(handle, out var link) == true)
                {
                    closed.Add(new ClosedByLimit(handle, link.RegionHandshake, link.OfferedObjectCache));
                    // Its simulator announced it once. Raising the limit opens it again from here.
                    _pendingNeighbors[handle] = new SimulatorEndpoint(handle, link.EndPoint);
                }

                CloseNeighbor(handle, "NeighborLimitChanged");
            }

            if (closed.Count > 0 || (_maximumNeighborRegions == 0 && wasOff == false))
            {
                // Behind what those regions sent and the reader has not come to yet
                WriteInbox(new NeighborsClosedByLimit([.. closed]));
            }

            // Raising the limit reuses simulators that were announced while the limit was lower.
            var missing = _maximumNeighborRegions - _neighbors.Count;
            if (missing <= 0)
            {
                return;
            }

            foreach (var simulator in _pendingNeighbors.Values
                .OrderBy(endpoint => RegionGridDistance(current, endpoint.RegionHandle))
                .Take(missing)
                .ToArray())
            {
                _ = OpenNeighborAsync(simulator);
            }

            if (wasOff == true)
            {
                // A region left by a teleport to the one next to it is not announced: its simulator still has the agent
                WriteInbox(new NeighborsWantedAgain());
            }
        }

        private sealed record NeighborsClosedByLimit(ClosedByLimit[] Closed) : Input;

        private sealed record NeighborsWantedAgain : Input;

        /// <summary>
        /// Forgets the objects and avatars of regions the limit closed. Nothing tells of them any more, and they stayed in memory until the
        /// next change of region. A region opened again meanwhile keeps what it has sent since. Without neighbours none is kept,
        /// nor one whose circuit had ended before.
        /// </summary>
        private void ForgetNeighborsClosedByLimit(ClosedByLimit[] closed)
        {
            var current = _login?.RegionHandle ?? 0;
            bool Keeps(ulong handle) => handle == current || _neighbors.ContainsKey(handle) == true
                || (_maximumNeighborRegions > 0 && Array.Exists(closed, region => region.Region == handle) == false);
            RememberForgotten(closed, Objects.RetainRegions(Keeps));
            _scene.ForgetRegions(Keeps);
        }

        private static int RegionGridDistance(ulong left, ulong right)
        {
            if (left == 0 || right == 0)
            {
                return int.MaxValue;
            }

            var leftX = (long)((left >> 32) / 256);
            var leftY = (long)((left & 0xFFFF_FFFF) / 256);
            var rightX = (long)((right >> 32) / 256);
            var rightY = (long)((right & 0xFFFF_FFFF) / 256);
            return (int)Math.Max(Math.Abs(leftX - rightX), Math.Abs(leftY - rightY));
        }

        private void ObserveRegionTransition(Packet packet)
        {
            switch (packet.Message)
            {
                case MessageId.EnableSimulator:
                    if (SimMessages.TryReadEnableSimulator(packet.Body, out var simulator) == true)
                    {
                        ObserveEnableSimulatorLlsd(simulator);
                    }

                    break;
                case MessageId.DisableSimulator:
                    if (SimMessages.TryReadDisableSimulator(packet.Body, out var acknowledged) == false || acknowledged == false)
                    {
                        return;
                    }

                    // DisableSimulator is sender-scoped. A message from the active simulator disables that
                    // region, not its neighbours; neighbour links close themselves through CloseNeighbor.
                    // The viewer force-disconnects the agent when its current region is disabled.
                    Fail("SimulatorDisabled");
                    break;
            }
        }

        /// <summary>Applies EnableSimulator from either the UDP form or its EventQueueGet LLSD form.</summary>
        internal void ObserveEnableSimulatorLlsd(SimulatorEndpoint simulator)
        {
            if (simulator.RegionHandle != 0)
            {
                _knownNeighborEndpoints[simulator.RegionHandle] = simulator;
            }

            if (ClientTraceSwitches.Packets)
            {
                Console.Error.WriteLine($"[neighbor announced] {simulator.RegionHandle:x} {simulator.EndPoint}");
            }

            if (simulator.RegionHandle == _login?.RegionHandle)
            {
                return;
            }

            _events.TryWrite(new NeighborRegionAnnouncedEvent(simulator.RegionHandle, simulator.EndPoint));
            _ = OpenNeighborAsync(simulator);
        }

        /// <summary>
        /// Reopens child circuits that were announced before a region change. The simulator may not send
        /// EnableSimulator again when an avatar returns, so without this Nearby loses every neighboring
        /// region after crossing or teleporting away and back.
        /// </summary>
        private void RestoreKnownNeighbors()
        {
            if (_login is not { } login || _maximumNeighborRegions <= 0)
            {
                return;
            }

            var current = login.RegionHandle;
            var candidates = _knownNeighborEndpoints.Values
                .Where(simulator => simulator.RegionHandle != current
                    && RegionGridDistance(current, simulator.RegionHandle) == 1
                    && _neighbors.ContainsKey(simulator.RegionHandle) == false)
                .OrderBy(simulator => RegionGridDistance(current, simulator.RegionHandle))
                .ToArray();
            if (ClientTraceSwitches.Packets)
            {
                Console.Error.WriteLine($"[neighbor restore] current={current:x} cached={_knownNeighborEndpoints.Count} candidates={candidates.Length} open={_neighbors.Count}");
            }

            foreach (var simulator in candidates)
            {
                if (_neighbors.Count >= _maximumNeighborRegions)
                {
                    break;
                }

                _ = OpenNeighborAsync(simulator, announceRestore: true);
            }
        }

        /// <summary>
        /// Seeds a child region's capabilities from EstablishAgentCommunication. The viewer matches the announced
        /// simulator endpoint to its neighbour list and calls setSeedCapability; without this the child region keeps
        /// repeating the announcement and will not accept a border crossing.
        /// </summary>
        internal void ObserveEstablishAgentCommunicationLlsd(LlsdXml.Value body, LoginData login)
        {
            if (SimMessages.TryReadEstablishAgentCommunicationLlsd(body, out var message) == false || message.AgentId != login.Agent)
            {
                return;
            }

            foreach (var link in _neighbors.Values)
            {
                if (link.MatchesEndpoint(message.EndPoint) == true)
                {
                    SeedNeighbor(link, message.SeedCapability);
                    return;
                }
            }

            // The announcement can arrive before EnableSimulator opens the circuit; the repeated message will match
            // the link once it exists.
        }

        /// <summary>
        /// Establishes a child region's grants and starts its event poll. Known grants (a region kept across a region
        /// change) are reused without posting the seed again: the simulator revokes a root agent's seed once the
        /// agent leaves, but its EventQueueGet keeps serving the child agent, as the viewer's surviving event poll does.
        /// </summary>
        private void SeedNeighbor(NeighborRegionLink link, Uri seedCapability, RegionCapabilities? knownGrants = null)
        {
            if (link.TryBeginSeed(seedCapability, out var token) == false)
            {
                return;
            }

            if (_services.CapabilitiesHttp is not { } http)
            {
                link.FailSeed(seedCapability);
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    var grants = knownGrants
                        ?? await http.DiscoverCapabilitiesAsync(seedCapability, _services.AdditionalCapabilities, token).ConfigureAwait(false);
                    if (link.CompleteSeed(seedCapability, grants) == false)
                    {
                        return;
                    }

                    _events.TryWrite(new NeighborCapabilitiesReceivedEvent(link.RegionHandle, grants.Names));
                    if (ClientTraceSwitches.Packets)
                    {
                        Console.Error.WriteLine($"[neighbor caps {link.RegionHandle:x}] {grants.Names.Count} grants{(knownGrants is null ? string.Empty : " (kept)")}");
                    }

                    // The viewer fetches each region's SimulatorFeatures as soon as its capabilities arrive
                    // (LLViewerRegion::requestSimulatorFeatures); the child document drives per-object
                    // feature decisions such as the physics shape types that region supports.
                    if (grants.Contains("SimulatorFeatures") == true)
                    {
                        _ = Task.Run(() => FetchNeighborSimulatorFeaturesAsync(link, http, token), CancellationToken.None);
                    }

                    // The viewer loads each region's environment from that region's ExtEnvironment grant
                    // (LLEnvironment::loadFromRegion); child sky/water documents are kept for border blending.
                    if (grants.Contains("ExtEnvironment") == true)
                    {
                        _ = Task.Run(() => FetchNeighborEnvironmentAsync(link, http, token), CancellationToken.None);
                    }

                    if (grants.Contains("EventQueueGet") == false)
                    {
                        link.ResetSeed(seedCapability);
                        return;
                    }

                    await PollNeighborEventQueueAsync(link, http, seedCapability, grants, token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is GridException or OperationCanceledException or ObjectDisposedException)
                {
                    if (ClientTraceSwitches.Packets)
                    {
                        Console.Error.WriteLine($"[neighbor caps {link.RegionHandle:x}] failed {error.GetType().Name} {(error as GridException)?.HttpStatus} {error.Message}");
                    }

                    if (error is GridException)
                    {
                        ForgetNeighborSeed(link.RegionHandle, seedCapability);
                    }

                    link.FailSeed(seedCapability);
                    _events.TryWrite(new NeighborCapabilitiesFailedEvent(link.RegionHandle,
                        error is GridException failure ? failure.Code.ToString() : "CapabilitiesCanceled",
                        (error as GridException)?.HttpStatus));
                }
            });
        }

        /// <summary>
        /// Fetches a child region's own SimulatorFeatures document. The viewer requests it as soon as the
        /// region's capabilities arrive (LLViewerRegion::requestSimulatorFeatures, llviewerregion.cpp:3428-3431)
        /// and retries any transport/HTTP failure up to 30 times without retrying a malformed 200
        /// (llviewerregion.cpp:90,539-612). The document is kept on the neighbour link so per-object decisions
        /// (for example the physics shape types a neighbour object's region supports) use that region's answer.
        /// </summary>
        private async Task FetchNeighborSimulatorFeaturesAsync(NeighborRegionLink link, GridHttp http, CancellationToken token)
        {
            var seed = link.CapabilitySeed;
            if (seed is null)
            {
                return;
            }

            if (link.Capabilities is not { } initialGrants || initialGrants.Contains("SimulatorFeatures") == false)
            {
                _events.TryWrite(new NeighborSimulatorFeaturesUnavailableEvent(link.RegionHandle, "SimulatorFeaturesNotGranted"));
                return;
            }

            const int MaximumFeatureAttempts = 30;
            GridException? failure = null;
            for (var attempt = 1; attempt <= MaximumFeatureAttempts; attempt++)
            {
                if (link.Capabilities is not { } grants || link.CapabilitySeed is null)
                {
                    return;
                }

                try
                {
                    var features = await http.GetSimulatorFeaturesAsync(grants, token).ConfigureAwait(false);
                    link.SetSimulatorFeatures(features);
                    _events.TryWrite(new NeighborSimulatorFeaturesReceivedEvent(link.RegionHandle, features));
                    return;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (GridException error)
                {
                    failure = error;
                    if (error.Code == GridErrorCode.HttpFailure && error.HttpStatus is 404 or 410)
                    {
                        // The region's capability URLs expired. EstablishAgentCommunication normally repeats the
                        // seed; re-fetch it here as the viewer does before its next attempt.
                        try
                        {
                            var refreshed = await http.DiscoverCapabilitiesAsync(seed, _services.AdditionalCapabilities, token).ConfigureAwait(false);
                            link.UpdateCapabilities(seed, refreshed);
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            return;
                        }
                        catch (GridException refreshError)
                        {
                            failure = refreshError;
                        }

                        continue;
                    }

                    if (attempt >= MaximumFeatureAttempts || IsRetryableFeatureFailure(error) == false)
                    {
                        break;
                    }
                }
            }

            _events.TryWrite(new NeighborSimulatorFeaturesUnavailableEvent(link.RegionHandle, failure?.Code.ToString() ?? "SimulatorFeaturesUnavailable"));
        }

        /// <summary>
        /// Fetches a child region's own ExtEnvironment document. The viewer loads each region's environment
        /// from that region's grant (LLEnvironment::loadFromRegion); sky and water settings differ per region,
        /// so the document is kept for border blending and diagnostics. External day-cycle/sky settings assets
        /// are resolved through the grid-wide ViewerAsset capability and cached.
        /// </summary>
        private async Task FetchNeighborEnvironmentAsync(NeighborRegionLink link, GridHttp http, CancellationToken token)
        {
            var seed = link.CapabilitySeed;
            if (seed is null)
            {
                return;
            }

            if (link.Capabilities is not { } initialGrants || initialGrants.Contains("ExtEnvironment") == false)
            {
                _events.TryWrite(new NeighborEnvironmentUnavailableEvent(link.RegionHandle, "ExtEnvironmentNotGranted"));
                return;
            }

            const int MaximumAttempts = 3;
            GridException? failure = null;
            for (var attempt = 1; attempt <= MaximumAttempts; attempt++)
            {
                if (link.Capabilities is not { } grants || link.CapabilitySeed is null)
                {
                    return;
                }

                try
                {
                    var document = await http.GetEnvironmentAsync(grants, parcelId: null, token).ConfigureAwait(false);
                    var settings = EnvironmentSettings.Read(
                        document,
                        EnvironmentSettings.DefaultDayLength,
                        EnvironmentSettings.DefaultDayOffset);
                    settings = await ResolveExternalEnvironmentAsync(settings, token).ConfigureAwait(false);
                    link.SetEnvironment(settings);
                    _events.TryWrite(new NeighborEnvironmentReceivedEvent(link.RegionHandle, settings));
                    return;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (GridException error)
                {
                    failure = error;
                    if (error.Code == GridErrorCode.HttpFailure && error.HttpStatus is 404 or 410)
                    {
                        try
                        {
                            var refreshed = await http.DiscoverCapabilitiesAsync(seed, _services.AdditionalCapabilities, token).ConfigureAwait(false);
                            link.UpdateCapabilities(seed, refreshed);
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            return;
                        }
                        catch (GridException refreshError)
                        {
                            failure = refreshError;
                        }

                        continue;
                    }

                    if (attempt >= MaximumAttempts || IsRetryableFeatureFailure(error) == false)
                    {
                        break;
                    }
                }
            }

            _events.TryWrite(new NeighborEnvironmentUnavailableEvent(link.RegionHandle, failure?.Code.ToString() ?? "ExtEnvironmentUnavailable"));
        }

        /// <summary>
        /// Keeps a child region's event queue alive. The viewer creates one event poll per region; the simulator
        /// repeats EstablishAgentCommunication until the child's poll is running, and crossings are not handed off
        /// while the destination region is still waiting for it.
        /// </summary>
        private async Task PollNeighborEventQueueAsync(NeighborRegionLink link, GridHttp http, Uri seedCapability,
            RegionCapabilities grants, CancellationToken token)
        {
            LlsdXml.Value ack = link.EventQueueAck ?? new LlsdXml.Undefined();
            var failures = 0;
            try
            {
                while (token.IsCancellationRequested == false)
                {
                    var started = _services.Time.GetTimestamp();
                    try
                    {
                        var batch = await http.PollEventQueueAsync(grants, ack, token).ConfigureAwait(false);
                        if (ClientTraceSwitches.EventQueue)
                        {
                            Console.Error.WriteLine($"[eq neighbor poll {link.RegionHandle:x}] id={LlsdNotation.Write(batch.Id, includeHeader: false)} ack={LlsdNotation.Write(ack, includeHeader: false)} messages={batch.Messages.Count}");
                        }

                        failures = 0;
                        var duplicate = ack is not LlsdXml.Undefined && ack.Equals(batch.Id);
                        link.EventQueueAck = batch.Id;
                        if (duplicate == false)
                        {
                            foreach (var message in batch.Messages)
                            {
                                if (WriteInbox(new NeighborQueueMessage(link.RegionHandle, message)) == false)
                                {
                                    return;
                                }
                            }
                        }

                        ack = batch.Id;
                        if (duplicate == true)
                        {
                            await Task.Delay(TimeSpan.FromMilliseconds(100), _services.Time, token).ConfigureAwait(false);
                        }
                    }
                    catch (GridException error)
                    {
                        if (ClientTraceSwitches.EventQueue)
                        {
                            Console.Error.WriteLine($"[eq neighbor poll {link.RegionHandle:x}] error status={error.HttpStatus} code={error.Code} ms={_services.Time.GetElapsedTime(started).TotalMilliseconds:0}");
                        }

                        var normalTimeout = _services.Time.GetElapsedTime(started) >= TimeSpan.FromSeconds(10)
                            && (error.HttpStatus is 499 or 500 or 502 or 503 or 504 || error is { Code: GridErrorCode.TransportFailure, HttpStatus: null, RequestError: null });
                        if (normalTimeout == true)
                        {
                            failures = 0;
                            continue;
                        }

                        if (error.HttpStatus is 404 or 410)
                        {
                            // The region's capability node ended; a later announcement seeds a new one.
                            ForgetNeighborSeed(link.RegionHandle, seedCapability);
                            link.ResetSeed(seedCapability);
                            return;
                        }

                        if (failures >= 15)
                        {
                            link.ResetSeed(seedCapability);
                            _events.TryWrite(new NeighborCapabilitiesFailedEvent(link.RegionHandle, "NeighborEventQueueFailed", error.HttpStatus));
                            return;
                        }

                        await Task.Delay(TimeSpan.FromSeconds(1 + 3 * failures), _services.Time, token).ConfigureAwait(false);
                        failures++;
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (ObjectDisposedException)
            {
                // Capability HTTP is disposed during shutdown.
            }
        }

        /// <summary>
        /// Applies one EventQueueGet message from a child region's own queue. The viewer runs an LLEventPoll
        /// per simulator and feeds every batch through the shared template handlers, so the region-scoped
        /// events (parcel properties, coarse locations, script dialogs, transitions) use the same adapters as
        /// the active region's queue. DisableSimulator is the one region-scoped difference: a child queue can
        /// only disable its own region, never the agent's.
        /// </summary>
        private void HandleNeighborQueueMessage(ulong regionHandle, SimulatorQueueMessage message, LoginData login)
        {
            if (ClientTraceSwitches.Packets)
            {
                Console.Error.WriteLine($"[neighbor eq {regionHandle:x}] {message.Name}");
            }

            if (message.Name == "DisableSimulator")
            {
                CloseNeighbor(regionHandle, "NeighborDisabledBySimulator");
                return;
            }

            // Object-scoped EQ replies are matched by object/item id, not by the agent region: a script's
            // GetScriptRunning reply arrives on the circuit that carries the object (the child queue for a
            // neighbour object), exactly as DispatchEventBatch handles it for the active region.
            ObserveObjectScriptState(message);
            HandleLlsdEventCore(message, regionHandle, login);
        }

        private async Task OpenNeighborAsync(SimulatorEndpoint simulator, bool announceRestore = false)
        {
            if (_login is not { } login || _closing == true)
            {
                return;
            }

            if (simulator.RegionHandle == login.RegionHandle)
            {
                // A region just left still announces its neighbours, the agent's own region among them. LLWorld::addRegion
                // keeps the region it has (llworld.cpp:152-158); a child link here would take over the simulator's
                // datagrams, and the agent's circuit would starve until its heartbeat times out.
                return;
            }

            if (_neighbors.TryGetValue(simulator.RegionHandle, out var existing) == true)
            {
                if (existing.EndPoint.Equals(simulator.EndPoint) == true)
                {
                    return;
                }

                // The viewer replaces a region whose announced host changed.
                CloseNeighbor(simulator.RegionHandle, "NeighborEndpointChanged");
            }

            if (_neighbors.Count >= _maximumNeighborRegions)
            {
                // Remember the announcement so raising the limit can open it without another region entry.
                _pendingNeighbors[simulator.RegionHandle] = simulator;
                _events.TryWrite(new NeighborRegionClosedEvent(simulator.RegionHandle, "NeighborLimitReached"));
                return;
            }

            if (ClientTraceSwitches.Packets)
            {
                Console.Error.WriteLine($"[neighbor open] {simulator.RegionHandle:x} {simulator.EndPoint}");
            }

            IDatagramTransport transport;
            try
            {
                transport = _services.OpenTransport(simulator.EndPoint);
            }
            catch (Exception error) when (error is System.Net.Sockets.SocketException or IOException)
            {
                _pendingNeighbors.TryRemove(simulator.RegionHandle, out _);
                _events.TryWrite(new NeighborRegionClosedEvent(simulator.RegionHandle, "NeighborCircuitOpenFailed"));
                return;
            }

            var regionHandle = simulator.RegionHandle;
            Action<ClientEvent> publish = update =>
            {
                if (update is NeighborRegionReadyEvent ready && string.IsNullOrWhiteSpace(ready.RegionName) == false)
                {
                    _knownNeighborNames[ready.RegionHandle] = (ready.RegionName, ready.RegionFlags);
                }

                _events.TryWrite(update);
            };
            var link = NeighborRegionLink.Start(transport, simulator.EndPoint, regionHandle, login.CircuitCode,
                login.Agent, login.Session, _services.Time, _started, _stopToken, publish,
                packet => WriteInbox(new NeighborPacket(regionHandle, packet)), CloseNeighbor,
                (region, cacheId) => _services.ObjectCache?.HasEntries(region, cacheId) == true);
            if (_neighbors.TryAdd(simulator.RegionHandle, link) == false)
            {
                await link.DisposeAsync().ConfigureAwait(false);
                return;
            }

            _pendingNeighbors.TryRemove(simulator.RegionHandle, out _);
            if (_knownNeighborSeeds.TryGetValue(regionHandle, out var knownSeed) == true)
            {
                link.EventQueueAck = knownSeed.Ack;
                SeedNeighbor(link, knownSeed.Seed, knownSeed.Grants);
            }

            if (announceRestore == true)
            {
                // A restored link is opened without a fresh EnableSimulator, so the viewmodel needs the
                // same announced/ready notifications to refresh Nearby and the region summary.
                _events.TryWrite(new NeighborRegionAnnouncedEvent(regionHandle, simulator.EndPoint));
                if (_knownNeighborNames.TryGetValue(regionHandle, out var known) == true)
                {
                    _events.TryWrite(new NeighborRegionReadyEvent(regionHandle, known.Name, known.Flags));
                }
            }
        }

        private sealed record NeighborPacket(ulong RegionHandle, Packet Packet) : Input;

        private sealed record NeighborQueueMessage(ulong RegionHandle, SimulatorQueueMessage Message) : Input;

        /// <summary>Applies the neighbour traffic the viewer would process for its child-region objects and scripts.</summary>
        private void HandleNeighborPayload(Packet packet, ulong regionHandle, LoginData login)
        {
            switch (packet.Message)
            {
                case MessageId.EnableSimulator:
                    ObserveRegionTransition(packet);
                    break;
                case MessageId.LayerData when _ready == true && _closing == false:
                    // The viewer renders neighbour terrain too; LayerData on a child circuit carries the
                    // same group header and patch payload as the current region.
                    PublishTerrainPatches(packet.Body, regionHandle);
                    break;
                case MessageId.ObjectUpdate or MessageId.ObjectUpdateCompressed or MessageId.ObjectUpdateCached or MessageId.ImprovedTerseObjectUpdate:
                {
                    var rows = ObjectUpdateRows.Decode(packet, regionHandle);
                    Objects.Observe(packet, regionHandle, rows);
                    ApplyPostponedAttachedSounds();
                    _scene.Observe(packet, regionHandle, rows);
                    break;
                }
                case MessageId.KillObject:
                    ForgetMaterialOverrides(packet, regionHandle);
                    Objects.Observe(packet, regionHandle);
                    _scene.Observe(packet, regionHandle);
                    break;
                case MessageId.ObjectProperties:
                    Objects.Observe(packet, regionHandle);
                    break;
                case MessageId.NameValuePair or MessageId.RemoveNameValuePair:
                    ObserveNameValueMessage(packet);
                    break;
                case MessageId.ObjectPropertiesFamily:
                    ObserveObjectPropertiesFamily(packet);
                    break;
                case MessageId.AvatarAnimation when _ready == true && _closing == false:
                    Interlocked.Increment(ref _avatarAnimationRawPackets);
                    ObserveAvatarAnimations(packet, login, regionHandle);
                    break;
                case MessageId.AvatarAppearance when _ready == true && _closing == false:
                    // Peer appearances arrive on the avatar's region circuit, including neighbours.
                    ObserveAvatarAppearance(packet, login.Agent);
                    break;
                case MessageId.ObjectAnimation when _ready == true && _closing == false:
                    ObserveObjectAnimation(packet);
                    break;
                case MessageId.ImprovedInstantMessage when _ready == true && _closing == false:
                    PublishInstantMessage(packet.Body, login.Agent, regionHandle);
                    break;
                case MessageId.OfferCallingCard when _ready == true && _closing == false:
                    ObserveCallingCardOffer(packet, regionHandle);
                    break;
                case MessageId.ScriptDialog when _ready == true && _closing == false:
                    ObserveScriptDialog(packet, regionHandle);
                    break;
                case MessageId.ScriptQuestion when _ready == true && _closing == false:
                    ObserveScriptQuestion(packet, regionHandle);
                    break;
                case MessageId.ScriptControlChange when _ready == true && _closing == false:
                    ObserveScriptControlChanges(packet);
                    break;
                case MessageId.PayPriceReply when _ready == true && _closing == false:
                    ObservePayPrice(packet);
                    break;
                case MessageId.AvatarSitResponse when _ready == true && _closing == false:
                    // A seat across a border answers on its own circuit (the official message system handles every
                    // circuit alike; process_avatar_sit_response, llviewermessage.cpp:4218).
                    if (SimMessages.TryReadSitResponse(packet.Body, out var neighbourSit) == true)
                    {
                        ObserveAvatarSitResponse(neighbourSit, login);
                    }

                    break;
                case MessageId.AlertMessage or MessageId.AgentAlertMessage when _ready == true && _closing == false:
                    // For example "There is no suitable surface to sit on" from a neighbour's seat.
                    if (SimMessages.TryReadAlert(packet, login.Agent, out var neighbourAlert) == true)
                    {
                        Objects.NoteAlert(neighbourAlert.Message);
                        _events.TryWrite(new SimulatorAlertEvent(neighbourAlert.Message, neighbourAlert.Modal, neighbourAlert.AgentOnly,
                            Array.AsReadOnly(neighbourAlert.Information.Select(info => new SimulatorAlertInfo(info.Name, info.ExtraParameters) { Parameters = info.Parameters }).ToArray())));
                    }

                    break;
                case MessageId.ParcelProperties or MessageId.ParcelDwellReply or MessageId.ParcelAccessListReply when _ready == true && _closing == false:
                    ObserveParcels(packet, regionHandle);
                    break;
                case MessageId.ParcelOverlay when _ready == true && _closing == false:
                    ObserveParcelOverlay(packet, regionHandle);
                    break;
                case MessageId.ParcelMediaUpdate or MessageId.ParcelMediaCommandMessage or MessageId.ParcelObjectOwnersReply or MessageId.ForceObjectSelect when _ready == true && _closing == false:
                    ObserveParcels(packet, regionHandle);
                    break;
                case MessageId.CoarseLocationUpdate when _ready == true && _closing == false:
                    ObserveCoarseLocations(packet, regionHandle);
                    break;
                case MessageId.ChatFromSimulator when _receiveNearbyChat == true && _ready == true:
                    PublishChat(packet.Body);
                    break;
                case MessageId.ViewerEffect when _ready == true && _closing == false:
                    // Effects are broadcast on the circuit whose region they belong to, so a nearby
                    // avatar's teleport spiral can arrive through its child-agent circuit.
                    ObserveViewerEffects(packet, regionHandle);
                    break;
                case MessageId.SoundTrigger or MessageId.AttachedSound or MessageId.AttachedSoundGainChange or MessageId.PreloadSound
                    when _ready == true && _closing == false:
                    ObserveSounds(packet);
                    break;
                case MessageId.TransferInfo or MessageId.TransferPacket or MessageId.TransferAbort when _ready == true && _closing == false:
                    // The viewer's transfer manager is circuit-agnostic: replies arrive on the circuit that carries
                    // the object, which is the neighbour circuit for task-inventory assets.
                    ObserveInventoryAssetTransfer(packet);
                    ObserveEstateAssetTransfer(packet);
                    break;
                case MessageId.GenericStreamingMessage when _ready == true && _closing == false:
                    ObserveGenericStreamingMessage(packet, regionHandle);
                    break;
                case MessageId.EstateOwnerMessage when _ready == true && _closing == false:
                    ObserveEstateOwnerMessage(packet, regionHandle);
                    break;
                case MessageId.LoadURL when _ready == true && _closing == false:
                    ObserveLoadUrl(packet);
                    break;
                case MessageId.TeleportProgress or MessageId.ScriptTeleportRequest when _ready == true && _closing == false:
                    ObserveTeleportExtras(packet, login);
                    break;
                case MessageId.MuteListUpdate or MessageId.UseCachedMuteList when _ready == true && _closing == false:
                    ObserveMuteListNotifications(packet, regionHandle);
                    break;
                case MessageId.SendXferPacket or MessageId.AbortXfer or MessageId.ConfirmXferPacket when _ready == true && _closing == false:
                    ObserveXfer(packet);
                    break;
                case MessageId.ReplyTaskInventory when _ready == true && _closing == false:
                    ObserveReplyTaskInventory(packet);
                    break;
                case MessageId.AssetUploadComplete when _ready == true && _closing == false:
                    if (SimMessages.TryReadAssetUploadComplete(packet.Body, out var uploadedId, out var uploadedType, out var uploaded) == true)
                    {
                        ObserveLegacyAssetUploadComplete(uploadedId, uploadedType, uploaded);
                        _events.TryWrite(new AssetUploadCompletedEvent(uploadedId, uploadedType, uploaded));
                    }

                    break;
            }
        }

        /// <summary>
        /// A datagram from an endpoint with no open route. Teleports and region crossings start this way, so the
        /// transition messages are decoded and handed to the normal handlers; other traffic is ignored.
        /// </summary>
        private void ObserveUnroutedDatagram(byte[] datagram, IPEndPoint source)
        {
            if (LibFopSLop.Protocol.Wire.PacketCodec.TryDecode(datagram, out var packet) == false)
            {
                return;
            }

            if (ClientTraceSwitches.Packets)
            {
                Console.Error.WriteLine($"[unrouted] {packet.Message} from {source}");
                if (packet.Message == MessageId.RegionHandshake)
                {
                    Console.Error.WriteLine("[unrouted handshake] " + source);
                }
            }

            if (_login is not { } login)
            {
                return;
            }

            switch (packet.Message)
            {
                case MessageId.EnableSimulator:
                    ObserveRegionTransition(packet);
                    break;
                case MessageId.CrossedRegion or MessageId.TeleportStart or MessageId.TeleportFinish:
                    ObserveRegionChange(packet, login);
                    break;
                case MessageId.TeleportFailed:
                    ObserveRemoteTeleport(packet, login);
                    break;
            }
        }

        /// <summary>Drops a cached child seed once the simulator ends that child connection or the seed fails.</summary>
        private void ForgetNeighborSeed(ulong regionHandle, Uri seed)
        {
            if (_knownNeighborSeeds.TryGetValue(regionHandle, out var known) == true && Equals(known.Seed, seed) == true)
            {
                _knownNeighborSeeds.TryRemove(KeyValuePair.Create(regionHandle, known));
            }
        }

        /// <summary>
        /// Keeps every established child seed, and the region being left, before a region change closes the links.
        /// </summary>
        private void RememberNeighborSeeds(LoginData previous, RegionCapabilities? previousGrants, LlsdXml.Value? previousAck)
        {
            foreach (var (handle, link) in _neighbors)
            {
                if (link.CapabilitySeed is { } seed)
                {
                    _knownNeighborSeeds[handle] = new KnownNeighborSeed(seed, link.Capabilities, link.EventQueueAck);
                }
            }

            // The root seed is revoked once the agent leaves, so the region only stays reusable through its grants.
            if (previousGrants is null)
            {
                _knownNeighborSeeds.TryRemove(previous.RegionHandle, out _);
                return;
            }

            _knownNeighborSeeds[previous.RegionHandle] = new KnownNeighborSeed(previous.Seed, previousGrants, previousAck);
        }

        private void CloseNeighbor(ulong regionHandle, string code)
        {
            if (_neighbors.ContainsKey(regionHandle) == false)
            {
                // A link set aside by a teleport reports its end here too; the session's own thread keeps those.
                WriteInbox(new DepartedLinkClosed(regionHandle, code));
            }

            if (code is "NeighborDisabledBySimulator" or "NeighborClosedBySimulator")
            {
                _knownNeighborSeeds.TryRemove(regionHandle, out _);
            }

            if (_neighbors.TryRemove(regionHandle, out var link) == true)
            {
                if (ClientTraceSwitches.Packets)
                {
                    Console.Error.WriteLine($"[neighbor close] {regionHandle:x} {code}");
                }

                var traffic = link.Traffic;
                RetireCircuitTraffic(traffic.PacketsIn, traffic.PacketsOut, traffic.BytesIn, traffic.BytesOut);
                _ = link.DisposeAsync();
                if (_login?.RegionHandle != regionHandle)
                {
                    _services.ObjectCache?.Release(regionHandle);
                }

                _events.TryWrite(new NeighborRegionClosedEvent(regionHandle, code));
            }
        }

        /// <summary>Closes every neighbour link (and pending announcement) whose region <paramref name="keep"/> rejects.</summary>
        private void CloseNeighborsExcept(Func<ulong, bool> keep, string code)
        {
            foreach (var handle in _pendingNeighbors.Keys.ToArray())
            {
                if (keep(handle) == false)
                {
                    _pendingNeighbors.TryRemove(handle, out _);
                }
            }

            foreach (var handle in _neighbors.Keys.ToArray())
            {
                if (keep(handle) == false)
                {
                    CloseNeighbor(handle, code);
                }
            }
        }

        private void CloseAllNeighbors(string code)
        {
            _pendingNeighbors.Clear();
            foreach (var handle in _neighbors.Keys.ToArray())
            {
                CloseNeighbor(handle, code);
            }
        }
    }
}
