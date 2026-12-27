using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.EditorLink
{
    /// <summary>
    /// The script editor server of the official viewer (llscripteditorws.cpp): programs on this computer, such as Visual
    /// Studio Code with the Second Life extension of Linden Lab, read and save the scripts of objects through it. It listens
    /// on the loopback addresses only.
    /// </summary>
    internal sealed class EditorLinkServer : IAsyncDisposable
    {
        public const int DefaultPort = 9020;
        private const int MostConnections = 8;
        private static readonly TimeSpan s_requestTime = TimeSpan.FromSeconds(10);

        private readonly IEditorLinkHost _host;
        private readonly TimeSpan _handshakeTime;
        private readonly List<TcpListener> _listeners = [];
        private readonly ConcurrentDictionary<int, EditorLinkConnection> _connections = new();
        private readonly CancellationTokenSource _stop = new();
        private int _lastId;
        private int _open;

        private EditorLinkServer(IEditorLinkHost host, TimeSpan handshakeTime)
        {
            _host = host;
            _handshakeTime = handshakeTime;
        }

        public int Port { get; private set; }

        public IEnumerable<EditorLinkConnection> Connections => _connections.Values.Where(static connection => connection.IsAccepted);

        /// <summary>Starts to listen; throws <see cref="SocketException"/> when another program has the port.</summary>
        public static EditorLinkServer Start(IEditorLinkHost host, int port, TimeSpan? handshakeTime = null)
        {
            var server = new EditorLinkServer(host, handshakeTime ?? TimeSpan.FromSeconds(30));
            var first = Listen(IPAddress.Loopback, port);
            server._listeners.Add(first);
            server.Port = ((IPEndPoint)first.LocalEndpoint).Port;
            try
            {
                // "localhost" is this one for some programs
                server._listeners.Add(Listen(IPAddress.IPv6Loopback, server.Port));
            }
            catch (SocketException)
            {
                // No IPv6 on this computer
            }

            foreach (var listener in server._listeners)
            {
                _ = server.AcceptAsync(listener);
            }

            return server;
        }

        public void NotifyAll(string method, JsonObject parameters)
        {
            string? message = null;
            foreach (var connection in Connections)
            {
                connection.SendText(message ??= EditorLinkConnection.Serialize(method, parameters));
            }
        }

        public void Notify(int connectionId, string method, JsonObject parameters)
        {
            if (_connections.TryGetValue(connectionId, out var connection))
            {
                connection.Notify(method, parameters);
            }
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var listener in _listeners)
            {
                listener.Stop();
            }

            foreach (var connection in _connections.Values)
            {
                connection.Close(0, "Goodbye");
            }

            for (var wait = 0; wait < 20 && _connections.IsEmpty == false; wait++)
            {
                await Task.Delay(50).ConfigureAwait(false);
            }

            await _stop.CancelAsync().ConfigureAwait(false);
        }

        private static TcpListener Listen(IPAddress address, int port)
        {
            var listener = new TcpListener(address, port) { ExclusiveAddressUse = true };
            listener.Start(4);
            return listener;
        }

        private async Task AcceptAsync(TcpListener listener)
        {
            while (_stop.IsCancellationRequested == false)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                if (Interlocked.Increment(ref _open) > MostConnections)
                {
                    Interlocked.Decrement(ref _open);
                    client.Dispose();
                    continue;
                }

                _ = ServeAsync(client);
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            try
            {
                using (client)
                {
                    client.NoDelay = true;
                    var stream = client.GetStream();
                    var (answer, isOpen) = EditorLinkUpgrade.Answer(await ReadRequestAsync(stream).ConfigureAwait(false));
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(answer), _stop.Token).ConfigureAwait(false);
                    if (isOpen == false)
                    {
                        DiagnosticsHub.Record("editor-link", "Connection refused.", new { answer = answer[..answer.IndexOf('\r')] });
                        return;
                    }

                    using var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(30) });
                    var connection = new EditorLinkConnection(Interlocked.Increment(ref _lastId), socket, _host, _handshakeTime, _stop.Token);
                    _connections[connection.Id] = connection;
                    try
                    {
                        await connection.RunAsync().ConfigureAwait(false);
                    }
                    finally
                    {
                        _connections.TryRemove(connection.Id, out _);
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or ObjectDisposedException or WebSocketException)
            {
                DiagnosticsHub.Record("editor-link", "Connection failed.", new { error = exception.Message });
            }
            finally
            {
                Interlocked.Decrement(ref _open);
            }
        }

        private async Task<string> ReadRequestAsync(NetworkStream stream)
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            patience.CancelAfter(s_requestTime);
            var request = new byte[EditorLinkUpgrade.MaximumLength];
            for (var length = 0; length < request.Length;)
            {
                var read = await stream.ReadAsync(request.AsMemory(length), patience.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                length += read;
                // The client waits for the answer before it says more, so the request ends what was read
                if (request.AsSpan(0, length).EndsWith("\r\n\r\n"u8))
                {
                    return Encoding.ASCII.GetString(request, 0, length);
                }
            }

            throw new IOException("The request to connect did not end.");
        }
    }
}
