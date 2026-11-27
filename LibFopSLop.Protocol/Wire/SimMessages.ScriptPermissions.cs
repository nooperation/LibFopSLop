namespace LibFopSLop.Protocol.Wire
{
    public sealed record SimScriptQuestion(Guid ObjectId, Guid ItemId, string ObjectName, string OwnerName, uint Questions, Guid ExperienceId)
    {
        public override string ToString()
        {
            return nameof(SimScriptQuestion);
        }
    }

    public static partial class SimMessages
    {
        public static bool TryReadScriptQuestion(ReadOnlySpan<byte> body, out SimScriptQuestion question)
        {
            question = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var objectId) == false
                || reader.TryGuid(out var itemId) == false
                || reader.TryString8(out var objectName) == false
                || reader.TryString8(out var ownerName) == false
                || reader.TryInt32(out var questions) == false)
            {
                return false;
            }

            var experienceId = Guid.Empty;
            if (reader.AtEnd == false && reader.TryGuid(out experienceId) == false)
            {
                return false;
            }
            if (reader.AtEnd == false || objectId == Guid.Empty || itemId == Guid.Empty)
            {
                return false;
            }

            question = new SimScriptQuestion(objectId, itemId, objectName, ownerName, unchecked((uint)questions), experienceId);
            return true;
        }

        public static byte[] AnswerScriptPermissions(Guid agentId, Guid sessionId, Guid objectId, Guid itemId, uint permissions)
        {
            var body = AgentBody(agentId, sessionId, 2 * GuidSize + sizeof(int));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(objectId);
            writer.Guid(itemId);
            writer.Int32(unchecked((int)permissions));
            return body;
        }

        public static byte[] RevokeScriptPermissions(Guid agentId, Guid sessionId, Guid objectId, uint permissions)
        {
            var body = AgentBody(agentId, sessionId, GuidSize + sizeof(uint));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(objectId);
            writer.UInt32(permissions);
            return body;
        }
    }
}
