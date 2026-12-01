using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>
    /// Published when the AgentState capability answer or the AgentStateUpdate EventQueueGet event reports whether
    /// this agent may rebake the region navmesh.
    /// </summary>
    public sealed record AgentStateChangedEvent(bool CanModifyNavmesh) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private bool? _canModifyNavmesh;

        internal bool? CanModifyNavmesh => _canModifyNavmesh;

        /// <summary>
        /// GETs the AgentState capability for can_modify_navmesh (LLPathfindingManager::navAgentStateRequestCoro,
        /// llpathfindingmanager.cpp:539-565). The viewer treats a failed request as false, so a missing capability or
        /// HTTP failure returns false instead of throwing.
        /// </summary>
        internal async Task<bool> GetAgentStateAsync(CancellationToken token)
        {
            var canModify = false;
            try
            {
                var reply = await SendCapabilityAsync("AgentState", HttpMethod.Get, token, null, null, null)
                    .ConfigureAwait(false);
                canModify = reply.ReadLlsdXml() is LlsdXml.Map map
                    && map.Entries.GetValueOrDefault("can_modify_navmesh") is LlsdXml.Scalar<bool> flag
                    && flag.Data;
            }
            catch (GridException)
            {
            }

            SetAgentState(canModify);
            return canModify;
        }

        /// <summary>The EventQueueGet AgentStateUpdate body carries the same can_modify_navmesh boolean (llpathfindingmanager.cpp:823-835).</summary>
        internal void ObserveAgentStateUpdate(LlsdXml.Value body)
        {
            if (body is LlsdXml.Map map
                && map.Entries.GetValueOrDefault("can_modify_navmesh") is LlsdXml.Scalar<bool> flag)
            {
                SetAgentState(flag.Data);
            }
        }

        private void SetAgentState(bool canModify)
        {
            _canModifyNavmesh = canModify;
            _events.TryWrite(new AgentStateChangedEvent(canModify));
        }
    }
}
