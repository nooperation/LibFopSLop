namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A chat an account does not save on this computer: with a person, of a group, or nearby (an empty id).</summary>
    public sealed record UnsavedChat(Guid AccountId, Guid TargetId);
}
