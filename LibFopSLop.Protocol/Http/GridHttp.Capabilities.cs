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
            bool allowRedirect = false,
            bool throwOnHttpFailure = true,
            TimeSpan? timeout = null,
            IReadOnlyDictionary<string, string>? headers = null)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ArgumentNullException.ThrowIfNull(method);
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ct.ThrowIfCancellationRequested();
            var endpoint = grants.Find(name) ?? throw new GridException(GridErrorCode.CapabilityNotGranted);
            // Production regions advertise the public asset CDN over HTTP. Only bodyless asset reads
            // may use it; authenticated capabilities and mutations remain HTTPS-only.
            var assetRead = name == "ViewerAsset" && method == HttpMethod.Get && body is null;
            if (!IsHttpsCapability(endpoint) && !(assetRead && IsAssetUri(endpoint)))
            {
                throw new GridException(GridErrorCode.CapabilityNotGranted);
            }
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
                if ((!IsHttpsCapability(target) && !(assetRead && IsAssetUri(target)))
                    || target.Scheme != endpoint.Scheme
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
            WebRetryHandler.Mark(request, name);
            if (body is { } content)
            {
                request.Content = new ReadOnlyMemoryContent(content);
                if (contentType is not null)
                {
                    request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
                }
            }

            if (headers is not null)
            {
                foreach (var (header, value) in headers)
                {
                    request.Headers.TryAddWithoutValidation(header, value);
                }
            }

            var response = await SendAsync(request, null, ct, headersOnly: false, allowRedirect, throwOnHttpFailure, timeout).ConfigureAwait(false);
            return new CapabilityResponse(response.Status, response.MediaType, response.Body)
            {
                Location = response.Location,
                ContentRange = response.ContentRange,
            };
        }

        /// <summary>Uploads a binary body to a simulator-provided uploader URL.</summary>
        public async Task<CapabilityResponse> PostBinaryAsync(Uri endpoint, ReadOnlyMemory<byte> body, string contentType, CancellationToken ct, TimeSpan? timeout = null)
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
            var response = await SendAsync(request, null, ct, timeout: timeout).ConfigureAwait(false);
            return new CapabilityResponse(response.Status, response.MediaType, response.Body)
            {
                Location = response.Location,
                ContentRange = response.ContentRange,
            };
        }

        /// <summary>
        /// POSTs a binary body to a simulator-provided uploader and follows HTTPS redirects, as the viewer's
        /// profile-image upload does for both stages (llpanelprofile.cpp:105-238).
        /// </summary>
        public async Task<CapabilityResponse> PostBinaryWithRedirectsAsync(Uri endpoint, ReadOnlyMemory<byte> body, string contentType, int maximumRedirects, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
            ArgumentOutOfRangeException.ThrowIfNegative(maximumRedirects);
            ct.ThrowIfCancellationRequested();
            var current = endpoint;
            for (var redirect = 0; ; redirect++)
            {
                if (IsHttpsCapability(current) == false)
                {
                    throw new ArgumentException("The uploader must be an absolute HTTPS URL without credentials or a fragment.", nameof(endpoint));
                }

                using var request = new HttpRequestMessage(HttpMethod.Post, current)
                {
                    Content = new ReadOnlyMemoryContent(body),
                };
                request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
                var response = await SendAsync(request, null, ct, headersOnly: false, allowRedirect: true, throwOnHttpFailure: false).ConfigureAwait(false);
                if (response.Status is >= 300 and < 400 && response.Location is { } location && redirect < maximumRedirects)
                {
                    current = location;
                    continue;
                }

                return new CapabilityResponse(response.Status, response.MediaType, response.Body)
                {
                    Location = response.Location,
                    ContentRange = response.ContentRange,
                };
            }
        }

        /// <summary>POSTs an LLSD body to a named capability and follows HTTPS redirects like the viewer's HTTP adapter.</summary>
        public async Task<CapabilityResponse> PostCapabilityWithRedirectsAsync(RegionCapabilities grants, string name, ReadOnlyMemory<byte> body,
            string contentType, int maximumRedirects, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
            ArgumentOutOfRangeException.ThrowIfNegative(maximumRedirects);
            ct.ThrowIfCancellationRequested();
            var current = grants.Find(name) ?? throw new GridException(GridErrorCode.CapabilityNotGranted);
            for (var redirect = 0; ; redirect++)
            {
                if (IsHttpsCapability(current) == false)
                {
                    throw new ArgumentException("Capability redirects must target an absolute HTTPS URL without credentials or a fragment.", nameof(name));
                }

                using var request = new HttpRequestMessage(HttpMethod.Post, current)
                {
                    Content = new ReadOnlyMemoryContent(body),
                };
                request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
                var response = await SendAsync(request, null, ct, headersOnly: false, allowRedirect: true, throwOnHttpFailure: false).ConfigureAwait(false);
                if (response.Status is >= 300 and < 400 && response.Location is { } location && redirect < maximumRedirects)
                {
                    current = location;
                    continue;
                }

                return new CapabilityResponse(response.Status, response.MediaType, response.Body)
                {
                    Location = response.Location,
                    ContentRange = response.ContentRange,
                };
            }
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
            var response = await SendCapabilityAsync(grants, name, HttpMethod.Post, ct, System.Text.Encoding.UTF8.GetBytes(LlsdXml.Write(body)), LlsdXml.MediaType).ConfigureAwait(false);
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

        /// <summary>Fields an ExtEnvironment write may set; null fields are omitted like the viewer's UpdateInfo.</summary>
        public sealed record EnvironmentUpdate(double? DayLength, double? DayOffset, IReadOnlyList<double>? TrackAltitudes, LlsdXml.Map? DayCycle, Guid? DayAssetId, string? DayName, int Flags);

        /// <summary>The ExtEnvironment write answer: success, the server message on failure and any new settings.</summary>
        public sealed record EnvironmentWriteResult(bool Success, string? Message, LlsdXml.Value? Environment);

        /// <summary>
        /// Writes region, parcel or track environment settings through ExtEnvironment PUT
        /// (llenvironment.cpp:2025-2140). Region altitude tracks are only sent when no parcel is addressed.
        /// </summary>
        public async Task<EnvironmentWriteResult> UpdateEnvironmentAsync(RegionCapabilities grants, int? parcelId, int? trackNo, EnvironmentUpdate update, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ArgumentNullException.ThrowIfNull(update);
            var fields = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal);
            if (update.DayLength is > 0)
            {
                fields["day_length"] = new LlsdXml.Scalar<double>(update.DayLength.Value);
            }

            if (update.DayOffset is > 0)
            {
                fields["day_offset"] = new LlsdXml.Scalar<double>(update.DayOffset.Value);
            }

            if (parcelId is null && update.TrackAltitudes is { Count: 3 } altitudes)
            {
                fields["track_altitudes"] = new LlsdXml.Array(altitudes
                    .Select(value => (LlsdXml.Value)new LlsdXml.Scalar<double>(value)).ToArray());
            }

            if (update.DayCycle is not null)
            {
                fields["day_cycle"] = update.DayCycle;
            }
            else if (update.DayAssetId is { } dayAsset && dayAsset != Guid.Empty)
            {
                fields["day_asset"] = new LlsdXml.Scalar<Guid>(dayAsset);
                if (string.IsNullOrEmpty(update.DayName) == false)
                {
                    fields["day_name"] = new LlsdXml.Scalar<string>(update.DayName!);
                }
            }

            fields["flags"] = new LlsdXml.Scalar<int>(update.Flags);
            var body = Body(new Dictionary<string, LlsdXml.Value>
            {
                ["environment"] = new LlsdXml.Map(fields),
            });
            var resource = EnvironmentResource(parcelId, trackNo);
            var response = await SendCapabilityAsync(grants, "ExtEnvironment", HttpMethod.Put, ct, body, LlsdXml.MediaType, resource, throwOnHttpFailure: false).ConfigureAwait(false);
            return ReadEnvironmentWrite(response, ct);
        }

        /// <summary>Resets region, parcel or track environment settings through ExtEnvironment DELETE.</summary>
        public async Task<EnvironmentWriteResult> ResetEnvironmentAsync(RegionCapabilities grants, int? parcelId, int? trackNo, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(grants);
            var resource = EnvironmentResource(parcelId, trackNo);
            var response = await SendCapabilityAsync(grants, "ExtEnvironment", HttpMethod.Delete, ct, null, null, resource, throwOnHttpFailure: false).ConfigureAwait(false);
            return ReadEnvironmentWrite(response, ct);
        }

        private static string? EnvironmentResource(int? parcelId, int? trackNo)
        {
            if (parcelId is < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelId));
            }

            if (trackNo is { } track && track < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(trackNo));
            }

            var parts = new List<string>(2);
            if (parcelId is { } parcel)
            {
                parts.Add("parcelid=" + parcel.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            if (trackNo is { } number)
            {
                parts.Add("trackno=" + number.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            return parts.Count == 0 ? null : "?" + string.Join("&", parts);
        }

        private static EnvironmentWriteResult ReadEnvironmentWrite(CapabilityResponse response, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (response.Body.Length == 0)
            {
                return new EnvironmentWriteResult(response.Status is >= 200 and <= 299, null, null);
            }

            LlsdXml.Value document;
            try
            {
                document = response.ReadLlsdXml();
            }
            catch (GridException)
            {
                return new EnvironmentWriteResult(false, null, null);
            }

            var map = document as LlsdXml.Map;
            var success = map?.Entries.GetValueOrDefault("success") switch
            {
                LlsdXml.Scalar<bool> flag => flag.Data,
                LlsdXml.Scalar<int> number => number.Data != 0,
                LlsdXml.Scalar<string> text => string.Equals(text.Data, "true", StringComparison.OrdinalIgnoreCase),
                _ => false,
            };
            var message = (map?.Entries.GetValueOrDefault("message") as LlsdXml.Scalar<string>)?.Data;
            return new EnvironmentWriteResult(success, message, map?.Entries.GetValueOrDefault("environment"));
        }

        /// <summary>Legacy Windlight settings served by the EnvironmentSettings capability.</summary>
        /// <remarks>
        /// The content array is <c>[region info, day cycle, sky presets, water]</c>: the viewer iterates
        /// entry 1 as the day-cycle keyframe array, entry 2 as the named sky preset map and entry 3 as the
        /// water map (llenvironment.cpp:2304-2331, llsettingsvo.cpp:1320-1355). Older viewers described the
        /// order as water/sky/day in their comments, but the code above is authoritative.
        /// </remarks>
        public sealed record LegacyEnvironmentSettings(Guid RegionId, bool MatchesRegion, LlsdXml.Value DayCycle, LlsdXml.Value Sky, LlsdXml.Value Water, IReadOnlyList<LlsdXml.Value> Entries);

        /// <summary>
        /// Reads the legacy EnvironmentSettings document, the viewer's fallback when ExtEnvironment is not granted
        /// (llwlhandlers.cpp:97-145). The content array starts with the region id and the legacy water, sky and
        /// day-cycle maps; a document naming another region is reported but not applied.
        /// </summary>
        public async Task<LegacyEnvironmentSettings> GetLegacyEnvironmentAsync(RegionCapabilities grants, Guid? expectedRegionId, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(grants);
            var response = await SendCapabilityAsync(grants, "EnvironmentSettings", HttpMethod.Get, ct, null, null).ConfigureAwait(false);
            // Second Life returns the array as the body itself; the viewer's HTTP adapter wraps non-map bodies in
            // result["content"] (llcorehttputil.cpp:433-440), and some proxies send the wrapped form directly.
            var content = response.ReadLlsdXml() switch
            {
                LlsdXml.Array array => array,
                LlsdXml.Map map when Field(map, "content") is LlsdXml.Array wrapped => wrapped,
                _ => throw InvalidCapability(response.Status),
            };
            if (content.Items.Count == 0 || content.Items[0] is not LlsdXml.Map first)
            {
                throw InvalidCapability(response.Status);
            }

            var regionId = Field(first, "regionID") switch
            {
                LlsdXml.Scalar<Guid> uuid => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var parsed) => parsed,
                _ => throw InvalidCapability(response.Status),
            };
            var matches = expectedRegionId is not { } expected || expected == Guid.Empty || expected == regionId;
            IReadOnlyList<LlsdXml.Value> entries = content.Items;
            return new LegacyEnvironmentSettings(regionId, matches,
                entries.Count > 1 ? entries[1] : new LlsdXml.Undefined(),
                entries.Count > 2 ? entries[2] : new LlsdXml.Undefined(),
                entries.Count > 3 ? entries[3] : new LlsdXml.Undefined(), entries);
        }

        /// <summary>
        /// Acknowledges one final batch of a queue that is being abandoned. The viewer's normal poll acknowledges on its
        /// next request; a region transition tears the queue down first, so this separate request prevents the simulator
        /// from redelivering the transition event when the agent enters the region again. It is an ordinary poll the
        /// caller gives up on: <c>done</c> stays false, as in every request the viewer sends (lleventpoll.cpp:200-207
        /// leaves the loop before it could post true). The simulator takes true as the end of the agent's queue there
        /// for good, and an agent that came back within minutes got a new queue that never delivered anything.
        /// </summary>
        public async Task AcknowledgeEventQueueAsync(RegionCapabilities grants, LlsdXml.Value ack, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ArgumentNullException.ThrowIfNull(ack);
            ct.ThrowIfCancellationRequested();
            var endpoint = grants.Find("EventQueueGet") ?? throw new GridException(GridErrorCode.CapabilityNotGranted);
            var body = LlsdXml.Write(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["ack"] = ack,
                ["done"] = new LlsdXml.Scalar<bool>(false),
            }));
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, LlsdXml.MediaType),
            };
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(LlsdXml.MediaType);
            WebRetryHandler.Mark(request, WebRetry.Never);
            var response = await SendAsync(request, null, ct, headersOnly: false, throwOnHttpFailure: false).ConfigureAwait(false);
            if (response.Status is < 200 or > 299)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }
        }

        public async Task<EventQueueBatch> PollEventQueueAsync(RegionCapabilities grants, LlsdXml.Value ack, CancellationToken ct)
        {
            var endpoint = grants.Find("EventQueueGet") ?? throw new GridException(GridErrorCode.CapabilityNotGranted);
            var body = WriteMap("ack", ack, "done", new LlsdXml.Scalar<bool>(false));
            var (document, status) = await PostXmlAsync(endpoint, LlsdXml.MediaType, body, GridErrorCode.InvalidCapabilityResponse, WebRetry.Never, ct).ConfigureAwait(false);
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
                // A message without a body is dispatched with an undefined body (lleventpoll.cpp:380-451).
                if (item is LlsdXml.Map entry && Text(entry, "message") is { Length: > 0 } message)
                {
                    entries.Add(new SimulatorQueueMessage(message, Field(entry, "body") ?? new LlsdXml.Undefined()));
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

        /// <summary>
        /// The raw <c>Content-Range</c> header of a 206 response ("bytes start-end/total"), when the server
        /// sends one. Capability proxies may scrub it, so a 206 can arrive with this null.
        /// </summary>
        public string? ContentRange { get; init; }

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
