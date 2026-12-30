using System.Diagnostics;
using System.Numerics;
using Avalonia.Threading;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Udp;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Owns one LibFopSLop session: creates the client, installs typed event subscriptions before
    /// connecting, marshals every event to the UI thread, and tears everything down on logout.
    /// </summary>
    public sealed class SlSessionService : IAsyncDisposable
    {
        private readonly Lock _gate = new();
        private readonly List<IDisposable> _subscriptions = [];
        // Typed subscriptions by event type, for overflow diagnostics and resubscription after a fault.
        private readonly Dictionary<Type, ISubscriptionStatistics> _subscriptionStatistics = [];
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, AvatarChangedEvent> _pendingAvatarChanges = new();
        private readonly PendingObjectUpdates _pendingObjectChanges = new();
        private sealed record ObjectView(ulong RegionHandle, Vector3 Eye, float Distance);
        private volatile ObjectView? _objectView;
        private readonly DispatcherTimer _avatarDispatchTimer;
        private readonly DispatcherTimer _objectDispatchTimer;
        private long _coalescedObjectUpdates;
        private long _objectAdds;
        private long _objectFlushBudgetHits;
        private long _deferredObjectUpdates;
        private long _subscriptionFaults;
        private long _subscriptionResubscriptions;
        private long _resyncedObjects;
        private long _resyncedAvatars;
        private long _resyncedAppearanceRequests;
        private SecondLifeClient? _client;
        private CancellationTokenSource? _pumpCancellation;

        private static readonly TimeSpan s_avatarPace = TimeSpan.FromMilliseconds(300);
        private static readonly TimeSpan s_objectPace = TimeSpan.FromMilliseconds(40);
        private static readonly TimeSpan s_calmAvatarPace = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan s_calmObjectPace = TimeSpan.FromMilliseconds(500);

        /// <summary>Calm while nothing of the world is drawn: movements then only feed the lists.</summary>
        internal void SetDispatchPace(bool isCalm)
        {
            _avatarDispatchTimer.Interval = isCalm ? s_calmAvatarPace : s_avatarPace;
            _objectDispatchTimer.Interval = isCalm ? s_calmObjectPace : s_objectPace;
        }

        public SlSessionService()
        {
            // Avatar movement arrives tens of times per second; coalesce it so chat events stay responsive.
            _avatarDispatchTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = s_avatarPace };
            _avatarDispatchTimer.Tick += (_, _) => FlushAvatarChanges();

            // Object updates are the bulk of a region load. Coalescing them per object before the
            // dispatcher collapses bursts into at most one render update per object per 40 ms while
            // keeping application on the UI thread.
            _objectDispatchTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = s_objectPace };
            _objectDispatchTimer.Tick += (_, _) => FlushObjectChanges();
        }

        /// <summary>Object updates waiting for the next coalesced flush.</summary>
        public int PendingObjectChanges => _pendingObjectChanges.Count;

        /// <summary>Update events superseded in the pending object queue by a newer event for the same object.</summary>
        public long CoalescedObjectUpdates => Interlocked.Read(ref _coalescedObjectUpdates);

        /// <summary>Object rows the library reported as new since login; a resent region shows up as a burst.</summary>
        public long ObjectAdds => Interlocked.Read(ref _objectAdds);

        /// <summary>Flushes that stopped at the time budget with updates still queued for the next tick.</summary>
        public long ObjectFlushBudgetHits => Interlocked.Read(ref _objectFlushBudgetHits);

        /// <summary>Updates deferred to a later flush because the budget ran out.</summary>
        public long DeferredObjectUpdates => Interlocked.Read(ref _deferredObjectUpdates);

        // A login flood can queue thousands of object updates. Applying them all in one tick would block input
        // for the duration; a soft 8 ms budget spreads the remaining ones over subsequent 40 ms ticks. While
        // the settling cover hides the world (and input is not being used) the view model raises this to
        // drain the initial region stream several times faster; the 40 ms timer still leaves UI time.
        private int _objectFlushBudgetMilliseconds = 8;

        public int ObjectFlushBudgetMilliseconds
        {
            get => Volatile.Read(ref _objectFlushBudgetMilliseconds);
            set => Volatile.Write(ref _objectFlushBudgetMilliseconds, Math.Clamp(value, 1, 38));
        }

        private void FlushAvatarChanges()
        {
            foreach (var key in _pendingAvatarChanges.Keys)
            {
                if (_pendingAvatarChanges.TryRemove(key, out var change))
                {
                    try
                    {
                        ClientEventReceived?.Invoke(this, change);
                    }
                    catch (Exception exception)
                    {
                        // Keep the avatar timer alive when one malformed change fails to apply.
                        DiagnosticsHub.Record("avatar-flush", "An avatar update handler failed.", new
                        {
                            avatarId = change.Entity.Id,
                            type = exception.GetType().Name,
                            message = exception.Message,
                        });
                    }
                }
            }
        }

        private void FlushObjectChanges()
        {
            var started = Stopwatch.GetTimestamp();
            var budgetMilliseconds = ObjectFlushBudgetMilliseconds;
            if (_pendingObjectChanges.Count > 2048)
            {
                budgetMilliseconds = Math.Max(budgetMilliseconds, 16);
            }

            var budget = TimeSpan.FromMilliseconds(budgetMilliseconds);
            while (Stopwatch.GetElapsedTime(started) < budget)
            {
                if (_pendingObjectChanges.Dequeue() is not { } change)
                {
                    return;
                }

                DispatchObjectChange(change);
            }

            var remaining = _pendingObjectChanges.Count;
            if (remaining > 0)
            {
                Interlocked.Increment(ref _objectFlushBudgetHits);
                Interlocked.Add(ref _deferredObjectUpdates, remaining);
            }
        }

        internal void UpdateObjectView(ulong regionHandle, Vector3 eye, float distance)
        {
            if (_objectView is not { } view || view.RegionHandle != regionHandle || view.Eye != eye || view.Distance != distance)
            {
                _objectView = new ObjectView(regionHandle, eye, distance);
            }
        }

        private ObjectUpdatePriority GetObjectPriority(SecondLifeClient client, WorldObjectSnapshot snapshot)
        {
            if (snapshot.AttachmentState is { } state && AttachmentStateCodec.IsAttachment(state))
            {
                return ObjectUpdatePriority.Attachment;
            }

            var view = _objectView;
            if (view is null || snapshot.RegionHandle != view.RegionHandle)
            {
                return ObjectUpdatePriority.Background;
            }

            var position = snapshot.ParentLocalId == 0 ? snapshot.Position
                : client.Objects.TryGetObservedPosition(snapshot.Id, out var resolved) ? resolved : (Vector3?)null;
            // Include large surfaces that intersect the draw radius even if their origin is outside it.
            var radius = view.Distance + (snapshot.Scale?.Length() ?? 0) * 0.5f;
            return position is { } center && Vector3.DistanceSquared(view.Eye, center) <= radius * radius
                ? ObjectUpdatePriority.Nearby : ObjectUpdatePriority.Background;
        }

        private void DispatchObjectChange(ObjectChangedEvent change)
        {
            try
            {
                ClientEventReceived?.Invoke(this, change);
            }
            catch (Exception exception)
            {
                // One malformed update must not stop the flush timer and leave the whole region's
                // object stream unapplied.
                DiagnosticsHub.Record("object-flush", "An object update handler failed.", new
                {
                    objectId = change.Object.Id,
                    type = exception.GetType().Name,
                    message = exception.Message,
                });
            }
        }

        /// <summary>Raised on the UI thread for every subscribed client event.</summary>
        public event EventHandler<ClientEvent>? ClientEventReceived;

        /// <summary>Raised on the UI thread when a subscription ends unexpectedly and could not be resubscribed.</summary>
        public event EventHandler<string>? SubscriptionFaulted;

        /// <summary>
        /// Raised on the UI thread after a faulted subscription was replaced and its derived state replayed
        /// (observed objects and avatars re-queued, appearances re-requested). The argument is the event type.
        /// </summary>
        public event EventHandler<Type>? SubscriptionResynced;

        /// <summary>Subscriptions that ended with an error while the session was live (should stay zero).</summary>
        public long SubscriptionFaults => Interlocked.Read(ref _subscriptionFaults);

        /// <summary>Faulted subscriptions that were replaced by a fresh subscription and resynced.</summary>
        public long SubscriptionResubscriptions => Interlocked.Read(ref _subscriptionResubscriptions);

        /// <summary>Observed objects re-queued by a resync of the object stream.</summary>
        public long ResyncedObjects => Interlocked.Read(ref _resyncedObjects);

        /// <summary>Observed avatars re-queued by a resync of the avatar stream.</summary>
        public long ResyncedAvatars => Interlocked.Read(ref _resyncedAvatars);

        /// <summary>avatartexturesrequest messages sent by a resync of the appearance stream.</summary>
        public long ResyncedAppearanceRequests => Interlocked.Read(ref _resyncedAppearanceRequests);

        /// <summary>
        /// Events that arrived while a typed pump's bounded queue was full and waited in its overflow queue,
        /// summed over the live subscriptions. Non-zero means a pump fell behind but lost nothing.
        /// </summary>
        public long SubscriptionOverflowedEvents
        {
            get
            {
                lock (_gate)
                {
                    long total = 0;
                    foreach (var statistics in _subscriptionStatistics.Values)
                    {
                        total += statistics.OverflowedEvents;
                    }

                    return total;
                }
            }
        }

        /// <summary>The deepest overflow queue any live typed pump has held, and its event type.</summary>
        public (int Depth, string? EventType) SubscriptionPeakBuffered
        {
            get
            {
                lock (_gate)
                {
                    var peak = 0;
                    string? type = null;
                    foreach (var pair in _subscriptionStatistics)
                    {
                        if (pair.Value.PeakBufferedEvents > peak)
                        {
                            peak = pair.Value.PeakBufferedEvents;
                            type = pair.Key.Name;
                        }
                    }

                    return (peak, type);
                }
            }
        }

        public SecondLifeClient? Client
        {
            get
            {
                lock (_gate)
                {
                    return _client;
                }
            }
        }

        public Guid SelfId { get; private set; }

        /// <summary>The account or display name captured at login; refreshed by the view model.</summary>
        public string SelfName { get; private set; } = string.Empty;

        public bool HasClient
        {
            get
            {
                lock (_gate)
                {
                    return _client is not null;
                }
            }
        }

        /// <summary>For the traffic with the simulators, from the next sign-in.</summary>
        public SocksProxy? Proxy { get; set; }

        /// <summary>The local port for the traffic with the simulators, from the next sign-in; 0 for any.</summary>
        public int LocalPort { get; set; }

        private volatile bool _objectCacheKeepsIndexOnly;

        /// <summary>Without a world to show, the object cache keeps what a simulator may ask for and not the objects themselves.</summary>
        public bool ObjectCacheKeepsIndexOnly
        {
            get => _objectCacheKeepsIndexOnly;
            set
            {
                _objectCacheKeepsIndexOnly = value;
                if (Client is { } client)
                {
                    client.ObjectCacheKeepsIndexOnly = value;
                }
            }
        }

        /// <summary>The space downloads may take on disk, from the next sign-in.</summary>
        public long DownloadCacheBytes { get; set; } = DiskSpace.DownloadBytes(DiskSpace.DefaultMegabytes);

        internal static string AssetCacheDirectory =>
            Environment.GetEnvironmentVariable("LIBFOPSLOP_ASSET_CACHE_DIR") is { Length: > 0 } directory ? directory : Path.Combine(PortableData.Root, "assets");

        public async Task ConnectAsync(string accountName, LoginCredential credential, string startLocation, int maximumNeighborRegions, CancellationToken cancellationToken, int throttleBandwidthKbps = SimMessages.DefaultThrottleKbps, float initialDrawDistance = 256f, LoginAnswers? answers = null)
        {
            await TeardownAsync().ConfigureAwait(false);

            // Benchmarks can point the object and asset caches at disposable directories to measure a
            // genuinely cold revisit without deleting the user's caches.
            var objectCacheDirectory = Environment.GetEnvironmentVariable("LIBFOPSLOP_OBJECT_CACHE_DIR");
            if (string.IsNullOrWhiteSpace(objectCacheDirectory) == true)
            {
                objectCacheDirectory = Path.Combine(ViewerPaths.RootDirectory, "object-cache", "v1");
            }

            var assetCacheOptions = new AssetCacheOptions { MaximumBytes = DownloadCacheBytes, DirectoryPath = AssetCacheDirectory };

            var client = new SecondLifeClient(
                receiveNearbyChat: true,
                enableDisplayNames: true,
                receiveSimulatorEvents: true,
                assetCacheOptions: assetCacheOptions,
                objectCacheOptions: new ObjectCacheOptions
                {
                    Directory = objectCacheDirectory,
                    KeepsIndexOnly = _objectCacheKeepsIndexOnly,
                },
                localUdpPort: LocalPort,
                nameCachePath: Path.Combine(ViewerPaths.RootDirectory, "names.json"),
                muteCacheDirectory: Path.Combine(PortableData.Root, "mute"))
            {
                AutoAcceptConferenceInvitations = false,
                AutoFetchConferenceHistory = true,
                MaximumNeighborRegions = maximumNeighborRegions,
                ThrottleBandwidthKbps = throttleBandwidthKbps,
                InitialDrawDistance = initialDrawDistance,
                Proxy = Proxy,
            };

            var pumpCancellation = new CancellationTokenSource();
            lock (_gate)
            {
                _client = client;
                _pumpCancellation = pumpCancellation;
                SelfId = Guid.Empty;
                SelfName = accountName;
                InstallSubscriptions(client, pumpCancellation.Token);
            }

            if (Dispatcher.UIThread.CheckAccess())
            {
                _avatarDispatchTimer.Start();
                _objectDispatchTimer.Start();
            }
            else
            {
                Dispatcher.UIThread.Post(_avatarDispatchTimer.Start);
                Dispatcher.UIThread.Post(_objectDispatchTimer.Start);
            }

            try
            {
                await client
                    .ConnectAsync(accountName, credential, startLocation, answers ?? LoginAnswers.None, cancellationToken)
                    .ConfigureAwait(false);
                SelfId = client.Avatar.Id;
            }
            catch
            {
                await TeardownAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>Requests an orderly logout and releases the client.</summary>
        public async Task<LogoutOutcome> DisconnectAsync(CancellationToken cancellationToken = default)
        {
            var client = Client;
            if (client is null)
            {
                return LogoutOutcome.NotConnected;
            }

            var outcome = await client.DisconnectAsync(cancellationToken).ConfigureAwait(false);
            await TeardownAsync().ConfigureAwait(false);
            return outcome;
        }

        /// <summary>Releases the current client without requesting a logout (used after a failed connect).</summary>
        public async Task TeardownAsync()
        {
            SecondLifeClient? client;
            CancellationTokenSource? pumps;
            lock (_gate)
            {
                client = _client;
                pumps = _pumpCancellation;
                _client = null;
                _pumpCancellation = null;
                foreach (var subscription in _subscriptions)
                {
                    subscription.Dispose();
                }

                _subscriptions.Clear();
                _subscriptionStatistics.Clear();
                SelfId = Guid.Empty;
            }

            _pendingAvatarChanges.Clear();
            _pendingObjectChanges.Clear();
            _objectView = null;
            if (Dispatcher.UIThread.CheckAccess())
            {
                _avatarDispatchTimer.Stop();
                _objectDispatchTimer.Stop();
            }
            else
            {
                Dispatcher.UIThread.Post(_avatarDispatchTimer.Stop);
                Dispatcher.UIThread.Post(_objectDispatchTimer.Stop);
            }

            pumps?.Cancel();
            pumps?.Dispose();

            if (client is not null)
            {
                try
                {
                    await client.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    Debug.WriteLine($"Client disposal failed: {exception}");
                }
            }
        }

        /// <summary>Convenience for calling a feature client on the UI thread with a clear error when disconnected.</summary>
        public SecondLifeClient Require()
        {
            var client = Client;
            if (client is null)
            {
                throw new InvalidOperationException("Sign in to Second Life first.");
            }

            return client;
        }

        private void InstallSubscriptions(SecondLifeClient client, CancellationToken token)
        {
            // Lifecycle and world state.
            Subscribe<ConnectionEvent>(client, token);
            Subscribe<ConnectionFailureEvent>(client, token);
            Subscribe<CapabilitiesGrantedEvent>(client, token);
            Subscribe<CapabilitiesRefreshedEvent>(client, token);
            Subscribe<CapabilityRefreshFailedEvent>(client, token);
            Subscribe<AssetCacheDiagnosticEvent>(client, token);
            Subscribe<RegionEnteredEvent>(client, token);
            Subscribe<NeighborRegionAnnouncedEvent>(client, token);
            Subscribe<NeighborRegionReadyEvent>(client, token);
            Subscribe<NeighborRegionClosedEvent>(client, token);
            Subscribe<NeighborSimulatorFeaturesReceivedEvent>(client, token);
            Subscribe<NeighborSimulatorFeaturesUnavailableEvent>(client, token);
            Subscribe<NeighborEnvironmentReceivedEvent>(client, token);
            Subscribe<NeighborEnvironmentUnavailableEvent>(client, token);
            Subscribe<LogoutEvent>(client, token);
            Subscribe<SimulatorKickEvent>(client, token);
            Subscribe<FrozenStateChangedEvent>(client, token);
            Subscribe<AvatarPositionEvent>(client, token);
            Subscribe<AvatarChangedEvent>(client, token, capacity: 16384);
            Subscribe<AvatarAnimationStateEvent>(client, token, capacity: 2048);
            Subscribe<OwnAnimationEndedEvent>(client, token);
            Subscribe<ObjectAnimationSignaledEvent>(client, token, capacity: 4096);
            Subscribe<ObjectChangedEvent>(client, token, capacity: 16384);
            Subscribe<ObjectMaterialOverrideEvent>(client, token);
            Subscribe<TerrainPatchReceivedEvent>(client, token, capacity: 4096);
            Subscribe<RegionWindReceivedEvent>(client, token);
            Subscribe<SimulatorFeaturesReceivedEvent>(client, token);
            Subscribe<CoarseLocationsUpdatedEvent>(client, token);
            Subscribe<SceneClearedEvent>(client, token);
            Subscribe<TeleportProgressEvent>(client, token);
            Subscribe<RemoteTeleportStartedEvent>(client, token);
            Subscribe<RemoteTeleportAcceptedEvent>(client, token);
            Subscribe<RemoteTeleportCancelledEvent>(client, token);
            Subscribe<TeleportRegionFullEvent>(client, token);
            Subscribe<TeleportRatingRefusedEvent>(client, token);
            Subscribe<LocalTeleportCompletedEvent>(client, token);
            Subscribe<LocalTeleportUnconfirmedEvent>(client, token);
            Subscribe<RegionTransitionStartedEvent>(client, token);
            // No handler of its own: it is a line in the crash report's breadcrumbs (NoteCrashReportEvent).
            Subscribe<RegionTransitionFailedEvent>(client, token);
            Subscribe<ViewerEffectReceivedEvent>(client, token);

            // Conversations.
            Subscribe<NearbyChatEvent>(client, token, capacity: 2048);
            Subscribe<NearbyChatTypingEvent>(client, token);
            Subscribe<InstantMessageReceivedEvent>(client, token, capacity: 2048);
            Subscribe<InstantMessageTypingEvent>(client, token);
            Subscribe<SystemInstantMessageEvent>(client, token);
            Subscribe<InstantMessageNoticeEvent>(client, token);
            Subscribe<DoNotDisturbMessageEvent>(client, token);
            Subscribe<ObjectInstantMessageEvent>(client, token);
            Subscribe<ConferenceInvitationEvent>(client, token);
            Subscribe<VoiceCallInvitationEvent>(client, token);
            Subscribe<ConferenceMessageReceivedEvent>(client, token, capacity: 2048);
            Subscribe<ConferenceInvitationAcceptedEvent>(client, token);
            Subscribe<ConferenceHistoryReceivedEvent>(client, token);
            Subscribe<ChatSessionStartedEvent>(client, token);
            Subscribe<ChatSessionParticipantsChangedEvent>(client, token);
            Subscribe<ChatSessionForceClosedEvent>(client, token);
            Subscribe<ChatSessionEventFailedEvent>(client, token);
            Subscribe<ChatDeliveryUnconfirmedEvent>(client, token);
            Subscribe<OfflineMessageReceivedEvent>(client, token);
            Subscribe<GroupChatMessageEvent>(client, token, capacity: 2048);

            // People, groups, offers.
            Subscribe<MuteListEntryUpdatedEvent>(client, token);
            Subscribe<MuteListEntryRemovedEvent>(client, token);
            Subscribe<MuteListAutoRemovedEvent>(client, token);
            Subscribe<GestureLoadFailedEvent>(client, token);
            Subscribe<MuteListDownloadedEvent>(client, token);
            Subscribe<MuteListCacheLoadedEvent>(client, token);
            Subscribe<MuteListClearedEvent>(client, token);
            Subscribe<GroupNoticeEvent>(client, token);
            Subscribe<GroupNoticePageEvent>(client, token);
            Subscribe<RequestedGroupNoticeEvent>(client, token);
            Subscribe<GroupInvitationEvent>(client, token);
            Subscribe<GroupMembershipEvent>(client, token);
            Subscribe<GroupMembershipEndedEvent>(client, token);
            Subscribe<SimulatorEvent>(client, token);
            Subscribe<ActiveGroupEvent>(client, token);
            Subscribe<FriendshipOfferEvent>(client, token);
            Subscribe<FriendshipAcceptedEvent>(client, token);
            Subscribe<FriendshipDeclinedEvent>(client, token);
            Subscribe<FriendshipTerminatedEvent>(client, token);
            Subscribe<FriendOnlineEvent>(client, token);
            Subscribe<FriendOfflineEvent>(client, token);
            Subscribe<FriendRightsChangedEvent>(client, token);
            Subscribe<FriendLocationEvent>(client, token);
            Subscribe<FriendCoarseLocationEvent>(client, token);
            Subscribe<CallingCardOfferedEvent>(client, token);
            Subscribe<CallingCardResponseEvent>(client, token);
            Subscribe<InventoryOfferEvent>(client, token);
            Subscribe<InventoryOfferResponseEvent>(client, token);
            Subscribe<InventoryOfferHandledEvent>(client, token);
            Subscribe<TeleportMessageEvent>(client, token);
            Subscribe<TeleportLureBlockedEvent>(client, token);

            // Script prompts and system notices.
            Subscribe<ScriptDialogRequestEvent>(client, token);
            Subscribe<ScriptDialogRequestClosedEvent>(client, token);
            Subscribe<ScriptPermissionRequestEvent>(client, token);
            Subscribe<ScriptPermissionRequestClosedEvent>(client, token);
            Subscribe<ScriptPermissionRevocationRequestedEvent>(client, token);
            Subscribe<ScriptControlsChangedEvent>(client, token);
            Subscribe<ScriptControlReleaseRequestedEvent>(client, token);
            Subscribe<ScriptTeleportRequestedEvent>(client, token);
            Subscribe<LoadUrlRequestedEvent>(client, token);
            Subscribe<UrlFloaterRequestedEvent>(client, token);
            Subscribe<SimulatorAlertEvent>(client, token);
            Subscribe<SimulatorErrorEvent>(client, token);
            Subscribe<FeatureDisabledEvent>(client, token);

            // Names, inventory notifications, money, world information.
            Subscribe<AgentNamesResolvedEvent>(client, token);
            Subscribe<GroupNamesResolvedEvent>(client, token);
            Subscribe<DisplayNameRefreshedEvent>(client, token);
            Subscribe<DisplayNameUpdatedEvent>(client, token);
            Subscribe<InventoryFolderNotifiedEvent>(client, token, capacity: 2048);
            Subscribe<InventoryItemNotifiedEvent>(client, token, capacity: 2048);
            Subscribe<InventoryItemRefreshedEvent>(client, token, capacity: 2048);
            Subscribe<InventoryItemRemovedEvent>(client, token);
            Subscribe<InventoryItemsMovedEvent>(client, token);
            Subscribe<InventoryFoldersRemovedEvent>(client, token);
            Subscribe<InventoryObjectsRemovedEvent>(client, token);
            Subscribe<InventoryAisDeltaEvent>(client, token);
            Subscribe<InventoryFolderListChangedEvent>(client, token);
            Subscribe<MoneyBalanceUpdatedEvent>(client, token);
            Subscribe<ObjectPayPriceEvent>(client, token);
            Subscribe<ParcelPropertiesReceivedEvent>(client, token);
            Subscribe<ParcelInfoReceivedEvent>(client, token);
            Subscribe<ParcelObjectOwnersReceivedEvent>(client, token);
            Subscribe<ObjectsOutlinedEvent>(client, token);
            Subscribe<SimStatsReceivedEvent>(client, token);
            Subscribe<ExperienceLogReceivedEvent>(client, token);

            // Appearance and seating feedback.
            Subscribe<SelfAppearanceReceivedEvent>(client, token);
            Subscribe<AvatarAppearanceReceivedEvent>(client, token);
            Subscribe<HoverHeightUpdatedEvent>(client, token);
            Subscribe<CollisionAlertEvent>(client, token);
            Subscribe<SimHealthEvent>(client, token);
            Subscribe<EnvironmentPushReceivedEvent>(client, token);
            Subscribe<ExperiencePermissionChangedEvent>(client, token);
            Subscribe<OutfitInitializationEvent>(client, token);
            Subscribe<CurrentOutfitChangedEvent>(client, token);
            Subscribe<ParcelCollisionReceivedEvent>(client, token);
            Subscribe<ParcelOverlayUpdatedEvent>(client, token);
            Subscribe<SoundTriggeredEvent>(client, token, capacity: 1024);
            Subscribe<AttachedSoundEvent>(client, token, capacity: 1024);
            Subscribe<AttachedSoundGainChangedEvent>(client, token, capacity: 1024);
            Subscribe<SoundPreloadRequestedEvent>(client, token, capacity: 256);
            Subscribe<AvatarSeatedEvent>(client, token);
            Subscribe<AvatarSitResponseEvent>(client, token);
            Subscribe<CameraFollowPropertiesEvent>(client, token);
            Subscribe<CameraFollowActiveEvent>(client, token);
            Subscribe<CameraFollowClearedEvent>(client, token);
            Subscribe<AvatarSeatingUnconfirmedEvent>(client, token);
            Subscribe<HomeLocationUpdatedEvent>(client, token);
        }

        private void Subscribe<T>(SecondLifeClient client, CancellationToken token, int capacity = 512)
            where T : ClientEvent
        {
            // Pumps never drop a subscriber for falling behind: a lost appearance pump clouded every avatar
            // and a lost object pump left children without parents for the rest of the session. Events that
            // do not fit the bounded queue wait in order in the subscription's overflow queue; only a pump
            // that is hundreds of thousands of events behind still faults, and is then resubscribed.
            var subscription = client.Subscribe<T>(capacity).BufferOnOverflow();
            _subscriptions.Add(subscription);
            _subscriptionStatistics[typeof(T)] = new SubscriptionStatistics<T>(subscription);
            _ = Task.Run(() => PumpAsync(client, subscription, token, capacity), CancellationToken.None);
        }

        private async Task PumpAsync<T>(SecondLifeClient client, EventSubscription<T> subscription, CancellationToken token, int capacity)
            where T : ClientEvent
        {
            try
            {
                await foreach (var clientEvent in subscription.ReadAllAsync(token).ConfigureAwait(false))
                {
                    if (clientEvent is AvatarChangedEvent avatar)
                    {
                        _pendingAvatarChanges[avatar.Entity.Id] = avatar;
                        continue;
                    }

                    if (clientEvent is ObjectChangedEvent objectChanged)
                    {
                        if (objectChanged.Change == SceneChange.Added)
                        {
                            Interlocked.Increment(ref _objectAdds);
                        }

                        // Last-wins per object: intermediate terse states are not needed for rendering.
                        if (_pendingObjectChanges.Enqueue(objectChanged, GetObjectPriority(client, objectChanged.Object)))
                        {
                            Interlocked.Increment(ref _coalescedObjectUpdates);
                        }

                        continue;
                    }

                    // Pending changes are not dropped on a region change: the render handlers convert each against the
                    // scene's frame when applied and ignore regions that are no longer streamed, and after a walking
                    // crossing the destination does not resend what its child agent already received.

                    Dispatcher.UIThread.Post(
                        () => ClientEventReceived?.Invoke(this, clientEvent),
                        DispatcherPriority.Input);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"Event pump for {typeof(T).Name} stopped: {exception}");
                Interlocked.Increment(ref _subscriptionFaults);
                DiagnosticsHub.Record("event-pump", "A typed event subscription faulted.", new
                {
                    eventType = typeof(T).Name,
                    type = exception.GetType().Name,
                    message = exception.Message,
                    overflowed = subscription.OverflowedEvents,
                    peakBuffered = subscription.PeakBufferedEvents,
                });
                if (TryResubscribe<T>(client, subscription, token, capacity) == true)
                {
                    Resync<T>(client);
                    Dispatcher.UIThread.Post(() => SubscriptionResynced?.Invoke(this, typeof(T)));
                    return;
                }

                Dispatcher.UIThread.Post(() => SubscriptionFaulted?.Invoke(this, exception.Message));
            }
        }

        /// <summary>
        /// Replaces a faulted subscription with a fresh one for the same event type while the session is still
        /// the current one. Returns false after teardown or when the client refuses the subscription.
        /// </summary>
        private bool TryResubscribe<T>(SecondLifeClient client, EventSubscription<T> faulted, CancellationToken token, int capacity)
            where T : ClientEvent
        {
            lock (_gate)
            {
                if (token.IsCancellationRequested == true || ReferenceEquals(_client, client) == false)
                {
                    return false;
                }

                _subscriptions.Remove(faulted);
                faulted.Dispose();
                try
                {
                    Subscribe<T>(client, token, capacity);
                }
                catch (Exception exception) when (exception is ObjectDisposedException or InvalidOperationException)
                {
                    return false;
                }
            }

            Interlocked.Increment(ref _subscriptionResubscriptions);
            return true;
        }

        /// <summary>
        /// Queues every object the session knows about for the renderer again, after it dropped its scene. Objects that
        /// were handed over before the scene was dropped are not announced a second time. Call on the UI thread, which
        /// is also the one that takes changes off the queue.
        /// </summary>
        internal int RequeueObservedObjects()
        {
            if (_client is not { } client)
            {
                return 0;
            }

            var queued = 0;
            foreach (var snapshot in client.Objects.GetObserved())
            {
                if (_pendingObjectChanges.EnqueueMissing(new ObjectChangedEvent(SceneChange.Updated, snapshot), GetObjectPriority(client, snapshot)))
                {
                    queued++;
                }
            }

            return queued;
        }

        /// <summary>
        /// Rebuilds the state a faulted stream would have delivered. The library keeps the observed object
        /// and avatar rows, each in a table of its own, so those are replayed through the normal coalescing queues; peer appearances are
        /// not retained by the library, so every observed avatar is asked to resend its appearance.
        /// </summary>
        private void Resync<T>(SecondLifeClient client)
            where T : ClientEvent
        {
            IReadOnlyList<WorldObjectSnapshot> observed;
            IReadOnlyList<SceneEntity> avatars;
            try
            {
                observed = client.Objects.GetObserved();
                avatars = client.Avatar.GetObserved();
            }
            catch (Exception exception) when (exception is ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            if (typeof(T) == typeof(ObjectChangedEvent))
            {
                foreach (var snapshot in observed)
                {
                    _pendingObjectChanges.Enqueue(new ObjectChangedEvent(SceneChange.Updated, snapshot), GetObjectPriority(client, snapshot));
                    Interlocked.Increment(ref _resyncedObjects);
                }
            }
            else if (typeof(T) == typeof(AvatarChangedEvent))
            {
                foreach (var avatar in avatars)
                {
                    _pendingAvatarChanges[avatar.Id] = new AvatarChangedEvent(SceneChange.Updated, avatar, null);
                    Interlocked.Increment(ref _resyncedAvatars);
                }
            }
            else if (typeof(T) == typeof(AvatarAppearanceReceivedEvent))
            {
                var self = SelfId;
                foreach (var avatar in avatars)
                {
                    if (avatar.Id == self)
                    {
                        continue;
                    }

                    Interlocked.Increment(ref _resyncedAppearanceRequests);
                    _ = RequestAvatarTexturesQuietlyAsync(client, avatar.Id);
                }
            }
        }

        /// <summary>Sends one avatartexturesrequest; a disconnect or send failure is only recorded.</summary>
        internal static async Task RequestAvatarTexturesQuietlyAsync(SecondLifeClient client, Guid avatarId)
        {
            try
            {
                await client.RequestAvatarTexturesAsync(avatarId).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                DiagnosticsHub.Record("avatar-appearance", "avatartexturesrequest could not be sent.", new
                {
                    avatarId,
                    type = exception.GetType().Name,
                    message = exception.Message,
                });
            }
        }

        private interface ISubscriptionStatistics
        {
            long OverflowedEvents { get; }

            int PeakBufferedEvents { get; }
        }

        private sealed class SubscriptionStatistics<T>(EventSubscription<T> subscription) : ISubscriptionStatistics
            where T : ClientEvent
        {
            public long OverflowedEvents => subscription.OverflowedEvents;

            public int PeakBufferedEvents => subscription.PeakBufferedEvents;
        }

        public async ValueTask DisposeAsync()
        {
            await TeardownAsync().ConfigureAwait(false);
        }
    }
}
