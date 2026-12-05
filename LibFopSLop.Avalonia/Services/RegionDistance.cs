using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Grid-global conversions and distances for avatars observed in neighbouring simulators.</summary>
    public static class RegionDistance
    {
        /// <summary>The 256-metre region grid cell a simulator handle belongs to.</summary>
        public static (int X, int Y) GridFromHandle(ulong regionHandle)
        {
            return (
                (int)((regionHandle >> 32) / 256),
                (int)((regionHandle & 0xFFFF_FFFF) / 256));
        }

        /// <summary>Converts a region-local position to grid-global metres using its simulator handle.</summary>
        public static (double X, double Y) GlobalFromRegion(ulong regionHandle, Vector3 position)
        {
            // A region handle stores the region's grid origin in metres in its two 32-bit halves.
            var regionX = (double)((regionHandle >> 32) & 0xFFFF_FFFF);
            var regionY = (double)(regionHandle & 0xFFFF_FFFF);
            return (regionX + position.X, regionY + position.Y);
        }

        /// <summary>
        /// Distance from the agent to a position in any connected region. An unknown region handle
        /// falls back to the agent's own region, which matches a local-only observation.
        /// </summary>
        public static double? Between(AvatarLocation? self, ulong regionHandle, Vector3? position)
        {
            if (self is null || position is null)
            {
                return null;
            }

            var handle = regionHandle == 0 ? self.RegionHandle : regionHandle;
            var (x, y) = GlobalFromRegion(handle, position.Value);
            var (selfX, selfY) = GlobalFromRegion(self.RegionHandle, self.Position);
            var deltaX = x - selfX;
            var deltaY = y - selfY;
            var deltaZ = position.Value.Z - self.Position.Z;
            return Math.Sqrt(deltaX * deltaX + deltaY * deltaY + deltaZ * deltaZ);
        }
    }
}
