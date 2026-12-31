using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Udp;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>
    /// A region the agent teleported out of is finished with: its simulator let go of the agent
    /// (<c>DisableSimulator</c>, <c>CloseCircuit</c>), the agent came back first (<c>Returned</c>), or it never said
    /// anything (<c>Expired</c>).
    /// </summary>
    public sealed record DepartedRegionClosedEvent(ulong RegionHandle, string Code, TimeSpan After, int ObjectsRestored) : ClientEvent;

    /// <summary>
    /// Regions the agent teleported out of, and the neighbours seen from there. The viewer does not hang up when it leaves: the old region keeps its circuit
    /// and its objects until that simulator sends DisableSimulator (process_disable_simulator, llworld.cpp:1206-1216),
    /// about 50 s later on the live grid. Until then the simulator counts the agent as present and, if the object cache
    /// was offered in the handshake, does not mention again anything the cache accounts for. A client that dropped the
    /// scene on leaving therefore came back to an empty region, whatever it answered to the second handshake, with none of
    /// the neighbours' objects either.
    /// </summary>
    internal sealed partial class ClientSession
    {
        // A simulator that never says goodbye must not hold a socket for the rest of the session.
        private static readonly TimeSpan s_departedRegionLimit = TimeSpan.FromSeconds(100);
        private static readonly TimeSpan s_departedPingInterval = TimeSpan.FromSeconds(5);

        // Movement of objects may be dropped beyond this many waiting messages; creation and removal never are.
        private const int DepartedUpdateLimit = 4096;
        private readonly List<DepartedRegion> _departedRegions = [];
        private bool _offeredObjectCache;

        private void KeepDepartedRegion(ulong regionHandle, IDatagramTransport transport, ReliableCircuit circuit,
            ObjectController.DepartedObject[] objects)
        {
            _departedRegions.Add(new DepartedRegion(regionHandle, objects, Now)
            {
                Transport = transport,
                Circuit = circuit,
                NextPing = Now + s_departedPingInterval,
            });
        }

        /// <summary>
        /// Takes every neighbour link out of use without closing it. To the rest of the session, and to subscribers, the
        /// neighbours are gone; their simulators see an agent that is still connected until they end it themselves.
        /// </summary>
        private void SetNeighborsAside()
        {
            foreach (var handle in _neighbors.Keys.ToArray())
            {
                if (_neighbors.TryGetValue(handle, out var link) == false || link.HandshakeReceived == false)
                {
                    continue;
                }

                var objects = link.OfferedObjectCache ? Objects.CopyRegionObjects(handle) : [];
                _departedRegions.Add(new DepartedRegion(handle, objects, Now) { Link = link, Traffic = link.Traffic });
                _neighbors.TryRemove(handle, out _);
                var traffic = link.Traffic;
                RetireCircuitTraffic(traffic.PacketsIn, traffic.PacketsOut, traffic.BytesIn, traffic.BytesOut);
                _events.TryWrite(new NeighborRegionClosedEvent(handle, "RegionChanged"));
            }

            CloseAllNeighbors("RegionChanged");
        }

        private bool IsDepartedLink(ulong regionHandle)
        {
            return _neighbors.ContainsKey(regionHandle) == false
                && _departedRegions.Exists(region => region.RegionHandle == regionHandle && region.Link is not null);
        }

        private bool TryObserveDepartedLink(NeighborPacket neighbor)
        {
            if (_login is not { } login
                || _neighbors.ContainsKey(neighbor.RegionHandle) == true
                || _departedRegions.Find(region => region.RegionHandle == neighbor.RegionHandle && region.Link is not null) is not { } departed)
            {
                return false;
            }

            ObserveDeparted(departed, neighbor.Packet, login);
            return true;
        }

        private void CloseDepartedOnGoodbye(NeighborQueueMessage message)
        {
            if (message.Message.Name == "DisableSimulator")
            {
                CloseDepartedLink(new DepartedLinkClosed(message.RegionHandle, "NeighborDisabledBySimulator"));
            }
        }

        private void CloseDepartedLink(DepartedLinkClosed closed)
        {
            if (_departedRegions.Find(region => region.RegionHandle == closed.RegionHandle && region.Link is not null) is { } departed)
            {
                CloseDeparted(departed, closed.Code, 0);
            }
        }

        /// <summary>
        /// Takes back what the simulators of this region and those around it still think this client holds, with what
        /// changed there meanwhile. Runs right after the scene was cleared for the new region and before that region's own
        /// messages.
        /// </summary>
        private void ReturnToDepartedRegions(ulong destinationHandle, LoginData login)
        {
            foreach (var departed in _departedRegions.ToArray())
            {
                // The region just left is added only after this, so everything here was left earlier.
                if (departed.RegionHandle == destinationHandle
                    || (_maximumNeighborRegions > 0 && RegionGridDistance(departed.RegionHandle, destinationHandle) == 1))
                {
                    ReturnToDepartedRegion(departed, login, asNeighbor: departed.RegionHandle != destinationHandle);
                }
            }
        }

        /// <summary>
        /// Neighbours are wanted again after a time without. What was left by a teleport meanwhile is taken back as on a
        /// return: its simulator still counts the agent as present and tells a new circuit nothing about cached objects.
        /// </summary>
        private void ReopenNeighbors()
        {
            if (_login is not { } login || _maximumNeighborRegions <= 0)
            {
                return;
            }

            foreach (var departed in _departedRegions.ToArray())
            {
                if (RegionGridDistance(departed.RegionHandle, login.RegionHandle) == 1)
                {
                    ReturnToDepartedRegion(departed, login, asNeighbor: true, isOnArrival: false);
                }
            }

            RestoreKnownNeighbors();
        }

        private void ReturnToDepartedRegion(DepartedRegion departed, LoginData login, bool asNeighbor, bool isOnArrival = true)
        {
            var regionHandle = departed.RegionHandle;
            if (asNeighbor == true && departed.Link is { } link && _neighbors.Count < _maximumNeighborRegions
                && _neighbors.TryAdd(regionHandle, link) == true)
            {
                // The same circuit goes back into use. The agent's circuit or a new link replaces the other kinds.
                departed.Link = null;
                RetireCircuitTraffic(-departed.Traffic.PacketsIn, -departed.Traffic.PacketsOut, -departed.Traffic.BytesIn, -departed.Traffic.BytesOut);
                _events.TryWrite(new NeighborRegionReadyEvent(regionHandle, link.RegionName, link.RegionFlags) { WaterHeight = link.WaterHeight });
            }

            if (departed.Objects.Length > 0)
            {
                Objects.RestoreRegionObjects(regionHandle, departed.Objects);
                foreach (var update in departed.Updates)
                {
                    HandleNeighborPayload(update, regionHandle, login);
                }

                // The replayed messages carry the old circuit's packet numbers.
                if (isOnArrival)
                {
                    Objects.ResetCircuitScopedState();
                }
                else
                {
                    // The circuit of the agent's region goes on, with what is asked and selected there
                    Objects.ForgetPacketNumbers(regionHandle);
                }
            }

            CloseDeparted(departed, "Returned", departed.Objects.Length);
        }

        /// <summary>Takes a datagram that did not come from the current region's transport.</summary>
        private void HandleDepartedDatagram(byte[] datagram, IDatagramTransport transport, LoginData login)
        {
            if (_departedRegions.Find(region => ReferenceEquals(region.Transport, transport)) is not { Circuit: { } circuit } departed)
            {
                return;
            }

            if (circuit.Receive(datagram, out var packet, out _) == true)
            {
                ObserveDeparted(departed, packet, login);
            }

            // The goodbye itself has to be acknowledged before the socket closes.
            circuit.FlushAcks();
            DrainDeparted(departed);
            if (departed.Goodbye is { } goodbye)
            {
                CloseDeparted(departed, goodbye, 0);
            }
        }

        private void ObserveDeparted(DepartedRegion departed, Packet packet, LoginData login)
        {
            if (ClientTraceSwitches.Packets)
            {
                Console.Error.WriteLine($"[departed {departed.RegionHandle:x}] {packet.Message} after {(Now - departed.Since).TotalSeconds:0.0} s");
            }

            switch (packet.Message)
            {
                case MessageId.DisableSimulator or MessageId.CloseCircuit when packet.Body.Length == 0:
                    departed.Goodbye = packet.Message.ToString();
                    break;
                case MessageId.ObjectUpdate or MessageId.ObjectUpdateCompressed or MessageId.KillObject when departed.Objects.Length > 0:
                    departed.Updates.Add(packet);
                    break;
                case MessageId.ImprovedTerseObjectUpdate when departed.Objects.Length > 0 && departed.Updates.Count < DepartedUpdateLimit:
                    departed.Updates.Add(packet);
                    break;
                case MessageId.ObjectUpdateCached when departed.Objects.Length > 0
                    && SimMessages.TryReadCachedObjects(packet.Body, departed.RegionHandle, out var rows):
                    RequestDepartedChanges(departed, rows, login);
                    break;
            }
        }

        /// <summary>Asks for the objects that changed or appeared since the agent left, while the circuit still answers.</summary>
        private void RequestDepartedChanges(DepartedRegion departed, SimMessages.SimCachedObject[] rows, LoginData login)
        {
            var known = departed.Known ??= departed.Objects.ToDictionary(static item => item.Snapshot.LocalId, static item => item.Crc);
            var changed = rows
                .Where(row => known.TryGetValue(row.LocalId, out var crc) == false || crc != row.Crc)
                .Select(static row => (row.LocalId, CacheMissType: (byte)0))
                .ToArray();
            foreach (var batch in changed.Chunk(255))
            {
                var body = SimMessages.RequestObjects(login.Agent, login.Session, batch);
                departed.Circuit?.Send(MessageId.RequestMultipleObjects, body, true, false, Now);
                departed.Link?.Send(MessageId.RequestMultipleObjects, body, true);
            }
        }

        private void TickDepartedRegions(TimeSpan now)
        {
            for (var index = _departedRegions.Count - 1; index >= 0; index--)
            {
                var departed = _departedRegions[index];
                if (now - departed.Since >= s_departedRegionLimit)
                {
                    CloseDeparted(departed, "Expired", 0);
                    continue;
                }

                if (departed.Circuit is not { } circuit)
                {
                    // A link keeps its own clock.
                    continue;
                }

                circuit.Tick(now);
                while (circuit.TryGetExpired(out _))
                {
                    // Whatever this circuit still had to say no longer matters.
                }

                if (now >= departed.NextPing)
                {
                    departed.NextPing = now + s_departedPingInterval;
                    circuit.Ping(departed.PingId++, now);
                }

                DrainDeparted(departed);
            }
        }

        private void CloseDeparted(DepartedRegion departed, string code, int restored)
        {
            _departedRegions.Remove(departed);
            RetireTransport(departed.Transport);
            if (code != "Returned")
            {
                _services.ObjectCache?.Release(departed.RegionHandle);
            }

            if (departed.Link is { } link)
            {
                _ = link.DisposeAsync();
            }

            _events.TryWrite(new DepartedRegionClosedEvent(departed.RegionHandle, code, Now - departed.Since, restored));
        }

        private void DrainDeparted(DepartedRegion departed)
        {
            while (departed.Circuit is { } circuit && circuit.TryDequeue(out var datagram))
            {
                _outbox.Writer.TryWrite(new Output(datagram, departed.Transport));
            }
        }

        /// <summary>The end of a neighbour link that is not in use, reported from the link's own thread.</summary>
        private sealed record DepartedLinkClosed(ulong RegionHandle, string Code) : Input;

        /// <summary>A region left behind: the agent's old circuit (transport and circuit) or a neighbour's link.</summary>
        private sealed class DepartedRegion(ulong regionHandle, ObjectController.DepartedObject[] objects, TimeSpan since)
        {
            public ulong RegionHandle { get; } = regionHandle;

            public IDatagramTransport? Transport { get; init; }

            public ReliableCircuit? Circuit { get; init; }

            public NeighborRegionLink? Link { get; set; }

            public (long PacketsIn, long PacketsOut, long BytesIn, long BytesOut) Traffic { get; init; }

            public ObjectController.DepartedObject[] Objects { get; } = objects;

            public TimeSpan Since { get; } = since;

            public List<Packet> Updates { get; } = [];

            public Dictionary<uint, uint>? Known { get; set; }

            public string? Goodbye { get; set; }

            public TimeSpan NextPing { get; set; }

            public byte PingId { get; set; }
        }
    }
}
