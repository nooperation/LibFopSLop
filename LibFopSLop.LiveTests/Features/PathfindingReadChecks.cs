using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    internal static class PathfindingReadChecks
    {
        /// <summary>
        /// Read-only pathfinding capability checks. AgentState and NavMeshGenerationStatus are granted on ordinary
        /// regions; CharacterProperties, RegionObjects and TerrainNavMeshProperties only exist on pathfinding-enabled
        /// regions, so they are exercised when granted and reported otherwise. On Omidyar (ordinary mainland) a normal
        /// resident reads can_modify_navmesh=false, matching the handshake estate flag; Sandbox Island reports true
        /// for the same account, so the check compares the library parse with a raw read instead of assuming rights.
        /// </summary>
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var granted = client.Capabilities.GetGranted();
            var results = new List<object>();

            if (granted.Contains("AgentState"))
            {
                // Compare the library's parsed answer with an independent raw read of the same capability, so the
                // check verifies the parse path on any region. Sandbox Island reports can_modify_navmesh=true for
                // this account even though the handshake does not mark it as an estate manager; Omidyar (ordinary
                // mainland) reports false, matching the handshake, so both values are logged rather than compared.
                var raw = await client.Capabilities.SendAsync("AgentState", HttpMethod.Get, token, null, null);
                var expected = LibFopSLop.Protocol.LlsdXml.Read(System.Xml.Linq.XDocument.Parse(raw.ReadText()))
                        is LibFopSLop.Protocol.LlsdXml.Map document
                    && document.Entries.GetValueOrDefault("can_modify_navmesh") is LibFopSLop.Protocol.LlsdXml.Scalar<bool> flag
                    && flag.Data;
                var canModify = await ReadAsync("AgentState", () => client.Features.GetAgentStateAsync(token));
                if (canModify != expected || client.Features.CanModifyNavmesh != canModify)
                {
                    throw new LiveCheckException("AgentStateParseMismatch");
                }

                var estateManager = client.Parcels.IsEstateManager;
                results.Add(new { capability = "AgentState", ok = true, canModifyNavmesh = canModify, estateManager });
                Write("AgentStateRead");
            }
            else
            {
                results.Add(new { capability = "AgentState", ok = false, reason = "NotGranted" });
            }

            if (granted.Contains("NavMeshGenerationStatus"))
            {
                var status = await ReadAsync("NavMeshGenerationStatus", () => client.Features.GetNavMeshStatusAsync(token));
                if (status.RegionId == Guid.Empty || Enum.IsDefined(status.Status) == false)
                {
                    throw new LiveCheckException("NavMeshStatusMalformed");
                }

                results.Add(new
                {
                    capability = "NavMeshGenerationStatus",
                    ok = true,
                    regionId = status.RegionId,
                    version = status.Version,
                    status = status.Status.ToString(),
                });
                Write("NavMeshStatusRead");
            }
            else
            {
                results.Add(new { capability = "NavMeshGenerationStatus", ok = false, reason = "NotGranted" });
            }

            if (granted.Contains("CharacterProperties"))
            {
                var characters = await ReadAsync("CharacterProperties", () => client.Features.GetPathfindingCharactersAsync(token));
                results.Add(new { capability = "CharacterProperties", ok = true, count = characters.Count, first = characters.FirstOrDefault()?.Name });
                Write("CharactersRead");
            }
            else
            {
                results.Add(new { capability = "CharacterProperties", ok = false, reason = "NotGranted" });
            }

            if (granted.Contains("RegionObjects"))
            {
                var linksets = await ReadAsync("RegionObjects", () => client.Features.GetPathfindingLinksetsAsync(token));
                results.Add(new { capability = "RegionObjects", ok = true, count = linksets.Count, owned = linksets.Count(linkset => linkset.OwnerId == client.Avatar.Id) });
                Write("LinksetsRead");
            }
            else
            {
                results.Add(new { capability = "RegionObjects", ok = false, reason = "NotGranted" });
            }

            if (granted.Contains("TerrainNavMeshProperties"))
            {
                var terrain = await ReadAsync("TerrainNavMeshProperties", () => client.Features.GetPathfindingTerrainLinksetAsync(token));
                results.Add(new { capability = "TerrainNavMeshProperties", ok = true, use = terrain.Use.ToString(), terrain.CanBeVolume });
                Write("TerrainRead");
            }
            else
            {
                results.Add(new { capability = "TerrainNavMeshProperties", ok = false, reason = "NotGranted" });
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "pathfinding",
                code = "PathfindingCapabilitiesRead",
                grantedCount = granted.Count,
                results,
            }));
        }

        /// <summary>Names the capability in a parse failure so the live output points at the right read.</summary>
        private static async Task<T> ReadAsync<T>(string capability, Func<Task<T>> read)
        {
            try
            {
                return await read();
            }
            catch (Exception error) when (error is GridException or RegionException)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "pathfinding",
                    code = "CapabilityReadFailed",
                    capability,
                    error = error.GetType().Name,
                    detail = error.ToString(),
                }));
                throw;
            }
        }

        private static void Write(string code)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "pathfinding", code }));
        }
    }
}
