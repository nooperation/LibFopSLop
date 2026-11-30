namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        /// <summary>
        /// Legacy AssetUploadRequest AssetBlock(TransactionID, Type, Tempfile, StoreLocal, AssetData Variable 2). Small
        /// uploads are inlined; larger ones are served from the client's VFile cache when the simulator sends
        /// RequestXfer with this asset id (llviewerassetstorage.cpp:156-235; llxfermanager.cpp:783-804).
        /// </summary>
        internal static byte[] AssetUploadRequest(Guid transactionId, sbyte assetType, bool tempFile, bool storeLocal,
            ReadOnlySpan<byte> assetData)
        {
            var body = new byte[GuidSize + 3 * sizeof(byte) + sizeof(ushort) + assetData.Length];
            var writer = new FieldWriter(body);
            writer.Guid(transactionId);
            writer.UInt8(unchecked((byte)assetType));
            writer.Bool(tempFile);
            writer.Bool(storeLocal);
            writer.Binary16(assetData);
            return body;
        }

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
