using System.Net;
using System.Text;
using System.Threading.Channels;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Udp;

namespace LibFopSLop.Client
{
    public sealed class SecondLifeClient : IAsyncDisposable
    {
        internal const int MaxChatBytes = 1023;

        private readonly Lock _gate = new();
        private readonly Channel<ClientEvent> _events = Channel.CreateBounded<ClientEvent>(
            new BoundedChannelOptions(512)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
            });

        private readonly SessionServices _services;
        private readonly GridHttp? _http;
        private readonly bool _receiveNearbyChat;
        private ClientSession? _session;
        private Task? _disposal;

        public SecondLifeClient(bool receiveNearbyChat = true)
        {
            _http = new GridHttp();
            _services = new SessionServices(_http.LoginAsync, _http.GrantSeedAsync, endpoint => new SocketTransport(endpoint), TimeProvider.System);
            _receiveNearbyChat = receiveNearbyChat;
        }

        internal SecondLifeClient(SessionServices services)
        {
            _services = services;
            _receiveNearbyChat = true;
        }

        /// <summary>Completes only after the simulator confirms initial region entry.</summary>
        public Task ConnectAsync(string username, string password, string start = "last", CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(password);
            cancellationToken.ThrowIfCancellationRequested();
            return ConnectAsync(username, LoginCredential.FromPassword(password), start, cancellationToken);
        }

        /// <summary>Connects using a precomputed credential and completes after initial region entry.</summary>
        public Task ConnectAsync(string username, LoginCredential credential, string start = "last", CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(username);
            ArgumentNullException.ThrowIfNull(credential);
            ArgumentException.ThrowIfNullOrWhiteSpace(start);
            cancellationToken.ThrowIfCancellationRequested();

            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposal is not null, this);
                if (_session is not null && !_session.Finished.IsCompleted)
                {
                    throw new InvalidOperationException("A session is already active or closing.");
                }

                _session = new ClientSession(_services, _events.Writer, _receiveNearbyChat, username, credential, start, cancellationToken);
                return _session.Connected;
            }
        }

        /// <summary>Queues reliable channel-zero speech locally; it does not confirm reception or display.</summary>
        public Task SendNearbyChatAsync(string text, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(text);
            if (text.Contains('\0') || Encoding.UTF8.GetByteCount(text) > MaxChatBytes)
            {
                throw new ArgumentException("Chat must contain no NUL and fit in 1023 UTF-8 bytes.", nameof(text));
            }

            cancellationToken.ThrowIfCancellationRequested();

            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposal is not null, this);
                if (_session is null || _session.Finished.IsCompleted)
                {
                    throw new InvalidOperationException("No active session.");
                }

                return _session.SendChatAsync(text, cancellationToken);
            }
        }

        /// <summary>Initiates logout. Cancellation stops waiting, not the bounded cleanup.</summary>
        public Task<LogoutOutcome> DisconnectAsync(CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (_session is null)
                {
                    return Task.FromResult(LogoutOutcome.NotConnected);
                }

                _session.RequestDisconnect();
                return _session.Finished.WaitAsync(cancellationToken);
            }
        }

        /// <summary>A single-consumer stream. The oldest buffered events may be dropped if the consumer falls behind.</summary>
        public IAsyncEnumerable<ClientEvent> ReadEventsAsync(CancellationToken cancellationToken = default)
        {
            return _events.Reader.ReadAllAsync(cancellationToken);
        }

        public ValueTask DisposeAsync()
        {
            lock (_gate)
            {
                _disposal ??= DisposeCoreAsync(_session);
                return new ValueTask(_disposal);
            }
        }

        private async Task DisposeCoreAsync(ClientSession? session)
        {
            if (session is not null)
            {
                session.RequestDisconnect();
                await session.Finished.ConfigureAwait(false);
            }

            _http?.Dispose();
            _events.Writer.TryComplete();
        }
    }

    internal sealed record SessionServices(
        Func<string, LoginCredential, string, CancellationToken, Task<LoginData>> Login,
        Func<LoginData, CancellationToken, Task> GrantSeed,
        Func<IPEndPoint, IDatagramTransport> OpenTransport,
        TimeProvider Time);
}
