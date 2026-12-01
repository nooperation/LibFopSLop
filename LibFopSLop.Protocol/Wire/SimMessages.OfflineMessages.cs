namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        internal static byte[] RetrieveInstantMessages(Guid agent, Guid session)
        {
            return AgentBody(agent, session, 0);
        }
    }
}
