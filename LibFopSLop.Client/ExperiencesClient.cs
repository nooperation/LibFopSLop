namespace LibFopSLop.Client
{
    /// <summary>Read-only access to the grid's experiences.</summary>
    public sealed class ExperiencesClient
    {
        private readonly SecondLifeClient _client;

        internal ExperiencesClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>
        /// Saves an edited experience profile through UpdateExperience. Fields use the experience service names
        /// (name, description, properties, maturity, extended_metadata, group_id, ...); public_id is added automatically.
        /// </summary>
        public Task<Protocol.LlsdXml.Map> UpdateAsync(Guid experienceId, IReadOnlyDictionary<string, Protocol.LlsdXml.Value> fields, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(experienceId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(fields);
            return _client.GetConnectedSession().UpdateExperienceAsync(experienceId, fields, cancellationToken);
        }

        /// <summary>Reads one experience by id through the GetExperienceInfo capability.</summary>
        public Task<Protocol.Http.ExperienceRow?> GetAsync(Guid experienceId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(experienceId, Guid.Empty);
            return _client.GetConnectedSession().GetExperienceAsync(experienceId, cancellationToken);
        }

        /// <summary>Reads up to 81 experiences per request, matching the viewer's batched public_id query.</summary>
        public Task<IReadOnlyList<Protocol.Http.ExperienceRow>> GetManyAsync(IReadOnlyList<Guid> experienceIds, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(experienceIds);
            return _client.GetConnectedSession().GetExperiencesAsync(experienceIds, cancellationToken);
        }

        /// <summary>Reads the allowed, blocked and owned experience lists (GetExperiences).</summary>
        public Task<Protocol.Http.GridHttp.ExperienceIdLists> GetAllowedAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetAllowedExperiencesAsync(cancellationToken);
        }

        /// <summary>Reads the experiences this resident owns or contributes to (AgentExperiences).</summary>
        public Task<IReadOnlyList<Guid>> GetAgentAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetAgentExperiencesAsync(cancellationToken);
        }

        /// <summary>Reads the owned experiences (AgentExperiences) and whether the service offers acquiring one.</summary>
        public Task<Protocol.Http.GridHttp.AgentExperienceAcquireResult> GetAgentStateAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetAgentExperienceStateAsync(cancellationToken);
        }

        /// <summary>Reads the experiences this resident administers (GetAdminExperiences).</summary>
        public Task<IReadOnlyList<Guid>> GetAdminAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetAdminExperiencesAsync(cancellationToken);
        }

        /// <summary>Reads the experiences this resident contributes to (GetCreatorExperiences).</summary>
        public Task<IReadOnlyList<Guid>> GetCreatorAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetCreatorExperiencesAsync(cancellationToken);
        }

        /// <summary>Reads the estate experience lists for the current region (RegionExperiences).</summary>
        public Task<Protocol.Http.GridHttp.RegionExperienceSettings> GetRegionExperiencesAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetRegionExperiencesAsync(cancellationToken);
        }

        /// <summary>
        /// Replaces the estate experience lists. This writes shared estate configuration and needs estate-manager or
        /// godlike rights; read the current lists first and restore them afterwards.
        /// </summary>
        public Task<Protocol.Http.GridHttp.RegionExperienceSettings> UpdateRegionExperiencesAsync(IReadOnlyList<Guid> allowed,
            IReadOnlyList<Guid> blocked, IReadOnlyList<Guid> trusted, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(allowed);
            ArgumentNullException.ThrowIfNull(blocked);
            ArgumentNullException.ThrowIfNull(trusted);
            return _client.GetConnectedSession().UpdateRegionExperiencesAsync(allowed, blocked, trusted, cancellationToken);
        }

        /// <summary>Reads the experiences a group owns (GroupExperiences).</summary>
        public Task<IReadOnlyList<Guid>> GetGroupAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return _client.GetConnectedSession().GetGroupExperiencesAsync(groupId, cancellationToken);
        }

        /// <summary>Reads whether this resident contributes to an experience.</summary>
        public Task<bool> IsContributorAsync(Guid experienceId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(experienceId, Guid.Empty);
            return _client.GetConnectedSession().IsExperienceContributorAsync(experienceId, cancellationToken);
        }
        /// <summary>Reads this resident's preference for one experience.</summary>
        public Task<string?> GetPreferenceAsync(Guid experienceId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(experienceId, Guid.Empty);
            return _client.GetConnectedSession().GetExperiencePreferenceAsync(experienceId, cancellationToken);
        }

        /// <summary>Writes this resident's preference for one experience ("Allow" or "Block") and returns the applied permission.</summary>
        public Task<string> SetPreferenceAsync(Guid experienceId, string permission, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(experienceId, Guid.Empty);
            return _client.GetConnectedSession().SetExperiencePreferenceAsync(experienceId, permission, cancellationToken);
        }

        /// <summary>Forgets this resident's preference for one experience, restoring the default.</summary>
        public Task<string> ForgetPreferenceAsync(Guid experienceId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(experienceId, Guid.Empty);
            return _client.GetConnectedSession().ForgetExperiencePreferenceAsync(experienceId, cancellationToken);
        }

        /// <summary>
        /// Acquires (creates) a new experience through AgentExperiences and reports the updated owned list. The service
        /// may charge for the acquisition, so do not call this without authorization.
        /// </summary>
        public Task<Protocol.Http.GridHttp.AgentExperienceAcquireResult> AcquireAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().AcquireExperienceAsync(cancellationToken);
        }

        /// <summary>Reads whether this resident administers an experience.</summary>
        public Task<bool> IsAdminAsync(Guid experienceId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(experienceId, Guid.Empty);
            return _client.GetConnectedSession().IsExperienceAdminAsync(experienceId, cancellationToken);
        }
        /// <summary>Searches experiences by name through the FindExperienceByName capability.</summary>
        public Task<IReadOnlyList<Protocol.Http.ExperienceRow>> SearchAsync(string query, int page = 0, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(query);
            return _client.GetConnectedSession().FindExperiencesAsync(query, page, cancellationToken);
        }
    }
}
