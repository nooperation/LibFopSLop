using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private readonly SemaphoreSlim _mapLookups = new(1, 1);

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
