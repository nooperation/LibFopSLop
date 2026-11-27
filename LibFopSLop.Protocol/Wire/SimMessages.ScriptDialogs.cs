namespace LibFopSLop.Protocol.Wire
{
    public sealed record SimScriptDialog(
        Guid ObjectId,
        string FirstName,
        string LastName,
        string ObjectName,
        string Message,
        int Channel,
        Guid ImageId,
        string[] Buttons,
        Guid[] OwnerIds)
    {
        public override string ToString()
        {
            return nameof(SimScriptDialog);
        }
    }

    public static partial class SimMessages
    {
        public const string ScriptTextBoxMarker = "!!llTextBox!!";

        public static bool TryReadScriptDialog(ReadOnlySpan<byte> body, out SimScriptDialog dialog)
        {
            dialog = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var objectId) == false
                || reader.TryString8(out var firstName) == false
                || reader.TryString8(out var lastName) == false
                || reader.TryString8(out var objectName) == false
                || reader.TryString16(out var message) == false
                || reader.TryInt32(out var channel) == false
                || reader.TryGuid(out var imageId) == false
                || reader.TryBlockCount(out var buttonCount) == false)
            {
                return false;
            }

            var buttons = new string[buttonCount];
            for (var index = 0; index < buttons.Length; index++)
            {
                if (reader.TryString8(out buttons[index]) == false)
                {
                    return false;
                }
            }

            var owners = Array.Empty<Guid>();
            if (reader.AtEnd == false)
            {
                if (reader.TryBlockCount(out var ownerCount) == false)
                {
                    return false;
                }
                owners = new Guid[ownerCount];
                for (var index = 0; index < owners.Length; index++)
                {
                    if (reader.TryGuid(out owners[index]) == false)
                    {
                        return false;
                    }
                }
            }
            if (reader.AtEnd == false || objectId == Guid.Empty)
            {
                return false;
            }

            dialog = new SimScriptDialog(objectId, firstName, lastName, objectName, message, channel, imageId, buttons, owners);
            return true;
        }

        public static byte[] ReplyScriptDialog(Guid agentId, Guid sessionId, Guid objectId, int channel, int buttonIndex, string text)
        {
            var body = AgentBody(agentId, sessionId, GuidSize + 2 * sizeof(int) + sizeof(byte) + StringPayloadSize(text, terminateEmpty: true));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(objectId);
            writer.Int32(channel);
            writer.Int32(buttonIndex);
            writer.String8(text, terminateEmpty: true);
            return body;
        }
    }
}
