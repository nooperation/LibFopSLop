namespace LibFopSLop.Protocol.Http
{
    /// <summary>The asset kinds the viewer's ViewerAsset capability accepts, named as LLAssetType::lookup returns them.</summary>
    /// <remarks>
    /// The viewer builds the query from <c>LLAssetType::lookup</c> (llassettype.cpp:74-100) and fetches any
    /// stored type through this capability: textures, meshes, scripts and glTF assets each have a named id
    /// (<c>texture_id</c>, <c>mesh_id</c>, <c>lsltext_id</c>, <c>gltf_id</c>, <c>glbin_id</c>) taken from that table.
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
    }
}
