using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>
    /// The resident's stored experience permission changed; the applied value is the server's permission
    /// (<c>Allow</c>, <c>Block</c> or <c>Forget</c>). This mirrors the viewer's
    /// <c>experience_permission</c> pump, which the environment listener uses to clear an experience's
    /// pushed sky/water instantly (Block) or over one second (Forget) (llenvironment.cpp:2612-2621).
    /// </summary>
    public sealed record ExperiencePermissionChangedEvent(Guid ExperienceId, string Permission) : ClientEvent;

    internal sealed partial class ClientSession
    {
        /// <summary>Reads one experience through the GetExperienceInfo capability.</summary>
        public async Task<ExperienceRow?> GetExperienceAsync(Guid experienceId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var row = await _services.CapabilitiesHttp!.GetExperienceAsync(context.Grants, experienceId, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return row;
        }

        /// <summary>Reads multiple experiences through the batched GetExperienceInfo query.</summary>
        public async Task<IReadOnlyList<ExperienceRow>> GetExperiencesAsync(IReadOnlyList<Guid> experienceIds, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var rows = await _services.CapabilitiesHttp!.GetExperiencesAsync(context.Grants, experienceIds, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return rows;
        }

        /// <summary>
        /// Saves an edited experience profile through UpdateExperience and returns the server map with any removed fields.
        /// </summary>
        public async Task<LlsdXml.Map> UpdateExperienceAsync(Guid experienceId, IReadOnlyDictionary<string, LlsdXml.Value> fields, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var updated = await (_services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured."))
                .UpdateExperienceAsync(context.Grants, experienceId, fields, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return updated;
        }

        /// <summary>Reads the allowed, blocked and owned experience lists.</summary>
        public async Task<Protocol.Http.GridHttp.ExperienceIdLists> GetAllowedExperiencesAsync(CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var lists = await _services.CapabilitiesHttp!.GetAllowedExperiencesAsync(context.Grants, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return lists;
        }

        /// <summary>Reads the experiences this agent owns or contributes to.</summary>
        public Task<IReadOnlyList<Guid>> GetAgentExperiencesAsync(CancellationToken token)
        {
            return WithExperienceIdsAsync((http, grants, ct) => http.GetAgentExperiencesAsync(grants, ct), token);
        }

        /// <summary>Reads the owned experiences and whether the service offers acquiring one.</summary>
        public async Task<GridHttp.AgentExperienceAcquireResult> GetAgentExperienceStateAsync(CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var state = await _services.CapabilitiesHttp!.GetAgentExperienceStateAsync(context.Grants, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return state;
        }

        /// <summary>Reads the experiences this agent administers.</summary>
        public Task<IReadOnlyList<Guid>> GetAdminExperiencesAsync(CancellationToken token)
        {
            return WithExperienceIdsAsync((http, grants, ct) => http.GetAdminExperiencesAsync(grants, ct), token);
        }

        /// <summary>Reads the experiences this agent contributes to.</summary>
        public Task<IReadOnlyList<Guid>> GetCreatorExperiencesAsync(CancellationToken token)
        {
            return WithExperienceIdsAsync((http, grants, ct) => http.GetCreatorExperiencesAsync(grants, ct), token);
        }

        /// <summary>Reads the estate experience lists for the current region.</summary>
        public async Task<GridHttp.RegionExperienceSettings> GetRegionExperiencesAsync(CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var settings = await _services.CapabilitiesHttp!.GetRegionExperiencesAsync(context.Grants, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return settings;
        }

        /// <summary>Replaces the estate experience lists. This writes shared estate configuration.</summary>
        public async Task<GridHttp.RegionExperienceSettings> UpdateRegionExperiencesAsync(IReadOnlyList<Guid> allowed,
            IReadOnlyList<Guid> blocked, IReadOnlyList<Guid> trusted, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var settings = await _services.CapabilitiesHttp!.UpdateRegionExperiencesAsync(context.Grants, allowed, blocked, trusted, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return settings;
        }

        /// <summary>Reads the experiences a group owns.</summary>
        public async Task<IReadOnlyList<Guid>> GetGroupExperiencesAsync(Guid groupId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ids = await _services.CapabilitiesHttp!.GetGroupExperiencesAsync(context.Grants, groupId, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return ids;
        }

        /// <summary>Reads this agent's preference for one experience.</summary>
        public async Task<string?> GetExperiencePreferenceAsync(Guid experienceId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var permission = await _services.CapabilitiesHttp!.GetExperiencePreferenceAsync(context.Grants, experienceId, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return permission;
        }

        /// <summary>Writes this agent's preference for one experience and returns the applied permission.</summary>
        public async Task<string> SetExperiencePreferenceAsync(Guid experienceId, string permission, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var applied = await _services.CapabilitiesHttp!.SetExperiencePreferenceAsync(context.Grants, experienceId, permission, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            _events.TryWrite(new ExperiencePermissionChangedEvent(experienceId, applied));
            return applied;
        }

        /// <summary>Forgets this agent's preference for one experience and returns the applied permission.</summary>
        public async Task<string> ForgetExperiencePreferenceAsync(Guid experienceId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var applied = await _services.CapabilitiesHttp!.ForgetExperiencePreferenceAsync(context.Grants, experienceId, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            _events.TryWrite(new ExperiencePermissionChangedEvent(experienceId, applied));
            return applied;
        }

        /// <summary>Acquires a new experience. The service may charge for the acquisition.</summary>
        public async Task<GridHttp.AgentExperienceAcquireResult> AcquireExperienceAsync(CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var result = await _services.CapabilitiesHttp!.AcquireAgentExperienceAsync(context.Grants, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return result;
        }

        /// <summary>Reads whether this agent administers an experience.</summary>
        public async Task<bool> IsExperienceAdminAsync(Guid experienceId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var admin = await _services.CapabilitiesHttp!.IsExperienceAdminAsync(context.Grants, experienceId, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return admin;
        }

        /// <summary>Reads whether this agent contributes to an experience.</summary>
        public async Task<bool> IsExperienceContributorAsync(Guid experienceId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var contributor = await _services.CapabilitiesHttp!.IsExperienceContributorAsync(context.Grants, experienceId, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return contributor;
        }
        private async Task<IReadOnlyList<Guid>> WithExperienceIdsAsync(Func<GridHttp, RegionCapabilities, CancellationToken, Task<IReadOnlyList<Guid>>> read, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ids = await read(_services.CapabilitiesHttp!, context.Grants, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return ids;
        }
        /// <summary>Searches experiences through the FindExperienceByName capability.</summary>
        public async Task<IReadOnlyList<ExperienceRow>> FindExperiencesAsync(string query, int page, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var rows = await _services.CapabilitiesHttp!.FindExperiencesAsync(context.Grants, query, page, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return rows;
        }
    }
}
