using System.Net;
using System.Xml;
using System.Xml.Linq;

namespace LibFopSLop.Protocol.Http
{
    public sealed partial class GridHttp : IDisposable
    {
        private static readonly Uri s_loginEndpoint = new("https://login.agni.lindenlab.com/cgi-bin/login.cgi");
        // Large mesh and texture assets legitimately exceed 4 MB; the disk cache accepts up to
        // 64 MB per asset, so the transport buffer must allow the same.
        private const int MaxResponseBytes = 64 * 1024 * 1024;
        /// <summary>Default per-request deadline; AIS requests pass the viewer's 180 s explicitly.</summary>
        private static readonly TimeSpan s_defaultRequestTimeout = TimeSpan.FromSeconds(40);

        // Texture (12) and mesh (16) windows plus capability traffic share the same CDN authority. The cap
        // keeps HTTP/1.1 fallback from opening an unbounded number of sockets; HTTP/2 multiplexes instead.
        private const int MaxConnectionsPerServer = 32;

        private readonly HttpClient _client;

        /// <summary>Local UDP port announced to capabilities that bind uploads to the agent's circuit.</summary>
        public int? UdpListenPort { get; set; }

        /// <summary>Delay used by capability retry loops (the viewer's media retry is 5 s); offline tests replace it.</summary>
        public Func<TimeSpan, CancellationToken, Task> DelayAsync { get; set; } = Task.Delay;

        private readonly RenewableHandler? _connections;

        public GridHttp() : this(new RenewableHandler(CreateConnections))
        {
        }

        private GridHttp(RenewableHandler connections) : this(new WebRetryHandler(new NetworkOutageHandler(connections)))
        {
            _connections = connections;
        }

        /// <summary>Gives up all open connections, as after a change of network. Requests under way fail.</summary>
        public void RenewConnections() => _connections?.Renew();

        private static SocketsHttpHandler CreateConnections() => new()
        {
            AllowAutoRedirect = false,
            Proxy = NetworkProxy.Grid,
            UseCookies = false,
            ActivityHeadersPropagator = null,
            MaxConnectionsPerServer = MaxConnectionsPerServer,
            EnableMultipleHttp2Connections = true,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            SslOptions = { RemoteCertificateValidationCallback = CertificateWatch.Check },
        };

        /// <summary>Creates an instance for offline testing. Disposing it also disposes the handler.</summary>
        public GridHttp(HttpMessageHandler handler)
        {
            ArgumentNullException.ThrowIfNull(handler);

            _client = new HttpClient(handler)
            {
                MaxResponseContentBufferSize = MaxResponseBytes,
                // Per-request deadlines are applied in SendAsync so AIS can use the viewer's 180 s.
                Timeout = Timeout.InfiniteTimeSpan,
                // The CDN and several capabilities offer HTTP/2; ALPN falls back to 1.1 automatically.
                DefaultRequestVersion = HttpVersion.Version20,
                DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
            };
        }

        /// <summary>Requests a UDP circuit from the official Second Life production grid.</summary>
        /// <param name="username">A username or a legacy first and last name separated by a space, dot, or underscore.</param>
        /// <param name="password">The original password, not an already computed verifier.</param>
        /// <param name="start">Last, home, a bare region name, or Region/X/Y[/Z].</param>
        /// <param name="ct">Cancels the login request.</param>
        public Task<LoginData> LoginAsync(string username, string password, string start, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return LoginAsync(username, LoginCredential.FromPassword(password), start, ct);
        }

        /// <summary>Requests a UDP circuit using a precomputed, password-equivalent credential.</summary>
        public Task<LoginData> LoginAsync(string username, LoginCredential credential, string start, CancellationToken ct)
        {
            return LoginAsync(username, credential, start, LoginAnswers.None, ct);
        }

        /// <summary>Requests a UDP circuit with answers to what the grid asked at an earlier attempt.</summary>
        public async Task<LoginData> LoginAsync(string username, LoginCredential credential, string start, LoginAnswers answers, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(credential);
            ArgumentNullException.ThrowIfNull(answers);
            ct.ThrowIfCancellationRequested();

            var request = GridLoginXml.CreateRequest(username, credential, start, answers);
            var (response, _) = await PostXmlAsync(s_loginEndpoint, "text/xml", request, GridErrorCode.InvalidLoginResponse, WebRetry.Never, ct).ConfigureAwait(false);
            var login = GridLoginXml.ReadResponse(response);

            ct.ThrowIfCancellationRequested();
            return login;
        }

        /// <summary>Confirms a successful seed response before the caller starts the UDP circuit.</summary>
        public async Task GrantSeedAsync(LoginData login, CancellationToken ct)
        {
            await ReadSeedAsync(login.Seed, ["ServerReleaseNotes"], ct).ConfigureAwait(false);
        }

        public Task<RegionCapabilities> DiscoverCapabilitiesAsync(LoginData login, IEnumerable<string>? additionalNames, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(login);
            return DiscoverCapabilitiesAsync(login.Seed, additionalNames, ct);
        }

        /// <summary>
        /// Requests capabilities from a specific region seed. A child region's EstablishAgentCommunication carries
        /// its own seed, so the viewer can seed that region without a login document.
        /// </summary>
        public async Task<RegionCapabilities> DiscoverCapabilitiesAsync(Uri seedCapability, IEnumerable<string>? additionalNames, CancellationToken ct)
        {
            var names = RegionCapabilities.ViewerSeedNames.Concat(additionalNames ?? []).Distinct(StringComparer.Ordinal).ToArray();
            var seed = await ReadSeedAsync(seedCapability, names, ct).ConfigureAwait(false);
            var grants = new Dictionary<string, Uri>(StringComparer.Ordinal);
            foreach (var entry in seed.Entries)
            {
                var url = entry.Value switch
                {
                    LlsdXml.Scalar<Uri> uri => uri.Data,
                    LlsdXml.Scalar<string> text when Uri.TryCreate(text.Data, UriKind.Absolute, out var parsed) => parsed,
                    _ => null,
                };
                if (url is not null && (IsHttpsCapability(url) || (entry.Key == "ViewerAsset" && IsAssetUri(url))))
                {
                    grants.Add(entry.Key, url);
                }
            }

            return new RegionCapabilities(grants);
        }

        private async Task<LlsdXml.Map> ReadSeedAsync(Uri seedCapability, string[] capabilities, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(seedCapability);
            ct.ThrowIfCancellationRequested();

            if (!IsHttpsCapability(seedCapability))
            {
                throw new GridException(GridErrorCode.InvalidSeedEndpoint);
            }

            var request = LlsdXml.WriteStringArray(capabilities);
            var (response, status) = await PostXmlAsync(seedCapability, LlsdXml.MediaType, request, GridErrorCode.InvalidSeedResponse, WebRetry.Always, ct).ConfigureAwait(false);
            LlsdXml.Value value;
            try
            {
                value = LlsdXml.Read(response);
            }
            catch (LlsdXml.ParseException error)
            {
                var code = error.Error switch
                {
                    LlsdXml.ParseError.InvalidEnvelope => GridErrorCode.SeedResponseNotLlsd,
                    LlsdXml.ParseError.InvalidKey => GridErrorCode.SeedResponseInvalidKey,
                    LlsdXml.ParseError.MissingValue => GridErrorCode.SeedResponseMissingValue,
                    _ => GridErrorCode.SeedResponseUnexpectedValue,
                };
                throw new GridException(code, httpStatus: status);
            }

            if (value is not LlsdXml.Map map)
            {
                throw new GridException(GridErrorCode.SeedResponseNotMap, httpStatus: status);
            }

            if (map.Entries.Keys.Any(string.IsNullOrWhiteSpace))
            {
                throw new GridException(GridErrorCode.SeedResponseInvalidKey, httpStatus: status);
            }

            if (map.Entries.ContainsKey("error"))
            {
                throw new GridException(GridErrorCode.SeedRejected, httpStatus: status);
            }

            ct.ThrowIfCancellationRequested();
            return map;
        }

        public void Dispose()
        {
            _client.Dispose();
        }

        internal static bool IsHttpsCapability(Uri uri)
        {
            return IsCapabilityUri(uri) && uri.Scheme == Uri.UriSchemeHttps;
        }

        /// <summary>
        /// Well-formed absolute asset URL. Agent appearance services are advertised over HTTP by the
        /// production login service, so asset downloads accept both schemes; login and capabilities stay HTTPS-only.
        /// </summary>
        internal static bool IsAssetUri(Uri uri)
        {
            return IsCapabilityUri(uri);
        }

        private static bool IsCapabilityUri(Uri uri)
        {
            return uri.IsAbsoluteUri
                && uri.IsWellFormedOriginalString()
                && uri.Host.Length > 0
                && uri.UserInfo.Length == 0
                && uri.Fragment.Length == 0
                && uri.Port > 0
                && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
        }

        private async Task<(XDocument Document, int Status)> PostXmlAsync(Uri endpoint, string mediaType, string body, GridErrorCode invalidXmlCode, WebRetry retry, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, mediaType),
            };
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);
            WebRetryHandler.Mark(request, retry);
            var (document, status) = await SendXmlAsync(request, mediaType, invalidXmlCode, ct).ConfigureAwait(false);
            return (document!, status);
        }

        private async Task<(XDocument? Document, int Status)> SendXmlAsync(HttpRequestMessage request, string mediaType, GridErrorCode invalidXmlCode, CancellationToken ct, bool headersOnly = false)
        {
            var (document, status, _) = await SendXmlWithLifetimeAsync(request, mediaType, invalidXmlCode, ct, headersOnly)
                .ConfigureAwait(false);
            return (document, status);
        }

        /// <summary>Reads an XML capability answer together with its Cache-Control max-age, which display names honor.</summary>
        private async Task<(XDocument? Document, int Status, TimeSpan? CacheLifetime)> SendXmlWithLifetimeAsync(
            HttpRequestMessage request, string mediaType, GridErrorCode invalidXmlCode, CancellationToken ct,
            bool headersOnly = false)
        {
            var response = await SendAsync(request, mediaType, ct, headersOnly).ConfigureAwait(false);
            if (headersOnly)
            {
                return (null, response.Status, response.CacheLifetime);
            }

            try
            {
                return (ReadXml(response.Body), response.Status, response.CacheLifetime);
            }
            catch (XmlException)
            {
                throw new GridException(invalidXmlCode, httpStatus: response.Status);
            }
        }

        private static XDocument ReadXml(byte[] body)
        {
            using var stream = new MemoryStream(body, writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxResponseBytes,
            });
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }

        internal static LlsdXml.Value ReadCapabilityBody(byte[] body, int status)
        {
            try
            {
                return ReadCapability(ReadXml(body), status);
            }
            catch (XmlException)
            {
                throw InvalidCapability(status);
            }
        }

        private async Task<(byte[] Body, int Status, string? MediaType, Uri? Location, TimeSpan? CacheLifetime, string? ContentRange)> SendAsync(
            HttpRequestMessage request,
            string? accept,
            CancellationToken ct,
            bool headersOnly = false,
            bool allowRedirect = false,
            bool throwOnHttpFailure = true,
            TimeSpan? timeout = null)
        {
            if (accept is not null)
            {
                request.Headers.Accept.ParseAdd(accept);
            }

            request.Headers.UserAgent.ParseAdd("LibFopSLop/0.1.0");
            if (UdpListenPort is { } listenPort)
            {
                request.Headers.TryAddWithoutValidation("X-SecondLife-UDP-Listen-Port", listenPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(timeout ?? s_defaultRequestTimeout);
            int? observedStatus = null;
            try
            {
                using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                observedStatus = status;
                var cacheLifetime = response.Headers.CacheControl?.MaxAge;
                // Range responses advertise the served window here. Capability proxies sometimes scrub it,
                // so callers must handle a 206 without Content-Range as well.
                var contentRange = response.Content.Headers.TryGetValues("Content-Range", out var contentRangeValues) == true
                    ? contentRangeValues.FirstOrDefault()
                    : null;
                if (status >= 300 && status < 400)
                {
                    if (allowRedirect == true)
                    {
                        // Some capabilities redirect to a page the viewer reads through the Location header.
                        return ([], status, null, response.Headers.Location, null, contentRange);
                    }

                    if (throwOnHttpFailure == false)
                    {
                        // Callers such as RequestTaskInventory treat 304 as a valid unchanged answer.
                        return ([], status, null, response.Headers.Location, null, contentRange);
                    }

                    throw new GridException(GridErrorCode.RedirectNotSupported, httpStatus: status);
                }

                if (!response.IsSuccessStatusCode && throwOnHttpFailure == true)
                {
                    throw new GridException(GridErrorCode.HttpFailure, httpStatus: status);
                }

                var mediaType = response.Content.Headers.ContentType?.MediaType;
                if (headersOnly)
                {
                    return ([], status, mediaType, response.Headers.Location, cacheLifetime, contentRange);
                }

                await response.Content.LoadIntoBufferAsync(MaxResponseBytes, deadline.Token).ConfigureAwait(false);
                var body = await response.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false);
                return (body, status, mediaType, response.Headers.Location, cacheLifetime, contentRange);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(ct);
            }
            catch (OperationCanceledException)
            {
                throw new GridException(GridErrorCode.TransportFailure, httpStatus: observedStatus);
            }
            catch (HttpRequestException exception)
            {
                throw new GridException(GridErrorCode.TransportFailure, httpStatus: observedStatus, requestError: exception.HttpRequestError)
                {
                    CertificateFault = exception.HttpRequestError != HttpRequestError.SecureConnectionError
                        ? CertificateFault.None
                        : exception.Data[nameof(CertificateFault)] as CertificateFault? ?? CertificateWatch.Take(request.RequestUri?.Host),
                };
            }
            catch (HttpIOException exception)
            {
                throw new GridException(GridErrorCode.TransportFailure, httpStatus: observedStatus, requestError: exception.HttpRequestError);
            }
            catch (IOException)
            {
                throw new GridException(GridErrorCode.TransportFailure, httpStatus: observedStatus);
            }
        }
    }
}
