using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>
        /// Files an abuse report. The SendUserReport capability is preferred when granted; otherwise the legacy UDP
        /// UserReport is sent to the current region (llfloaterreporter.cpp:521-530, 841-866).
        /// </summary>
        public Task ReportAbuseAsync(AbuseReport report, CancellationToken token)
        {
            return ReportAbuseAsync(report, screenshot: null, token);
        }

        /// <summary>
        /// Files an abuse report with a JPEG2000 screenshot through SendUserReportWithScreenshot when granted: the
        /// report map is posted to the capability, the image bytes to the returned uploader, and state=complete is
        /// required (llviewerassetupload.cpp:854-980; LLARScreenShotUploader in llfloaterreporter.cpp:98-140).
        /// Without that grant the caller-supplied screenshot cannot be uploaded, so this reports CapabilityNotGranted.
        /// </summary>
        public Task ReportAbuseAsync(AbuseReport report, ReadOnlyMemory<byte> screenshotJpeg2000, CancellationToken token)
        {
            if (screenshotJpeg2000.Length == 0)
            {
                throw new ArgumentException("Screenshot bytes are required.", nameof(screenshotJpeg2000));
            }

            return ReportAbuseAsync(report, (ReadOnlyMemory<byte>?)screenshotJpeg2000, token);
        }

        private async Task ReportAbuseAsync(AbuseReport report, ReadOnlyMemory<byte>? screenshot, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(report);
            if (float.IsFinite(report.Position.X) == false || float.IsFinite(report.Position.Y) == false
                || float.IsFinite(report.Position.Z) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(report), report.Position, "The report position must be finite.");
            }

            var context = GetRegionContext();
            if (screenshot is { } image)
            {
                if (context.Grants.Contains("SendUserReportWithScreenshot") == false)
                {
                    throw new GridException(GridErrorCode.CapabilityNotGranted);
                }

                await ReportAbuseWithScreenshotAsync(report, image, token).ConfigureAwait(false);
                return;
            }

            if (context.Grants.Contains("SendUserReport") == true)
            {
                var body = Encoding.UTF8.GetBytes(LlsdXml.Write(AbuseReportLlsd(report)));
                await SendCapabilityAsync("SendUserReport", HttpMethod.Post, token, body, LlsdXml.MediaType, null)
                    .ConfigureAwait(false);
                return;
            }

            var login = _login ?? throw new InvalidOperationException("Reporting requires a ready session.");
            await QueuePacketToRegionAsync(login.RegionHandle, MessageId.UserReport,
                SimMessages.UserReport(login.Agent, login.Session, report), reliable: true, token).ConfigureAwait(false);
        }

        private async Task ReportAbuseWithScreenshotAsync(AbuseReport report, ReadOnlyMemory<byte> image,
            CancellationToken token)
        {
            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(AbuseReportLlsd(report)));
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                var issued = await SendCapabilityAsync("SendUserReportWithScreenshot", HttpMethod.Post, token, body,
                    LlsdXml.MediaType, null).ConfigureAwait(false);
                var uploader = ReadAssetUploader(issued);
                CapabilityResponse uploaded;
                try
                {
                    uploaded = await http.PostBinaryAsync(uploader, image, "application/octet-stream", token)
                        .ConfigureAwait(false);
                }
                catch (GridException) when (attempt < 3)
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
                    throw new AssetUploadException("AbuseReportUploadFailed");
                }

                if (result is LlsdXml.Map map
                    && map.Entries.GetValueOrDefault("state") is LlsdXml.Scalar<string> state
                    && string.Equals(state.Data, "complete", StringComparison.Ordinal))
                {
                    return;
                }

                if (attempt < 3)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), _services.Time, token).ConfigureAwait(false);
                }
            }

            throw new AssetUploadException("AbuseReportUploadFailed");
        }

        private static LlsdXml.Map AbuseReportLlsd(AbuseReport report)
        {
            return new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["report-type"] = new LlsdXml.Scalar<int>((byte)report.ReportType),
                ["category"] = new LlsdXml.Scalar<int>(report.Category),
                ["position"] = new LlsdXml.Array(
                [
                    new LlsdXml.Scalar<double>(report.Position.X),
                    new LlsdXml.Scalar<double>(report.Position.Y),
                    new LlsdXml.Scalar<double>(report.Position.Z),
                ]),
                ["check-flags"] = new LlsdXml.Scalar<int>(report.CheckFlags),
                ["screenshot-id"] = new LlsdXml.Scalar<Guid>(report.ScreenshotId),
                ["object-id"] = new LlsdXml.Scalar<Guid>(report.ObjectId),
                ["abuser-id"] = new LlsdXml.Scalar<Guid>(report.AbuserId),
                ["abuse-region-name"] = new LlsdXml.Scalar<string>(report.AbuseRegionName),
                ["abuse-region-id"] = new LlsdXml.Scalar<Guid>(report.AbuseRegionId),
                ["summary"] = new LlsdXml.Scalar<string>(report.Summary),
                ["details"] = new LlsdXml.Scalar<string>(report.Details),
                ["version-string"] = new LlsdXml.Scalar<string>(report.VersionString),
            });
        }
    }
}
