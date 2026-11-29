using System.Xml.Linq;

namespace LibFopSLop.Protocol.Http
{
    public sealed partial class GridHttp
    {
        public async Task<CapabilityResponse> SendCapabilityAsync(
            RegionCapabilities grants,
            string name,
            HttpMethod method,
            CancellationToken ct,
            ReadOnlyMemory<byte>? body = null,
            string? contentType = null,
            string? resource = null,
            bool allowRedirect = false)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ArgumentNullException.ThrowIfNull(method);
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ct.ThrowIfCancellationRequested();
            var endpoint = grants.Find(name) ?? throw new GridException(GridErrorCode.CapabilityNotGranted);
            if (!string.IsNullOrEmpty(resource))
            {
                // A child resource or query must never replace the granted origin.
                if (resource.StartsWith('/')
                    || resource.Contains('\\')
                    || resource.Contains('#')
                    || Uri.TryCreate(resource, UriKind.Absolute, out _)
                    || !Uri.TryCreate(resource, UriKind.Relative, out var relative))
                {
                    throw new ArgumentException("Use a relative capability resource or query.", nameof(resource));
                }

                var root = new UriBuilder(endpoint);
                if (!resource.StartsWith('?'))
                {
                    root.Path = root.Path.TrimEnd('/') + "/";
                }

                var target = new Uri(root.Uri, relative);
                if (!IsHttpsCapability(target)
                    || target.Authority != endpoint.Authority
                    || (!resource.StartsWith('?') && !target.AbsolutePath.StartsWith(root.Uri.AbsolutePath, StringComparison.Ordinal)))
                {
                    throw new ArgumentException("The resource must stay within the granted capability.", nameof(resource));
                }

                var targetQuery = target.Query;
                if (endpoint.Query.Length > 0)
                {
                    targetQuery = targetQuery.Length == 0 ? endpoint.Query : $"{endpoint.Query}&{targetQuery[1..]}";
                }

                endpoint = new UriBuilder(target) { Query = targetQuery }.Uri;
            }

            using var request = new HttpRequestMessage(method, endpoint);
            if (body is { } content)
            {
                request.Content = new ReadOnlyMemoryContent(content);
                if (contentType is not null)
                {
                    request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
                }
            }

            var response = await SendAsync(request, null, ct, headersOnly: false, allowRedirect).ConfigureAwait(false);
            return new CapabilityResponse(response.Status, response.MediaType, response.Body)
            {
                Location = response.Location,
            };
        }

        /// <summary>Uploads a binary body to a simulator-provided uploader URL.</summary>
        public async Task<CapabilityResponse> PostBinaryAsync(Uri endpoint, ReadOnlyMemory<byte> body, string contentType, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
            ct.ThrowIfCancellationRequested();
            if (IsHttpsCapability(endpoint) == false)
            {
                throw new ArgumentException("The uploader must be an absolute HTTPS URL without credentials or a fragment.", nameof(endpoint));
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new ReadOnlyMemoryContent(body),
            };
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
            var response = await SendAsync(request, null, ct).ConfigureAwait(false);
            return new CapabilityResponse(response.Status, response.MediaType, response.Body)
            {
                Location = response.Location,
            };
        }

        /// <summary>Reads the region SimulatorFeatures document. Missing grants or malformed documents fail explicitly.</summary>
        public async Task<SimulatorFeatures> GetSimulatorFeaturesAsync(RegionCapabilities grants, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ct.ThrowIfCancellationRequested();
            var endpoint = grants.Find("SimulatorFeatures") ?? throw new GridException(GridErrorCode.CapabilityNotGranted);
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            var (document, status) = await SendXmlAsync(request, LlsdXml.MediaType, GridErrorCode.InvalidCapabilityResponse, ct).ConfigureAwait(false);
            if (document is null)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, httpStatus: status);
            }

            return SimulatorFeatures.Read(ReadCapability(document, status));
        }

        /// <summary>POSTs an LLSD body to a capability and rejects non-2xx statuses with the capability error code.</summary>
        public async Task<LlsdXml.Value?> SendCapabilityLlsdAsync(RegionCapabilities grants, string name, LlsdXml.Value body, GridErrorCode failureCode, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(body);
            var response = await SendCapabilityAsync(grants, name, HttpMethod.Post, ct,
                System.Text.Encoding.UTF8.GetBytes(LlsdXml.Write(body)), LlsdXml.MediaType).ConfigureAwait(false);
            if (response.Status is < 200 or > 299)
            {
                throw new GridException(failureCode, response.Status);
            }

            if (response.Body.Length == 0)
            {
                return null;
            }

            try
            {
                return response.ReadLlsdXml();
            }
            catch (System.Xml.XmlException)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }
        }

        /// <summary>Reads the environment document from the ExtEnvironment capability, optionally for one parcel.</summary>
        public async Task<LlsdXml.Value> GetEnvironmentAsync(RegionCapabilities grants, int? parcelId, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ct.ThrowIfCancellationRequested();
            var resource = parcelId is { } id ? $"?parcelid={id}" : null;
            if (parcelId is { } requested && requested < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelId));
            }

            var response = await SendCapabilityAsync(grants, "ExtEnvironment", HttpMethod.Get, ct, null, null, resource).ConfigureAwait(false);
            if (response.Status != (int)System.Net.HttpStatusCode.OK)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, (int)response.Status);
            }

            LlsdXml.Value document;
            try
            {
                document = response.ReadLlsdXml();
            }
            catch (System.Xml.XmlException)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, (int)response.Status);
            }

            return document is LlsdXml.Map map && map.Entries.GetValueOrDefault("environment") is { } environment
                ? environment
                : throw new GridException(GridErrorCode.InvalidCapabilityResponse, (int)response.Status);
        }

        public async Task<EventQueueBatch> PollEventQueueAsync(RegionCapabilities grants, LlsdXml.Value ack, CancellationToken ct)
        {
            var endpoint = grants.Find("EventQueueGet") ?? throw new GridException(GridErrorCode.CapabilityNotGranted);
            var body = WriteMap("ack", ack, "done", new LlsdXml.Scalar<bool>(false));
            var (document, status) = await PostXmlAsync(endpoint, LlsdXml.MediaType, body, GridErrorCode.InvalidCapabilityResponse, ct).ConfigureAwait(false);
            if (ReadCapability(document, status) is not LlsdXml.Map map
                || Field(map, "id") is not { } id
                || id is not (LlsdXml.Undefined or LlsdXml.Scalar<int> or LlsdXml.Scalar<string>)
                || Field(map, "events") is not LlsdXml.Array events)
            {
                throw InvalidCapability(status);
            }

            var entries = new List<SimulatorQueueMessage>();
            var malformed = 0;
            foreach (var item in events.Items)
            {
                if (item is LlsdXml.Map entry && Text(entry, "message") is { Length: > 0 } message && Field(entry, "body") is { } data)
                {
                    entries.Add(new SimulatorQueueMessage(message, data));
                }
                else
                {
                    malformed++;
                }
            }

            return new EventQueueBatch(id, entries.AsReadOnly(), malformed);
        }

        private static string WriteMap(string key, LlsdXml.Value value, string? otherKey = null, LlsdXml.Value? other = null)
        {
            var fields = new Dictionary<string, LlsdXml.Value> { [key] = value };
            if (otherKey is not null && other is not null)
            {
                fields.Add(otherKey, other);
            }

            return LlsdXml.Write(new LlsdXml.Map(fields));
        }

        private static string? Text(LlsdXml.Map map, string key)
        {
            return (Field(map, key) as LlsdXml.Scalar<string>)?.Data;
        }

        private static LlsdXml.Value? Field(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key);
        }

        private static LlsdXml.Value ReadCapability(XDocument document, int status)
        {
            try
            {
                return LlsdXml.Read(document);
            }
            catch (LlsdXml.ParseException)
            {
                throw InvalidCapability(status);
            }
        }

        private static GridException InvalidCapability(int status)
        {
            return new(GridErrorCode.InvalidCapabilityResponse, httpStatus: status);
        }
    }

    public sealed class CapabilityResponse
    {
        private readonly byte[] _body;

        internal CapabilityResponse(int status, string? mediaType, byte[] body)
        {
            Status = status;
            MediaType = mediaType;
            _body = body;
        }

        public int Status { get; }
        public string? MediaType { get; }
        public ReadOnlyMemory<byte> Body => _body;

        /// <summary>The response Location header, which ServerReleaseNotes uses for its redirect target.</summary>
        public Uri? Location { get; init; }

        public LlsdXml.Value ReadLlsdXml()
        {
            return GridHttp.ReadCapabilityBody(_body, Status);
        }

        /// <summary>Reads the body as UTF-8 text, for capabilities that serve pages or plain text.</summary>
        public string ReadText()
        {
            return _body.Length == 0 ? string.Empty : System.Text.Encoding.UTF8.GetString(_body);
        }
    }

    public sealed record SimulatorQueueMessage(string Name, LlsdXml.Value Body)
    {
        public override string ToString()
        {
            return nameof(SimulatorQueueMessage);
        }
    }

    public sealed record EventQueueBatch(LlsdXml.Value Id, IReadOnlyList<SimulatorQueueMessage> Messages, int MalformedCount);
}
