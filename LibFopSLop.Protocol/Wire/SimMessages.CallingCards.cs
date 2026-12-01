namespace LibFopSLop.Protocol.Wire
{
    /// <summary>OfferCallingCard (Low 301): who offered, and the transaction id used to accept or decline.</summary>
    public sealed record SimCallingCardOffer(Guid SourceId, Guid TransactionId)
    {
        public override string ToString()
        {
            return nameof(SimCallingCardOffer);
        }
    }

    public static partial class SimMessages
    {
        /// <summary>OfferCallingCard: the viewer handles this with a notification; the offer block carries the recipient and id.</summary>
        internal static byte[] OfferCallingCard(Guid agent, Guid session, Guid destination, Guid transactionId)
        {
            var body = AgentBody(agent, session, 2 * GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(destination);
            writer.Guid(transactionId);
            return body;
        }

        /// <summary>
        /// Reads the relayed offer. The simulator echoes the same layout the offerer sent (AgentData agent/session then the
        /// AgentBlock destination/transaction), so the source is AgentData.AgentID and the answer key is the transaction id.
        /// </summary>
        internal static bool TryReadOfferCallingCard(ReadOnlySpan<byte> body, out SimCallingCardOffer offer)
        {
            offer = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var sourceId) == false
                || reader.TryGuid(out var ignoredSession) == false
                || reader.TryGuid(out var ignoredDestination) == false
                || reader.TryGuid(out var transactionId) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            offer = new SimCallingCardOffer(sourceId, transactionId);
            return true;
        }

        /// <summary>Reads a relayed AcceptCallingCard/DeclineCallingCard reply's transaction id.</summary>
        internal static bool TryReadCallingCardResponse(ReadOnlySpan<byte> body, out Guid transactionId)
        {
            transactionId = Guid.Empty;
            if (body.Length < AgentDataSize + GuidSize)
            {
                return false;
            }

            transactionId = ReadGuid(body[AgentDataSize..]);
            return true;
        }

        /// <summary>AcceptCallingCard: the transaction id plus a variable folder block with the calling-card folder.</summary>
        internal static byte[] AcceptCallingCard(Guid agent, Guid session, Guid transactionId, Guid folderId)
        {
            var body = AgentBody(agent, session, GuidSize + 1 + GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(transactionId);
            writer.BlockCount(1);
            writer.Guid(folderId);
            return body;
        }

        internal static byte[] DeclineCallingCard(Guid agent, Guid session, Guid transactionId)
        {
            var body = AgentBody(agent, session, GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(transactionId);
            return body;
        }
    }
}
