using System.Globalization;
using System.Text;

namespace LibFopSLop.Protocol.Http
{
    /// <summary>
    /// A region's AvatarRenderInfo answer (llavatarrenderinfoaccountant.cpp:119-189): the complexity other viewers
    /// reported for each avatar, and how many of the viewers reporting on this agent render it over their limit.
    /// The counts are null when the region left either one out.
    /// </summary>
    public sealed record AvatarRenderInfoReport(IReadOnlyDictionary<Guid, int> Weights, int? ReportingCount, int? OverLimitCount);

    /// <summary>One avatar's entry in an AvatarRenderInfo POST: our computed complexity and whether we jelly-doll it.</summary>
    public readonly record struct AvatarRenderInfoEntry(int Weight, bool TooComplex);

    public sealed partial class GridHttp
    {
        /// <summary>GETs the region's reported complexities and the over-limit counts for the agent.</summary>
        public async Task<AvatarRenderInfoReport> GetAvatarRenderInfoAsync(RegionCapabilities grants, CancellationToken token)
        {
            var response = await SendCapabilityAsync(grants, "AvatarRenderInfo", HttpMethod.Get, token, null, null).ConfigureAwait(false);
            if (response.ReadLlsdXml() is not LlsdXml.Map map)
            {
                throw InvalidCapability(response.Status);
            }

            var weights = new Dictionary<Guid, int>();
            if (Field(map, "agents") is LlsdXml.Map agents)
            {
                foreach (var (key, value) in agents.Entries)
                {
                    if (Guid.TryParse(key, out var agentId) && value is LlsdXml.Map info && Field(info, "weight") is { } weight)
                    {
                        weights[agentId] = ReadInteger(weight);
                    }
                }
            }

            var reporting = Field(map, "reportinglimit");
            var overLimit = Field(map, "overlimit");
            return reporting is null || overLimit is null
                ? new AvatarRenderInfoReport(weights, null, null)
                : new AvatarRenderInfoReport(weights, ReadInteger(reporting), ReadInteger(overLimit));
        }

        /// <summary>
        /// POSTs our complexities for the region's avatars as <c>{agents: {id: {weight, tooComplex}}}</c> (:226-266). Weights
        /// are clamped to S32 as upstream. Returns the region's error text when it answers with an <c>error</c> map.
        /// </summary>
        public async Task<string?> PostAvatarRenderInfoAsync(RegionCapabilities grants, IReadOnlyDictionary<Guid, AvatarRenderInfoEntry> agents, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(agents);
            var entries = new Dictionary<string, LlsdXml.Value>(agents.Count, StringComparer.Ordinal);
            foreach (var (agentId, entry) in agents)
            {
                if (agentId == Guid.Empty || entry.Weight <= 0)
                {
                    continue;
                }

                entries[agentId.ToString("D", CultureInfo.InvariantCulture)] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
                {
                    ["weight"] = new LlsdXml.Scalar<int>(entry.Weight),
                    ["tooComplex"] = new LlsdXml.Scalar<bool>(entry.TooComplex),
                });
            }

            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["agents"] = new LlsdXml.Map(entries),
            })));
            var response = await SendCapabilityAsync(grants, "AvatarRenderInfo", HttpMethod.Post, token, body, LlsdXml.MediaType).ConfigureAwait(false);
            if (response.ReadLlsdXml() is LlsdXml.Map map && Field(map, "error") is LlsdXml.Map error)
            {
                var identifier = Field(error, "identifier") is LlsdXml.Scalar<string> id ? id.Data : string.Empty;
                var message = Field(error, "message") is LlsdXml.Scalar<string> text ? text.Data : string.Empty;
                return $"{identifier}: {message}";
            }

            return null;
        }
    }
}
