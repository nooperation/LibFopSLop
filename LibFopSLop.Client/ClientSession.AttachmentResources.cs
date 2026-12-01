using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>One attachment object's script resources from the AttachmentResources capability.</summary>
    public sealed record AttachmentResourceObject(Guid Id, string Name, long MemoryBytes, int UrlCount);

    /// <summary>One attachment location and its objects (the response's attachments array row).</summary>
    public sealed record AttachmentResourceEntry(string Location, IReadOnlyList<AttachmentResourceObject> Objects);

    /// <summary>
    /// The agent's attachment resource totals. Amounts are bytes for memory and counts for URLs; null when the
    /// response did not carry that resource type.
    /// </summary>
    public sealed record AttachmentResourceSummary(long? MemoryUsedBytes, long? MemoryAvailableBytes, int? UrlsUsed, int? UrlsAvailable);

    /// <summary>The AttachmentResources answer: per-attachment objects plus the summary totals.</summary>
    public sealed record AttachmentResourcesResult(IReadOnlyList<AttachmentResourceEntry> Attachments, AttachmentResourceSummary? Summary);

    internal sealed partial class ClientSession
    {
        /// <summary>
        /// GETs the agent's per-attachment script resources (llfloatermyscripts.cpp:70-240;
        /// llpanelwearing.cpp:452-500): attachments[].location/objects[].id/name/resources.memory/urls, plus the
        /// summary used/available rows matched by type.
        /// </summary>
        internal async Task<AttachmentResourcesResult> GetAttachmentResourcesAsync(CancellationToken token)
        {
            var reply = await SendCapabilityAsync("AttachmentResources", HttpMethod.Get, token, null, null, null)
                .ConfigureAwait(false);
            if (reply.ReadLlsdXml() is not LlsdXml.Map map)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, reply.Status);
            }

            var attachments = new List<AttachmentResourceEntry>();
            if (map.Entries.GetValueOrDefault("attachments") is LlsdXml.Array rows)
            {
                foreach (var row in rows.Items)
                {
                    if (row is not LlsdXml.Map attachment)
                    {
                        continue;
                    }

                    var location = attachment.Entries.GetValueOrDefault("location") is LlsdXml.Scalar<string> place
                        ? place.Data
                        : string.Empty;
                    var objects = new List<AttachmentResourceObject>();
                    if (attachment.Entries.GetValueOrDefault("objects") is LlsdXml.Array objectRows)
                    {
                        foreach (var objectRow in objectRows.Items)
                        {
                            if (objectRow is LlsdXml.Map entry
                                && ReadAttachmentId(entry) is { } id)
                            {
                                var resources = entry.Entries.GetValueOrDefault("resources") as LlsdXml.Map;
                                objects.Add(new AttachmentResourceObject(
                                    id,
                                    ReadAttachmentText(entry, "name"),
                                    ReadAttachmentNumber(resources, "memory") ?? 0,
                                    (int)(ReadAttachmentNumber(resources, "urls") ?? 0)));
                            }
                        }
                    }

                    attachments.Add(new AttachmentResourceEntry(location, objects.AsReadOnly()));
                }
            }

            return new AttachmentResourcesResult(attachments.AsReadOnly(), ReadAttachmentSummary(map));
        }

        private static Guid? ReadAttachmentId(LlsdXml.Map map)
        {
            return map.Entries.GetValueOrDefault("id") switch
            {
                LlsdXml.Scalar<Guid> uuid when uuid.Data != Guid.Empty => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var parsed) == true
                    && parsed != Guid.Empty => parsed,
                _ => null,
            };
        }

        private static string ReadAttachmentText(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) is LlsdXml.Scalar<string> text ? text.Data : string.Empty;
        }

        private static long? ReadAttachmentNumber(LlsdXml.Map? map, string key)
        {
            return map?.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<int> number => number.Data,
                LlsdXml.Scalar<long> number => number.Data,
                _ => null,
            };
        }

        private static AttachmentResourceSummary? ReadAttachmentSummary(LlsdXml.Map map)
        {
            if (map.Entries.GetValueOrDefault("summary") is not LlsdXml.Map summary)
            {
                return null;
            }

            var used = summary.Entries.GetValueOrDefault("used") as LlsdXml.Array;
            var available = summary.Entries.GetValueOrDefault("available") as LlsdXml.Array;
            return new AttachmentResourceSummary(
                SummaryAmount(used, available, "memory", availableRow: false),
                SummaryAmount(used, available, "memory", availableRow: true),
                (int?)SummaryAmount(used, available, "urls", availableRow: false),
                (int?)SummaryAmount(used, available, "urls", availableRow: true));
        }

        /// <summary>
        /// The viewer finds the memory/urls row by type in used[] and reads the same index from available[]
        /// (llfloatermyscripts.cpp:213-250).
        /// </summary>
        private static long? SummaryAmount(LlsdXml.Array? used, LlsdXml.Array? available, string type, bool availableRow)
        {
            if (used is null)
            {
                return null;
            }

            for (var index = 0; index < used.Items.Count; index++)
            {
                if (used.Items[index] is not LlsdXml.Map row
                    || row.Entries.GetValueOrDefault("type") is not LlsdXml.Scalar<string> name
                    || string.Equals(name.Data, type, StringComparison.Ordinal) == false)
                {
                    continue;
                }

                if (availableRow == false)
                {
                    return ReadAttachmentNumber(row, "amount");
                }

                return available is not null && index < available.Items.Count && available.Items[index] is LlsdXml.Map peer
                    ? ReadAttachmentNumber(peer, "amount")
                    : null;
            }

            return null;
        }
    }
}
