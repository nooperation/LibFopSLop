using System.Numerics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Resolves landmark assets to map coordinates and teleports to them.</summary>
    public static class LandmarkService
    {
        public static async Task<LandmarkTarget> ResolveAsync(
            SecondLifeClient client,
            Guid itemId,
            InventorySource source,
            string name,
            CancellationToken token)
        {
            var asset = await client.Inventory.GetInventoryAssetAsync(itemId, source, ViewerAssetType.Landmark, token).ConfigureAwait(false);
            return await ResolveAssetAsync(client, asset, name, token).ConfigureAwait(false);
        }

        public static async Task<LandmarkTarget> ResolveAssetAsync(
            SecondLifeClient client,
            ReadOnlyMemory<byte> asset,
            string name,
            CancellationToken token)
        {
            var landmark = LandmarkCodec.Decode(asset.Span);

            ulong handle;
            int gridX;
            int gridY;
            float localX;
            float localY;
            float localZ;
            if (landmark.LocalPosition is { } local)
            {
                handle = await client.Regions.GetHandleAsync(landmark.RegionId, token).ConfigureAwait(false);
                if (handle == 0)
                {
                    throw new InvalidOperationException("LandmarkRegionUnavailable");
                }

                gridX = (int)((handle >> 32) / 256);
                gridY = (int)((handle & 0xFFFF_FFFF) / 256);
                localX = local.X;
                localY = local.Y;
                localZ = local.Z;
            }
            else if (landmark.GlobalPosition is { } global)
            {
                gridX = (int)Math.Floor(global.X / 256.0);
                gridY = (int)Math.Floor(global.Y / 256.0);
                handle = RegionsClient.HandleFromGlobal(global.X, global.Y);
                localX = (float)(global.X - gridX * 256.0);
                localY = (float)(global.Y - gridY * 256.0);
                localZ = global.Z;
            }
            else
            {
                throw new FormatException("LandmarkAssetPositionMissing");
            }

            localX = Math.Clamp(localX, 0, 255.999f);
            localY = Math.Clamp(localY, 0, 255.999f);
            localZ = Math.Max(0, localZ);
            var isRegionKnown = false;
            var regionName = $"grid {gridX}, {gridY}";
            try
            {
                var region = await client.Map.GetRegionByHandleAsync(handle, token).ConfigureAwait(false);
                if (region is { Exists: true })
                {
                    regionName = region.Name;
                    isRegionKnown = true;
                }
            }
            catch (Exception) when (token.IsCancellationRequested == false)
            {
                // A stale landmark may still have usable coordinates even when the map lookup fails.
            }

            return new LandmarkTarget(name, regionName, handle, gridX, gridY, localX, localY, localZ)
            {
                RegionId = landmark.LocalPosition is null ? Guid.Empty : landmark.RegionId,
                IsRegionKnown = isRegionKnown,
            };
        }

        /// <summary>
        /// Teleports by a landmark item: the request names the landmark's asset and the grid finds the place
        /// (LLAgent::teleportViaLandmark). RLV treats it apart from a teleport to a location (<c>@tplm</c>, <c>@tploc</c>).
        /// </summary>
        public static async Task<string> TeleportAsync(SecondLifeClient client, Guid itemId, InventorySource source, CancellationToken token)
        {
            var details = await client.Inventory.FetchItemDetailsAsync(itemId, source, token).ConfigureAwait(false);
            if (details.AssetId is not { } assetId || assetId == Guid.Empty)
            {
                // An empty asset id would mean the teleport home
                throw new InvalidOperationException("LandmarkRegionUnavailable");
            }

            var entered = await client.Teleport.ToLandmarkAsync(assetId, token).ConfigureAwait(false);
            return entered.Name;
        }
    }
}
