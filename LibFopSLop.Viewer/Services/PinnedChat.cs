namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A chat one account keeps at the top of its list. The title is for the time before the name is known.</summary>
    public sealed record PinnedChat(Guid AccountId, bool IsGroup, Guid TargetId, string Title);
}
