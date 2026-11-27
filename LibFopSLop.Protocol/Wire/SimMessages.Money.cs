namespace LibFopSLop.Protocol.Wire
{
    public sealed record SimMoneyTransaction(int Type, Guid SourceId, bool SourceIsGroup, Guid DestinationId, bool DestinationIsGroup, int Amount, string ItemDescription)
    {
        public override string ToString()
        {
            return nameof(SimMoneyTransaction);
        }
    }

    public sealed record SimMoneyBalance(
        Guid AgentId,
        Guid TransactionId,
        bool Success,
        int Balance,
        int LandCredit,
        int LandCommitted,
        string Description,
        SimMoneyTransaction? Transaction)
    {
        public override string ToString()
        {
            return nameof(SimMoneyBalance);
        }
    }

    public static partial class SimMessages
    {
        public static byte[] RequestMoneyBalance(Guid agentId, Guid sessionId)
        {
            var body = AgentBody(agentId, sessionId, GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(Guid.Empty);
            return body;
        }

        public static bool TryReadMoneyBalance(ReadOnlySpan<byte> body, out SimMoneyBalance balance)
        {
            balance = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agentId) == false
                || reader.TryGuid(out var transactionId) == false
                || reader.TryBool(out var success) == false
                || reader.TryInt32(out var amount) == false
                || reader.TryInt32(out var credit) == false
                || reader.TryInt32(out var committed) == false
                || reader.TryString8(out var description) == false)
            {
                return false;
            }

            SimMoneyTransaction? transaction = null;
            if (reader.AtEnd == false)
            {
                if (reader.TryInt32(out var type) == false
                    || reader.TryGuid(out var sourceId) == false
                    || reader.TryBool(out var sourceIsGroup) == false
                    || reader.TryGuid(out var destinationId) == false
                    || reader.TryBool(out var destinationIsGroup) == false
                    || reader.TryInt32(out var transferredAmount) == false
                    || reader.TryString8(out var itemDescription) == false)
                {
                    return false;
                }
                transaction = new SimMoneyTransaction(type, sourceId, sourceIsGroup, destinationId, destinationIsGroup, transferredAmount, itemDescription);
            }
            if (reader.AtEnd == false)
            {
                return false;
            }

            balance = new SimMoneyBalance(agentId, transactionId, success, amount, credit, committed, description, transaction);
            return true;
        }
    }
}
