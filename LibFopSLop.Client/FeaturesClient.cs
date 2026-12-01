using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    public sealed record SimulatorFeaturesReceivedEvent(SimulatorFeatures Features) : ClientEvent;

    public sealed record SimulatorFeaturesUnavailableEvent(string Code) : ClientEvent;

    public sealed class FeaturesClient
    {
        private readonly SecondLifeClient _client;

        internal FeaturesClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>Latest parsed region features, or null before arrival or when the region does not provide them.</summary>
        public SimulatorFeatures? Current
        {
            get
            {
                return _client.GetConnectedSession().GetRegionFeatures();
            }
        }

        /// <summary>Waits for the region feature document requested after the seed grant.</summary>
        public Task<SimulatorFeatures> GetAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetSimulatorFeaturesAsync(cancellationToken);
        }

        /// <summary>Refetches the region feature document and publishes the result.</summary>
        public Task<SimulatorFeatures> RefreshAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().RefreshSimulatorFeaturesAsync(cancellationToken);
        }

        /// <summary>
        /// Reads the region's pathfinding characters through the CharacterProperties capability
        /// (llpathfindingmanager.cpp:667-692). Each row carries the pathfinding object fields (name, description,
        /// owner, group flag, position) plus cpu_time, horizontal, length and radius; malformed rows are skipped.
        /// </summary>
        public Task<IReadOnlyList<PathfindingCharacter>> GetPathfindingCharactersAsync(
            CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetPathfindingCharactersAsync(cancellationToken);
        }

        /// <summary>Latest can_modify_navmesh value, or null before an AgentState answer or AgentStateUpdate event.</summary>
        public bool? CanModifyNavmesh => _client.GetConnectedSession().CanModifyNavmesh;

        /// <summary>
        /// Reads the region's object linksets through the RegionObjects capability (llpathfindingmanager.cpp:596-628;
        /// llpathfindinglinksetlist.cpp:199-210), including land impact, modifiability, script flag, phantom/category
        /// use and the four walkability coefficients.
        /// </summary>
        public Task<IReadOnlyList<PathfindingLinkset>> GetPathfindingLinksetsAsync(
            CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetPathfindingLinksetsAsync(cancellationToken);
        }

        /// <summary>
        /// Writes linkset use and walkability through ObjectNavMeshProperties (llpathfindingmanager.cpp:271-320).
        /// Each update is diffed against a fresh RegionObjects read, so only changed fields are PUT; supplied
        /// coefficients are clamped to 0-100.
        /// </summary>
        public Task SetPathfindingLinksetsAsync(IReadOnlyList<PathfindingLinksetUpdate> updates,
            CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SetPathfindingLinksetsAsync(updates, cancellationToken);
        }

        /// <summary>
        /// Reads the region's terrain linkset from TerrainNavMeshProperties (llpathfindingmanager.cpp:632-664): the
        /// phantom/category use, can_be_volume and the four walkability coefficients.
        /// </summary>
        public Task<PathfindingTerrainLinkset> GetPathfindingTerrainLinksetAsync(
            CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetPathfindingTerrainLinksetAsync(cancellationToken);
        }

        /// <summary>
        /// Changes terrain walkability through TerrainNavMeshProperties. The viewer's terrain encode skips the
        /// use/category fields, so only supplied coefficients that differ from a fresh read are PUT, clamped 0-100.
        /// </summary>
        public Task SetPathfindingTerrainLinksetAsync(int? walkabilityA = null, int? walkabilityB = null,
            int? walkabilityC = null, int? walkabilityD = null, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SetPathfindingTerrainLinksetAsync(walkabilityA, walkabilityB,
                walkabilityC, walkabilityD, cancellationToken);
        }

        /// <summary>Latest navmesh status, or null before a NavMeshGenerationStatus read or NavMeshStatusUpdate event.</summary>
        public NavMeshStatus? CurrentNavMeshStatus => _client.GetConnectedSession().NavMeshStatus;

        /// <summary>
        /// Reads the navmesh build status through NavMeshGenerationStatus (llpathfindingmanager.cpp:452-539) and
        /// publishes NavMeshStatusChangedEvent. Later NavMeshStatusUpdate events update the same cache and event.
        /// </summary>
        public Task<NavMeshStatus> GetNavMeshStatusAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetNavMeshStatusAsync(cancellationToken);
        }

        /// <summary>
        /// Requests a navmesh rebuild by POSTing {"command": "rebuild"} to NavMeshGenerationStatus
        /// (llpathfindingmanager.cpp:567-590). Returns false when the capability is missing or the request fails,
        /// matching the viewer's rebake callback.
        /// </summary>
        public Task<bool> RebakeNavMeshAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().RebakeNavMeshAsync(cancellationToken);
        }

        /// <summary>
        /// GETs the AgentState capability for can_modify_navmesh and publishes AgentStateChangedEvent
        /// (llpathfindingmanager.cpp:539-565). A missing capability or HTTP failure reports false, as the viewer does.
        /// Later AgentStateUpdate EventQueueGet events update the same value and event.
        /// </summary>
        public Task<bool> GetAgentStateAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetAgentStateAsync(cancellationToken);
        }
    }
}
