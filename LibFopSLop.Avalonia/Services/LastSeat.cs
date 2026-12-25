namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What an account sat on last. An object keeps its id when its region restarts.</summary>
    public sealed record LastSeat(Guid AccountId, Guid ObjectId, string Name, Guid RegionId, string RegionName);
}
