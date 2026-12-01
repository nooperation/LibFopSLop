using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class RegionExtrasChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            using var economies = owner.Subscribe<RegionEconomyEvent>();
            using var telehubs = owner.Subscribe<RegionTelehubEvent>();
            using var simStatsEvents = owner.Subscribe<SimStatsReceivedEvent>();
            using var covenantTextEvents = owner.Subscribe<EstateCovenantTextEvent>();
            // Both messages are simulator-initiated, so this waits a bounded window instead of requesting them. A region may
            // legitimately never send either one, which is reported rather than treated as a failure.
            var economy = (await TryWaitAsync(economies, TimeSpan.FromSeconds(20), token))?.Economy ?? owner.Regions.Economy;
            EstateCovenant? covenant = null;
            string covenantCode;
            try
            {
                covenant = await owner.Parcels.GetCovenantAsync(token).WaitAsync(TimeSpan.FromSeconds(25), token);
                covenantCode = covenant.HasCovenant ? "EstateCovenantReceived" : "EstateHasNoCovenant";
            }
            catch (Exception error) when (error is ParcelException or TimeoutException)
            {
                covenantCode = "EstateCovenantNotAnswered";
            }

            string covenantTextCode;
            var covenantTextLength = 0;
            EstateCovenantTextEvent? automaticCovenantText = null;
            if (covenant?.HasCovenant == true)
            {
                // The viewer starts the estate transfer as soon as the reply names a covenant.
                automaticCovenantText = await TryWaitAsync(covenantTextEvents, TimeSpan.FromSeconds(35), token);
                try
                {
                    var text = await owner.Parcels.GetCovenantTextAsync(token).WaitAsync(TimeSpan.FromSeconds(35), token);
                    covenantTextCode = text is null ? "EstateCovenantTextUnavailable" : "EstateCovenantTextReceived";
                    covenantTextLength = text?.Length ?? 0;
                }
                catch (Exception error) when (error is ParcelException or TimeoutException)
                {
                    covenantTextCode = "EstateCovenantTextNotAnswered:" + (error is ParcelException parcel ? parcel.Code : "Timeout");
                }
            }
            else
            {
                covenantTextCode = "EstateHasNoCovenant";
            }
            var telehub = (await TryWaitAsync(telehubs, TimeSpan.FromSeconds(5), token))?.Telehub ?? owner.Regions.Telehub;
            // RegionHandleRequest is the viewer landmark path: ask for this region's own UUID and require our known handle.
            var regionId = owner.Regions.Current?.RegionId ?? Guid.Empty;
            string handleCode;
            ulong? resolvedHandle = null;
            if (regionId == Guid.Empty)
            {
                handleCode = "RegionIdUnavailable";
            }
            else
            {
                try
                {
                    resolvedHandle = await owner.Regions.GetHandleAsync(regionId, token).WaitAsync(TimeSpan.FromSeconds(25), token);
                    handleCode = resolvedHandle == owner.Regions.Current?.Handle ? "RegionHandleConfirmed" : "RegionHandleMismatch";
                }
                catch (Exception error) when (error is RegionException or TimeoutException)
                {
                    handleCode = "RegionHandleNotAnswered";
                }
            }
            var statsEvent = await TryWaitAsync(simStatsEvents, TimeSpan.FromSeconds(20), token);
            var stats = statsEvent?.Stats ?? owner.Diagnostics.LastSimStats;
            var statsFlags = stats?.RegionFlagsExtended ?? stats?.RegionFlags;
            string simStatsCode;
            if (stats is null)
            {
                simStatsCode = "SimStatsNotOffered";
            }
            else if (owner.Regions.Current?.Flags != statsFlags || owner.Regions.Current?.ObjectCapacity != stats.ObjectCapacity)
            {
                throw new LiveCheckException("SimStatsRegionStateMismatch");
            }
            else
            {
                simStatsCode = "SimStatsRegionStateApplied";
            }

            var overlay = owner.Parcels.CurrentOverlay;
            if (overlay is null || overlay.IsComplete == false)
            {
                throw new LiveCheckException(overlay is null ? "ParcelOverlayNotOffered" : "ParcelOverlayIncomplete");
            }
            var overlayCode = "ParcelOverlayComplete";
            string? overlayOwnership = null;
            var overlayHelpersCode = "ParcelOverlayHelpersUnavailable";
            var overlayOwned = false;
            var overlaySoundLocal = false;
            var overlayOwnedRatio = overlay.OwnedRatio;
            if (owner.Avatar.Location is { } avatarLocation)
            {
                var position = avatarLocation.Position;
                var cell = overlay.OwnershipAt(position);
                overlayOwnership = cell.ToString();
                overlayOwned = overlay.IsOwned(position);
                overlaySoundLocal = overlay.IsSoundLocal(position);
                var box = (position, position);
                var ownedCell = cell is ParcelOwnershipCell.Self or ParcelOwnershipCell.Group;
                if (overlayOwned != (cell != ParcelOwnershipCell.Available)
                    || overlay.EncroachesOwned([box]) != ownedCell
                    || overlay.EncroachesOnUnowned([box]) != (cell != ParcelOwnershipCell.Self))
                {
                    throw new LiveCheckException("ParcelOverlayHelperMismatch");
                }

                overlayHelpersCode = "ParcelOverlayHelpersConfirmed";
            }

            // MapItemRequest agent locations are the one layer where the region handle matters, so both bots should appear.
            string mapItemsCode;
            var agentLocations = -1;
            var botsFound = 0;
            try
            {
                var handle = owner.Regions.Current?.Handle ?? 0;
                var items = await owner.Map.GetItemsAsync(handle, MapItemType.AgentLocations, token).WaitAsync(TimeSpan.FromSeconds(25), token);
                agentLocations = items.Count;
                // The requesting agent is excluded from its own map layer, so require rows inside this region's grid square.
                var west = (uint)((handle >> 32) & 0xFFFFFFFF);
                var south = (uint)(handle & 0xFFFFFFFF);
                botsFound = items.Count(item => item.X >= west && item.X < west + 256 && item.Y >= south && item.Y < south + 256);
                mapItemsCode = agentLocations > 0 && botsFound > 0 ? "MapAgentLocationsConfirmed" : "MapAgentLocationsAnswered";
            }
            catch (Exception error) when (error is MapException or TimeoutException)
            {
                mapItemsCode = "MapAgentLocationsNotAnswered";
            }
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "region-extras",
                code = economy is null ? "EconomyDataNotOffered" : "EconomyDataObserved",
                region = owner.Regions.Current?.Name,
                observer = observer.Avatar.Id,
                priceUpload = economy?.PriceUpload,
                priceGroupCreate = economy?.PriceGroupCreate,
                teleportMinPrice = economy?.TeleportMinPrice,
                objectCapacity = economy?.ObjectCapacity,
                telehubOffered = telehub is not null,
                telehubObject = telehub?.ObjectId,
                telehubName = telehub?.Name,
                spawnPoints = telehub?.SpawnPoints.Count,
                mapItemsCode,
                simStatsCode,
                overlayCode,
                overlayChunks = overlay?.ChunksReceived,
                overlayOwnership,
                overlayHelpersCode,
                overlayOwned,
                overlaySoundLocal,
                overlayOwnedRatio,
                regionFlags = owner.Regions.Current?.Flags,
                simStatsObjectCapacity = owner.Regions.Current?.ObjectCapacity,
                agentLocations,
                botsFound,
                regionId,
                handleCode,
                resolvedHandle,
                covenantCode,
                covenantId = covenant?.CovenantId,
                estateName = covenant?.EstateName,
                estateOwner = covenant?.EstateOwnerId,
                covenantTextCode,
                covenantTextLength,
                covenantTextAutoCode = automaticCovenantText is null ? "EstateCovenantTextAutoNotObserved" : "EstateCovenantTextAutoReceived",
                covenantTextAutoLength = automaticCovenantText?.Text.Length,
            }));
        }

        private static async Task<T?> TryWaitAsync<T>(EventSubscription<T> subscription, TimeSpan window, CancellationToken token)
            where T : ClientEvent
        {
            using var deadline = new CancellationTokenSource(window);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await foreach (var update in subscription.ReadAllAsync(stop.Token))
                {
                    return update;
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
            }

            return default;
        }
    }
}
