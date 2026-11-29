using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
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

        /// <summary>Reads the experiences the current region allows.</summary>
        public Task<IReadOnlyList<Guid>> GetRegionExperiencesAsync(CancellationToken token)
        {
            return WithExperienceIdsAsync((http, grants, ct) => http.GetRegionExperiencesAsync(grants, ct), token);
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

        /// <summary>Writes this agent's preference for one experience.</summary>
        public async Task SetExperiencePreferenceAsync(Guid experienceId, string permission, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _services.CapabilitiesHttp!.SetExperiencePreferenceAsync(context.Grants, experienceId, permission, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
        }

        /// <summary>Forgets this agent's preference for one experience.</summary>
        public async Task ForgetExperiencePreferenceAsync(Guid experienceId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _services.CapabilitiesHttp!.ForgetExperiencePreferenceAsync(context.Grants, experienceId, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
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