using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>
        /// Files an abuse report. The SendUserReport capability is preferred when granted; otherwise the legacy UDP
        /// UserReport is sent to the current region (llfloaterreporter.cpp:521-530, 841-866).
        /// </summary>
        public async Task ReportAbuseAsync(AbuseReport report, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(report);
            if (float.IsFinite(report.Position.X) == false || float.IsFinite(report.Position.Y) == false
                || float.IsFinite(report.Position.Z) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(report), report.Position, "The report position must be finite.");
            }

            var context = GetRegionContext();
            if (context.Grants.Contains("SendUserReport") == true)
            {
                var fields = new Dictionary<string, LlsdXml.Value>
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
                };
                var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(fields)));
                await SendCapabilityAsync("SendUserReport", HttpMethod.Post, token, body, LlsdXml.MediaType, null)
                    .ConfigureAwait(false);
                return;
            }

            var login = _login ?? throw new InvalidOperationException("Reporting requires a ready session.");
            await QueuePacketToRegionAsync(login.RegionHandle, MessageId.UserReport,
                SimMessages.UserReport(login.Agent, login.Session, report), reliable: true, token).ConfigureAwait(false);
        }
    }
}
