using System.Numerics;
using System.Text;

namespace LibFopSLop.Protocol.Wire
{
    /// <summary>LLFloaterReporter's report types: BUG=1, COMPLAINT=2.</summary>
    public enum AbuseReportType : byte
    {
        Bug = 1,
        Complaint = 2,
    }

    /// <summary>
    /// One UserReport/SendUserReport payload. Position is region-local; the viewer sends an empty abuse region name and
    /// a null region id, and CheckFlags is always zero (llfloaterreporter.cpp:811-866).
    /// </summary>
    public sealed record AbuseReport(
        AbuseReportType ReportType,
        byte Category,
        Vector3 Position,
        Guid ScreenshotId,
        Guid ObjectId,
        Guid AbuserId,
        string Summary,
        string Details,
        string VersionString)
    {
        public byte CheckFlags { get; init; }
        public string AbuseRegionName { get; init; } = string.Empty;
        public Guid AbuseRegionId { get; init; }
    }

    public static partial class SimMessages
    {
        /// <summary>
        /// Builds the legacy UDP UserReport (Low 133, Zerocoded) in template field order: Summary, Details,
        /// VersionString (llfloaterreporter.cpp:841-866; message_template.msg UserReport).
        /// </summary>
        internal static byte[] UserReport(Guid agent, Guid session, AbuseReport report)
        {
            ArgumentNullException.ThrowIfNull(report);
            var reportType = (byte)report.ReportType;
            if (reportType is not (1 or 2))
            {
                throw new ArgumentOutOfRangeException(nameof(report), "ReportType must be Bug or Complaint.");
            }

            var summary = StringPayloadSize(report.Summary, terminateEmpty: true);
            var details = StringPayloadSize(report.Details, terminateEmpty: true);
            var version = StringPayloadSize(report.VersionString, terminateEmpty: true);
            var regionName = StringPayloadSize(report.AbuseRegionName, terminateEmpty: true);
            if (summary > byte.MaxValue || version > byte.MaxValue || regionName > byte.MaxValue || details > ushort.MaxValue)
            {
                throw new ArgumentException("The abuse report exceeds the wire field limits.", nameof(report));
            }

            // ReportType, Category, CheckFlags (3 bytes); Position; four UUIDs; String8 prefixes for
            // AbuseRegionName, Summary and VersionString; String16 prefix for Details.
            const int Fixed = sizeof(byte) * 3 + VectorSize + GuidSize * 4 + sizeof(byte) * 3 + sizeof(ushort);
            var body = AgentBody(agent, session, Fixed + regionName + summary + details + version);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt8(reportType);
            writer.UInt8(report.Category);
            writer.Vector(report.Position);
            writer.UInt8(report.CheckFlags);
            writer.Guid(report.ScreenshotId);
            writer.Guid(report.ObjectId);
            writer.Guid(report.AbuserId);
            writer.String8(report.AbuseRegionName, terminateEmpty: true);
            writer.Guid(report.AbuseRegionId);
            writer.String8(report.Summary, terminateEmpty: true);
            writer.String16(report.Details, terminateEmpty: true);
            writer.String8(report.VersionString, terminateEmpty: true);
            return body;
        }
    }
}
