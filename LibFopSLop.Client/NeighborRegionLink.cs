using System.Net;
using System.Threading.Channels;
using LibFopSLop.Protocol.Udp;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>A neighbouring simulator announced by EnableSimulator; holds its own circuit but no capabilities.</summary>
    public sealed record NeighborRegionAnnouncedEvent(ulong RegionHandle, IPEndPoint Simulator) : ClientEvent;

    /// <summary>The neighbour answered the handshake and is ready to carry the agent when the border is crossed.</summary>
    public sealed record NeighborRegionReadyEvent(ulong RegionHandle, string RegionName, ulong RegionFlags) : ClientEvent;

    public sealed record NeighborRegionConfirmedEvent(ulong RegionHandle) : ClientEvent;

    public sealed record NeighborRegionClosedEvent(ulong RegionHandle, string Code) : ClientEvent;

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
        private Task? _receive;
        private Task? _send;
        private Task? _ticker;
        private byte _pingId;
        private TimeSpan _lastPing;
        private int _disposed;

        private NeighborRegionLink(IDatagramTransport transport, IPEndPoint endPoint, ulong regionHandle, uint circuitCode,
            Guid agent, Guid session, TimeProvider time, long started, CancellationToken token, Action<ClientEvent> publish,
            Action<Packet> forward, Action<ulong, string> closed)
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
            _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            _useCircuit = _circuit.Send(MessageId.UseCircuitCode, SimMessages.UseCircuit(circuitCode, agent, session), true, false, Now);
        }

        public IPEndPoint EndPoint { get; }
        public ulong RegionHandle { get; }
        public string RegionName { get; private set; } = string.Empty;
        public ulong RegionFlags { get; private set; }

        /// <summary>The handshake's SimAccess byte (PG/Mature/Adult) when the region announced it.</summary>
        public byte SimAccess { get; private set; }
        /// <summary>The handshake's sim owner id, used by the estate-manager land gates.</summary>
        public Guid SimOwner { get; private set; }
        /// <summary>True when the handshake reported this agent as an estate manager.</summary>
        public bool IsEstateManager { get; private set; }
        public bool HandshakeReceived { get; private set; }

        private TimeSpan Now => _time.GetElapsedTime(_started);

        internal static NeighborRegionLink Start(IDatagramTransport transport, IPEndPoint endPoint, ulong regionHandle,
            uint circuitCode, Guid agent, Guid session, TimeProvider time, long started, CancellationToken token,
            Action<ClientEvent> publish, Action<Packet> forward, Action<ulong, string> closed)
        {
            var link = new NeighborRegionLink(transport, endPoint, regionHandle, circuitCode, agent, session, time, started, token, publish, forward, closed);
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
                case MessageId.RegionHandshake when HandshakeReceived == false:
                    if (SimMessages.TryReadHandshake(packet.Body, out SimRegionHandshake handshake) == false)
                    {
                        return;
                    }

                    HandshakeReceived = true;
                    RegionName = handshake.SimName;
                    RegionFlags = handshake.RegionFlagsExtended ?? handshake.RegionFlags;
                    SimAccess = handshake.SimAccess;
                    SimOwner = handshake.SimOwner;
                    IsEstateManager = handshake.IsEstateManager;
                    Enqueue(MessageId.RegionHandshakeReply, SimMessages.HandshakeReply(_agent, _session), true, true);
                    _publish(new NeighborRegionReadyEvent(RegionHandle, RegionName, RegionFlags));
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
                    if (Environment.GetEnvironmentVariable("LIBFOPSLOP_TRACE_PACKETS") == "1")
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
                    await _transport.SendAsync(datagram, token).ConfigureAwait(false);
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
                    lock (_circuitGate)
                    {
                        _circuit.Tick(now);
                        if (HandshakeReceived == true && now - _lastPing >= s_pingInterval)
                        {
                            _lastPing = now;
                            _circuit.Ping(_pingId++, now);
                        }
                    }

                    Drain();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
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
