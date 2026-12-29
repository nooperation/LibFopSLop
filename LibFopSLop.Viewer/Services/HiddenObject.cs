namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// An object the user hid on this computer: the clicked id, what it was called and where, and every part that was known
    /// then. <paramref name="Always"/> keeps it hidden after a region change or a restart.
    /// </summary>
    public sealed record HiddenObject(Guid Id, string Name, string Region, IReadOnlyList<Guid> Parts, bool Always);
}
