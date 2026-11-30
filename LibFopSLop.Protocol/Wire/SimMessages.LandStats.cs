namespace LibFopSLop.Protocol.Wire
{
    /// <summary>One LandStatReply ReportData row.</summary>
    public sealed record SimLandStatEntry(uint TaskLocalId, Guid TaskId, float LocationX, float LocationY, float LocationZ,
        float Score, string TaskName, string OwnerName)
    {
        /// <summary>DataExtended.TimeStamp when the EventQueueGet server sends the extended row.</summary>
        public uint? MostRecentTimeStamp { get; init; }
        public float? MonoScore { get; init; }
        public int? PublicUrls { get; init; }
        public string? ParcelName { get; init; }
        public float? ScriptSize { get; init; }
    }

    /// <summary>One LandStatReply: RequestData totals plus its report rows.</summary>
    public sealed record SimLandStatReport(uint ReportType, uint RequestFlags, uint TotalObjectCount,
        IReadOnlyList<SimLandStatEntry> Rows)
    {
        public override string ToString()
        {
            return nameof(SimLandStatReport);
        }
    }

    /// <summary>LLFloaterTopObjects report types and filter flags.</summary>
    public static class LandStatFlags
    {
        public const uint ReportTopScripts = 0;
        public const uint ReportTopColliders = 1;
        public const uint ByParcel = 1u << 0;
        public const uint ByOwner = 1u << 1;
        public const uint ByObject = 1u << 2;
        public const uint ByParcelName = 1u << 3;
    }

    public static partial class SimMessages
    {
        /// <summary>LandStatRequest: AgentData plus RequestData(ReportType, RequestFlags, Filter, ParcelLocalID=0).</summary>
        internal static byte[] LandStatRequest(Guid agent, Guid session, uint reportType, uint requestFlags, string filter)
        {
            ArgumentNullException.ThrowIfNull(filter);
            if (System.Text.Encoding.UTF8.GetByteCount(filter) >= byte.MaxValue)
            {
                throw new ArgumentException("The land-stat filter must fit in one byte length prefix.", nameof(filter));
            }

            var body = AgentBody(agent, session, 2 * sizeof(uint) + sizeof(int) + 1 + StringPayloadSize(filter));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(reportType);
            writer.UInt32(requestFlags);
            writer.String8(filter);
            writer.Int32(0);
            return body;
        }

        internal static bool TryReadLandStatReply(ReadOnlySpan<byte> body, out SimLandStatReport report)
        {
            report = default!;
            var reader = new FieldReader(body);
            if (reader.TryUInt32(out var reportType) == false
                || reader.TryUInt32(out var requestFlags) == false
                || reader.TryUInt32(out var totalObjectCount) == false
                || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new SimLandStatEntry[count];
            for (var index = 0; index < rows.Length; index++)
            {
                if (reader.TryUInt32(out var taskLocalId) == false
                    || reader.TryGuid(out var taskId) == false
                    || reader.TryFloat32(out var locationX) == false
                    || reader.TryFloat32(out var locationY) == false
                    || reader.TryFloat32(out var locationZ) == false
                    || reader.TryFloat32(out var score) == false
                    || reader.TryString8(out var taskName) == false
                    || reader.TryString8(out var ownerName) == false)
                {
                    return false;
                }

                rows[index] = new SimLandStatEntry(taskLocalId, taskId, locationX, locationY, locationZ, score, taskName,
                    ownerName);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            report = new SimLandStatReport(reportType, requestFlags, totalObjectCount, Array.AsReadOnly(rows));
            return true;
        }
    }
}
