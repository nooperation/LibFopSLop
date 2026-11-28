namespace LibFopSLop.Protocol.Http
{
    /// <summary>The asset kinds the viewer's ViewerAsset capability accepts, named as LLAssetType::lookup returns them.</summary>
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
        BodyPart,
        Animation,
        Gesture,
        Settings,
        Material,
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
            ViewerAssetType.BodyPart => "bodypart",
            ViewerAssetType.Animation => "animatn",
            ViewerAssetType.Gesture => "gesture",
            ViewerAssetType.Settings => "settings",
            ViewerAssetType.Material => "material",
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

            var resource = "?" + ViewerAssetTypeName(type) + "_id=" + assetId.ToString("D");
            var response = await SendCapabilityAsync(grants, "ViewerAsset", HttpMethod.Get, token, null, null, resource).ConfigureAwait(false);
            if (response.Body.Length == 0)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }

            return response.Body.ToArray();
        }
    }
}