namespace LibFopSLop.Protocol.Wire
{
    /// <summary>EstateCovenantReply (Low 204): the region estate's covenant identity and owner.</summary>
    public sealed record SimEstateCovenant(Guid CovenantId, uint CovenantTimestamp, string EstateName, Guid EstateOwnerId)
    {
        public override string ToString()
        {
            return nameof(SimEstateCovenant);
        }
    }

    public static partial class SimMessages
    {

        /// <summary>EstateCovenantRequest: AgentData only.</summary>
        internal static byte[] EstateCovenantRequest(Guid agent, Guid session)
        {
            return AgentBody(agent, session, 0);
        }

        internal static bool TryReadEstateCovenant(ReadOnlySpan<byte> body, out SimEstateCovenant covenant)
        {
            covenant = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var covenantId) == false
                || reader.TryUInt32(out var timestamp) == false
                || reader.TryString8(out var estateName) == false
                || reader.TryGuid(out var ownerId) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            covenant = new SimEstateCovenant(covenantId, timestamp, estateName, ownerId);
            return true;
        }
    }
}
