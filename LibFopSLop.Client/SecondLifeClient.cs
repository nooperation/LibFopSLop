using System.Net;
using System.Text;
using System.Threading.Channels;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Udp;

namespace LibFopSLop.Client
{
    public sealed partial class SecondLifeClient : IAsyncDisposable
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

        public SecondLifeClient(bool receiveNearbyChat = true) : this(receiveNearbyChat, enableDisplayNames: false)
        {
        }

        public SecondLifeClient(bool receiveNearbyChat, bool enableDisplayNames, bool receiveSimulatorEvents = false,
            IEnumerable<string>? additionalCapabilities = null)
        {
            _http = new GridHttp();
            _services = new SessionServices(_http.LoginAsync, _http.GrantSeedAsync, endpoint => new SocketTransport(endpoint), TimeProvider.System,
                _http, enableDisplayNames, receiveSimulatorEvents, additionalCapabilities?.ToArray());
            _receiveNearbyChat = receiveNearbyChat;
        }

        /// <summary>Lists the initial region's usable grants, without exposing their URLs.</summary>
        public IReadOnlyList<string> GetGrantedCapabilities() => GetConnectedSession().GetGrantedCapabilities();

        /// <summary>Sends one request to a granted capability. The event queue is reserved for the session.</summary>
        public Task<CapabilityResponse> SendCapabilityAsync(string name, HttpMethod method, CancellationToken cancellationToken = default,
            ReadOnlyMemory<byte>? body = null, string? contentType = null, string? resource = null)
        {
            if (name is "EventQueueGet" or "SetDisplayName")
            {
                throw new ArgumentException("This capability is managed by the session.", nameof(name));
            }

            return GetConnectedSession().SendCapabilityAsync(name, method, cancellationToken, body, contentType, resource);
        }

        /// <summary>Waits for a valid event queue batch and looks up the connected account's current name.</summary>
        public Task<DisplayNameSessionInfo> GetOwnDisplayNameAsync(CancellationToken cancellationToken = default)
        {
            return DisplayNameSession().GetOwnDisplayNameAsync(cancellationToken);
        }

        /// <summary>Submits at most one name change per circuit and waits for the simulator's separate reply.</summary>
        public Task<DisplayNameChangeResult> SetDisplayNameAsync(string newName, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(newName);
            if (newName != newName.Trim() || newName.EnumerateRunes().Count() > 31 || newName.Any(char.IsControl))
            {
                throw new ArgumentException("Use 1 to 31 characters without surrounding whitespace or control characters.", nameof(newName));
            }

            return DisplayNameSession().SetDisplayNameAsync(newName, cancellationToken);
        }

        private ClientSession DisplayNameSession()
        {
            if (!_services.EnableDisplayNames)
            {
                throw new InvalidOperationException("Display names are not enabled.");
            }

            return GetConnectedSession();
        }

        private ClientSession GetConnectedSession()
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposal is not null, this);
                if (_services.CapabilitiesHttp is null || _session is null || !_session.Connected.IsCompletedSuccessfully || _session.Finished.IsCompleted)
                {
                    throw new InvalidOperationException("Capabilities require a connected session.");
                }

                return _session;
            }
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
        public Task SendNearbyChatAsync(string text, CancellationToken cancellationToken = default) => SendNearbyChatAsync(text, NearbyChatKind.Normal, cancellationToken);

        public Task SendNearbyChatAsync(string text, NearbyChatKind kind, CancellationToken cancellationToken = default)
        {
            if (kind is not (NearbyChatKind.Normal or NearbyChatKind.Whisper or NearbyChatKind.Shout))
            {
                throw new ArgumentOutOfRangeException(nameof(kind));
            }

            return QueueChat(text, kind, Guid.Empty, false, cancellationToken);
        }

        private Task QueueChat(string text, NearbyChatKind kind, Guid target, bool conference, CancellationToken cancellationToken)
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

                return _session.SendChatAsync(text, kind, target, conference, cancellationToken);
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
        TimeProvider Time,
        GridHttp? CapabilitiesHttp = null,
        bool EnableDisplayNames = false,
        bool ReceiveSimulatorEvents = false,
        IReadOnlyList<string>? AdditionalCapabilities = null);
}
