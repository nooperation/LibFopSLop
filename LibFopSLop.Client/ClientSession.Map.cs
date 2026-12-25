using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private readonly SemaphoreSlim _mapLookups = new(1, 1);

        private const uint MapLayerFlag = 2;
        private const uint MapReturnNullSims = 0x00010000;

        internal readonly record struct MapBlockRequestArea(ushort MinX, ushort MinY, ushort MaxX, ushort MaxY);

        /// <summary>
        /// Sends several MapBlockRequest rectangles and collects every reply until the simulator has
        /// been quiet for a short interval. Replies carry no request id, so the caller must keep its
        /// batches serialized; the region service serializes them with the same gate.
        /// </summary>
        internal async Task<IReadOnlyList<MapRegion>> GetMapBlocksAsync(
            IReadOnlyList<MapBlockRequestArea> areas,
            Func<EventSubscription<MapRegionsEvent>> subscribe,
            CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(areas);
            if (areas.Count == 0)
            {
                return [];
            }

            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _mapLookups.WaitAsync(regionStop.Token).ConfigureAwait(false);
            try
            {
                using var regions = subscribe();
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
                try
                {
                    var login = _login!;
                    foreach (var area in areas)
                    {
                        if (area.MinX > area.MaxX || area.MinY > area.MaxY)
                        {
                            throw new ArgumentOutOfRangeException(nameof(areas), "Each map block must have ordered bounds.");
                        }

                        await QueueObjectPacketAsync(
                            MessageId.MapBlockRequest,
                            SimMessages.MapBlockRequest(login.Agent, login.Session, MapLayerFlag, area.MinX, area.MinY, area.MaxX, area.MaxY),
                            stop.Token).ConfigureAwait(false);
                        // Keep large zoomed-out views from bursting the simulator's map queue.
                        await Task.Delay(TimeSpan.FromMilliseconds(20), stop.Token).ConfigureAwait(false);
                    }

                    var collected = new Dictionary<ulong, MapRegion>();
                    var receivedAny = false;
                    while (true)
                    {
                        // The protocol has no completion marker. Return once the simulator stops
                        // answering; the first reply gets a longer grace period than later gaps.
                        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                        quiet.CancelAfter(receivedAny ? TimeSpan.FromMilliseconds(600) : TimeSpan.FromSeconds(5));
                        MapRegionsEvent reply;
                        try
                        {
                            reply = await regions.ReadAsync(quiet.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (stop.IsCancellationRequested == false)
                        {
                            break;
                        }

                        if (reply.AgentId != login.Agent || reply.Flags != MapLayerFlag)
                        {
                            continue;
                        }

                        receivedAny = true;
                        foreach (var region in reply.Regions)
                        {
                            collected[region.RegionHandle] = new MapRegion(
                                region.X,
                                region.Y,
                                region.Name,
                                region.Access,
                                region.Flags,
                                region.WaterHeight,
                                region.Agents,
                                region.ImageId);
                        }
                    }

                    if (receivedAny == false)
                    {
                        throw new MapException("MapBlockTimeout");
                    }

                    return collected.Values.ToArray();
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
                {
                    throw new MapException("MapBlockTimeout");
                }
            }
            finally
            {
                _mapLookups.Release();
            }
        }

        /// <summary>Requests a world-map rectangle in region-width units with MapBlockRequest.</summary>
        public async Task<IReadOnlyList<MapRegion>> GetMapBlockAsync(ushort minX, ushort minY, ushort maxX, ushort maxY, Func<EventSubscription<MapRegionsEvent>> subscribe, CancellationToken token)
        {
            if (minX > maxX || minY > maxY)
            {
                throw new ArgumentOutOfRangeException(nameof(minX), "The minimum grid coordinate must not exceed the maximum.");
            }

            return await RequestMapBlockAsync(minX, minY, maxX, maxY, false, subscribe, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Checks one region handle through MapBlockRequest's null-sim mode. Returns null when the range has no valid
        /// region row for the handle.
        /// </summary>
        public async Task<MapRegion?> GetMapRegionByHandleAsync(ulong regionHandle, Func<EventSubscription<MapRegionsEvent>> subscribe, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfZero(regionHandle);
            var x = (uint)(regionHandle >> 32) / 256u;
            var y = (uint)(regionHandle & 0xFFFFFFFFu) / 256u;
            if (x > ushort.MaxValue || y > ushort.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(regionHandle));
            }

            var rows = await RequestMapBlockAsync((ushort)x, (ushort)y, (ushort)x, (ushort)y, true, subscribe, token).ConfigureAwait(false);
            return rows.FirstOrDefault(row => row.RegionHandle == regionHandle && row.Exists == true);
        }

        private async Task<IReadOnlyList<MapRegion>> RequestMapBlockAsync(ushort minX, ushort minY, ushort maxX, ushort maxY,
            bool returnNonexistent, Func<EventSubscription<MapRegionsEvent>> subscribe, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _mapLookups.WaitAsync(regionStop.Token).ConfigureAwait(false);
            try
            {
                using var regions = subscribe();
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
                try
                {
                    var login = _login!;
                    var flags = returnNonexistent ? MapReturnNullSims : MapLayerFlag;
                    await QueueObjectPacketAsync(MessageId.MapBlockRequest, SimMessages.MapBlockRequest(login.Agent, login.Session, flags, minX, minY, maxX, maxY), stop.Token)
                        .ConfigureAwait(false);
                    await foreach (var reply in regions.ReadAllAsync(stop.Token).ConfigureAwait(false))
                    {
                        if (reply.AgentId != login.Agent)
                        {
                            continue;
                        }

                        if (reply.Flags != MapLayerFlag && (returnNonexistent == false || reply.Regions.Count != 1))
                        {
                            continue;
                        }

                        var entries = reply.Regions
                            .Select(region => new MapRegion(region.X, region.Y, region.Name, region.Access, region.Flags, region.WaterHeight, region.Agents, region.ImageId))
                            .ToArray();
                        return Array.AsReadOnly(entries);
                    }

                    throw new MapException("MapBlockStreamClosed");
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
                {
                    throw new MapException("MapBlockTimeout");
                }
            }
            finally
            {
                _mapLookups.Release();
            }
        }

        private static readonly TimeSpan s_regionSearchWait = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan s_regionSearchPause = TimeSpan.FromSeconds(3);

        public async Task<MapRegion> GetMapRegionAsync(string name, Func<EventSubscription<MapRegionsEvent>> subscribe, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _mapLookups.WaitAsync(regionStop.Token).ConfigureAwait(false);
            try
            {
                using var regions = subscribe();
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
                try
                {
                    await QueueObjectPacketAsync(MessageId.MapNameRequest, SimMessages.RequestNamedRegion(_login!.Agent, _login.Session, name), stop.Token).ConfigureAwait(false);
                    await foreach (var reply in regions.ReadAllAsync(stop.Token).ConfigureAwait(false))
                    {
                        if (reply.AgentId != _login.Agent || reply.Flags != SimMessages.NamedRegionMapLayer)
                        {
                            continue;
                        }

                        var named = reply.Regions.Where(region => string.Equals(region.Name, name, StringComparison.OrdinalIgnoreCase) == true).ToArray();
                        var matches = named
                            .Where(region => region.Exists == true)
                            .GroupBy(region => region.RegionHandle)
                            .Select(group => group.Last())
                            .ToArray();
                        if (matches.Length > 1)
                        {
                            throw new MapException("MapRegionIdentityAmbiguous");
                        }
                        if (matches.Length == 1)
                        {
                            return matches[0];
                        }
                        if (named.Length > 0)
                        {
                            throw new MapException("MapRegionDoesNotExist");
                        }
                    }

                    throw new MapException("MapRegionStreamClosed");
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
                {
                    throw new MapException("MapRegionConfirmationTimeout");
                }
            }
            catch (MapException error)
            {
                _events.TryWrite(new MapRegionLookupUnconfirmedEvent(name, error.Code));
                throw;
            }
            catch (OperationCanceledException) when (regionStop.IsCancellationRequested == true)
            {
                _events.TryWrite(new MapRegionLookupUnconfirmedEvent(name, "Canceled"));
                throw;
            }
            finally
            {
                _mapLookups.Release();
            }
        }

        /// <summary>
        /// Every region the grid sends for the beginning of a name. A row without a region ends the answer; when it is lost,
        /// a pause after the last reply does.
        /// </summary>
        public async Task<IReadOnlyList<MapRegion>> FindMapRegionsAsync(string start, Func<EventSubscription<MapRegionsEvent>> subscribe, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _mapLookups.WaitAsync(regionStop.Token).ConfigureAwait(false);
            try
            {
                using var replies = subscribe();
                using var deadline = new CancellationTokenSource(s_regionSearchWait, _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
                var found = new Dictionary<ulong, MapRegion>();
                try
                {
                    var asked = start.Length < MapClient.ShortestRegionSearch ? start + "#" : start;
                    await QueueObjectPacketAsync(MessageId.MapNameRequest, SimMessages.RequestNamedRegion(_login!.Agent, _login.Session, asked.ToLowerInvariant()), stop.Token).ConfigureAwait(false);
                    await foreach (var reply in replies.ReadAllAsync(stop.Token).ConfigureAwait(false))
                    {
                        if (reply.AgentId != _login.Agent || reply.Flags != SimMessages.NamedRegionMapLayer)
                        {
                            continue;
                        }

                        foreach (var region in reply.Regions.Where(region => region.Exists && region.Name.StartsWith(start, StringComparison.OrdinalIgnoreCase)))
                        {
                            found[region.RegionHandle] = region;
                        }

                        if (reply.Regions.Any(static region => region.Exists == false))
                        {
                            break;
                        }

                        deadline.CancelAfter(s_regionSearchPause);
                    }
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested && regionStop.IsCancellationRequested == false)
                {
                    if (found.Count == 0)
                    {
                        throw new MapException("MapRegionConfirmationTimeout");
                    }
                }

                return found.Values.OrderBy(static region => region.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            }
            finally
            {
                _mapLookups.Release();
            }
        }

        private void ObserveMapRegions(Packet packet)
        {
            if (SimMessages.TryReadMapRegions(packet.Body, out var agentId, out var flags, out var regions) == false)
            {
                return;
            }

            var entries = regions.Select(region => new MapRegion(region.X, region.Y, region.Name, region.Access, region.Flags, region.WaterHeight, region.Agents, region.ImageId)).ToArray();
            _events.TryWrite(new MapRegionsEvent(agentId, flags, Array.AsReadOnly(entries)));
        }
    }
}
