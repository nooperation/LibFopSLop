using System.Globalization;

namespace LibFopSLop.Protocol.Http
{
    /// <summary>The asset kinds the viewer's ViewerAsset capability accepts, named as LLAssetType::lookup returns them.</summary>
    /// <remarks>
    /// The viewer builds the query from <c>LLAssetType::lookup</c> (llassettype.cpp:74-100) and fetches any
    /// stored type through this capability: textures, meshes, scripts and glTF assets each have a named id
    /// (<c>texture_id</c>, <c>mesh_id</c>, <c>lsltext_id</c>, <c>gltf_id</c>, <c>glbin_id</c>) taken from that table.
    /// The asset cache on disk uses the numbers: add new types at the end.
    /// </remarks>
    public enum ViewerAssetType
    {
        Texture,
        Sound,
        CallingCard,
        Landmark,
        Script,
        Clothing,
        Object,
        Notecard,
        Category,
        ScriptText,
        ScriptBytecode,
        TextureTga,
        BodyPart,
        SoundWav,
        ImageTga,
        ImageJpeg,
        Animation,
        Gesture,
        SimState,
        Link,
        LinkFolder,
        Mesh,
        Widget,
        Person,
        Settings,
        Material,
        Gltf,
        GltfBinary,
    }

    public sealed partial class GridHttp
    {
        /// <summary>The wire name the viewer builds the ViewerAsset query from (llassettype.cpp:74-100).</summary>
        public static string ViewerAssetTypeName(ViewerAssetType type) => type switch
        {
            ViewerAssetType.Texture => "texture",
            ViewerAssetType.Sound => "sound",
            ViewerAssetType.CallingCard => "callcard",
            ViewerAssetType.Landmark => "landmark",
            ViewerAssetType.Script => "script",
            ViewerAssetType.Clothing => "clothing",
            ViewerAssetType.Object => "object",
            ViewerAssetType.Notecard => "notecard",
            ViewerAssetType.Category => "category",
            ViewerAssetType.ScriptText => "lsltext",
            ViewerAssetType.ScriptBytecode => "lslbyte",
            ViewerAssetType.TextureTga => "txtr_tga",
            ViewerAssetType.BodyPart => "bodypart",
            ViewerAssetType.SoundWav => "snd_wav",
            ViewerAssetType.ImageTga => "img_tga",
            ViewerAssetType.ImageJpeg => "jpeg",
            ViewerAssetType.Animation => "animatn",
            ViewerAssetType.Gesture => "gesture",
            ViewerAssetType.SimState => "simstate",
            ViewerAssetType.Link => "link",
            ViewerAssetType.LinkFolder => "link_f",
            ViewerAssetType.Mesh => "mesh",
            ViewerAssetType.Widget => "widget",
            ViewerAssetType.Person => "person",
            ViewerAssetType.Settings => "settings",
            ViewerAssetType.Material => "material",
            ViewerAssetType.Gltf => "gltf",
            ViewerAssetType.GltfBinary => "glbin",
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };

        /// <summary>
        /// Downloads raw asset bytes through the ViewerAsset capability, which is the viewer's current asset path
        /// (llviewerassetstorage.cpp:569-674 builds <c>&lt;cap&gt;/?&lt;type&gt;_id=&lt;uuid&gt;</c>).
        /// </summary>
        public async Task<byte[]> GetViewerAssetAsync(RegionCapabilities grants, ViewerAssetType type, Guid assetId, CancellationToken token)
        {
            if (assetId == Guid.Empty)
            {
                throw new ArgumentException("An asset id is required.", nameof(assetId));
            }

            // The viewer appends "/?" to the granted URL, so the resource keeps the trailing slash that
            // ViewerAsset serves (llmeshrepository.cpp:1443, lltexturefetch.cpp:1284-1290).
            var resource = "./?" + ViewerAssetTypeName(type) + "_id=" + assetId.ToString("D");
            var response = await SendCapabilityAsync(grants, "ViewerAsset", HttpMethod.Get, token, null, null, resource).ConfigureAwait(false);
            if (response.Body.Length == 0)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }

            return response.Body.ToArray();
        }

        /// <summary>
        /// Fetches a byte range of one asset through ViewerAsset, as LLMeshRepository's header and LOD
        /// block requests do. Servers that ignore Range answer 200 with the whole asset; callers must
        /// treat that as a complete download rather than a block.
        /// </summary>
        public async Task<ViewerAssetRange> GetViewerAssetRangeAsync(
            RegionCapabilities grants,
            ViewerAssetType type,
            Guid assetId,
            long offset,
            int length,
            CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(grants);
            if (assetId == Guid.Empty)
            {
                throw new ArgumentException("An asset id is required.", nameof(assetId));
            }

            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            ArgumentOutOfRangeException.ThrowIfLessThan(length, 1);
            if (offset > long.MaxValue - length)
            {
                throw new ArgumentOutOfRangeException(nameof(offset));
            }

            var resource = "./?" + ViewerAssetTypeName(type) + "_id=" + assetId.ToString("D");
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Range"] = $"bytes={offset}-{offset + length - 1}",
            };
            var response = await SendCapabilityAsync(
                grants,
                "ViewerAsset",
                HttpMethod.Get,
                token,
                null,
                null,
                resource,
                headers: headers).ConfigureAwait(false);
            if (response.Status != 200 && response.Status != 206)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }

            if (response.Body.Length == 0)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }

            return ViewerAssetRange.FromResponse(response.Body.ToArray(), response.Status == 206, response.ContentRange);
        }

        /// <summary>
        /// GETs an absolute asset URL such as an agent-appearance service baked texture. The viewer's texture
        /// fetcher sends <c>Accept: image/x-j2c</c> for these requests (lltexturefetch.cpp:2476-2477).
        /// </summary>
        public async Task<byte[]> GetAbsoluteAssetAsync(Uri uri, CancellationToken token) =>
            (await GetAbsoluteAssetStartAsync(uri, null, token).ConfigureAwait(false)).Bytes;

        /// <summary>The same, but no more than the first <paramref name="maximumBytes"/> when the server allows it.</summary>
        public async Task<ViewerAssetRange> GetAbsoluteAssetStartAsync(Uri uri, int? maximumBytes, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(uri);
            if (IsAssetUri(uri) == false)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.ParseAdd("image/x-j2c");
            if (maximumBytes is { } bytes)
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(bytes, 1);
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, bytes - 1);
            }

            var response = await SendAsync(request, accept: null, token, timeout: TimeSpan.FromSeconds(45)).ConfigureAwait(false);
            if (response.Status is < 200 or >= 300 || response.Body.Length == 0)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }

            return ViewerAssetRange.FromResponse(response.Body, response.Status == 206, response.ContentRange);
        }
    }

    /// <summary>
    /// One ViewerAsset Range response. <see cref="Partial"/> is false when the server returned the whole asset.
    /// When the server sent <c>Content-Range</c>, <see cref="Offset"/>/<see cref="Length"/>/<see cref="TotalLength"/>
    /// describe the served window; capability proxies sometimes scrub the header, so they can be null even for a
    /// 206 response.
    /// </summary>
    public sealed record ViewerAssetRange(
        byte[] Bytes,
        bool Partial,
        long? Offset = null,
        long? Length = null,
        long? TotalLength = null)
    {
        /// <summary>The exclusive end of the served window, when known.</summary>
        public long? EndExclusive => Offset is { } offset && Length is { } length ? offset + length : null;

        /// <summary>True when the bytes are the complete asset (a 200, or a 206 covering the reported total).</summary>
        public bool Complete => Partial == false
            || (Offset == 0 && Length == Bytes.Length && TotalLength is { } total && Length == total);

        internal static ViewerAssetRange FromResponse(byte[] bytes, bool partial, string? contentRange)
        {
            if (partial == false || string.IsNullOrWhiteSpace(contentRange) == true)
            {
                return new ViewerAssetRange(bytes, partial);
            }

            // RFC 7233: "bytes START-END/TOTAL"; TOTAL may be "*".
            var text = contentRange.Trim();
            if (text.StartsWith("bytes ", StringComparison.OrdinalIgnoreCase) == false)
            {
                return new ViewerAssetRange(bytes, partial);
            }

            var span = text[6..].Trim();
            var slash = span.IndexOf('/');
            if (slash < 0)
            {
                return new ViewerAssetRange(bytes, partial);
            }

            var range = span[..slash];
            var dash = range.IndexOf('-');
            if (dash < 0)
            {
                return new ViewerAssetRange(bytes, partial);
            }

            if (long.TryParse(range[..dash], NumberStyles.Integer, CultureInfo.InvariantCulture, out var start) == false
                || long.TryParse(range[(dash + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var end) == false
                || end < start)
            {
                return new ViewerAssetRange(bytes, partial);
            }

            long? total = long.TryParse(span[(slash + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedTotal) == true
                && parsedTotal >= end
                ? parsedTotal
                : null;
            return new ViewerAssetRange(bytes, partial, start, end - start + 1, total);
        }
    }
}
