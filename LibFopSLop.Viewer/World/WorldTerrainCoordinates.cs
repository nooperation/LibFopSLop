using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Converts a terrain patch's region-local coordinates into the current region's scene space.
    /// Region handles encode the region's south-west corner in global metres in their high (X) and
    /// low (Y) halves (llregionhandle.h to_region_handle/from_region_handle), so an adjacent region's
    /// patches sit one 256 m region away from the patches of the region the agent is in.
    /// </summary>
    public static class WorldTerrainCoordinates
    {
        public const int RegionSize = 256;

        /// <summary>
        /// The Second Life region-space offset in metres from the current region's frame to a source
        /// region's frame (X east, Y north, Z up). Only the eight immediately adjacent regions are
        /// accepted; farther entities are not streamed as child agents anyway.
        /// </summary>
        public static bool TryGetSceneOffset(
            ulong currentRegionHandle,
            ulong sourceRegionHandle,
            out Vector3 offset)
        {
            offset = default;
            if (currentRegionHandle == 0 || sourceRegionHandle == 0)
            {
                return false;
            }

            var currentX = (long)(currentRegionHandle >> 32);
            var currentY = (long)(currentRegionHandle & 0xFFFF_FFFF);
            var sourceX = (long)(sourceRegionHandle >> 32);
            var sourceY = (long)(sourceRegionHandle & 0xFFFF_FFFF);
            var deltaX = sourceX - currentX;
            var deltaY = sourceY - currentY;
            if (deltaX % RegionSize != 0
                || deltaY % RegionSize != 0
                || Math.Abs(deltaX) > RegionSize
                || Math.Abs(deltaY) > RegionSize)
            {
                return false;
            }

            offset = new Vector3(deltaX, deltaY, 0);
            return true;
        }

        /// <summary>
        /// The inverse of <see cref="TryGetSceneOffset"/>: the region containing a scene position (relative to
        /// <paramref name="currentRegionHandle"/>) and the position local to it. False off the grid's positive quadrant.
        /// </summary>
        public static bool TrySceneToRegion(ulong currentRegionHandle, Vector3 scene, out ulong regionHandle, out Vector3 local)
        {
            regionHandle = currentRegionHandle;
            local = scene;
            if (currentRegionHandle == 0 || float.IsFinite(scene.X) == false || float.IsFinite(scene.Y) == false)
            {
                return false;
            }

            var stepX = (long)MathF.Floor(scene.X / RegionSize);
            var stepY = (long)MathF.Floor(scene.Y / RegionSize);
            if (stepX == 0 && stepY == 0)
            {
                return true;
            }

            var globalX = (long)(currentRegionHandle >> 32) + stepX * RegionSize;
            var globalY = (long)(currentRegionHandle & 0xFFFF_FFFF) + stepY * RegionSize;
            if (globalX < 0 || globalY < 0 || globalX > uint.MaxValue || globalY > uint.MaxValue)
            {
                return false;
            }

            regionHandle = ((ulong)globalX << 32) | (ulong)globalY;
            local = new Vector3(scene.X - stepX * RegionSize, scene.Y - stepY * RegionSize, scene.Z);
            return true;
        }

        public static bool TryGetPatchOffset(
            ulong currentRegionHandle,
            ulong sourceRegionHandle,
            int patchSize,
            out int offsetX,
            out int offsetY)
        {
            offsetX = 0;
            offsetY = 0;
            if (currentRegionHandle == 0 || sourceRegionHandle == 0 || patchSize < 2)
            {
                return false;
            }

            var currentX = (long)(currentRegionHandle >> 32);
            var currentY = (long)(currentRegionHandle & 0xFFFF_FFFF);
            var sourceX = (long)(sourceRegionHandle >> 32);
            var sourceY = (long)(sourceRegionHandle & 0xFFFF_FFFF);
            var deltaX = sourceX - currentX;
            var deltaY = sourceY - currentY;
            if (deltaX % patchSize != 0
                || deltaY % patchSize != 0
                || Math.Abs(deltaX) > RegionSize
                || Math.Abs(deltaY) > RegionSize)
            {
                return false;
            }

            offsetX = (int)(deltaX / patchSize);
            offsetY = (int)(deltaY / patchSize);
            return true;
        }
    }
}
