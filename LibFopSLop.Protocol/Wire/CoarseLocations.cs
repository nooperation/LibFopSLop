namespace LibFopSLop.Protocol.Wire
{
    /// <summary>One coarsely quantised avatar position: one-metre X/Y and four-metre Z steps within the region.</summary>
    public sealed record CoarseAvatarLocation(Guid AgentId, int X, int Y, int Z);

    /// <summary>The coarse map-avatar picture the simulator last reported, excluding the viewer and its tracked target.</summary>
    public sealed record CoarseLocations(int YouIndex, int PreyIndex, IReadOnlyList<CoarseAvatarLocation> Avatars)
    {
        public bool IsEmpty => Avatars.Count == 0;

        public override string ToString()
        {
            return nameof(CoarseLocations);
        }
    }
}
