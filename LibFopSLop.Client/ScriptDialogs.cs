using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record ScriptDialogRequest(
        Guid Id,
        Guid ObjectId,
        string OwnerFirstName,
        string OwnerLastName,
        string ObjectName,
        string Message,
        int Channel,
        Guid ImageId,
        IReadOnlyList<string> Buttons,
        IReadOnlyList<Guid> OwnerIds,
        DateTimeOffset ExpiresAt)
    {
        public bool IsTextBox => Buttons.Contains(SimMessages.ScriptTextBoxMarker);

        public override string ToString()
        {
            return nameof(ScriptDialogRequest);
        }
    }

    public sealed record ScriptDialogRequestEvent(ScriptDialogRequest Request) : ClientEvent;
    public sealed record ScriptDialogRequestClosedEvent(Guid RequestId, string Code) : ClientEvent;
    public sealed record ScriptDialogDiagnosticEvent(string Code) : ClientEvent;

    public sealed class ScriptDialogException : Exception
    {
        public ScriptDialogException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }
}
