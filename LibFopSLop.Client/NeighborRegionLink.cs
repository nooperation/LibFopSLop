using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Udp;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>A neighbouring simulator announced by EnableSimulator; holds its own circuit but no capabilities.</summary>
    public sealed record NeighborRegionAnnouncedEvent(ulong RegionHandle, IPEndPoint Simulator) : ClientEvent;

    /// <summary>The neighbour answered the handshake and is ready to carry the agent when the border is crossed.</summary>
    public sealed record NeighborRegionReadyEvent(ulong RegionHandle, string RegionName, ulong RegionFlags) : ClientEvent
    {
        /// <summary>The region's water height from its handshake; each simulator owns its own water body.</summary>
        public float WaterHeight { get; init; }
    }

    public sealed record NeighborRegionConfirmedEvent(ulong RegionHandle) : ClientEvent;

    public sealed record NeighborRegionClosedEvent(ulong RegionHandle, string Code) : ClientEvent;

    /// <summary>The child region answered its EstablishAgentCommunication seed with capability grants.</summary>
    public sealed record NeighborCapabilitiesReceivedEvent(ulong RegionHandle, IReadOnlyList<string> Names) : ClientEvent;

    public sealed record NeighborCapabilitiesFailedEvent(ulong RegionHandle, string Code, int? HttpStatus = null) : ClientEvent;

    /// <summary>The child region answered its own SimulatorFeatures grant with its document.</summary>
    public sealed record NeighborSimulatorFeaturesReceivedEvent(ulong RegionHandle, SimulatorFeatures Features) : ClientEvent;

    /// <summary>The child region's SimulatorFeatures fetch ended without a document.</summary>
    public sealed record NeighborSimulatorFeaturesUnavailableEvent(ulong RegionHandle, string Code) : ClientEvent;

    /// <summary>The child region answered its own ExtEnvironment grant with its environment document.</summary>
    public sealed record NeighborEnvironmentReceivedEvent(ulong RegionHandle, EnvironmentSettings Settings) : ClientEvent;

    /// <summary>The child region's environment fetch ended without usable settings.</summary>
    public sealed record NeighborEnvironmentUnavailableEvent(ulong RegionHandle, string Code) : ClientEvent;

    /// <summary>
    /// One neighbour simulator circuit. The viewer keeps a full region object per neighbour; this link keeps only
    /// the circuit, handshake and ping replies that a border crossing needs. Capabilities are seeded on promotion.
    /// </summary>
    internal sealed class NeighborRegionLink : IAsyncDisposable
    {
        private const int MaximumOutputQueue = 256;
        private static readonly TimeSpan s_pingInterval = TimeSpan.FromSeconds(5);

        private readonly IDatagramTransport _transport;
        private readonly object _circuitGate = new();
        private readonly object _seedGate = new();
        private readonly ReliableCircuit _circuit = new();
        private readonly Channel<byte[]> _outbox = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(MaximumOutputQueue) { SingleReader = true, SingleWriter = false });
        private readonly CancellationTokenSource _stop;
        private readonly TimeProvider _time;
        private readonly long _started;
        private readonly Guid _agent;
        private readonly Guid _session;
        private readonly Action<ClientEvent> _publish;
        private readonly Action<Packet> _forward;
        private readonly Action<ulong, string> _closed;
        private readonly uint _useCircuit;
        private bool _hasRepliedToHandshake;
        private readonly Func<ulong, Guid, bool>? _hasObjectCache;
        private Task? _receive;
        private Task? _send;
        private Task? _ticker;
        private byte _pingId;
        private TimeSpan _lastPing;
        private int _disposed;
        private Uri? _seed;
        private bool _seedPending;
        private bool _seedEstablished;
        private CancellationTokenSource? _capabilityStop;

        private NeighborRegionLink(IDatagramTransport transport, IPEndPoint endPoint, ulong regionHandle, uint circuitCode,
            Guid agent, Guid session, TimeProvider time, long started, CancellationToken token, Action<ClientEvent> publish,
            Action<Packet> forward, Action<ulong, string> closed, Func<ulong, Guid, bool>? hasObjectCache)
        {
            _transport = transport;
            EndPoint = endPoint;
            RegionHandle = regionHandle;
            _agent = agent;
            _session = session;
            _time = time;
            _started = started;
            _publish = publish;
            _forward = forward;
            _closed = closed;
            _hasObjectCache = hasObjectCache;
            _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            _useCircuit = _circuit.Send(MessageId.UseCircuitCode, SimMessages.UseCircuit(circuitCode, agent, session), true, false, Now, maxRetries: 30);
        }

        public IPEndPoint EndPoint { get; }
        public ulong RegionHandle { get; }
        public string RegionName { get; private set; } = string.Empty;
        public ulong RegionFlags { get; private set; }

        /// <summary>The region's water height from its handshake (LLViewerRegion::getWaterHeight).</summary>
        public float WaterHeight { get; private set; }

        /// <summary>
        /// The parsed RegionHandshake. Terrain detail textures and height bands are per region, so the
        /// renderer uses this region's values for its own patches.
        /// </summary>
        public SimRegionHandshake? RegionHandshake { get; private set; }

        /// <summary>The handshake's SimAccess byte (PG/Mature/Adult) when the region announced it.</summary>
        public byte SimAccess { get; private set; }
        /// <summary>The handshake's sim owner id, used by the estate-manager land gates.</summary>
        public Guid SimOwner { get; private set; }
        /// <summary>True when the handshake reported this agent as an estate manager.</summary>
        public bool IsEstateManager { get; private set; }
        /// <summary>The region is known: by its handshake, or by the one it sent on an earlier circuit (<see cref="ResumeAfter"/>).</summary>
        public bool HandshakeReceived { get; private set; }
        /// <summary>The simulator has sent something on this circuit.</summary>
        public bool IsAnswered { get; private set; }
        /// <summary>True when the handshake reply offered stored objects, so the simulator will not describe those twice.</summary>
        public bool OfferedObjectCache { get; private set; }

        /// <summary>The child region's capability grants once its EstablishAgentCommunication seed is fetched.</summary>
        public RegionCapabilities? Capabilities { get; private set; }

        /// <summary>The child region's SimulatorFeatures document once its own seed fetch completes.</summary>
        public SimulatorFeatures? SimulatorFeatures { get; private set; }

        /// <summary>The child region's ExtEnvironment document once its own grant fetch completes.</summary>
        public EnvironmentSettings? RegionEnvironment { get; private set; }

        /// <summary>
        /// The id of the last batch this child region's event queue delivered. It is carried across region changes
        /// with the seed so a reopened or promoted poll acknowledges where the previous one stopped instead of
        /// starting the simulator's queue over.
        /// </summary>
        public LibFopSLop.Protocol.LlsdXml.Value? EventQueueAck
        {
            get => Volatile.Read(ref _eventQueueAck);
            set => Volatile.Write(ref _eventQueueAck, value);
        }

        private LibFopSLop.Protocol.LlsdXml.Value? _eventQueueAck;

        /// <summary>The seed URL behind the current grants, or null when no seed is established.</summary>
        public Uri? CapabilitySeed
        {
            get
            {
                lock (_seedGate)
                {
                    return _seedEstablished == true ? _seed : null;
                }
            }
        }

        /// <summary>
        /// This circuit's datagram and byte totals for the Statistics window. Read without the circuit lock: each is an
        /// aligned 64-bit counter written by one thread, so a reader sees a recent value, never a torn one.
        /// </summary>
        public (long PacketsIn, long PacketsOut, long BytesIn, long BytesOut) Traffic =>
            (_circuit.TotalPacketsIn, _circuit.PacketsOut, _circuit.BytesIn, _circuit.BytesOut);

        /// <summary>Cancels when this link closes; child-region capability calls are scoped to it.</summary>
        public CancellationToken LifetimeToken => _stop.Token;

        /// <summary>
        /// Applies grants re-fetched from the same seed after a capability URL expired (llviewerregion.cpp
        /// re-requests its seed on 404/410). A seed replaced in the meantime wins and the refresh is dropped.
        /// </summary>
        public void UpdateCapabilities(Uri seed, RegionCapabilities capabilities)
        {
            lock (_seedGate)
            {
                if (Equals(_seed, seed) == false || _seedEstablished == false)
                {
                    return;
                }

                Capabilities = capabilities;
            }
        }

        /// <summary>Stores the child region's features fetched from its own SimulatorFeatures grant.</summary>
        public void SetSimulatorFeatures(SimulatorFeatures features)
        {
            ArgumentNullException.ThrowIfNull(features);
            SimulatorFeatures = features;
        }

        /// <summary>Stores the child region's environment fetched from its own ExtEnvironment grant.</summary>
        public void SetEnvironment(EnvironmentSettings environment)
        {
            ArgumentNullException.ThrowIfNull(environment);
            RegionEnvironment = environment;
        }

        /// <summary>True when this link's endpoint is the one named by an EstablishAgentCommunication.</summary>
        public bool MatchesEndpoint(IPEndPoint endpoint)
        {
            return EndPoint.Equals(endpoint);
        }

        /// <summary>
        /// Claims the region seed for one capability and event-queue cycle. Repeated announcements of the same seed
        /// are ignored while the cycle is pending or established; a failed cycle can be claimed again. The token is
        /// cancelled when the link closes or the region announces a replacement seed.
        /// </summary>
        public bool TryBeginSeed(Uri seed, out CancellationToken token)
        {
            token = default;
            lock (_seedGate)
            {
                if (Volatile.Read(ref _disposed) != 0 || _seedPending == true || (_seedEstablished == true && Equals(_seed, seed) == true))
                {
                    return false;
                }

                _capabilityStop?.Cancel();
                _capabilityStop?.Dispose();
                _capabilityStop = new CancellationTokenSource();
                _seed = seed;
                // A replaced seed invalidates the old grants until CompleteSeed installs the new ones.
                Capabilities = null;
                _seedPending = true;
                token = _capabilityStop.Token;
                return true;
            }
        }

        public bool CompleteSeed(Uri seed, RegionCapabilities capabilities)
        {
            lock (_seedGate)
            {
                if (Equals(_seed, seed) == false)
                {
                    return false;
                }

                _seedPending = false;
                _seedEstablished = true;
                Capabilities = capabilities;
                return true;
            }
        }

        public void FailSeed(Uri seed)
        {
            lock (_seedGate)
            {
                if (Equals(_seed, seed) == false)
                {
                    return;
                }

                _seedPending = false;
                _seed = null;
                Capabilities = null;
            }
        }

        /// <summary>Lets a later EstablishAgentCommunication restart a seed whose event-queue poll ended.</summary>
        public void ResetSeed(Uri seed)
        {
            lock (_seedGate)
            {
                if (Equals(_seed, seed) == false || _seedPending == true)
                {
                    return;
                }

                _seedEstablished = false;
                _seed = null;
                Capabilities = null;
            }
        }

        private TimeSpan Now => _time.GetElapsedTime(_started);

        internal static NeighborRegionLink Start(IDatagramTransport transport, IPEndPoint endPoint, ulong regionHandle,
            uint circuitCode, Guid agent, Guid session, TimeProvider time, long started, CancellationToken token,
            Action<ClientEvent> publish, Action<Packet> forward, Action<ulong, string> closed,
            Func<ulong, Guid, bool>? hasObjectCache = null)
        {
            var link = new NeighborRegionLink(transport, endPoint, regionHandle, circuitCode, agent, session, time, started, token, publish, forward, closed, hasObjectCache);
            link.Drain();
            link._receive = Task.Run(link.ReceiveAsync);
            link._send = Task.Run(link.SendAsync);
            link._ticker = Task.Run(link.TickAsync);
            return link;
        }

        private async Task ReceiveAsync()
        {
            var token = _stop.Token;
            try
            {
                while (token.IsCancellationRequested == false)
                {
                    var datagram = await _transport.ReceiveAsync(token).ConfigureAwait(false);
                    if (datagram.Length == 0)
                    {
                        continue;
                    }

                    Packet packet;
                    lock (_circuitGate)
                    {
                        if (_circuit.Receive(datagram, out packet, out _) == false)
                        {
                            DrainLocked();
                            continue;
                        }
                    }

                    IsAnswered = true;
                    Handle(packet);
                    Drain();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException)
            {
                _closed(RegionHandle, "NeighborTransportFailed");
            }
        }

        private void Handle(Packet packet)
        {
            switch (packet.Message)
            {
                // StartPingCheck is answered by ReliableCircuit itself; the link must not send a second reply.
                case MessageId.RegionHandshake when _hasRepliedToHandshake == false:
                    if (SimMessages.TryReadHandshake(packet.Body, out SimRegionHandshake handshake) == false)
                    {
                        return;
                    }

                    _hasRepliedToHandshake = true;
                    var offersObjectCache = _hasObjectCache?.Invoke(RegionHandle, handshake.CacheId) == true;
                    Enqueue(MessageId.RegionHandshakeReply, SimMessages.HandshakeReply(_agent, _session, offersObjectCache), true, true);
                    Apply(handshake, offersObjectCache);
                    if (ClientTraceSwitches.Packets)
                    {
                        Console.Error.WriteLine($"[neighbor ready] {RegionHandle:x} {RegionName} {EndPoint}");
                    }

                    break;
                case MessageId.ConfirmEnableSimulator:
                    if (SimMessages.TryReadConfirmEnableSimulator(packet.Body, out var agent, out var session) == true
                        && agent == _agent
                        && session == _session)
                    {
                        _publish(new NeighborRegionConfirmedEvent(RegionHandle));
                    }

                    break;
                case MessageId.TeleportFinish or MessageId.CrossedRegion or MessageId.TeleportStart or MessageId.TeleportFailed or MessageId.TeleportCancel:
                    // Region transitions are addressed to the agent, not to this circuit; the session decides.
                    _forward(packet);
                    break;
                case MessageId.DisableSimulator when packet.Body.Length == 0:
                    _closed(RegionHandle, "NeighborDisabledBySimulator");
                    break;
                case MessageId.CloseCircuit when packet.Body.Length == 0:
                    _closed(RegionHandle, "NeighborClosedBySimulator");
                    break;
                default:
                    if (ClientTraceSwitches.Packets)
                    {
                        Console.Error.WriteLine($"[neighbor {RegionHandle:x}] {packet.Message}");
                    }

                    // The viewer keeps a full region object per neighbour. Forward the remaining traffic so the
                    // session can apply child-region object updates and script/IM events with the right region.
                    _forward(packet);
                    break;
            }
        }

        private async Task SendAsync()
        {
            var token = _stop.Token;
            try
            {
                await foreach (var datagram in _outbox.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    try
                    {
                        await _transport.SendAsync(datagram, token).ConfigureAwait(false);
                    }
                    catch (SocketException) when (token.IsCancellationRequested == false)
                    {
                        // Lost like any other packet; without this the link stayed open and never sent again
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException)
            {
                _closed(RegionHandle, "NeighborSendFailed");
            }
        }

        private async Task TickAsync()
        {
            var token = _stop.Token;
            try
            {
                while (token.IsCancellationRequested == false)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(100), _time, token).ConfigureAwait(false);
                    var now = Now;
                    var isUnanswered = false;
                    lock (_circuitGate)
                    {
                        _circuit.Tick(now);

                        // Undelivered packets count against the send window until they are taken; left there, 256 of them ended all sending
                        while (_circuit.TryGetExpired(out var sequence))
                        {
                            isUnanswered |= sequence == _useCircuit;
                        }

                        if (HandshakeReceived == true && now - _lastPing >= s_pingInterval)
                        {
                            _lastPing = now;
                            _circuit.Ping(_pingId++, now);
                        }
                    }

                    if (isUnanswered && HandshakeReceived == false)
                    {
                        // Closed, a later announcement of the region can open it again
                        _closed(RegionHandle, "NeighborCircuitTimeout");
                        return;
                    }

                    Drain();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }

        /// <summary>
        /// The simulator still counts the agent as present from the circuit before this one, and does not send its handshake
        /// again: what it said then holds. Does nothing when it did send one.
        /// </summary>
        public void ResumeAfter(SimRegionHandshake handshake, bool hadOfferedObjectCache)
        {
            if (HandshakeReceived == false)
            {
                Apply(handshake, hadOfferedObjectCache);
            }
        }

        private void Apply(SimRegionHandshake handshake, bool offeredObjectCache)
        {
            RegionName = handshake.SimName;
            RegionFlags = handshake.RegionFlagsExtended ?? handshake.RegionFlags;
            SimAccess = handshake.SimAccess;
            SimOwner = handshake.SimOwner;
            IsEstateManager = handshake.IsEstateManager;
            WaterHeight = handshake.WaterHeight;
            RegionHandshake = handshake;
            OfferedObjectCache = offeredObjectCache;
            HandshakeReceived = true;
            _publish(new NeighborRegionReadyEvent(RegionHandle, RegionName, RegionFlags) { WaterHeight = handshake.WaterHeight });
        }

        /// <summary>Queues one message on this neighbour circuit; used for the viewer's multi-region self-reports.</summary>
        public void Send(MessageId kind, byte[] body, bool reliable)
        {
            Enqueue(kind, body, reliable, false);
        }

        private void Enqueue(MessageId kind, byte[] body, bool reliable, bool zeroCode)
        {
            lock (_circuitGate)
            {
                _circuit.Send(kind, body, reliable, zeroCode, Now);
                DrainLocked();
            }
        }

        private void Drain()
        {
            lock (_circuitGate)
            {
                DrainLocked();
            }
        }

        private void DrainLocked()
        {
            while (_circuit.TryDequeue(out var datagram) == true)
            {
                if (_outbox.Writer.TryWrite(datagram) == false)
                {
                    _ = DisposeAsync();
                    return;
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _stop.Cancel();
            lock (_seedGate)
            {
                _capabilityStop?.Cancel();
                _capabilityStop?.Dispose();
                _capabilityStop = null;
            }

            _outbox.Writer.TryComplete();
            _transport.Dispose();
            foreach (var task in new[] { _receive, _send, _ticker })
            {
                if (task is null)
                {
                    continue;
                }

                try
                {
                    await task.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }

            _stop.Dispose();
        }
    }
}
