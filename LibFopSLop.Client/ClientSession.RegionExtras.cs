using System.Numerics;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>The region's published economy and upload prices (EconomyData).</summary>
    public sealed record RegionEconomy(
        int ObjectCapacity,
        int ObjectCount,
        int PriceUpload,
        int PriceGroupCreate,
        int TeleportMinPrice,
        float TeleportPriceExponent,
        float EnergyEfficiency,
        int PriceRentLight,
        float PriceObjectRent,
        float PriceObjectScaleFactor,
        int PriceParcelRent,
        int PriceParcelClaim,
        float PriceParcelClaimFactor,
        int PriceObjectClaim,
        int PricePublicObjectDecay,
        int PricePublicObjectDelete,
        int PriceEnergyUnit);

    /// <summary>The region telehub (TelehubInfo), resolved from the simulator's fallback transform.</summary>
    public sealed record RegionTelehub(Guid ObjectId, string Name, Vector3 Position, Quaternion Rotation, IReadOnlyList<Vector3> SpawnPoints);

    /// <summary>A region-level request failed, timed out or was already in progress.</summary>
    public sealed class RegionException : Exception
    {
        public RegionException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }
    /// <summary>Published when a region handle reply arrives that no pending request claimed.</summary>
    public sealed record RegionHandleReplyEvent(Guid RegionId, ulong RegionHandle) : ClientEvent;
    /// <summary>Published whenever the region reports its economy values.</summary>
    public sealed record RegionEconomyEvent(RegionEconomy Economy) : ClientEvent;

    /// <summary>Published when the region announces a telehub; a region without one reports a null object id.</summary>
    public sealed record RegionTelehubEvent(RegionTelehub Telehub) : ClientEvent;

    /// <summary>A feature the simulator refused, with the error text and the transaction it belonged to.</summary>
    public sealed record FeatureDisabledEvent(string ErrorMessage, Guid AgentId, Guid TransactionId) : ClientEvent;

    /// <summary>Published whenever the simulator reports the agent's health percentage (HealthMessage).</summary>
    public sealed record SimHealthEvent(float Health) : ClientEvent;

    /// <summary>Published when the simulator reports that the agent was bumped (MeanCollisionAlert).</summary>
    public sealed record CollisionAlertEvent(IReadOnlyList<SimCollision> Collisions) : ClientEvent;

    /// <summary>Published when the simulator freezes or unfreezes the agent (ViewerFrozenMessage).</summary>
    public sealed record FrozenStateChangedEvent(bool Frozen) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private RegionEconomy? _economy;
        private RegionTelehub? _telehub;
        private float? _health;
        private bool _frozen;
        private string? _channelVersion;

        internal RegionEconomy? Economy => _economy;

        internal RegionTelehub? Telehub => _telehub;

        internal SimRegionHandshake? Handshake => _regionHandshake;

        internal float? Health => _health;

        /// <summary>The simulator's version channel from the last AgentMovementComplete (SimData.ChannelVersion).</summary>
        internal string? ChannelVersion => Volatile.Read(ref _channelVersion);

        internal bool IsFrozen => _frozen;

        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, RegionHandleRequest> _regionHandles = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, RegionHandleCacheEntry> _regionHandleCache = new();

        /// <summary>
        /// Resolves a region UUID to its region handle the way <c>LLLandmark::requestRegionHandle</c> does: a null id
        /// returns zero, the active region and recently cached replies resolve locally, and concurrent misses share one
        /// RegionHandleRequest. Replies are cached for ten minutes.
        /// </summary>
        public async Task<ulong> GetRegionHandleAsync(Guid regionId, CancellationToken token)
        {
            if (regionId == Guid.Empty)
            {
                return 0;
            }

            if (CurrentRegion is { } current && current.RegionId == regionId)
            {
                return current.Handle;
            }

            if (_regionHandleCache.TryGetValue(regionId, out var cached) == true)
            {
                if (cached.ExpiresAt > Now)
                {
                    return cached.Handle;
                }

                _regionHandleCache.TryRemove(regionId, out _);
            }

            var request = _regionHandles.GetOrAdd(regionId, static _ => new RegionHandleRequest());
            if (request.TryStartSend() == true)
            {
                try
                {
                    await SendRawAsync(MessageId.RegionHandleRequest, SimMessages.RegionHandleRequest(regionId), true, false, token).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    _regionHandles.TryRemove(regionId, out _);
                    request.Completion.TrySetException(error);
                    throw;
                }
            }

            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, deadline.Token);
            try
            {
                return await request.Completion.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && linked.IsCancellationRequested == false)
            {
                // The next caller asks again instead of waiting for this answer
                _regionHandles.TryRemove(KeyValuePair.Create(regionId, request));
                throw new RegionException("RegionHandleTimeout");
            }
        }

        private sealed class RegionHandleRequest
        {
            private int _started;

            public TaskCompletionSource<ulong> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public bool TryStartSend()
            {
                return Interlocked.Exchange(ref _started, 1) == 0;
            }
        }

        private sealed record RegionHandleCacheEntry(ulong Handle, TimeSpan ExpiresAt);
        private readonly System.Collections.Concurrent.ConcurrentDictionary<uint, TaskCompletionSource<IReadOnlyList<SimMapItem>>> _mapItems = new();

        /// <summary>
        /// Requests one map layer with MapItemRequest and resolves the matching MapItemReply by item type, mirroring the viewer
        /// map layers. The region handle only affects agent locations.
        /// </summary>
        public async Task<IReadOnlyList<SimMapItem>> RequestMapItemsAsync(ulong regionHandle, uint itemType, CancellationToken token)
        {
            var login = _login!;
            var received = new TaskCompletionSource<IReadOnlyList<SimMapItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_mapItems.TryAdd(itemType, received) == false)
            {
                throw new MapException("MapItemRequestInProgress");
            }

            try
            {
                const uint OrdinaryEstateId = 0;
                const uint LayerFlag = 2;
                await SendRawAsync(
                    MessageId.MapItemRequest,
                    SimMessages.MapItemRequest(login.Agent, login.Session, LayerFlag, OrdinaryEstateId, false, itemType, regionHandle),
                    true,
                    false,
                    token).ConfigureAwait(false);
                var context = GetRegionContext();
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, deadline.Token);
                try
                {
                    return await received.Task.WaitAsync(stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && linked.IsCancellationRequested == false)
                {
                    throw new MapException("MapItemTimeout");
                }
            }
            finally
            {
                _mapItems.TryRemove(itemType, out _);
            }
        }
        /// <summary>
        /// Sends one MapItemRequest without waiting for its reply. The caller collects the matching
        /// MapItemsEvent replies; this is used to ask for many regions at once, because the reply
        /// carries no region handle and is correlated only by item type.
        /// </summary>
        internal async Task SendMapItemRequestAsync(ulong regionHandle, uint itemType, CancellationToken token)
        {
            var login = _login!;
            const uint OrdinaryEstateId = 0;
            const uint LayerFlag = 2;
            await SendRawAsync(
                MessageId.MapItemRequest,
                SimMessages.MapItemRequest(login.Agent, login.Session, LayerFlag, OrdinaryEstateId, false, itemType, regionHandle),
                true,
                false,
                token).ConfigureAwait(false);
        }

        private void ObserveRegionExtras(Packet packet, LoginData login)
        {
            switch (packet.Message)
            {
                case MessageId.RegionIDAndHandleReply:
                    if (SimMessages.TryReadRegionHandleReply(packet.Body, out var handleRegion, out var handle) == true)
                    {
                        _regionHandleCache[handleRegion] = new RegionHandleCacheEntry(handle, Now + TimeSpan.FromMinutes(10));
                        if (_regionHandles.TryRemove(handleRegion, out var waiting) == true)
                        {
                            waiting.Completion.TrySetResult(handle);
                        }
                        else
                        {
                            _events.TryWrite(new RegionHandleReplyEvent(handleRegion, handle));
                        }
                    }

                    break;
                case MessageId.MapItemReply:
                    if (SimMessages.TryReadMapItemReply(packet.Body, out var mapAgent, out _, out var mapType, out var mapRows) == true
                        && mapAgent == login.Agent)
                    {
                        if (_mapItems.TryGetValue(mapType, out var waitingItems) == true)
                        {
                            waitingItems.TrySetResult(mapRows);
                        }
                        else
                        {
                            _events.TryWrite(new MapItemsEvent(mapType, mapRows.Select(row => new MapItem(row.X, row.Y, row.Id, row.Extra, row.Extra2, row.Name)).ToArray()));
                        }
                    }

                    break;
                case MessageId.EconomyData:
                    if (SimMessages.TryReadEconomyData(packet.Body, out var economy) == true)
                    {
                        var converted = Convert(economy);
                        _economy = converted;
                        _events.TryWrite(new RegionEconomyEvent(converted));
                    }

                    break;
                case MessageId.TelehubInfo:
                    if (SimMessages.TryReadTelehubInfo(packet.Body, out var telehub) == true)
                    {
                        // A null object id means the region has no telehub; clearing the cached value is the whole result.
                        _telehub = telehub.ObjectId == Guid.Empty
                            ? null
                            : new RegionTelehub(telehub.ObjectId, telehub.ObjectName, telehub.Position, telehub.Rotation, telehub.SpawnPoints);
                        if (_telehub is not null)
                        {
                            _events.TryWrite(new RegionTelehubEvent(_telehub));
                        }

                        lock (_telehubGate)
                        {
                            _telehubRequest?.TrySetResult(_telehub);
                        }
                    }

                    break;
                case MessageId.FeatureDisabled:
                    if (SimMessages.TryReadFeatureDisabled(packet.Body, out var disabled) == true
                        && disabled.AgentId == login.Agent)
                    {
                        _events.TryWrite(new FeatureDisabledEvent(disabled.ErrorMessage, disabled.AgentId, disabled.TransactionId));
                    }

                    break;
            }
        }

        private void ObserveSimAlerts(Packet packet)
        {
            switch (packet.Message)
            {
                case MessageId.HealthMessage:
                    ObserveHealthMessage(packet);
                    break;
                case MessageId.MeanCollisionAlert:
                    ObserveMeanCollisionAlert(packet);
                    break;
                case MessageId.ViewerFrozenMessage:
                    ObserveViewerFrozenMessage(packet);
                    break;
            }
        }

        private static RegionEconomy Convert(SimEconomyData economy)
        {
            return new RegionEconomy(
                economy.ObjectCapacity,
                economy.ObjectCount,
                economy.PriceUpload,
                economy.PriceGroupCreate,
                economy.TeleportMinPrice,
                economy.TeleportPriceExponent,
                economy.EnergyEfficiency,
                economy.PriceRentLight,
                economy.PriceObjectRent,
                economy.PriceObjectScaleFactor,
                economy.PriceParcelRent,
                economy.PriceParcelClaim,
                economy.PriceParcelClaimFactor,
                economy.PriceObjectClaim,
                economy.PricePublicObjectDecay,
                economy.PricePublicObjectDelete,
                economy.PriceEnergyUnit);
        }

        private void ObserveHealthMessage(Packet packet)
        {
            if (SimMessages.TryReadHealthMessage(packet.Body, out var health) == false)
            {
                return;
            }

            _health = health;
            _events.TryWrite(new SimHealthEvent(health));
        }

        private void ObserveMeanCollisionAlert(Packet packet)
        {
            if (SimMessages.TryReadMeanCollisionAlert(packet.Body, out var collisions) == false)
            {
                return;
            }

            _events.TryWrite(new CollisionAlertEvent(collisions));
        }

        private void ObserveViewerFrozenMessage(Packet packet)
        {
            if (SimMessages.TryReadViewerFrozenMessage(packet.Body, out var frozen) == false || _frozen == frozen)
            {
                return;
            }

            _frozen = frozen;
            _events.TryWrite(new FrozenStateChangedEvent(frozen));
        }
    }
}
