namespace LibFopSLop.Protocol.Http
{
    public sealed partial class GridHttp
    {
        private const string ObjectMediaKey = "object_media_data";
        private const string ObjectMediaVersionKey = "object_media_version";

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
                // A face with no media entry at all comes back as LLSD undefined, which is the viewer's default entry.
                faces.Add(entry is LlsdXml.Undefined ? new ObjectMediaEntry() : ObjectMediaEntry.Read(entry));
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

        /// <summary>Asks the region to point one face at another URL; the simulator broadcasts the result.</summary>
        public async Task NavigateObjectMediaAsync(RegionCapabilities grants, Guid objectId, int face, string url, CancellationToken ct)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegative(face);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(face, 255);
            ArgumentNullException.ThrowIfNull(url);
            var body = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["object_id"] = new LlsdXml.Scalar<string>(objectId.ToString("D")),
                ["current_url"] = new LlsdXml.Scalar<string>(url),
                ["texture_index"] = new LlsdXml.Scalar<int>(face),
            });
            await PostObjectMediaAsync(grants, "ObjectMediaNavigate", body, ct).ConfigureAwait(false);
        }

        private static LlsdXml.Map RequestBody(string verb, Guid objectId, LlsdXml.Array? entries)
        {
            var content = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["verb"] = new LlsdXml.Scalar<string>(verb),
                ["object_id"] = new LlsdXml.Scalar<string>(objectId.ToString("D")),
            };
            if (entries is not null)
            {
                content[ObjectMediaKey] = entries;
            }

            return new LlsdXml.Map(content);
        }

        private async Task<(LlsdXml.Value? Document, int Status)> PostObjectMediaAsync(RegionCapabilities grants, string capability, LlsdXml.Value body, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ct.ThrowIfCancellationRequested();
            var response = await SendCapabilityAsync(grants, capability, HttpMethod.Post, ct,
                System.Text.Encoding.UTF8.GetBytes(LlsdXml.Write(body)), LlsdXml.MediaType).ConfigureAwait(false);
            if (response.Status is < 200 or > 299)
            {
                throw new GridException(GridErrorCode.ObjectMediaRejected, response.Status);
            }

            if (response.Body.Length == 0)
            {
                return (null, response.Status);
            }

            LlsdXml.Value document;
            try
            {
                document = response.ReadLlsdXml();
            }
            catch (System.Xml.XmlException)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }

            // A 200 response may still carry an error map; the viewer reads error.code and error.message.
            if (document is LlsdXml.Map map && map.Entries.ContainsKey("error") == true)
            {
                throw new GridException(GridErrorCode.ObjectMediaRejected, response.Status);
            }

            return (document, response.Status);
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
                LlsdXml.Scalar<string> text when int.TryParse(text.Data, out var parsed) == true => parsed,
                _ => 0,
            };
        }
    }
}
