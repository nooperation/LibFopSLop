using System.Diagnostics;
using Avalonia.Threading;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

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
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, AvatarChangedEvent> _pendingAvatarChanges = new();
        private readonly DispatcherTimer _avatarDispatchTimer;
        private SecondLifeClient? _client;
        private CancellationTokenSource? _pumpCancellation;

        public SlSessionService()
        {
            // Avatar movement arrives tens of times per second; coalesce it so chat events stay responsive.
            // Movement updates arrive at tens per second; coalesce them at a priority that keeps
            // running while the world view is compositing (the DispatcherTimer default is Background).
            _avatarDispatchTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(300) };
            _avatarDispatchTimer.Tick += (_, _) => FlushAvatarChanges();
        }

        private void FlushAvatarChanges()
        {
            foreach (var key in _pendingAvatarChanges.Keys)
            {
                if (_pendingAvatarChanges.TryRemove(key, out var change))
                {
                    ClientEventReceived?.Invoke(this, change);
                }
            }
        }

        /// <summary>Raised on the UI thread for every subscribed client event.</summary>
        public event EventHandler<ClientEvent>? ClientEventReceived;

        /// <summary>Raised on the UI thread when a subscription ends unexpectedly.</summary>
        public event EventHandler<string>? SubscriptionFaulted;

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

        public async Task ConnectAsync(string accountName, LoginCredential credential, string startLocation, int maximumNeighborRegions, CancellationToken cancellationToken)
        {
            await TeardownAsync().ConfigureAwait(false);

            var client = new SecondLifeClient(
                receiveNearbyChat: true,
                enableDisplayNames: true,
                assetCacheOptions: new AssetCacheOptions { MaximumBytes = 5L * 1024 * 1024 * 1024 })
            {
                AutoAcceptConferenceInvitations = false,
                AutoFetchConferenceHistory = true,
                MaximumNeighborRegions = maximumNeighborRegions,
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
            }
            else
            {
                Dispatcher.UIThread.Post(_avatarDispatchTimer.Start);
            }

            try
            {
                await client
                    .ConnectAsync(accountName, credential, startLocation, cancellationToken)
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
                SelfId = Guid.Empty;
            }

            _pendingAvatarChanges.Clear();
            if (Dispatcher.UIThread.CheckAccess())
            {
                _avatarDispatchTimer.Stop();
            }
            else
            {
                Dispatcher.UIThread.Post(_avatarDispatchTimer.Stop);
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
            Subscribe<AssetCacheDiagnosticEvent>(client, token);
            Subscribe<RegionEnteredEvent>(client, token);
            Subscribe<NeighborRegionAnnouncedEvent>(client, token);
            Subscribe<NeighborRegionReadyEvent>(client, token);
            Subscribe<NeighborRegionClosedEvent>(client, token);
            Subscribe<LogoutEvent>(client, token);
            Subscribe<SimulatorKickEvent>(client, token);
            Subscribe<FrozenStateChangedEvent>(client, token);
            Subscribe<AvatarPositionEvent>(client, token);
            Subscribe<AvatarChangedEvent>(client, token, capacity: 16384);
            Subscribe<AvatarAnimationStateEvent>(client, token, capacity: 2048);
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
            Subscribe<LocalTeleportCompletedEvent>(client, token);
            Subscribe<LocalTeleportUnconfirmedEvent>(client, token);
            Subscribe<RegionTransitionStartedEvent>(client, token);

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
            Subscribe<GroupNoticeEvent>(client, token);
            Subscribe<GroupNoticePageEvent>(client, token);
            Subscribe<RequestedGroupNoticeEvent>(client, token);
            Subscribe<GroupInvitationEvent>(client, token);
            Subscribe<GroupMembershipEvent>(client, token);
            Subscribe<GroupMembershipEndedEvent>(client, token);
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
            Subscribe<InventoryItemRemovedEvent>(client, token);
            Subscribe<InventoryItemsMovedEvent>(client, token);
            Subscribe<InventoryFoldersRemovedEvent>(client, token);
            Subscribe<InventoryAisDeltaEvent>(client, token);
            Subscribe<MoneyBalanceUpdatedEvent>(client, token);
            Subscribe<ObjectPayPriceEvent>(client, token);
            Subscribe<ParcelPropertiesReceivedEvent>(client, token);
            Subscribe<ParcelInfoReceivedEvent>(client, token);
            Subscribe<SimStatsReceivedEvent>(client, token);
            Subscribe<WorldTimeReceivedEvent>(client, token);
            Subscribe<RegionEconomyEvent>(client, token);

            // Appearance and seating feedback.
            Subscribe<SelfAppearanceReceivedEvent>(client, token);
            Subscribe<AvatarAppearanceReceivedEvent>(client, token);
            Subscribe<AvatarSeatedEvent>(client, token);
            Subscribe<AvatarSitResponseEvent>(client, token);
            Subscribe<AvatarSeatingUnconfirmedEvent>(client, token);
            Subscribe<HomeLocationUpdatedEvent>(client, token);
        }

        private void Subscribe<T>(SecondLifeClient client, CancellationToken token, int capacity = 512)
            where T : ClientEvent
        {
            var subscription = client.Subscribe<T>(capacity);
            _subscriptions.Add(subscription);
            _ = Task.Run(() => PumpAsync(subscription, token), CancellationToken.None);
        }

        private async Task PumpAsync<T>(EventSubscription<T> subscription, CancellationToken token)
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

                    if (clientEvent is SceneClearedEvent)
                    {
                        _pendingAvatarChanges.Clear();
                    }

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
                Dispatcher.UIThread.Post(() => SubscriptionFaulted?.Invoke(this, exception.Message));
            }
        }

        public async ValueTask DisposeAsync()
        {
            await TeardownAsync().ConfigureAwait(false);
        }
    }
}
