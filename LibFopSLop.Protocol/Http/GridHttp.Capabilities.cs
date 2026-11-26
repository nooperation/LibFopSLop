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
            string? resource = null)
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

            var response = await SendAsync(request, null, ct).ConfigureAwait(false);
            return new CapabilityResponse(response.Status, response.MediaType, response.Body);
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

        public LlsdXml.Value ReadLlsdXml()
        {
            return GridHttp.ReadCapabilityBody(_body, Status);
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
