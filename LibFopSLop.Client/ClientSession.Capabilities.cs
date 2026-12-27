using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record CapabilitiesGrantedEvent(IReadOnlyList<string> Names) : ClientEvent;

    public sealed record CapabilitiesRefreshedEvent(IReadOnlyList<string> Names) : ClientEvent;

    public sealed record CapabilityRefreshFailedEvent(string Code, int? HttpStatus = null) : ClientEvent
    {
        /// <summary>The number of the attempt that follows after a pause; 0 when none does.</summary>
        public int NextAttempt { get; init; }
    }

    public sealed record EventQueueDiagnosticEvent(string Code, int? HttpStatus = null, HttpRequestError? RequestError = null, int? Count = null) : ClientEvent;

    public sealed record SimulatorEvent(SimulatorQueueMessage Message) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private volatile TaskCompletionSource<RegionContext> _queueReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private RegionCapabilities? _capabilities;
        private volatile RegionContext? _regionContext;
        private TaskCompletionSource _regionContextChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private CancellationTokenSource? _capabilityStop;
        private volatile bool _eventQueueReady;
        private volatile SimulatorFeatures? _simulatorFeatures;
        private TaskCompletionSource<SimulatorFeatures>? _featuresReady;
        private readonly SemaphoreSlim _capabilityRefreshGate = new(1, 1);
        private long _capabilityGeneration;

        public IReadOnlyList<string> GetGrantedCapabilities()
        {
            return GetRegionContext().Grants.Names;
        }

        internal SimulatorFeatures? GetRegionFeatures()
        {
            return _simulatorFeatures;
        }

        /// <summary>
        /// The ExtEnvironment day cycle for one connected region: the active region's last fetched document
        /// or a child region's own. Each region's sky and water settings can differ.
        /// </summary>
        internal EnvironmentSettings? GetEnvironmentForRegion(ulong regionHandle)
        {
            if (_login is not { } login || regionHandle == 0 || regionHandle == login.RegionHandle)
            {
                return _activeEnvironment;
            }

            return _neighbors.TryGetValue(regionHandle, out var link) == true ? link.RegionEnvironment : null;
        }

        /// <summary>
        /// The RegionHandshake for one connected region: the active region or a child whose handshake
        /// answered. Terrain textures and height bands are per region.
        /// </summary>
        internal SimRegionHandshake? GetRegionHandshakeForRegion(ulong regionHandle)
        {
            if (_login is not { } login || regionHandle == 0 || regionHandle == login.RegionHandle)
            {
                return Handshake;
            }

            return _neighbors.TryGetValue(regionHandle, out var link) == true ? link.RegionHandshake : null;
        }

        /// <summary>
        /// The SimulatorFeatures document for one connected region: the active region or a seeded child
        /// region. Null before that region reports its document.
        /// </summary>
        internal SimulatorFeatures? GetSimulatorFeaturesForRegion(ulong regionHandle)
        {
            if (_login is not { } login || regionHandle == 0 || regionHandle == login.RegionHandle)
            {
                return _simulatorFeatures;
            }

            return _neighbors.TryGetValue(regionHandle, out var link) == true ? link.SimulatorFeatures : null;
        }

        internal async Task<SimulatorFeatures> GetSimulatorFeaturesAsync(CancellationToken token)
        {
            var ready = _featuresReady ?? throw new InvalidOperationException("No active region capabilities.");
            return await ready.Task.WaitAsync(token).ConfigureAwait(false);
        }

        internal async Task<SimulatorFeatures> RefreshSimulatorFeaturesAsync(CancellationToken token)
        {
            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            var features = await WithCapabilityRefreshAsync(context,
                (grants, ct) => (_services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured."))
                    .GetSimulatorFeaturesAsync(grants, ct),
                linked.Token).ConfigureAwait(false);
            _simulatorFeatures = features;
            _events.TryWrite(new SimulatorFeaturesReceivedEvent(features));
            return features;
        }

        private async Task FetchSimulatorFeaturesAsync(GridHttp http, RegionContext context)
        {
            var ready = _featuresReady;
            if (ready is null)
            {
                return;
            }

            if (context.Grants.Contains("SimulatorFeatures") == false)
            {
                _events.TryWrite(new SimulatorFeaturesUnavailableEvent("SimulatorFeaturesNotGranted"));
                ready.TrySetException(new GridException(GridErrorCode.CapabilityNotGranted));
                return;
            }

            // LLViewerRegionImpl::requestSimulatorFeatureCoro retries any HTTP failure up to 30 times
            // (llviewerregion.cpp:90,539-612); a malformed 200 document is not retried.
            const int MaximumFeatureAttempts = 30;
            GridException? failure = null;
            for (var attempt = 1; attempt <= MaximumFeatureAttempts; attempt++)
            {
                try
                {
                    var features = await WithCapabilityRefreshAsync(context, (grants, ct) => http.GetSimulatorFeaturesAsync(grants, ct), context.Token).ConfigureAwait(false);
                    _simulatorFeatures = features;
                    _events.TryWrite(new SimulatorFeaturesReceivedEvent(features));
                    ready.TrySetResult(features);
                    return;
                }
                catch (OperationCanceledException) when (context.Token.IsCancellationRequested)
                {
                    return;
                }
                catch (GridException error)
                {
                    failure = error;
                    if (attempt >= MaximumFeatureAttempts || IsRetryableFeatureFailure(error) == false)
                    {
                        break;
                    }
                }
            }

            _events.TryWrite(new SimulatorFeaturesUnavailableEvent(failure?.Code.ToString() ?? "SimulatorFeaturesUnavailable"));
            ready.TrySetException(failure ?? new GridException(GridErrorCode.InvalidCapabilityResponse));
        }

        private static bool IsRetryableFeatureFailure(GridException error)
        {
            return error.Code is GridErrorCode.TransportFailure or GridErrorCode.HttpFailure;
        }

        public async Task<CapabilityResponse> SendCapabilityAsync(string name, HttpMethod method, CancellationToken token,
            ReadOnlyMemory<byte>? body, string? contentType, string? resource, bool allowRedirect = false, bool throwOnHttpFailure = true,
            bool refreshOnExpired = true, TimeSpan? timeout = null)
        {
            var context = GetRegionContext();
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            // llaisapi.cpp:50 sets the AIS HTTP timeout to 180 s; other capabilities keep the 40 s default.
            timeout ??= name is AgentInventoryCapability or "LibraryAPIv3" ? TimeSpan.FromSeconds(180) : (TimeSpan?)null;
            // A 404/410 from a child resource means that item or category is gone (llaisapi.cpp:886-918), not that
            // the capability URL expired; only a base-capability failure triggers the seed refresh and retry.
            var shouldRefresh = refreshOnExpired && string.IsNullOrEmpty(resource);
            var response = await WithCapabilityRefreshAsync(context,
                (grants, ct) => _services.CapabilitiesHttp!.SendCapabilityAsync(grants, name, method, ct, body, contentType, resource, allowRedirect, throwOnHttpFailure, timeout),
                cancel.Token, shouldRefresh).ConfigureAwait(false);
            cancel.Token.ThrowIfCancellationRequested();
            ObserveInventoryAisDelta(name, method, response);
            return response;
        }

        private static bool IsExpiredCapability(GridException error)
        {
            return error.Code == GridErrorCode.HttpFailure && error.HttpStatus is 404 or 410;
        }

        private async Task<T> WithCapabilityRefreshAsync<T>(RegionContext context, Func<RegionCapabilities, CancellationToken, Task<T>> action, CancellationToken token, bool refreshOnExpired = true)
        {
            var generation = Interlocked.Read(ref _capabilityGeneration);
            try
            {
                return await action(context.Grants, token).ConfigureAwait(false);
            }
            catch (GridException error) when (refreshOnExpired == true && IsExpiredCapability(error))
            {
                await RefreshCapabilitiesAsync(context, generation, token).ConfigureAwait(false);
                return await action(context.Grants, token).ConfigureAwait(false);
            }
        }

        private async Task RefreshCapabilitiesAsync(RegionContext context, long observedGeneration, CancellationToken token)
        {
            await _capabilityRefreshGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (Interlocked.Read(ref _capabilityGeneration) != observedGeneration)
                {
                    // Another request already refreshed the seed; reuse its grants.
                    return;
                }

                var login = _login ?? throw new GridException(GridErrorCode.InvalidCapabilityResponse);
                var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
                RegionCapabilities grants;
                try
                {
                    grants = await http.DiscoverCapabilitiesAsync(login, _services.AdditionalCapabilities, token).ConfigureAwait(false);
                }
                catch (GridException error)
                {
                    _events.TryWrite(new CapabilityRefreshFailedEvent(error.Code.ToString(), error.HttpStatus));
                    throw;
                }

                if (Interlocked.Read(ref _capabilityGeneration) != observedGeneration)
                {
                    // A region transition replaced this context while the seed request was in flight.
                    return;
                }

                context.Grants = grants;
                _capabilities = grants;
                Interlocked.Increment(ref _capabilityGeneration);
                _events.TryWrite(new CapabilitiesRefreshedEvent(grants.Names));
            }
            finally
            {
                _capabilityRefreshGate.Release();
            }
        }

        /// <summary>
        /// The services of the agent's own data. A simulator that has just taken the agent over from a neighbour can
        /// answer the seed request without them (live, Dore to Ahern, 2026-12-24: 110 of 114 grants), and then has them on
        /// the next request.
        /// </summary>
        private static readonly string[] s_agentServiceCapabilities = [AgentInventoryCapability, "LibraryAPIv3", "InventoryThumbnailUpload", "GroupAPIv1"];
        private const int MaximumCapabilityCompletions = 6;
        private static readonly TimeSpan s_firstCapabilityCompletion = TimeSpan.FromSeconds(1);

        /// <summary>The ones this grid has granted in this session, so one without them is not asked over and over.</summary>
        private readonly HashSet<string> _agentServicesSeen = new(StringComparer.Ordinal);

        /// <summary>
        /// Asks the seed again for agent services a promoted region left out, and adds what it grants then. The viewer
        /// repeats the request when a child region becomes the agent's and keeps the larger set
        /// (LLViewerRegion::setSeedCapability and requestBaseCapabilitiesCompleteCoro, llviewerregion.cpp:3371-3391,405-535).
        /// Grants already in use keep their URLs.
        /// </summary>
        private async Task CompleteCapabilitiesAsync(GridHttp http, RegionContext context, string[] wanted)
        {
            var delay = s_firstCapabilityCompletion;
            try
            {
                for (var attempt = 0; attempt < MaximumCapabilityCompletions && wanted.Any(name => context.Grants.Contains(name) == false); attempt++)
                {
                    await Task.Delay(delay, _services.Time, context.Token).ConfigureAwait(false);
                    delay += delay;
                    await _capabilityRefreshGate.WaitAsync(context.Token).ConfigureAwait(false);
                    try
                    {
                        var login = _login;
                        if (login is null || login.RegionHandle != context.Movement.RegionHandle)
                        {
                            return;
                        }

                        var later = await http.DiscoverCapabilitiesAsync(login, _services.AdditionalCapabilities, context.Token).ConfigureAwait(false);
                        if (ReferenceEquals(context, _regionContext) == false)
                        {
                            return;
                        }

                        var complete = context.Grants.With(later);
                        if (complete.Names.Count == context.Grants.Names.Count)
                        {
                            continue;
                        }

                        context.Grants = complete;
                        _capabilities = complete;
                        _events.TryWrite(new CapabilitiesRefreshedEvent(complete.Names));
                        WriteInbox(new CapabilitiesCompleted(context));
                    }
                    catch (GridException error)
                    {
                        _events.TryWrite(new CapabilityRefreshFailedEvent(error.Code.ToString(), error.HttpStatus));
                    }
                    finally
                    {
                        _capabilityRefreshGate.Release();
                    }
                }
            }
            catch (OperationCanceledException) when (context.Token.IsCancellationRequested)
            {
            }
        }

        internal bool HasRegionCapabilities(ulong regionHandle)
        {
            var context = _regionContext;
            if (regionHandle == 0 || regionHandle == context?.Movement.RegionHandle)
            {
                return context is not null && context.Token.IsCancellationRequested == false;
            }

            return _neighbors.TryGetValue(regionHandle, out var link) == true
                && link.CapabilitySeed is not null
                && link.Capabilities is not null;
        }

        private RegionContext GetRegionContext()
        {
            var context = _regionContext ?? throw new InvalidOperationException("No active region capabilities.");
            context.Token.ThrowIfCancellationRequested();
            return context;
        }

        /// <summary>
        /// Runs a capability call against one connected simulator: the agent region or a seeded child region.
        /// The viewer resolves each request through the owning region's grants (LLViewerRegion::getCapability;
        /// ObjectMedia uses llmediadataclient.cpp:501-505), so an object or terrain request for a child region
        /// must not go to the agent region's capability URLs. An unknown handle keeps the active-region
        /// behaviour. A child region must have completed its EstablishAgentCommunication seed.
        /// </summary>
        private async Task<T> WithRegionCapabilityAsync<T>(
            ulong regionHandle,
            Func<RegionCapabilities, CancellationToken, Task<T>> action,
            CancellationToken token,
            Func<Exception>? regionUnavailable = null,
            bool refreshOnExpired = true)
        {
            var active = GetRegionContext();
            if (regionHandle == 0 || regionHandle == active.Movement.RegionHandle)
            {
                using var activeScope = CancellationTokenSource.CreateLinkedTokenSource(token, active.Token);
                return await WithCapabilityRefreshAsync(active, action, activeScope.Token, refreshOnExpired).ConfigureAwait(false);
            }

            var link = _neighbors.TryGetValue(regionHandle, out var found) == true ? found : null;
            var seed = link?.CapabilitySeed;
            var grants = link?.Capabilities;
            if (link is null || seed is null || grants is null)
            {
                throw regionUnavailable?.Invoke()
                    ?? new InvalidOperationException("The region has no capability grants yet.");
            }

            using var childScope = CancellationTokenSource.CreateLinkedTokenSource(token, link.LifetimeToken);
            var scopedToken = childScope.Token;
            try
            {
                return await action(grants, scopedToken).ConfigureAwait(false);
            }
            catch (GridException error) when (refreshOnExpired == true && IsExpiredCapability(error))
            {
                // The viewer re-requests a region's seed when one of its capability URLs answers 404/410;
                // a child region refreshes the same seed EstablishAgentCommunication carried.
                var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
                var refreshed = await http.DiscoverCapabilitiesAsync(seed, _services.AdditionalCapabilities, scopedToken).ConfigureAwait(false);
                link.UpdateCapabilities(seed, refreshed);
                return await action(refreshed, scopedToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Runs an object-addressed capability call against the object's own simulator. An unknown object
        /// region keeps the active-region behaviour the UDP object paths use.
        /// </summary>
        private Task<T> WithObjectRegionCapabilityAsync<T>(
            Guid objectId,
            Func<RegionCapabilities, CancellationToken, Task<T>> action,
            CancellationToken token,
            Func<Exception>? regionUnavailable = null,
            bool refreshOnExpired = true)
        {
            var regionHandle = Objects.TryGetRegionHandle(objectId, out var handle) == true ? handle : 0;
            return WithRegionCapabilityAsync(regionHandle, action, token, regionUnavailable, refreshOnExpired);
        }

        /// <summary>
        /// Sends a capability request to the simulator that owns <paramref name="objectId"/>. Object-region
        /// capabilities (UpdateScriptTask, CreateTaskInventoryItem, ModifyMaterialParams, …) must use that
        /// region's seed, as the viewer resolves them from the object's LLViewerRegion.
        /// </summary>
        private Task<CapabilityResponse> SendObjectCapabilityAsync(
            Guid objectId,
            string name,
            HttpMethod method,
            CancellationToken token,
            ReadOnlyMemory<byte>? body,
            string? contentType,
            string? resource,
            bool allowRedirect = false,
            bool throwOnHttpFailure = true,
            bool refreshOnExpired = true,
            Func<Exception>? regionUnavailable = null)
        {
            var regionHandle = Objects.TryGetRegionHandle(objectId, out var handle) == true ? handle : 0;
            return SendRegionCapabilityAsync(regionHandle, name, method, token, body, contentType, resource, allowRedirect, throwOnHttpFailure, refreshOnExpired, regionUnavailable);
        }

        /// <summary>Sends a capability request to one connected simulator by region handle.</summary>
        private async Task<CapabilityResponse> SendRegionCapabilityAsync(
            ulong regionHandle,
            string name,
            HttpMethod method,
            CancellationToken token,
            ReadOnlyMemory<byte>? body,
            string? contentType,
            string? resource,
            bool allowRedirect = false,
            bool throwOnHttpFailure = true,
            bool refreshOnExpired = true,
            Func<Exception>? regionUnavailable = null)
        {
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            // llaisapi.cpp:50 sets the AIS HTTP timeout to 180 s; other capabilities keep the 40 s default.
            var timeout = name is AgentInventoryCapability or "LibraryAPIv3" ? TimeSpan.FromSeconds(180) : (TimeSpan?)null;
            // A 404/410 from a child resource means that item or category is gone (llaisapi.cpp:886-918), not that
            // the capability URL expired; only a base-capability failure triggers the seed refresh and retry.
            var shouldRefresh = refreshOnExpired && string.IsNullOrEmpty(resource);
            var response = await WithRegionCapabilityAsync(
                regionHandle,
                (grants, ct) => http.SendCapabilityAsync(grants, name, method, ct, body, contentType, resource, allowRedirect, throwOnHttpFailure, timeout),
                token,
                regionUnavailable,
                shouldRefresh).ConfigureAwait(false);
            ObserveInventoryAisDelta(name, method, response);
            return response;
        }

        /// <summary>
        /// The SimulatorFeatures document for the simulator that owns <paramref name="objectId"/>: the child
        /// region's own document once fetched, or the active region's for unknown/local objects. Null only
        /// when a child region has not reported features yet.
        /// </summary>
        internal SimulatorFeatures? GetObjectRegionFeatures(Guid objectId)
        {
            return Objects.TryGetRegionHandle(objectId, out var regionHandle) == true
                ? GetSimulatorFeaturesForRegion(regionHandle)
                : _simulatorFeatures;
        }

        /// <summary>
        /// Grants for the simulator that owns <paramref name="objectId"/>: the child region's grants once its
        /// seed is established, or the active region's grants for unknown/local objects. False means a
        /// neighbour object's region has not been seeded yet, so a capability-gated path should fall back to
        /// its UDP form rather than sending to the wrong region.
        /// </summary>
        private bool TryGetObjectRegionCapabilities(Guid objectId, out RegionCapabilities grants)
        {
            var active = GetRegionContext();
            var regionHandle = Objects.TryGetRegionHandle(objectId, out var handle) == true ? handle : 0;
            if (regionHandle == 0 || regionHandle == active.Movement.RegionHandle)
            {
                grants = active.Grants;
                return true;
            }

            if (_neighbors.TryGetValue(regionHandle, out var link) == true && link.Capabilities is { } childGrants)
            {
                grants = childGrants;
                return true;
            }

            grants = active.Grants;
            return false;
        }

        /// <summary>Wakes callers waiting for a region capability context to appear or disappear.</summary>
        private void SignalRegionContextChanged()
        {
            Interlocked.Exchange(ref _regionContextChanged, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
        }

        /// <summary>The child queue position a promoted region resumes from, consumed by its first capability context.</summary>
        private (Uri Queue, LlsdXml.Value Ack)? _resumedEventQueue;

        private void StartCapabilities(Movement movement)
        {
            if (_services.CapabilitiesHttp is not { } http || _capabilities is not { } grants)
            {
                return;
            }

            if (_regionContext is not null)
            {
                // One capability cycle per region; a promoted seed and the startup path may race here.
                return;
            }

            _capabilityStop = CancellationTokenSource.CreateLinkedTokenSource(_stopToken);
            var context = new RegionContext(movement, grants, _capabilityStop.Token)
            {
                // The same queue URL means the child poll's position carries over (one LLEventPoll per region).
                LastBatchId = _resumedEventQueue is { } resumed && Equals(grants.Find("EventQueueGet"), resumed.Queue)
                    ? resumed.Ack
                    : null,
            };
            if (ClientTraceSwitches.EventQueue)
            {
                Console.Error.WriteLine($"[caps start] queue={grants.Find("EventQueueGet")?.AbsolutePath} resumed={_resumedEventQueue?.Queue.AbsolutePath}");
            }

            _resumedEventQueue = null;
            _regionContext = context;
            SignalRegionContextChanged();
            if (_defaultObjectPermissions is { } defaults && _defaultObjectPermissionsSent == false && grants.Contains("AgentPreferences") == true)
            {
                // LLViewerRegion::setCapabilitiesReceived calls LLFloaterPermsDefault::sendInitialPerms, which posts the
                // saved masks once per process; a failed post is retried when the next region receives capabilities.
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await SetDefaultObjectPermissionsAsync(defaults.Group, defaults.Everyone, defaults.NextOwner, context.Token)
                            .ConfigureAwait(false);
                    }
                    catch (Exception error) when (error is GridException or OperationCanceledException)
                    {
                    }
                });
            }

            foreach (var name in s_agentServiceCapabilities.Where(grants.Contains))
            {
                _agentServicesSeen.Add(name);
            }

            var missingServices = _agentServicesSeen.Where(name => grants.Contains(name) == false).ToArray();
            if (missingServices.Length > 0)
            {
                _ = Task.Run(() => CompleteCapabilitiesAsync(http, context, missingServices));
            }

            _featuresReady = new TaskCompletionSource<SimulatorFeatures>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Task.Run(() => FetchSimulatorFeaturesAsync(http, context));
            if (grants.Contains("AgentPreferences"))
            {
                _ = Task.Run(() => InitializeHoverHeightAsync(http, context));
            }
            else
            {
                _events.TryWrite(new AvatarHoverInitializationEvent(false, "AgentPreferencesNotGranted"));
            }

            if (!grants.Contains("EventQueueGet"))
            {
                StopEventQueue("EventQueueNotGranted");
                return;
            }

            _ = Task.Run(() => PollEventQueueAsync(http, context));
        }

        private async Task PollEventQueueAsync(GridHttp http, RegionContext context)
        {
            var token = context.Token;
            LlsdXml.Value ack = context.LastBatchId ?? new LlsdXml.Undefined();
            var failures = 0;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var started = _services.Time.GetTimestamp();
                    if (ClientTraceSwitches.EventQueue)
                    {
                        Console.Error.WriteLine($"[eq poll {context.GetHashCode():x}] request ack={LlsdNotation.Write(ack, includeHeader: false)} at={TrueTime.UtcNow.UtcDateTime:HH:mm:ss.fff}");
                    }

                    try
                    {
                        var batch = await http.PollEventQueueAsync(context.Grants, ack, token).ConfigureAwait(false);
                        if (ClientTraceSwitches.EventQueue)
                        {
                            Console.Error.WriteLine($"[eq poll {context.GetHashCode():x}] id={LlsdNotation.Write(batch.Id, includeHeader: false)} ack={LlsdNotation.Write(ack, includeHeader: false)} messages={batch.Messages.Count} ms={_services.Time.GetElapsedTime(started).TotalMilliseconds:0}");
                        }

                        failures = 0;
                        var duplicate = ack is not LlsdXml.Undefined && ack.Equals(batch.Id);
                        var consumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        if (!WriteInbox(new QueueBatch(context, batch, duplicate, consumed)))
                        {
                            return;
                        }

                        await consumed.Task.WaitAsync(token).ConfigureAwait(false);
                        ack = batch.Id;
                        if (duplicate)
                        {
                            await Task.Delay(TimeSpan.FromMilliseconds(100), _services.Time, token).ConfigureAwait(false);
                        }
                    }
                    catch (GridException error)
                    {
                        if (ClientTraceSwitches.EventQueue)
                        {
                            Console.Error.WriteLine($"[eq poll {context.GetHashCode():x}] error status={error.HttpStatus} code={error.Code} request={error.RequestError} ms={_services.Time.GetElapsedTime(started).TotalMilliseconds:0}");
                        }

                        var normalTimeout = _services.Time.GetElapsedTime(started) >= TimeSpan.FromSeconds(10)
                            && (error.HttpStatus is 499 or 500 or 502 or 503 or 504 || error is { Code: GridErrorCode.TransportFailure, HttpStatus: null, RequestError: null });
                        if (normalTimeout)
                        {
                            failures = 0;
                            continue;
                        }

                        if (error.HttpStatus == 404)
                        {
                            // The viewer treats 404 as the server cancelling this poll (lleventpoll.cpp:277-283).
                            StopEventQueue("EventQueueCanceled", error);
                            return;
                        }

                        // Any other failure retries up to 15 times with a 1 + 3n-second backoff (lleventpoll.cpp:76-78,291-352).
                        if (failures >= 15)
                        {
                            StopEventQueue("EventQueueFailed", error);
                            // The viewer force-disconnects when the main region's poll exhausts its retries
                            // (lleventpoll.cpp:325-350); child polls would only stop, but this client polls the main region.
                            RequestDisconnect();
                            return;
                        }

                        WriteInbox(new QueueFailure(context, false, error));
                        await Task.Delay(TimeSpan.FromSeconds(1 + 3 * failures), _services.Time, token).ConfigureAwait(false);
                        failures++;
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception error) when (ClientTraceSwitches.EventQueue)
            {
                Console.Error.WriteLine($"[eq poll {context.GetHashCode():x}] exited {error.GetType().Name}: {error.Message}");
                throw;
            }
            finally
            {
                if (ClientTraceSwitches.EventQueue)
                {
                    Console.Error.WriteLine($"[eq poll {context.GetHashCode():x}] loop ended cancelled={token.IsCancellationRequested}");
                }
            }
        }

        private void HandleCapabilityInput(Input input)
        {
            switch (input)
            {
                case CapabilitiesCompleted completed when !_closing:
                    if (ReferenceEquals(completed.Context, _regionContext) == true)
                    {
                        InitializeOutfit();
                    }

                    break;
                case OutfitBaked baked:
                    HandleOutfitBake(baked);
                    break;
                case OutfitRuntimeCommand command:
                    HandleOutfitRuntimeCommand(command);
                    break;
                case QueueBatch batch:
                    if (!_closing && ReferenceEquals(batch.Context, _regionContext))
                    {
                        DispatchEventBatch(batch);
                    }

                    batch.Consumed.TrySetResult();
                    break;
                case QueueFailure failure when !_closing:
                    if (ReferenceEquals(failure.Context, _regionContext) == false)
                    {
                        // The previous region's poll reported after a transition; it cannot stop the new queue.
                        break;
                    }

                    if (failure.Terminal)
                    {
                        StopEventQueue("EventQueueFailed", failure.Error);
                    }
                    else
                    {
                        _events.TryWrite(new EventQueueDiagnosticEvent("EventQueueRetry", failure.Error.HttpStatus, failure.Error.RequestError));
                    }

                    break;
                default:
                    HandleDisplayNameInput(input);
                    break;
            }
        }

        private void DispatchEventBatch(QueueBatch input)
        {
            if (!_eventQueueReady)
            {
                _eventQueueReady = true;
                _queueReady.TrySetResult(input.Context);
                _events.TryWrite(new EventQueueDiagnosticEvent("EventQueueReady"));
            }

            if (input.Duplicate)
            {
                return;
            }

            input.Context.LastBatchId = input.Batch.Id;
            if (input.Batch.MalformedCount > 0)
            {
                _events.TryWrite(new EventQueueDiagnosticEvent("EventQueueMalformedEntries", Count: input.Batch.MalformedCount));
            }

            foreach (var message in input.Batch.Messages)
            {
                if (ClientTraceSwitches.EventQueue)
                {
                    Console.Error.WriteLine($"[eq] {message.Name}");
                    if (message.Name == "ChatterBoxInvitation" && message.Body is { } traced)
                    {
                        // Invitation bodies are small and their shape varies by kind (text, voice, immediate).
                        Console.Error.WriteLine("[eq-body] " + LlsdXml.Write(traced));
                    }
                }

                ObserveInventoryCopyEvent(message);
                ObserveObjectScriptState(message);
                ObserveObjectPhysics(message, input.Context);
                ObserveRequiredVoiceVersion(message);
                HandleConversationEvent(message);
                HandleLlsdEvent(message, input.Context);
                if (_services.EnableDisplayNames || message.Name == "DisplayNameUpdate")
                {
                    HandleDisplayNameMessage(message);
                }

                if (_services.ReceiveSimulatorEvents)
                {
                    _events.TryWrite(new SimulatorEvent(message));
                }
            }
        }

        /// <summary>
        /// Acknowledges the batch that carried a region transition with a standalone EventQueueGet request, dropped
        /// after two seconds because nothing more is wanted from that queue. The normal poll only acknowledges on its next
        /// request, which the transition cancels.
        /// </summary>
        private void AcknowledgeRegionEventQueue()
        {
            if (_regionContext is not { LastBatchId: { } ack } context
                || _services.CapabilitiesHttp is not { } http
                || context.Grants.Contains("EventQueueGet") == false)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await http.AcknowledgeEventQueueAsync(context.Grants, ack, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is GridException or OperationCanceledException or ObjectDisposedException)
                {
                }
            });
        }

        private void StopEventQueue(string code, GridException? error = null)
        {
            _eventQueueReady = false;
            _queueReady.TrySetException(new ConnectionException(_stage, code));
            _events.TryWrite(new EventQueueDiagnosticEvent(code, error?.HttpStatus, error?.RequestError));
            FinishNamePost(DisplayNameChangeOutcome.Unconfirmed);
        }

        private void CloseCapabilities()
        {
            var source = _capabilityStop;
            _capabilityStop = null;
            source?.Cancel();
            source?.Dispose();
            _featuresReady?.TrySetCanceled();
            _featuresReady = null;
            _simulatorFeatures = null;
            _regionContext = null;
            SignalRegionContextChanged();
            _eventQueueReady = false;
            _queueReady.TrySetCanceled();
            FinishNamePost(DisplayNameChangeOutcome.Unconfirmed);
        }

        /// <summary>
        /// Clears the old region's grants and event-queue state before a promoted region seeds its own,
        /// matching LLViewerRegion::setSeedCapability's capability/event-poll reset.
        /// </summary>
        private void BeginPromotedRegionCapabilities()
        {
            _capabilities = null;
            Interlocked.Increment(ref _capabilityGeneration);
            _queueReady = new TaskCompletionSource<RegionContext>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private sealed class RegionContext(Movement movement, RegionCapabilities grants, CancellationToken token)
        {
            public Movement Movement { get; } = movement;
            public RegionCapabilities Grants { get; set; } = grants;
            public CancellationToken Token { get; } = token;

            /// <summary>The most recently dispatched polled batch, used to acknowledge a transition explicitly.</summary>
            public LlsdXml.Value? LastBatchId { get; set; }
        }
        private sealed record CapabilitiesCompleted(RegionContext Context) : Input;
        private sealed record QueueBatch(RegionContext Context, EventQueueBatch Batch, bool Duplicate, TaskCompletionSource Consumed) : Input;
        private sealed record QueueFailure(RegionContext Context, bool Terminal, GridException Error) : Input;
    }
}
