using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

namespace LibFopSLop.Protocol.Udp
{
    /// <summary>
    /// One unconnected UDP socket for the whole agent, so any simulator (source, neighbour, teleport destination)
    /// can send to the same source port. Datagrams are demultiplexed into per-endpoint transports by source address.
    /// </summary>
    public sealed class DatagramHub : IDisposable
    {
        private const int ReceiveBufferSize = 65_535;

        private readonly Lock _socketGate = new();
        private volatile Socket _socket;
        private readonly ConcurrentDictionary<IPEndPoint, Channel<byte[]>> _routes = new();
        private readonly CancellationTokenSource _stop = new();
        private Task _receive;
        private int _disposed;
        private volatile SocksRelay? _relay;

        /// <summary>The ports tried when the wanted one is taken (PORT_DISCOVERY_RANGE_MIN and _MAX, llmessage/net.h:71).</summary>
        private const int FirstSparePort = 13_000;
        private const int LastSparePort = 13_050;

        /// <param name="port">The local port to use, for a firewall that lets only that one through; 0 for any.</param>
        public DatagramHub(int port = 0)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(port);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(port, IPEndPoint.MaxPort);
            _port = port;
            var socket = OpenSocket(port);
            _socket = socket;
            _receive = Task.Run(() => ReceiveLoopAsync(socket));
        }

        private readonly int _port;

        /// <summary>
        /// Goes on with a new socket. The simulators then hear from another address and do not know it until each circuit is
        /// announced again with UseCircuitCode.
        /// </summary>
        public void Reopen()
        {
            lock (_socketGate)
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                var before = _socket;
                // The port is still taken by the socket before, unless the user wants this very one
                if (_port != 0)
                {
                    before.Dispose();
                }

                var socket = OpenSocket(_port);
                _socket = socket;
                before.Dispose();
                _receive = Task.Run(() => ReceiveLoopAsync(socket));
            }
        }

        private static Socket OpenSocket(int port)
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            try
            {
                SocketTransport.ApplyViewerBufferSizes(socket);
                Bind(socket, port);
                return socket;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        /// <summary>start_net (llmessage/net.cpp:210): the wanted port, then the spare ones, then whichever is free.</summary>
        private static void Bind(Socket socket, int port)
        {
            var spares = port == 0 ? [] : Enumerable.Range(FirstSparePort, LastSparePort - FirstSparePort + 1).Where(spare => spare != port).Prepend(port);
            foreach (var candidate in spares)
            {
                try
                {
                    socket.Bind(new IPEndPoint(IPAddress.Any, candidate));
                    return;
                }
                catch (SocketException error) when (error.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
                {
                    // In use, or set aside by Windows.
                }
            }

            socket.Bind(new IPEndPoint(IPAddress.Any, 0));
        }

        /// <summary>Datagrams from endpoints with no open route, such as a teleport destination announcing itself.</summary>
        public Action<byte[], IPEndPoint>? Unrouted { get; set; }

        /// <summary>Local UDP endpoint every simulator should reply to.</summary>
        public IPEndPoint LocalEndPoint => (IPEndPoint)_socket.LocalEndPoint!;

        /// <summary>The address of this computer that packets to <paramref name="endpoint"/> leave from; null without a way there. Sends nothing.</summary>
        public IPAddress? FindLocalAddress(IPEndPoint endpoint)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            try
            {
                using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                probe.Connect(_relay?.EndPoint ?? endpoint);
                return (probe.LocalEndPoint as IPEndPoint)?.Address;
            }
            catch (SocketException)
            {
                return null;
            }
        }

        /// <summary>Sends and receives through a proxy from now on, or with null directly. The hub closes the one before.</summary>
        public void UseRelay(SocksRelay? relay)
        {
            var before = _relay;
            _relay = relay;
            before?.Dispose();
        }

        public IDatagramTransport Open(IPEndPoint endpoint)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (endpoint.AddressFamily != AddressFamily.InterNetwork)
            {
                return new SocketTransport(endpoint);
            }

            var channel = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
            _routes[endpoint] = channel;
            return new HubTransport(this, endpoint, channel);
        }

        private async Task ReceiveLoopAsync(Socket socket)
        {
            var buffer = new byte[ReceiveBufferSize];
            // The SocketAddress overload fills this one address in place; the EndPoint overload allocates a new
            // IPEndPoint (and its IPAddress) for every datagram. Known senders resolve to one cached endpoint each.
            var addressSize = SocketAddress.GetMaximumAddressSize(AddressFamily.InterNetwork);
            var address = new SocketAddress(AddressFamily.InterNetwork, addressSize);
            var endpoints = new SocketAddressEndPointCache();
            while (_stop.IsCancellationRequested == false)
            {
                try
                {
                    address.Size = addressSize;
                    var received = await socket.ReceiveFromAsync(buffer.AsMemory(), SocketFlags.None, address, _stop.Token).ConfigureAwait(false);
                    if (received == 0 || address.Family != AddressFamily.InterNetwork || NetworkOutage.IsActive || NetworkOutage.LosesThis())
                    {
                        continue;
                    }

                    var source = endpoints.Resolve(address);
                    var start = 0;
                    if (_relay is { } relay)
                    {
                        // Whatever does not come from the proxy is not meant for this session
                        if (source.Address.Equals(relay.EndPoint.Address) == false || SocksRelay.TryReadHeader(buffer.AsSpan(0, received), out source) == false)
                        {
                            continue;
                        }

                        start = SocksRelay.HeaderLength;
                    }

                    // Exact-length copy: consumers own the returned byte[] with no release path (it is queued in the
                    // session inbox and decoded by array length), so the receive buffer cannot be handed out or pooled.
                    var datagram = buffer.AsSpan(start, received - start).ToArray();
                    if (_routes.TryGetValue(source, out var channel) == true)
                    {
                        channel.Writer.TryWrite(datagram);
                    }
                    else
                    {
                        Unrouted?.Invoke(datagram, source);
                    }
                }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested)
                {
                    return;
                }
                catch (SocketException)
                {
                    if (_stop.IsCancellationRequested || ReferenceEquals(socket, _socket) == false)
                    {
                        return;
                    }
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
            }
        }

        private async ValueTask SendAsync(byte[] datagram, IPEndPoint endpoint, CancellationToken ct)
        {
            NetworkOutage.ThrowIfActive();
            if (NetworkOutage.LosesThis())
            {
                return;
            }

            if (_relay is { } relay)
            {
                datagram = SocksRelay.Wrap(datagram, endpoint);
                endpoint = relay.EndPoint;
            }

            int sent;
            try
            {
                sent = await _socket.SendToAsync(datagram.AsMemory(), SocketFlags.None, endpoint, ct).ConfigureAwait(false);
            }
            catch (ObjectDisposedException) when (Volatile.Read(ref _disposed) == 0)
            {
                // Reopened meanwhile; lost like any other packet
                return;
            }

            if (sent != datagram.Length)
            {
                throw new IOException("The UDP socket did not send the whole datagram.");
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _stop.Cancel();
            _socket.Dispose();
            _relay?.Dispose();
            foreach (var channel in _routes.Values)
            {
                channel.Writer.TryComplete();
            }

            try
            {
                _receive.Wait(TimeSpan.FromSeconds(2));
            }
            catch (AggregateException)
            {
            }

            _stop.Dispose();
        }

        private sealed class HubTransport(DatagramHub hub, IPEndPoint endpoint, Channel<byte[]> channel) : IDatagramTransport
        {
            private int _disposed;

            public ValueTask SendAsync(byte[] datagram, CancellationToken ct)
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                return hub.SendAsync(datagram, endpoint, ct);
            }

            public async ValueTask<byte[]> ReceiveAsync(CancellationToken ct)
            {
                try
                {
                    return await channel.Reader.ReadAsync(ct).ConfigureAwait(false);
                }
                catch (ChannelClosedException)
                {
                    throw new OperationCanceledException("The transport has closed.", ct);
                }
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                {
                    return;
                }

                channel.Writer.TryComplete();
                hub._routes.TryRemove(new KeyValuePair<IPEndPoint, Channel<byte[]>>(endpoint, channel));
            }
        }
    }
}
