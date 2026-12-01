using System.Numerics;
using System.Text;

namespace LibFopSLop.Protocol.Http
{
    /// <summary>The follow-up document URLs a LandResources answer names for a parcel.</summary>
    public sealed record LandResourceDocuments(string ParcelId, Uri? Summary, Uri? Details);

    /// <summary>The mesh upload permission answer. The viewer accepts an empty or "valid" status as allowed.</summary>
    public sealed record MeshUploadPermission(bool Allowed, string Status, LlsdXml.Map Document);

    /// <summary>The LSL keyword document from the LSLSyntax capability, with its declared schema version.</summary>
    public sealed record LslSyntaxDocument(int Version, LlsdXml.Map Document);

    public sealed partial class GridHttp
    {
        /// <summary>
        /// Resolves the parcel id at a region position with RemoteParcelRequest
        /// (llremoteparcelrequest.cpp:199-247 posts location plus region id or handle).
        /// </summary>
        public async Task<Guid> GetParcelIdAsync(RegionCapabilities grants, Guid regionId, Vector3 position, ulong? regionHandle, CancellationToken token)
        {
            var fields = new Dictionary<string, LlsdXml.Value>
            {
                ["location"] = new LlsdXml.Array([
                    new LlsdXml.Scalar<double>(position.X),
                    new LlsdXml.Scalar<double>(position.Y),
                    new LlsdXml.Scalar<double>(position.Z),
                ]),
            };
            if (regionId != Guid.Empty)
            {
                fields["region_id"] = new LlsdXml.Scalar<Guid>(regionId);
            }

            if (regionHandle is { } handle and not 0)
            {
                // The viewer sends the 64-bit handle as LLSD binary: big-endian high word then low word (llsdutil.cpp).
                var bytes = new byte[8];
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0, 4), (uint)(handle >> 32));
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4, 4), (uint)(handle & 0xFFFF_FFFF));
                fields["region_handle"] = new LlsdXml.Scalar<ReadOnlyMemory<byte>>(bytes);
            }

            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(fields)));
            var response = await SendCapabilityAsync(grants, "RemoteParcelRequest", HttpMethod.Post, token, body, LlsdXml.MediaType).ConfigureAwait(false);
            if (response.ReadLlsdXml() is not LlsdXml.Map map)
            {
                throw InvalidCapability(response.Status);
            }

            return Field(map, "parcel_id") switch
            {
                LlsdXml.Scalar<Guid> uuid => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var parsed) => parsed,
                _ => throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status),
            };
        }

        /// <summary>Asks LandResources for a parcel's script-resource documents (llfloaterscriptlimits.cpp:159-219).</summary>
        public async Task<LandResourceDocuments> GetLandResourcesAsync(RegionCapabilities grants, Guid parcelId, CancellationToken token)
        {
            if (parcelId == Guid.Empty)
            {
                throw new ArgumentException("A parcel id is required.", nameof(parcelId));
            }

            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["parcel_id"] = new LlsdXml.Scalar<Guid>(parcelId),
            })));
            var response = await SendCapabilityAsync(grants, "LandResources", HttpMethod.Post, token, body, LlsdXml.MediaType).ConfigureAwait(false);
            if (response.ReadLlsdXml() is not LlsdXml.Map map)
            {
                throw InvalidCapability(response.Status);
            }

            return new LandResourceDocuments(parcelId.ToString("D"), OptionalUri(map, "ScriptResourceSummary"), OptionalUri(map, "ScriptResourceDetails"));
        }

        /// <summary>Fetches an absolute HTTPS document URL a capability handed back, such as the script resource summary.</summary>
        public async Task<LlsdXml.Value> GetAbsoluteDocumentAsync(Uri endpoint, string mediaType, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            if (IsHttpsCapability(endpoint) == false)
            {
                throw new ArgumentException("The document URL must be an absolute HTTPS URL without credentials or a fragment.", nameof(endpoint));
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            var (document, status) = await SendXmlAsync(request, mediaType, GridErrorCode.InvalidCapabilityResponse, token).ConfigureAwait(false);
            return document is null ? throw new GridException(GridErrorCode.InvalidCapabilityResponse, status) : ReadCapability(document, status);
        }

        /// <summary>Reads the mesh upload permission (llfloatermodeluploadbase.cpp:41-94).</summary>
        public async Task<MeshUploadPermission> GetMeshUploadPermissionAsync(RegionCapabilities grants, CancellationToken token)
        {
            var response = await SendCapabilityAsync(grants, "MeshUploadFlag", HttpMethod.Get, token, null, null).ConfigureAwait(false);
            if (response.ReadLlsdXml() is not LlsdXml.Map map)
            {
                throw InvalidCapability(response.Status);
            }

            var status = Field(map, "mesh_upload_status") is LlsdXml.Scalar<string> text ? text.Data : string.Empty;
            return new MeshUploadPermission(status.Length == 0 || string.Equals(status, "valid", StringComparison.Ordinal), status, map);
        }

        /// <summary>Reads the LSL keyword document (llsyntaxid.cpp:185-235, the legacy LSLSyntax capability).</summary>
        public async Task<LslSyntaxDocument> GetLslSyntaxAsync(RegionCapabilities grants, CancellationToken token)
        {
            var response = await SendCapabilityAsync(grants, "LSLSyntax", HttpMethod.Get, token, null, null).ConfigureAwait(false);
            if (response.ReadLlsdXml() is not LlsdXml.Map map)
            {
                throw InvalidCapability(response.Status);
            }

            if (Field(map, "llsd-lsl-syntax-version") is not LlsdXml.Scalar<int> { Data: 2 } version)
            {
                // LLViewerSyntaxID accepts only schema version 2.
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }

            return new LslSyntaxDocument(version.Data, map);
        }

        /// <summary>
        /// Reads the ScriptDefinitions document, which the viewer prefers over the legacy LSLSyntax capability
        /// (llsyntaxid.cpp:257-300). The answer is gzip-compressed LLSD whose <c>files</c> map holds the serialized
        /// keyword files by name; the payload uses the binary serialization, not XML.
        /// </summary>
        public async Task<IReadOnlyDictionary<string, byte[]>> GetScriptDefinitionsAsync(RegionCapabilities grants, CancellationToken token)
        {
            var response = await SendCapabilityAsync(grants, "ScriptDefinitions", HttpMethod.Get, token, null, null).ConfigureAwait(false);
            var payload = response.Body.ToArray();
            if (payload.Length > 1 && payload[0] == 0x1F && payload[1] == 0x8B)
            {
                using var compressed = new MemoryStream(payload);
                using var gzip = new System.IO.Compression.GZipStream(compressed, System.IO.Compression.CompressionMode.Decompress);
                using var plain = new MemoryStream();
                gzip.CopyTo(plain);
                payload = plain.ToArray();
            }
            var document = LlsdBinary.IsBinary(payload)
                ? LlsdBinary.Read(payload)
                : LlsdXml.Read(System.Xml.Linq.XDocument.Parse(new System.Text.UTF8Encoding(false, true).GetString(payload)));
            if (document is not LlsdXml.Map map)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }

            // The viewer warns and keeps its previous definitions when the files map is absent or malformed.
            if (Field(map, "files") is not LlsdXml.Map files)
            {
                return new Dictionary<string, byte[]>(StringComparer.Ordinal);
            }

            var content = new Dictionary<string, byte[]>(files.Entries.Count, StringComparer.Ordinal);
            foreach (var entry in files.Entries)
            {
                // The viewer caches any LLSD value: binary blobs are written raw and text or structured values are
                // serialized as LLSD XML (llsyntaxid.cpp:333-357).
                content[entry.Key] = entry.Value switch
                {
                    LlsdXml.Scalar<ReadOnlyMemory<byte>> binary => binary.Data.ToArray(),
                    LlsdXml.Scalar<string> text => System.Text.Encoding.UTF8.GetBytes(text.Data),
                    _ => System.Text.Encoding.UTF8.GetBytes(LlsdXml.Write(entry.Value)),
                };
            }

            return content;
        }
        private static Uri? OptionalUri(LlsdXml.Map map, string key)
        {
            if (Field(map, key) is not LlsdXml.Scalar<string> text || string.IsNullOrWhiteSpace(text.Data))
            {
                return null;
            }

            return Uri.TryCreate(text.Data, UriKind.Absolute, out var uri) && IsHttpsCapability(uri) ? uri : null;
        }
    }
}
