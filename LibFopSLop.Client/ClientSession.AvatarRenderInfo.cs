using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>The AvatarRenderInfo GET for one connected region (0 = the agent's region).</summary>
        public Task<AvatarRenderInfoReport> GetAvatarRenderInfoAsync(ulong regionHandle, CancellationToken token)
        {
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            return WithRegionCapabilityAsync(regionHandle, (grants, ct) => http.GetAvatarRenderInfoAsync(grants, ct), token);
        }

        /// <summary>The AvatarRenderInfo POST for one connected region (0 = the agent's region); the region's error text or null.</summary>
        public Task<string?> PostAvatarRenderInfoAsync(ulong regionHandle, IReadOnlyDictionary<Guid, AvatarRenderInfoEntry> agents, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(agents);
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            return WithRegionCapabilityAsync(regionHandle, (grants, ct) => http.PostAvatarRenderInfoAsync(grants, agents, ct), token);
        }
    }
}
