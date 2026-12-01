namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        /// <summary>SetGroupContribution (Low 369): the viewer's own weekly contribution for one group.</summary>
        internal static byte[] SetGroupContribution(Guid agent, Guid session, Guid groupId, int contribution)
        {
            var body = AgentBody(agent, session, GuidSize + sizeof(int));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(groupId);
            writer.Int32(contribution);
            return body;
        }

        /// <summary>SetGroupAcceptNotices (Low 370): notice subscription plus the list-in-profile flag.</summary>
        internal static byte[] SetGroupAcceptNotices(Guid agent, Guid session, Guid groupId, bool acceptNotices, bool listInProfile)
        {
            var body = AgentBody(agent, session, GuidSize + 2 * sizeof(byte));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(groupId);
            writer.Bool(acceptNotices);
            writer.Bool(listInProfile);
            return body;
        }

    }
}
