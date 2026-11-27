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

        private readonly Socket _socket;
        private readonly ConcurrentDictionary<IPEndPoint, Channel<byte[]>> _routes = new();
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _receive;
        private int _disposed;

        public DatagramHub()
        {
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            try
            {
                _socket.Bind(new IPEndPoint(IPAddress.Any, 0));
            }
            catch
            {
                _socket.Dispose();
                throw;
            }

            _receive = Task.Run(ReceiveLoopAsync);
        }

        /// <summary>Datagrams from endpoints with no open route, such as a teleport destination announcing itself.</summary>
        public Action<byte[], IPEndPoint>? Unrouted { get; set; }

        /// <summary>Local UDP endpoint every simulator should reply to.</summary>
        public IPEndPoint LocalEndPoint => (IPEndPoint)_socket.LocalEndPoint!;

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

        private async Task ReceiveLoopAsync()
        {
            var buffer = new byte[ReceiveBufferSize];
            var remote = new IPEndPoint(IPAddress.Any, 0);
            while (_stop.IsCancellationRequested == false)
            {
                try
                {
                    var result = await _socket.ReceiveFromAsync(buffer.AsMemory(), SocketFlags.None, remote, _stop.Token).ConfigureAwait(false);
                    if (result.ReceivedBytes == 0 || result.RemoteEndPoint is not IPEndPoint source)
                    {
                        continue;
                    }

                    var datagram = buffer.AsSpan(0, result.ReceivedBytes).ToArray();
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
                    if (_stop.IsCancellationRequested)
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
            var sent = await _socket.SendToAsync(datagram.AsMemory(), SocketFlags.None, endpoint, ct).ConfigureAwait(false);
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
