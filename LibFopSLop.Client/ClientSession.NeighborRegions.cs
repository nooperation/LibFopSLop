using System.Collections.Concurrent;
using System.Net;
using LibFopSLop.Protocol.Udp;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const int MaximumNeighborLinks = 8;
        private readonly ConcurrentDictionary<ulong, NeighborRegionLink> _neighbors = new();

        /// <summary>The active region identity, or null before entry.</summary>
        public CurrentRegion? CurrentRegion
        {
            get
            {
                if (_login is not { } login || _ready == false)
                {
                    return null;
                }

                return new CurrentRegion(login.RegionHandle, _regionName, _regionFlags) { RegionId = _regionId };
            }
        }

        /// <summary>Announced neighbour regions, keyed by region handle.</summary>
        public IReadOnlyList<ulong> NeighborRegions => _neighbors.Keys.ToArray();

        private void ObserveRegionTransition(Packet packet)
        {
            switch (packet.Message)
            {
                case MessageId.EnableSimulator:
                    if (SimMessages.TryReadEnableSimulator(packet.Body, out var simulator) == false)
                    {
                        return;
                    }

                    _events.TryWrite(new NeighborRegionAnnouncedEvent(simulator.RegionHandle, simulator.EndPoint));
                    _ = OpenNeighborAsync(simulator);
                    break;
                case MessageId.DisableSimulator:
                    if (SimMessages.TryReadDisableSimulator(packet.Body, out var acknowledged) == false || acknowledged == false)
                    {
                        return;
                    }

                    CloseAllNeighbors("NeighborDisabled");
                    break;
            }
        }

        private async Task OpenNeighborAsync(SimulatorEndpoint simulator)
        {
            if (_login is not { } login || _closing == true)
            {
                return;
            }

            if (_neighbors.ContainsKey(simulator.RegionHandle) == true)
            {
                return;
            }

            if (_neighbors.Count >= MaximumNeighborLinks)
            {
                _events.TryWrite(new NeighborRegionClosedEvent(simulator.RegionHandle, "NeighborLimitReached"));
                return;
            }

            IDatagramTransport transport;
            try
            {
                transport = _services.OpenTransport(simulator.EndPoint);
            }
            catch (Exception error) when (error is System.Net.Sockets.SocketException or IOException)
            {
                _events.TryWrite(new NeighborRegionClosedEvent(simulator.RegionHandle, "NeighborCircuitOpenFailed"));
                return;
            }

            var link = NeighborRegionLink.Start(transport, simulator.EndPoint, simulator.RegionHandle, login.CircuitCode,
                login.Agent, login.Session, _services.Time, _started, _stopToken, update => _events.TryWrite(update),
                packet => _inbox.Writer.TryWrite(new NeighborPacket(packet)));
            if (_neighbors.TryAdd(simulator.RegionHandle, link) == false)
            {
                await link.DisposeAsync().ConfigureAwait(false);
            }
        }

        private sealed record NeighborPacket(Packet Packet) : Input;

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

            if (Environment.GetEnvironmentVariable("LIBFOPSLOP_TRACE_PACKETS") == "1")
            {
                Console.Error.WriteLine($"[unrouted] {packet.Message} from {source}");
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

        private void CloseNeighbor(ulong regionHandle, string code)
        {
            if (_neighbors.TryRemove(regionHandle, out var link) == true)
            {
                _ = link.DisposeAsync();
                _events.TryWrite(new NeighborRegionClosedEvent(regionHandle, code));
            }
        }

        private void CloseAllNeighbors(string code)
        {
            foreach (var handle in _neighbors.Keys.ToArray())
            {
                CloseNeighbor(handle, code);
            }
        }
    }
}
