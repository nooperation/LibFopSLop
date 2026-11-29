namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        /// <summary>Reads the GenericMessage method, invoice and ordered string parameters used by viewer dispatchers.</summary>
        internal static bool TryReadGenericMessage(ReadOnlySpan<byte> body, out SimGenericMessage message)
        {
            message = default;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agentId) == false
                || reader.TryGuid(out _) == false
                || reader.TryGuid(out var transactionId) == false
                || reader.TryString8(out var method) == false
                || reader.TryGuid(out var invoice) == false
                || reader.TryBlockCount(out var rowCount) == false)
            {
                return false;
            }

            var parameters = new string[rowCount];
            for (var index = 0; index < rowCount; index++)
            {
                if (reader.TryString8(out var parameter) == false)
                {
                    return false;
                }

                parameters[index] = parameter;
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            message = new SimGenericMessage(agentId, transactionId, method, invoice, Array.AsReadOnly(parameters));
            return true;
        }
    }

    internal readonly record struct SimGenericMessage(Guid AgentId, Guid TransactionId, string Method, Guid Invoice,
        IReadOnlyList<string> Parameters);
}
