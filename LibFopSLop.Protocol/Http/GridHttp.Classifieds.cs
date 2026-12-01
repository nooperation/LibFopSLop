namespace LibFopSLop.Protocol.Http
{
    /// <summary>The six click counters SearchStatRequest returns (llpanelclassified.cpp:207-217).</summary>
    public sealed record ClassifiedStats(int TeleportClicks, int MapClicks, int ProfileClicks, int SearchTeleportClicks, int SearchMapClicks, int SearchProfileClicks);

    public sealed partial class GridHttp
    {
        /// <summary>Reads a classified's click counters through SearchStatRequest.</summary>
        public async Task<ClassifiedStats> GetClassifiedStatsAsync(RegionCapabilities grants, Guid classifiedId, CancellationToken token)
        {
            if (classifiedId == Guid.Empty)
            {
                throw new ArgumentException("A classified id is required.", nameof(classifiedId));
            }

            var body = Body(new Dictionary<string, LlsdXml.Value>
            {
                ["classified_id"] = new LlsdXml.Scalar<Guid>(classifiedId),
            });
            var response = await SendCapabilityAsync(grants, "SearchStatRequest", HttpMethod.Post, token, body, LlsdXml.MediaType)
                .ConfigureAwait(false);
            if (response.ReadLlsdXml() is not LlsdXml.Map map)
            {
                throw InvalidCapability(response.Status);
            }

            return new ClassifiedStats(
                Integer(map, "teleport_clicks"),
                Integer(map, "map_clicks"),
                Integer(map, "profile_clicks"),
                Integer(map, "search_teleport_clicks"),
                Integer(map, "search_map_clicks"),
                Integer(map, "search_profile_clicks"));
        }

        /// <summary>
        /// Reports a classified click through SearchStatTracking. Type is "teleport", "map" or "profile"
        /// (llpanelclassified.cpp:537-548).
        /// </summary>
        public async Task TrackClassifiedClickAsync(
            RegionCapabilities grants,
            string type,
            bool fromSearch,
            Guid classifiedId,
            Guid parcelId,
            (double X, double Y, double Z) destination,
            string regionName,
            CancellationToken token)
        {
            if (type is not ("teleport" or "map" or "profile"))
            {
                throw new ArgumentOutOfRangeException(nameof(type), type, "Use teleport, map or profile.");
            }

            ArgumentNullException.ThrowIfNull(regionName);
            var body = Body(new Dictionary<string, LlsdXml.Value>
            {
                ["type"] = new LlsdXml.Scalar<string>(type),
                ["from_search"] = new LlsdXml.Scalar<bool>(fromSearch),
                ["classified_id"] = new LlsdXml.Scalar<Guid>(classifiedId),
                ["parcel_id"] = new LlsdXml.Scalar<Guid>(parcelId),
                ["dest_pos_global"] = new LlsdXml.Array(
                [
                    new LlsdXml.Scalar<double>(destination.X),
                    new LlsdXml.Scalar<double>(destination.Y),
                    new LlsdXml.Scalar<double>(destination.Z),
                ]),
                ["region_name"] = new LlsdXml.Scalar<string>(regionName),
            });
            await SendCapabilityAsync(grants, "SearchStatTracking", HttpMethod.Post, token, body, LlsdXml.MediaType)
                .ConfigureAwait(false);
        }

        private static int Integer(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<int> value => value.Data,
                _ => 0,
            };
        }
    }
}
