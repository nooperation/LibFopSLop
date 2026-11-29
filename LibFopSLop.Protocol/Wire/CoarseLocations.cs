namespace LibFopSLop.Protocol.Wire
{
    /// <summary>One coarsely quantised avatar position: one-metre X/Y and four-metre Z steps within the region.</summary>
    public sealed record CoarseAvatarLocation(Guid AgentId, int X, int Y, int Z);

    /// <summary>The coarse map-avatar picture the simulator last reported, excluding the viewer's own row.</summary>
    public sealed record CoarseLocations(int YouIndex, int PreyIndex, IReadOnlyList<CoarseAvatarLocation> Avatars)
    {
        /// <summary>The tracked (prey) row's position, or null when no valid prey index was supplied.</summary>
        public CoarseAvatarLocation? Prey { get; init; }

        public bool IsEmpty => Avatars.Count == 0;

        public override string ToString()
        {
            return nameof(CoarseLocations);
        }
    }
}
