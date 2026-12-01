using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const int PostcardUploadAttempts = 3;

        /// <summary>
        /// Sends a snapshot postcard through the SendPostcard capability (LLPostcardUploadInfo::generatePostBody and
        /// LLViewerAssetUpload::AssetInventoryUploadCoproc, llpostcard.cpp:35-65; llviewerassetupload.cpp:854-980):
        /// stage 1 posts {pos-global, to, name, subject, msg} and receives an uploader URL, stage 2 posts the JPEG
        /// bytes, and "state" = "complete" is the success signal. Returns false on a missing capability or HTTP
        /// failure, matching the viewer's reportPostResult.
        /// </summary>
        internal async Task<bool> SendPostcardAsync(string toEmail, string fromName, string subject,
            string message, ReadOnlyMemory<byte> jpegBytes, double globalX, double globalY, double globalZ,
            CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(toEmail);
            ArgumentException.ThrowIfNullOrWhiteSpace(fromName);
            if (jpegBytes.Length == 0)
            {
                throw new ArgumentException("Postcard image bytes are required.", nameof(jpegBytes));
            }
            if (double.IsFinite(globalX) == false || double.IsFinite(globalY) == false || double.IsFinite(globalZ) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(globalX), "The postcard position must be finite.");
            }

            var body = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["pos-global"] = new LlsdXml.Array([
                    new LlsdXml.Scalar<double>(globalX),
                    new LlsdXml.Scalar<double>(globalY),
                    new LlsdXml.Scalar<double>(globalZ),
                ]),
                ["to"] = new LlsdXml.Scalar<string>(toEmail),
                ["name"] = new LlsdXml.Scalar<string>(fromName),
                ["subject"] = new LlsdXml.Scalar<string>(subject ?? string.Empty),
                ["msg"] = new LlsdXml.Scalar<string>(message ?? string.Empty),
            });
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            for (var attempt = 1; attempt <= PostcardUploadAttempts; attempt++)
            {
                CapabilityResponse issued;
                try
                {
                    issued = await SendCapabilityAsync("SendPostcard", HttpMethod.Post, token,
                        Encoding.UTF8.GetBytes(LlsdXml.Write(body)), LlsdXml.MediaType, null).ConfigureAwait(false);
                }
                catch (GridException)
                {
                    return false;
                }

                Uri uploader;
                try
                {
                    uploader = ReadAssetUploader(issued);
                }
                catch (AssetUploadException)
                {
                    return false;
                }

                CapabilityResponse uploaded;
                try
                {
                    uploaded = await http.PostBinaryAsync(uploader, jpegBytes, "application/octet-stream", token)
                        .ConfigureAwait(false);
                }
                catch (GridException)
                {
                    if (attempt < PostcardUploadAttempts)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(1), _services.Time, token).ConfigureAwait(false);
                        continue;
                    }

                    return false;
                }

                LlsdXml.Value result;
                try
                {
                    result = uploaded.ReadLlsdXml();
                }
                catch (GridException)
                {
                    return false;
                }

                var complete = result is LlsdXml.Map map
                    && map.Entries.GetValueOrDefault("state") is LlsdXml.Scalar<string> state
                    && string.Equals(state.Data, "complete", StringComparison.Ordinal);
                if (complete)
                {
                    return true;
                }

                if (attempt < PostcardUploadAttempts)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), _services.Time, token).ConfigureAwait(false);
                }
            }

            return false;
        }
    }
}
