namespace LibFopSLop.Client
{
    /// <summary>
    /// The viewer's saved agent preferences that are sent to AgentPreferences on region entry: the per-account hover
    /// offset and the default object permission masks from the Permissions preference tab
    /// (llvoavatarself.cpp:233-255; llfloaterperms.cpp:177-275).
    /// </summary>
    public sealed record AgentPreferences(float HoverHeight, ObjectPermissionBits DefaultGroup,
        ObjectPermissionBits DefaultEveryone, ObjectPermissionBits DefaultNextOwner)
    {
        /// <summary>
        /// The shipped viewer defaults from settings.xml: no hover offset, no group/everyone sharing, next owner
        /// move and transfer. A store should return this when the account has no saved settings.
        /// </summary>
        public static AgentPreferences ViewerDefaults { get; } = new(0f, ObjectPermissionBits.None,
            ObjectPermissionBits.None, ObjectPermissionBits.Move | ObjectPermissionBits.Transfer);
    }

    /// <summary>
    /// Optional persistence for <see cref="AgentPreferences"/>. When supplied, the session loads the saved values
    /// before the first region's capabilities are used and saves every accepted hover-height or default-permission
    /// change. Implementations are caller-owned; storage failures are ignored so they cannot fail a network write.
    /// </summary>
    public interface IAgentPreferencesStore
    {
        /// <summary>
        /// Returns the account's saved preferences, or null when there are no account-specific values; on the first
        /// region the session then uses <see cref="AgentPreferences.ViewerDefaults"/>.
        /// </summary>
        AgentPreferences? Load(Guid agentId);

        /// <summary>Persists the current preferences for the account.</summary>
        void Save(Guid agentId, AgentPreferences preferences);
    }
}
