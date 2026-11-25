using System.Xml;
using System.Xml.Linq;

namespace LibFopSLop.Protocol.Http
{
    public sealed class GridHttp : IDisposable
    {
        private static readonly Uri s_loginEndpoint = new("https://login.agni.lindenlab.com/cgi-bin/login.cgi");
        private const string LlsdMediaType = "application/llsd+xml";
        private const int MaxResponseBytes = 4 * 1024 * 1024;

        private readonly HttpClient _client;

        public GridHttp() : this(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ActivityHeadersPropagator = null,
        })
        {
        }

        /// <summary>Creates an instance for offline testing. Disposing it also disposes the handler.</summary>
        public GridHttp(HttpMessageHandler handler)
        {
            ArgumentNullException.ThrowIfNull(handler);

            _client = new HttpClient(handler)
            {
                MaxResponseContentBufferSize = MaxResponseBytes,
                Timeout = TimeSpan.FromSeconds(40),
            };
        }

        /// <summary>Requests a UDP circuit from the official Second Life production grid.</summary>
        /// <param name="username">A username or a legacy first and last name separated by a space, dot, or underscore.</param>
        /// <param name="password">The original password, not an already computed verifier.</param>
        /// <param name="start">Last, home, a bare region name, or Region/X/Y[/Z].</param>
        /// <param name="ct">Cancels the login request.</param>
        public async Task<LoginData> LoginAsync(string username, string password, string start, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            var request = GridLoginXml.CreateRequest(username, password, start);
            var response = await PostXmlAsync(s_loginEndpoint, "text/xml", request, ct).ConfigureAwait(false);
            var login = GridLoginXml.ReadResponse(response);

            ct.ThrowIfCancellationRequested();
            return login;
        }

        /// <summary>Confirms a successful seed response before the caller starts the UDP circuit.</summary>
        public async Task GrantSeedAsync(LoginData login, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(login);
            ct.ThrowIfCancellationRequested();

            if (!IsHttpsCapability(login.Seed))
            {
                throw new GridException(GridErrorCode.InvalidSeedEndpoint);
            }

            // Request one optional viewer capability to exercise the seed exchange. Nearby chat
            // and initial movement use UDP; no returned capability (including EventQueueGet) is consumed.
            var request = new XElement("llsd", new XElement("array", new XElement("string", "ServerReleaseNotes")));
            var response = await PostXmlAsync(login.Seed, LlsdMediaType, request, ct).ConfigureAwait(false);
            ValidateSeedResponse(response);

            ct.ThrowIfCancellationRequested();
        }

        public void Dispose()
        {
            _client.Dispose();
        }

        internal static bool IsHttpsCapability(Uri uri)
        {
            return IsCapabilityUri(uri) && uri.Scheme == Uri.UriSchemeHttps;
        }

        private static bool IsCapabilityUri(Uri uri)
        {
            return uri.IsAbsoluteUri && uri.IsWellFormedOriginalString() && uri.Host.Length > 0 &&
                uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && uri.Port > 0 &&
                (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
        }

        private static void ValidateSeedResponse(XDocument document)
        {
            if (document.Root is not { } root || root.Name != "llsd" || !GridLoginXml.HasOnlyChildElements(root))
            {
                throw new GridException(GridErrorCode.InvalidSeedResponse);
            }

            var maps = root.Elements().ToArray();
            if (maps.Length != 1 || maps[0].Name != "map" || !GridLoginXml.HasOnlyChildElements(maps[0]))
            {
                throw new GridException(GridErrorCode.InvalidSeedResponse);
            }

            var names = new HashSet<string>(StringComparer.Ordinal);
            using var elements = maps[0].Elements().GetEnumerator();
            while (elements.MoveNext())
            {
                var key = elements.Current;
                if (key.Name != "key" || key.HasElements || string.IsNullOrWhiteSpace(key.Value) || !names.Add(key.Value))
                {
                    throw new GridException(GridErrorCode.InvalidSeedResponse);
                }
                if (key.Value == "error")
                {
                    throw new GridException(GridErrorCode.SeedRejected);
                }
                if (!elements.MoveNext())
                {
                    throw new GridException(GridErrorCode.InvalidSeedResponse);
                }

                var value = elements.Current;
                if ((value.Name != "string" && value.Name != "uri") || value.HasElements ||
                    !Uri.TryCreate(value.Value, UriKind.Absolute, out var uri) || !IsCapabilityUri(uri))
                {
                    throw new GridException(GridErrorCode.InvalidSeedResponse);
                }
            }
        }

        private async Task<XDocument> PostXmlAsync(Uri endpoint, string mediaType, XElement body, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(body.ToString(SaveOptions.DisableFormatting), System.Text.Encoding.UTF8, mediaType),
            };
            request.Headers.Accept.ParseAdd(mediaType);
            request.Headers.UserAgent.ParseAdd("LibFopSLop/0.1.0");

            try
            {
                using var response = await _client.SendAsync(request, ct).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                if (status >= 300 && status < 400)
                {
                    throw new GridException(GridErrorCode.RedirectNotSupported);
                }
                if (!response.IsSuccessStatusCode)
                {
                    throw new GridException(GridErrorCode.HttpFailure);
                }

                using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var reader = XmlReader.Create(stream, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = MaxResponseBytes,
                });

                return XDocument.Load(reader);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(ct);
            }
            catch (OperationCanceledException)
            {
                throw new GridException(GridErrorCode.TransportFailure);
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException)
            {
                throw new GridException(GridErrorCode.TransportFailure);
            }
            catch (XmlException)
            {
                throw new GridException(mediaType == LlsdMediaType
                    ? GridErrorCode.InvalidSeedResponse
                    : GridErrorCode.InvalidLoginResponse);
            }
        }
    }
}
