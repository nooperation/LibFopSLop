using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const int ThumbnailUploadAttempts = 3;

        /// <summary>
        /// Uploads a JPEG2000 thumbnail for an inventory item, category or task item through InventoryThumbnailUpload.
        /// Stage 1 posts {item_id}|{item_id, task_id}|{category_id}, stage 2 posts the image with application/jp2, and
        /// state=complete with new_asset is success (LLFloaterSimpleSnapshot::uploadImageUploadFile and
        /// post_thumbnail_image_coro, llfloatersimplesnapshot.cpp:49-230). Retries stage 2 up to three times.
        /// </summary>
        internal async Task<Guid> UploadThumbnailAsync(Guid inventoryId, ReadOnlyMemory<byte> jpeg2000, Guid? taskId,
            bool isCategory, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(inventoryId, Guid.Empty);
            if (jpeg2000.Length == 0)
            {
                throw new ArgumentException("Thumbnail image bytes are required.", nameof(jpeg2000));
            }
            if (taskId == Guid.Empty)
            {
                throw new ArgumentOutOfRangeException(nameof(taskId), "A task id must be non-empty when supplied.");
            }
            if (taskId is not null && isCategory == true)
            {
                throw new ArgumentException("A task thumbnail cannot also be a category thumbnail.", nameof(isCategory));
            }

            var fields = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal);
            if (taskId is { } task)
            {
                fields["item_id"] = new LlsdXml.Scalar<Guid>(inventoryId);
                fields["task_id"] = new LlsdXml.Scalar<Guid>(task);
            }
            else if (isCategory == true)
            {
                fields["category_id"] = new LlsdXml.Scalar<Guid>(inventoryId);
            }
            else
            {
                fields["item_id"] = new LlsdXml.Scalar<Guid>(inventoryId);
            }

            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(fields)));
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            for (var attempt = 1; attempt <= ThumbnailUploadAttempts; attempt++)
            {
                var issued = await SendCapabilityAsync("InventoryThumbnailUpload", HttpMethod.Post, token, body,
                    LlsdXml.MediaType, null).ConfigureAwait(false);
                var uploader = ReadAssetUploader(issued);

                CapabilityResponse uploaded;
                try
                {
                    uploaded = await http.PostBinaryAsync(uploader, jpeg2000, "application/jp2", token)
                        .ConfigureAwait(false);
                }
                catch (GridException) when (attempt < ThumbnailUploadAttempts)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), _services.Time, token).ConfigureAwait(false);
                    continue;
                }

                LlsdXml.Value result;
                try
                {
                    result = uploaded.ReadLlsdXml();
                }
                catch (GridException)
                {
                    throw new AssetUploadException("ThumbnailUploadFailed");
                }

                if (result is LlsdXml.Map map
                    && map.Entries.GetValueOrDefault("state") is LlsdXml.Scalar<string> state
                    && string.Equals(state.Data, "complete", StringComparison.Ordinal)
                    && map.Entries.GetValueOrDefault("new_asset") is LlsdXml.Scalar<Guid> asset
                    && asset.Data != Guid.Empty)
                {
                    return asset.Data;
                }

                if (attempt < ThumbnailUploadAttempts)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), _services.Time, token).ConfigureAwait(false);
                }
            }

            throw new AssetUploadException("ThumbnailUploadFailed");
        }
    }
}
