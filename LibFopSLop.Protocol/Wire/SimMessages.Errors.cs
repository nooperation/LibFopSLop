namespace LibFopSLop.Protocol.Wire
{
    /// <summary>A simulator Error packet: code, token, related id, system path and human message.</summary>
    public sealed record SimErrorMessage(int Code, string Token, Guid Id, string System, string Message, byte[] Data)
    {
        public override string ToString()
        {
            return nameof(SimErrorMessage);
        }
    }

    public static partial class SimMessages
    {
        /// <summary>Reads Error AgentData(AgentID) plus Data(Code, Token, ID, System, Message, Data).</summary>
        internal static bool TryReadError(ReadOnlySpan<byte> body, Guid agent, out SimErrorMessage error)
        {
            error = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var recipient) == false
                || recipient != agent
                || reader.TryInt32(out var code) == false
                || reader.TryString8(out var token) == false
                || reader.TryGuid(out var id) == false
                || reader.TryString8(out var system) == false
                || reader.TryString16(out var message) == false)
            {
                return false;
            }

            var data = Array.Empty<byte>();
            if (reader.AtEnd == false)
            {
                if (reader.TryBytes16(out var payload) == false)
                {
                    return false;
                }

                data = payload;
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            error = new SimErrorMessage(code, token, id, system, message, data);
            return true;
        }
    }
}
