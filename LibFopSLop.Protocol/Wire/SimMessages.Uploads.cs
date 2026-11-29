namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        /// <summary>Reads the legacy AssetUploadComplete AssetBlock(UUID, Type, Success).</summary>
        internal static bool TryReadAssetUploadComplete(ReadOnlySpan<byte> body, out Guid assetId, out sbyte assetType, out bool success)
        {
            assetId = Guid.Empty;
            assetType = 0;
            success = false;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var id) == false
                || reader.TryInt8(out var type) == false
                || reader.TryBool(out var uploaded) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            assetId = id;
            assetType = type;
            success = uploaded;
            return true;
        }
    }
}
