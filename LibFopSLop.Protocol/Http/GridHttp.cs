using System.Xml;
using System.Xml.Linq;

namespace LibFopSLop.Protocol.Http
{
    public sealed class GridHttp : IDisposable
    {
        private static readonly Uri s_loginEndpoint = new("https://login.agni.lindenlab.com/cgi-bin/login.cgi");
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
        public Task<LoginData> LoginAsync(string username, string password, string start, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return LoginAsync(username, LoginCredential.FromPassword(password), start, ct);
        }

        /// <summary>Requests a UDP circuit using a precomputed, password-equivalent credential.</summary>
        public async Task<LoginData> LoginAsync(string username, LoginCredential credential, string start, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(credential);
            ct.ThrowIfCancellationRequested();

            var request = GridLoginXml.CreateRequest(username, credential, start);
            var (response, _) = await PostXmlAsync(s_loginEndpoint, "text/xml", request, GridErrorCode.InvalidLoginResponse, ct).ConfigureAwait(false);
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
            var request = LlsdXml.WriteStringArray("ServerReleaseNotes");
            var (response, status) = await PostXmlAsync(login.Seed, LlsdXml.MediaType, request, GridErrorCode.InvalidSeedResponse, ct).ConfigureAwait(false);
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

        private async Task<(XDocument Document, int Status)> PostXmlAsync(Uri endpoint, string mediaType, string body,
            GridErrorCode invalidXmlCode, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, mediaType),
            };
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);
            request.Headers.Accept.ParseAdd(mediaType);
            request.Headers.UserAgent.ParseAdd("LibFopSLop/0.1.0");

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(_client.Timeout);
            int? observedStatus = null;
            try
            {
                using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                observedStatus = status;
                if (status >= 300 && status < 400)
                {
                    throw new GridException(GridErrorCode.RedirectNotSupported, httpStatus: status);
                }
                if (!response.IsSuccessStatusCode)
                {
                    throw new GridException(GridErrorCode.HttpFailure, httpStatus: status);
                }

                await response.Content.LoadIntoBufferAsync(MaxResponseBytes, deadline.Token).ConfigureAwait(false);
                using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
                using var reader = XmlReader.Create(stream, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = MaxResponseBytes,
                });

                return (XDocument.Load(reader, LoadOptions.PreserveWhitespace), status);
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
                throw new GridException(GridErrorCode.TransportFailure, httpStatus: observedStatus, requestError: exception.HttpRequestError);
            }
            catch (HttpIOException exception)
            {
                throw new GridException(GridErrorCode.TransportFailure, httpStatus: observedStatus, requestError: exception.HttpRequestError);
            }
            catch (IOException)
            {
                throw new GridException(GridErrorCode.TransportFailure, httpStatus: observedStatus);
            }
            catch (XmlException)
            {
                throw new GridException(invalidXmlCode, httpStatus: observedStatus);
            }
        }
    }
}
