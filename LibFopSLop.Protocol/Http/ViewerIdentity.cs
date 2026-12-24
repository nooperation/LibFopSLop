namespace LibFopSLop.Protocol.Http
{
    /// <summary>
    /// The channel and version this client logs in as (login_to_simulator "channel"/"version"), the values the official
    /// viewer substitutes for [CHANNEL] and [VERSION] in its web addresses (<c>LLWeb::expandURLSubstitutions</c>).
    /// </summary>
    public static class ViewerIdentity
    {
        public const string Channel = "LibFopSLop";

        // The login service gates modern fields (including agent_appearance_service) on the viewer version.
        public const string Version = "26.5.0";
    }
}
