namespace LibFopSLop.Protocol.Wire
{
    /// <summary>One EstateOwnerMessage command or reply: method, invoice and variable parameters.</summary>
    public sealed record SimEstateOwnerMessage(Guid AgentId, Guid SessionId, Guid TransactionId, string Method,
        Guid Invoice, IReadOnlyList<string> Parameters);

    public static partial class SimMessages
    {
        /// <summary>
        /// EstateOwnerMessage (Low 260, Zerocoded): AgentData(agent, session, TransactionID), MethodData(method,
        /// invoice) and a ParamList block. The viewer sends one empty Parameter row when the list is empty
        /// (llfloaterregioninfo.cpp:855-886).
        /// </summary>
        internal static byte[] EstateOwnerMessage(Guid agent, Guid session, string method, Guid invoice,
            IReadOnlyList<string> parameters)
        {
            ArgumentNullException.ThrowIfNull(parameters);
            var rows = parameters.Count == 0 ? new[] { string.Empty } : parameters;
            var methodSize = StringPayloadSize(method, terminateEmpty: true) + sizeof(byte);
            var parameterSize = rows.Sum(row => StringPayloadSize(row, terminateEmpty: true) + sizeof(byte));
            var body = AgentBody(agent, session, GuidSize + methodSize + GuidSize + BlockCountSize + parameterSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(Guid.Empty); // TransactionID, unused by the estate dispatcher.
            writer.String8(method, terminateEmpty: true);
            writer.Guid(invoice);
            writer.BlockCount(checked((byte)rows.Count));
            foreach (var row in rows)
            {
                writer.String8(row, terminateEmpty: true);
            }

            return body;
        }

        internal static bool TryReadEstateOwnerMessage(ReadOnlySpan<byte> body, out SimEstateOwnerMessage message)
        {
            message = default!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agent) == false
                || reader.TryGuid(out var session) == false
                || reader.TryGuid(out var transaction) == false
                || reader.TryString8(out var method) == false
                || reader.TryGuid(out var invoice) == false
                || reader.TryUInt8(out var count) == false)
            {
                return false;
            }

            var parameters = new List<string>(count);
            for (var index = 0; index < count; index++)
            {
                if (reader.TryString8(out var parameter) == false)
                {
                    return false;
                }

                parameters.Add(parameter);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            message = new SimEstateOwnerMessage(agent, session, transaction, method, invoice,
                parameters.AsReadOnly());
            return true;
        }
    }
}
