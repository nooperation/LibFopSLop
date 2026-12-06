namespace LibFopSLop.Protocol.Wire
{
    /// <summary>One coarsely quantised avatar position: one-metre X/Y and four-metre Z steps within the region.</summary>
    public sealed record CoarseAvatarLocation(Guid AgentId, int X, int Y, int Z);

    /// <summary>The coarse map-avatar picture the simulator last reported, excluding the viewer's own row.</summary>
    public sealed record CoarseLocations(int YouIndex, int PreyIndex, IReadOnlyList<CoarseAvatarLocation> Avatars)
    {
        /// <summary>The tracked (prey) row's position, or null when no valid prey index was supplied.</summary>
        public CoarseAvatarLocation? Prey { get; init; }

        /// <summary>The region that sent the update; zero when the sender did not identify itself.</summary>
        public ulong RegionHandle { get; init; }

        /// <summary>
        /// The tracked row as a grid-global position, computed from the region origin the same way
        /// LLViewerRegion::updateCoarseLocations/CoarseLocationUpdate does (x/y in metres, z in 4-metre steps).
        /// </summary>
        public (double X, double Y, double Z)? PreyGlobalPosition
        {
            get
            {
                if (RegionHandle == 0 || Prey is not { } prey)
                {
                    return null;
                }

                // A region handle stores the region's grid origin in metres in its two 32-bit halves.
                var originX = (double)(RegionHandle >> 32);
                var originY = (double)(RegionHandle & 0xFFFFFFFFUL);
                return (originX + prey.X, originY + prey.Y, prey.Z * 4.0);
            }
        }

        public bool IsEmpty => Avatars.Count == 0;

        public override string ToString()
        {
            return nameof(CoarseLocations);
        }
    }
}
