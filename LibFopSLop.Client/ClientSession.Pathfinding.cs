using System.Numerics;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>
    /// One pathfinding character from the CharacterProperties capability: the base pathfinding object fields plus
    /// the character's CPU time and footprint (llpathfindingobject.cpp:145-175; llpathfindingcharacter.cpp:83-105).
    /// </summary>
    public sealed record PathfindingCharacter(Guid Id, string Name, string Description, Guid OwnerId, bool OwnerIsGroup, Vector3 Position, float CpuTime, bool Horizontal, float Length, float Radius);

    /// <summary>
    /// One pathfinding linkset from the RegionObjects capability: the pathfinding object fields plus the land
    /// impact, modifiability, script flag, phantom/category use and walkability coefficients (llpathfindinglinkset.cpp).
    /// </summary>
    public sealed record PathfindingLinkset(
        Guid Id,
        string Name,
        string Description,
        Guid OwnerId,
        bool OwnerIsGroup,
        Vector3 Position,
        int LandImpact,
        bool Modifiable,
        bool? IsScripted,
        bool Phantom,
        int NavMeshCategory,
        bool CanBeVolume,
        int WalkabilityA,
        int WalkabilityB,
        int WalkabilityC,
        int WalkabilityD)
    {
        public PathfindingLinksetUse Use => PathfindingLinksetUses.From(Phantom, NavMeshCategory);
    }

    /// <summary>The viewer's linkset use states (LLPathfindingLinkset::ELinksetUse).</summary>
    public enum PathfindingLinksetUse
    {
        Unknown,
        Walkable,
        StaticObstacle,
        DynamicObstacle,
        MaterialVolume,
        ExclusionVolume,
        DynamicPhantom,
    }

    /// <summary>The navmesh build state reported by NavMeshGenerationStatus and NavMeshStatusUpdate.</summary>
    public enum NavMeshBuildStatus
    {
        Complete,
        Pending,
        Building,
        Repending,
    }

    /// <summary>A region navmesh status: region id, build version and build state (llpathfindingnavmeshstatus.cpp:37-150).</summary>
    public sealed record NavMeshStatus(Guid RegionId, uint Version, NavMeshBuildStatus Status);

    /// <summary>
    /// Published when a navmesh status is read from NavMeshGenerationStatus or pushed by the NavMeshStatusUpdate
    /// EventQueueGet event.
    /// </summary>
    public sealed record NavMeshStatusChangedEvent(NavMeshStatus Status) : ClientEvent;

    /// <summary>
    /// The region's terrain linkset from TerrainNavMeshProperties: phantom/category use plus can_be_volume and the
    /// four walkability coefficients (LLPathfindingLinkset terrain constructor, llpathfindinglinkset.cpp:60-105).
    /// </summary>
    public sealed record PathfindingTerrainLinkset(PathfindingLinksetUse Use, bool CanBeVolume, int WalkabilityA, int WalkabilityB, int WalkabilityC, int WalkabilityD);

    /// <summary>
    /// One requested linkset change for the ObjectNavMeshProperties PUT. Supplied coefficients are compared with the
    /// current linkset and only changed fields are sent, matching LLPathfindingLinkset::encodeAlteredFields.
    /// </summary>
    public sealed record PathfindingLinksetUpdate(Guid Id, PathfindingLinksetUse Use, int? WalkabilityA = null, int? WalkabilityB = null, int? WalkabilityC = null, int? WalkabilityD = null);

    internal static class PathfindingLinksetUses
    {
        /// <summary>LLPathfindingLinkset::getLinksetUse: phantom plus 0=include, 1=exclude, 2=ignore.</summary>
        internal static PathfindingLinksetUse From(bool phantom, int category)
        {
            return (phantom, category) switch
            {
                (false, 0) => PathfindingLinksetUse.Walkable,
                (false, 1) => PathfindingLinksetUse.StaticObstacle,
                (false, 2) => PathfindingLinksetUse.DynamicObstacle,
                (true, 0) => PathfindingLinksetUse.MaterialVolume,
                (true, 1) => PathfindingLinksetUse.ExclusionVolume,
                (true, 2) => PathfindingLinksetUse.DynamicPhantom,
                _ => PathfindingLinksetUse.Unknown,
            };
        }

        internal static (bool Phantom, int Category) ToFields(PathfindingLinksetUse use)
        {
            return use switch
            {
                PathfindingLinksetUse.Walkable => (false, 0),
                PathfindingLinksetUse.StaticObstacle => (false, 1),
                PathfindingLinksetUse.DynamicObstacle => (false, 2),
                PathfindingLinksetUse.MaterialVolume => (true, 0),
                PathfindingLinksetUse.ExclusionVolume => (true, 1),
                PathfindingLinksetUse.DynamicPhantom => (true, 2),
                _ => throw new ArgumentOutOfRangeException(nameof(use), use, "A concrete linkset use is required."),
            };
        }
    }

    internal sealed partial class ClientSession
    {
        private NavMeshStatus? _navMeshStatus;

        internal NavMeshStatus? NavMeshStatus => _navMeshStatus;
        /// <summary>
        /// GETs the region's pathfinding characters (LLPathfindingManager::charactersCoro,
        /// llpathfindingmanager.cpp:667-692). The response is a map keyed by character UUID.
        /// </summary>
        internal async Task<IReadOnlyList<PathfindingCharacter>> GetPathfindingCharactersAsync(CancellationToken token)
        {
            var reply = await SendCapabilityAsync("CharacterProperties", HttpMethod.Get, token, null, null, null)
                .ConfigureAwait(false);
            var document = reply.ReadLlsdXml();
            if (document is LlsdXml.Undefined)
            {
                // A region without pathfinding characters answers <llsd><undef /></llsd>; the viewer builds an
                // empty LLPathfindingCharacterList from an empty result (llpathfindingmanager.cpp:667-692).
                return Array.Empty<PathfindingCharacter>();
            }

            if (document is not LlsdXml.Map map)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, reply.Status);
            }

            var characters = new List<PathfindingCharacter>(map.Entries.Count);
            foreach (var (key, value) in map.Entries)
            {
                if (value is not LlsdXml.Map data
                    || Guid.TryParseExact(key, "D", out var id) == false
                    || id == Guid.Empty)
                {
                    continue;
                }

                characters.Add(new PathfindingCharacter(
                    id,
                    ReadPathfindingText(data, "name"),
                    ReadPathfindingText(data, "description"),
                    ReadPathfindingId(data, "owner"),
                    ReadPathfindingBool(data, "owner_is_group"),
                    ReadPathfindingPosition(data),
                    (float)(ReadPathfindingReal(data, "cpu_time") ?? 0),
                    ReadPathfindingBool(data, "horizontal"),
                    (float)(ReadPathfindingReal(data, "length") ?? 0),
                    (float)(ReadPathfindingReal(data, "radius") ?? 0)));
            }

            return characters.AsReadOnly();
        }

        /// <summary>
        /// GETs the region's object linksets through RegionObjects (LLPathfindingManager::linksetObjectsCoro,
        /// llpathfindingmanager.cpp:596-628; llpathfindinglinksetlist.cpp:199-210). The response is a map keyed by
        /// linkset UUID; empty maps are ignored.
        /// </summary>
        internal async Task<IReadOnlyList<PathfindingLinkset>> GetPathfindingLinksetsAsync(CancellationToken token)
        {
            var reply = await SendCapabilityAsync("RegionObjects", HttpMethod.Get, token, null, null, null)
                .ConfigureAwait(false);
            var document = reply.ReadLlsdXml();
            if (document is LlsdXml.Undefined)
            {
                // A region without pathfinding data answers <llsd><undef /></llsd>; the viewer builds an empty
                // LLPathfindingLinksetList from an empty result (llpathfindingmanager.cpp:596-628).
                return Array.Empty<PathfindingLinkset>();
            }

            if (document is not LlsdXml.Map map)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, reply.Status);
            }

            var linksets = new List<PathfindingLinkset>(map.Entries.Count);
            foreach (var (key, value) in map.Entries)
            {
                if (value is not LlsdXml.Map data
                    || data.Entries.Count == 0
                    || Guid.TryParseExact(key, "D", out var id) == false
                    || id == Guid.Empty)
                {
                    continue;
                }

                linksets.Add(new PathfindingLinkset(
                    id,
                    ReadPathfindingText(data, "name"),
                    ReadPathfindingText(data, "description"),
                    ReadPathfindingId(data, "owner"),
                    ReadPathfindingBool(data, "owner_is_group"),
                    ReadPathfindingPosition(data),
                    (int)(ReadPathfindingReal(data, "landimpact") ?? 0),
                    ReadPathfindingBoolOrDefault(data, "modifiable", true),
                    ReadPathfindingNullableBool(data, "is_scripted"),
                    ReadPathfindingBool(data, "phantom"),
                    (int)(ReadPathfindingReal(data, "navmesh_category") ?? 2),
                    ReadPathfindingBoolOrDefault(data, "can_be_volume", true),
                    (int)(ReadPathfindingReal(data, "A") ?? 0),
                    (int)(ReadPathfindingReal(data, "B") ?? 0),
                    (int)(ReadPathfindingReal(data, "C") ?? 0),
                    (int)(ReadPathfindingReal(data, "D") ?? 0)));
            }

            return linksets.AsReadOnly();
        }

        /// <summary>
        /// PUTs linkset changes to ObjectNavMeshProperties (LLPathfindingManager::requestSetLinksets,
        /// llpathfindingmanager.cpp:271-320; LLPathfindingLinkset::encodeAlteredFields, llpathfindinglinkset.cpp:156-198).
        /// Each linkset is diffed against a fresh RegionObjects read, and only the changed phantom/category and
        /// coefficient fields are sent. Coefficients are clamped to 0-100 as the viewer does.
        /// </summary>
        internal async Task SetPathfindingLinksetsAsync(IReadOnlyList<PathfindingLinksetUpdate> updates, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(updates);
            if (updates.Count == 0)
            {
                return;
            }

            foreach (var update in updates)
            {
                ArgumentOutOfRangeException.ThrowIfEqual(update.Id, Guid.Empty);
                _ = PathfindingLinksetUses.ToFields(update.Use);
            }

            var current = await GetPathfindingLinksetsAsync(token).ConfigureAwait(false);
            var body = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal);
            foreach (var update in updates)
            {
                var existing = current.FirstOrDefault(linkset => linkset.Id == update.Id);
                if (existing is null)
                {
                    throw new GridException(GridErrorCode.InvalidCapabilityResponse);
                }

                var fields = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal);
                var (phantom, category) = PathfindingLinksetUses.ToFields(update.Use);
                if (update.Use != existing.Use && (existing.CanBeVolume || update.Use is not (PathfindingLinksetUse.MaterialVolume or PathfindingLinksetUse.ExclusionVolume)))
                {
                    if (existing.Modifiable == true)
                    {
                        fields["phantom"] = new LlsdXml.Scalar<bool>(phantom);
                    }

                    fields["navmesh_category"] = new LlsdXml.Scalar<int>(category);
                }

                AddChangedCoefficient(fields, "A", update.WalkabilityA, existing.WalkabilityA);
                AddChangedCoefficient(fields, "B", update.WalkabilityB, existing.WalkabilityB);
                AddChangedCoefficient(fields, "C", update.WalkabilityC, existing.WalkabilityC);
                AddChangedCoefficient(fields, "D", update.WalkabilityD, existing.WalkabilityD);
                if (fields.Count > 0)
                {
                    body[update.Id.ToString("D")] = new LlsdXml.Map(fields);
                }
            }

            if (body.Count == 0)
            {
                return;
            }

            var bytes = System.Text.Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(body)));
            var response = await SendCapabilityAsync("ObjectNavMeshProperties", HttpMethod.Put, token, bytes, LlsdXml.MediaType, null).ConfigureAwait(false);
            if (response.Status is < 200 or >= 300)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }
        }

        /// <summary>
        /// GETs the navmesh status from NavMeshGenerationStatus (LLPathfindingManager::navMeshStatusRequestCoro,
        /// llpathfindingmanager.cpp:452-539): region id, version and pending/building/complete/repending state.
        /// </summary>
        internal async Task<NavMeshStatus> GetNavMeshStatusAsync(CancellationToken token)
        {
            var reply = await SendCapabilityAsync("NavMeshGenerationStatus", HttpMethod.Get, token, null, null, null)
                .ConfigureAwait(false);
            if (TryReadNavMeshStatus(reply.ReadLlsdXml(), out var status) == false)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, reply.Status);
            }

            SetNavMeshStatus(status);
            return status;
        }

        /// <summary>
        /// Requests a navmesh rebuild by POSTing {"command": "rebuild"} to NavMeshGenerationStatus
        /// (LLPathfindingManager::navMeshRebakeCoro, llpathfindingmanager.cpp:567-590). The viewer reports failure
        /// as a false callback, so a missing capability or HTTP failure returns false.
        /// </summary>
        internal async Task<bool> RebakeNavMeshAsync(CancellationToken token)
        {
            try
            {
                var body = LlsdXml.Write(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
                {
                    ["command"] = new LlsdXml.Scalar<string>("rebuild"),
                }));
                var response = await SendCapabilityAsync("NavMeshGenerationStatus", HttpMethod.Post, token, System.Text.Encoding.UTF8.GetBytes(body), LlsdXml.MediaType, null).ConfigureAwait(false);
                return response.Status is >= 200 and < 300;
            }
            catch (GridException)
            {
                return false;
            }
        }

        /// <summary>The EventQueueGet NavMeshStatusUpdate body carries region_id, version and status (llpathfindingmanager.cpp:823-835).</summary>
        internal void ObserveNavMeshStatusUpdate(LlsdXml.Value body)
        {
            if (TryReadNavMeshStatus(body, out var status) == true)
            {
                SetNavMeshStatus(status);
            }
        }

        private void SetNavMeshStatus(NavMeshStatus status)
        {
            _navMeshStatus = status;
            _events.TryWrite(new NavMeshStatusChangedEvent(status));
        }

        internal bool TryReadNavMeshStatus(LlsdXml.Value value, out NavMeshStatus status)
        {
            status = null!;
            if (value is not LlsdXml.Map map
                || map.Entries.GetValueOrDefault("version") is not LlsdXml.Scalar<int> version
                || version.Data < 0)
            {
                return false;
            }

            var buildStatus = map.Entries.GetValueOrDefault("status") switch
            {
                LlsdXml.Scalar<string> text when string.Equals(text.Data, "pending", StringComparison.OrdinalIgnoreCase) => NavMeshBuildStatus.Pending,
                LlsdXml.Scalar<string> text when string.Equals(text.Data, "building", StringComparison.OrdinalIgnoreCase) => NavMeshBuildStatus.Building,
                LlsdXml.Scalar<string> text when string.Equals(text.Data, "repending", StringComparison.OrdinalIgnoreCase) => NavMeshBuildStatus.Repending,
                // An unknown or missing status falls back to complete, matching LLPathfindingNavMeshStatus::parseStatus.
                _ => NavMeshBuildStatus.Complete,
            };
            var regionId = ReadPathfindingId(map, "region_id");
            if (regionId == Guid.Empty)
            {
                // The GET form may omit region_id; the viewer supplies the region UUID it queried.
                regionId = CurrentRegion?.RegionId ?? Guid.Empty;
            }

            status = new NavMeshStatus(regionId, (uint)version.Data, buildStatus);
            return true;
        }

        private static void AddChangedCoefficient(Dictionary<string, LlsdXml.Value> fields, string key, int? requested, int current)
        {
            if (requested is not { } value || value == current)
            {
                return;
            }

            fields[key] = new LlsdXml.Scalar<int>(Math.Clamp(value, 0, 100));
        }

        /// <summary>
        /// GETs the terrain linkset from TerrainNavMeshProperties (LLPathfindingManager::linksetTerrainCoro,
        /// llpathfindingmanager.cpp:632-664). Terrain data is a flat map rather than the UUID-keyed object map.
        /// </summary>
        internal async Task<PathfindingTerrainLinkset> GetPathfindingTerrainLinksetAsync(CancellationToken token)
        {
            var reply = await SendCapabilityAsync("TerrainNavMeshProperties", HttpMethod.Get, token, null, null, null)
                .ConfigureAwait(false);
            var document = reply.ReadLlsdXml();
            if (document is LlsdXml.Undefined)
            {
                // LLPathfindingLinkset's terrain constructor starts from unknown use and zero coefficients, so an
                // empty result is a valid "no pathfinding data" answer (llpathfindinglinkset.cpp:60-75,201-230).
                return new PathfindingTerrainLinkset(PathfindingLinksetUse.Unknown, false, 0, 0, 0, 0);
            }

            if (document is not LlsdXml.Map map)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, reply.Status);
            }

            var phantom = ReadPathfindingBool(map, "phantom");
            var use = map.Entries.ContainsKey("navmesh_category")
                ? PathfindingLinksetUses.From(phantom, (int)(ReadPathfindingReal(map, "navmesh_category") ?? 2))
                : PathfindingLinksetUse.Unknown;
            return new PathfindingTerrainLinkset(
                use,
                ReadPathfindingBool(map, "can_be_volume"),
                (int)(ReadPathfindingReal(map, "A") ?? 0),
                (int)(ReadPathfindingReal(map, "B") ?? 0),
                (int)(ReadPathfindingReal(map, "C") ?? 0),
                (int)(ReadPathfindingReal(map, "D") ?? 0));
        }

        /// <summary>
        /// PUTs terrain walkability changes to TerrainNavMeshProperties. LLPathfindingLinkset::encodeAlteredFields
        /// skips the use/category fields for terrain (the isTerrain guard), so only changed coefficients are sent.
        /// </summary>
        internal async Task SetPathfindingTerrainLinksetAsync(int? walkabilityA, int? walkabilityB, int? walkabilityC, int? walkabilityD, CancellationToken token)
        {
            var current = await GetPathfindingTerrainLinksetAsync(token).ConfigureAwait(false);
            var fields = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal);
            AddChangedCoefficient(fields, "A", walkabilityA, current.WalkabilityA);
            AddChangedCoefficient(fields, "B", walkabilityB, current.WalkabilityB);
            AddChangedCoefficient(fields, "C", walkabilityC, current.WalkabilityC);
            AddChangedCoefficient(fields, "D", walkabilityD, current.WalkabilityD);
            if (fields.Count == 0)
            {
                return;
            }

            var bytes = System.Text.Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(fields)));
            var response = await SendCapabilityAsync("TerrainNavMeshProperties", HttpMethod.Put, token, bytes, LlsdXml.MediaType, null).ConfigureAwait(false);
            if (response.Status is < 200 or >= 300)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }
        }

        private static string ReadPathfindingText(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) is LlsdXml.Scalar<string> text ? text.Data : string.Empty;
        }

        private static Guid ReadPathfindingId(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<Guid> uuid => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var parsed) == true => parsed,
                _ => Guid.Empty,
            };
        }

        private static bool ReadPathfindingBool(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) is LlsdXml.Scalar<bool> flag && flag.Data;
        }

        private static bool ReadPathfindingBoolOrDefault(LlsdXml.Map map, string key, bool fallback)
        {
            return map.Entries.GetValueOrDefault(key) is LlsdXml.Scalar<bool> flag ? flag.Data : fallback;
        }

        private static bool? ReadPathfindingNullableBool(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) is LlsdXml.Scalar<bool> flag ? flag.Data : null;
        }

        private static double? ReadPathfindingReal(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<double> real => real.Data,
                LlsdXml.Scalar<int> number => number.Data,
                _ => null,
            };
        }

        private static Vector3 ReadPathfindingPosition(LlsdXml.Map map)
        {
            if (map.Entries.GetValueOrDefault("position") is not LlsdXml.Array position
                || position.Items.Count < 3)
            {
                return Vector3.Zero;
            }

            var values = new float[3];
            for (var index = 0; index < 3; index++)
            {
                values[index] = position.Items[index] switch
                {
                    LlsdXml.Scalar<double> real => (float)real.Data,
                    LlsdXml.Scalar<int> number => number.Data,
                    _ => 0,
                };
            }

            return new Vector3(values[0], values[1], values[2]);
        }
    }
}
