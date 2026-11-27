namespace LibFopSLop.Protocol.Wire
{
    public sealed record SimScriptControlChange(bool TakeControls, uint Controls, bool PassToAgent);

    public static partial class SimMessages
    {
        public static bool TryReadScriptControlChanges(ReadOnlySpan<byte> body, out IReadOnlyList<SimScriptControlChange> changes)
        {
            changes = [];
            var reader = new FieldReader(body);
            if (reader.TryBlockCount(out var count) == false)
            {
                return false;
            }
            var rows = new SimScriptControlChange[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryBool(out var take) == false || reader.TryUInt32(out var controls) == false || reader.TryBool(out var pass) == false)
                {
                    return false;
                }
                rows[index] = new SimScriptControlChange(take, controls, pass);
            }
            if (reader.AtEnd == false)
            {
                return false;
            }
            changes = Array.AsReadOnly(rows);
            return true;
        }

        public static byte[] ForceReleaseScriptControls(Guid agentId, Guid sessionId)
        {
            return AgentBody(agentId, sessionId, 0);
        }
    }
}
