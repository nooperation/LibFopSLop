namespace LibFopSLop.Protocol.Http
{
    /// <summary>The outcome of an ObjectMediaNavigate request, matching the viewer's handler (llmediadataclient.cpp:1064-1121).</summary>
    public enum ObjectMediaNavigateOutcome
    {
        /// <summary>The region accepted the URL.</summary>
        Accepted,

        /// <summary>The region denied the navigation (error 8002) or the transport failed; the viewer bounces the face.</summary>
        Bounced,

        /// <summary>Another application error arrived; the viewer only logs it and does not bounce.</summary>
        Rejected,
    }

    public sealed record ObjectMediaNavigateResult(ObjectMediaNavigateOutcome Outcome, int? ErrorCode, string? ErrorMessage);

    public sealed partial class GridHttp
    {
        private const string ObjectMediaKey = "object_media_data";
        private const string ObjectMediaVersionKey = "object_media_version";
        private const int MediaUnavailableRetries = 4;
        private const int MediaPermissionDeniedCode = 8002;
        private static readonly TimeSpan s_mediaRetryDelay = TimeSpan.FromSeconds(5);

        /// <summary>Reads every face's media entry through the ObjectMedia capability.</summary>
        public async Task<ObjectMedia> GetObjectMediaAsync(RegionCapabilities grants, Guid objectId, CancellationToken ct)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            var response = await PostObjectMediaAsync(grants, "ObjectMedia", RequestBody("GET", objectId, null), ct).ConfigureAwait(false);
            var map = response.Document as LlsdXml.Map ?? throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            if (ReadObjectId(map) != objectId)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse);
            }

            if (map.Entries.GetValueOrDefault(ObjectMediaKey) is not LlsdXml.Array entries)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse);
            }

            var faces = new List<ObjectMediaEntry>(entries.Items.Count);
            foreach (var entry in entries.Items)
            {
                // A face with no media entry at all comes back as LLSD undefined (no media on that face).
                faces.Add(entry is LlsdXml.Undefined ? ObjectMediaEntry.None : ObjectMediaEntry.Read(entry));
            }

            var version = ReadMediaVersion(map);
            return new ObjectMedia(objectId, version, faces.AsReadOnly());
        }

        /// <summary>Sends the whole face array as an UPDATE; the capability itself enforces modify rights.</summary>
        public async Task UpdateObjectMediaAsync(RegionCapabilities grants, Guid objectId, IReadOnlyList<ObjectMediaEntry> faces, CancellationToken ct)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(faces);
            var entries = faces.Select(face => face.Write()).ToArray();
            await PostObjectMediaAsync(grants, "ObjectMedia", RequestBody("UPDATE", objectId, new LlsdXml.Array(entries)), ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Asks the region to point one face at another URL; the simulator broadcasts the result. A permission denial
        /// (error 8002) or a non-503 transport failure is reported as <see cref="ObjectMediaNavigateOutcome.Bounced"/>
        /// so the caller can restore the face, as the viewer does.
        /// </summary>
        public async Task<ObjectMediaNavigateResult> NavigateObjectMediaAsync(RegionCapabilities grants, Guid objectId, int face, string url, CancellationToken ct)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegative(face);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(face, 255);
            ArgumentNullException.ThrowIfNull(url);
            var body = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["object_id"] = new LlsdXml.Scalar<Guid>(objectId),
                ["current_url"] = new LlsdXml.Scalar<string>(url),
                ["texture_index"] = new LlsdXml.Scalar<int>(face),
            });
            var (document, status) = await PostObjectMediaRawAsync(grants, "ObjectMediaNavigate", body, ct).ConfigureAwait(false);
            if (status == 503)
            {
                // The viewer exhausts its four attempts and stops without bouncing the face.
                return new ObjectMediaNavigateResult(ObjectMediaNavigateOutcome.Rejected, status, "ServiceUnavailable");
            }

            if (status is < 200 or > 299)
            {
                return new ObjectMediaNavigateResult(ObjectMediaNavigateOutcome.Bounced, status, null);
            }

            if (document is LlsdXml.Map map && ReadCapabilityError(map) is { } error)
            {
                var code = ReadMediaErrorCode(map);
                var outcome = code == MediaPermissionDeniedCode
                    ? ObjectMediaNavigateOutcome.Bounced
                    : ObjectMediaNavigateOutcome.Rejected;
                return new ObjectMediaNavigateResult(outcome, code, error.Message);
            }

            return new ObjectMediaNavigateResult(ObjectMediaNavigateOutcome.Accepted, null, null);
        }

        private static LlsdXml.Map RequestBody(string verb, Guid objectId, LlsdXml.Array? entries)
        {
            var content = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["verb"] = new LlsdXml.Scalar<string>(verb),
                // The viewer writes the object's LLUUID, not a string (llmediadataclient.cpp:872-879).
                ["object_id"] = new LlsdXml.Scalar<Guid>(objectId),
            };
            if (entries is not null)
            {
                content[ObjectMediaKey] = entries;
            }

            return new LlsdXml.Map(content);
        }

        private async Task<(LlsdXml.Value? Document, int Status)> PostObjectMediaAsync(RegionCapabilities grants, string capability, LlsdXml.Value body, CancellationToken ct)
        {
            var (document, status) = await PostObjectMediaRawAsync(grants, capability, body, ct).ConfigureAwait(false);
            if (status is < 200 or > 299)
            {
                throw new GridException(GridErrorCode.ObjectMediaRejected, status);
            }

            // A 200 response may still carry an error map; the viewer reads error.code and error.message.
            if (document is LlsdXml.Map map && map.Entries.ContainsKey("error") == true)
            {
                throw new GridException(GridErrorCode.ObjectMediaRejected, status);
            }

            return (document, status);
        }

        /// <summary>
        /// POSTs a media request, retrying HTTP 503 up to the viewer's four attempts at five-second intervals
        /// (llmediadataclient.cpp:83-84,620-645). Parse and application errors are returned for the caller to classify.
        /// </summary>
        private async Task<(LlsdXml.Value? Document, int Status)> PostObjectMediaRawAsync(RegionCapabilities grants, string capability, LlsdXml.Value body, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ct.ThrowIfCancellationRequested();
            CapabilityResponse response;
            var attempt = 0;
            while (true)
            {
                attempt++;
                response = await SendCapabilityAsync(
                    grants,
                    capability,
                    HttpMethod.Post,
                    ct,
                    System.Text.Encoding.UTF8.GetBytes(LlsdXml.Write(body)),
                    LlsdXml.MediaType,
                    throwOnHttpFailure: false).ConfigureAwait(false);
                if (response.Status != 503 || attempt >= MediaUnavailableRetries)
                {
                    break;
                }

                await DelayAsync(s_mediaRetryDelay, ct).ConfigureAwait(false);
            }

            if (response.Status is < 200 or > 299 || response.Body.Length == 0)
            {
                return (null, response.Status);
            }

            try
            {
                return (response.ReadLlsdXml(), response.Status);
            }
            catch (System.Xml.XmlException)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }
        }

        private static int? ReadMediaErrorCode(LlsdXml.Map map)
        {
            return Field(map, "error") is LlsdXml.Map error
                ? Field(error, "code") switch
                {
                    LlsdXml.Scalar<int> number => number.Data,
                    LlsdXml.Scalar<string> text when int.TryParse(text.Data, out var parsed) == true => parsed,
                    _ => null,
                }
                : null;
        }

        private static Guid ReadObjectId(LlsdXml.Map map)
        {
            return map.Entries.GetValueOrDefault("object_id") switch
            {
                LlsdXml.Scalar<Guid> uuid => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParse(text.Data, out var parsed) == true => parsed,
                _ => Guid.Empty,
            };
        }

        private static int ReadMediaVersion(LlsdXml.Map map)
        {
            return map.Entries.GetValueOrDefault(ObjectMediaVersionKey) switch
            {
                LlsdXml.Scalar<int> integer => integer.Data,
                LlsdXml.Scalar<string> text => ParseMediaVersion(text.Data),
                _ => 0,
            };
        }

        /// <summary>
        /// The counter in a media version string "x-mv:NNNNNNNNNN/agent-uuid" (also the object's MediaUrl), as
        /// LLTextureEntry::getVersionFromMediaVersionString reads it (lltextureentry.cpp:760-774); a bare number is
        /// accepted too. Anything else is version 0.
        /// </summary>
        public static int ParseMediaVersion(string? version)
        {
            if (string.IsNullOrEmpty(version))
            {
                return 0;
            }

            var text = version.AsSpan();
            const string prefix = "x-mv:";
            var start = text.IndexOf(prefix, StringComparison.Ordinal);
            if (start >= 0)
            {
                text = text[(start + prefix.Length)..];
                var slash = text.IndexOf('/');
                if (slash >= 0)
                {
                    text = text[..slash];
                }
            }

            return int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
        }
    }
}
