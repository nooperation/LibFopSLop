using System.Numerics;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>One scripted object in a LandResources details document (llfloaterscriptlimits.cpp:396-560).</summary>
    public sealed record LandScriptObject(
        Guid Id,
        string Name,
        Guid OwnerId,
        string? OwnerName,
        bool GroupOwned,
        long MemoryBytes,
        int UrlCount,
        Vector3? Location);

    /// <summary>One parcel row of the details document; <see cref="LocalId"/> is null when the server omits it.</summary>
    public sealed record LandScriptParcel(string Name, int? LocalId, IReadOnlyList<LandScriptObject> Objects);

    /// <summary>
    /// The parcel script-resource picture: totals from the summary document (bytes and counts, null when absent;
    /// an available amount of 0 means "no limit shown", <c>ScriptLimitsMemoryUsedSimple</c>) and per-parcel objects
    /// from the details document (null when the details request was not offered or failed).
    /// </summary>
    public sealed record LandScriptResources(
        Guid ParcelId,
        long? MemoryUsedBytes,
        long? MemoryAvailableBytes,
        int? UrlsUsed,
        int? UrlsAvailable,
        IReadOnlyList<LandScriptParcel>? Parcels);

    internal sealed partial class ClientSession
    {
        /// <summary>
        /// LandResources for a parcel, then its summary and details documents in parallel, as
        /// <c>LLPanelScriptLimitsRegionMemory::getLandScriptResourcesCoro</c> does (llfloaterscriptlimits.cpp:174-290).
        /// </summary>
        public async Task<LandScriptResources> GetLandScriptResourcesAsync(Guid parcelId, CancellationToken token)
        {
            var documents = await GetLandResourcesAsync(parcelId, token).ConfigureAwait(false);
            var summaryTask = documents.Summary is { } summaryUri ? GetAbsoluteDocumentAsync(summaryUri, token) : null;
            var detailsTask = documents.Details is { } detailsUri ? GetAbsoluteDocumentAsync(detailsUri, token) : null;
            var summaryDocument = summaryTask is null ? null : await summaryTask.ConfigureAwait(false);
            var detailsDocument = detailsTask is null ? null : await detailsTask.ConfigureAwait(false);
            return ParseLandScriptResources(parcelId, summaryDocument, detailsDocument);
        }

        internal static LandScriptResources ParseLandScriptResources(Guid parcelId, LlsdXml.Value? summaryDocument, LlsdXml.Value? detailsDocument)
        {
            long? memoryUsed = null;
            long? memoryAvailable = null;
            int? urlsUsed = null;
            int? urlsAvailable = null;
            if (summaryDocument is LlsdXml.Map summaryMap && ReadAttachmentSummary(summaryMap) is { } summary)
            {
                (memoryUsed, memoryAvailable, urlsUsed, urlsAvailable) =
                    (summary.MemoryUsedBytes, summary.MemoryAvailableBytes, summary.UrlsUsed, summary.UrlsAvailable);
            }

            List<LandScriptParcel>? parcels = null;
            if (detailsDocument is LlsdXml.Map details)
            {
                parcels = [];
                if (details.Entries.GetValueOrDefault("parcels") is LlsdXml.Array parcelRows)
                {
                    foreach (var parcelRow in parcelRows.Items)
                    {
                        if (parcelRow is not LlsdXml.Map parcel)
                        {
                            continue;
                        }

                        var objects = new List<LandScriptObject>();
                        if (parcel.Entries.GetValueOrDefault("objects") is LlsdXml.Array objectRows)
                        {
                            foreach (var objectRow in objectRows.Items)
                            {
                                if (objectRow is not LlsdXml.Map entry)
                                {
                                    continue;
                                }

                                var resources = entry.Entries.GetValueOrDefault("resources") as LlsdXml.Map;
                                objects.Add(new LandScriptObject(
                                    ReadAttachmentId(entry) ?? Guid.Empty,
                                    ReadAttachmentText(entry, "name"),
                                    ReadLandScriptGuid(entry, "owner_id"),
                                    entry.Entries.GetValueOrDefault("owner_name") is LlsdXml.Scalar<string> owner ? owner.Data : null,
                                    entry.Entries.GetValueOrDefault("is_group_owned") is LlsdXml.Scalar<bool> { Data: true },
                                    ReadAttachmentNumber(resources, "memory") ?? 0,
                                    (int)(ReadAttachmentNumber(resources, "urls") ?? 0),
                                    ReadLandScriptVector(entry.Entries.GetValueOrDefault("location"))));
                            }
                        }

                        parcels.Add(new LandScriptParcel(
                            ReadAttachmentText(parcel, "name"),
                            (int?)ReadAttachmentNumber(parcel, "local_id"),
                            objects.AsReadOnly()));
                    }
                }
            }

            return new LandScriptResources(parcelId, memoryUsed, memoryAvailable, urlsUsed, urlsAvailable, parcels?.AsReadOnly());
        }

        private static Guid ReadLandScriptGuid(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<Guid> uuid => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParse(text.Data, out var parsed) => parsed,
                _ => Guid.Empty,
            };
        }

        /// <summary>ll_vector3_from_sd: a three-element array of reals.</summary>
        private static Vector3? ReadLandScriptVector(LlsdXml.Value? value)
        {
            if (value is not LlsdXml.Array { Items.Count: >= 3 } array)
            {
                return null;
            }

            static float Component(LlsdXml.Value item) => item switch
            {
                LlsdXml.Scalar<double> real => (float)real.Data,
                LlsdXml.Scalar<int> integer => integer.Data,
                LlsdXml.Scalar<long> integer => integer.Data,
                _ => 0f,
            };

            return new Vector3(Component(array.Items[0]), Component(array.Items[1]), Component(array.Items[2]));
        }
    }
}
