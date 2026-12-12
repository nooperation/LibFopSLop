using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises TeleportLandmarkRequest: create a landmark at the owner's current position, move away, then teleport
    /// back to the landmark's asset id. A same-region landmark completes through TeleportLocal, which the remote
    /// teleport pump reports as a RegionEnteredEvent for the origin region; the second bot confirms the arrival
    /// position. The probe folder is trashed afterwards.
    /// </summary>
    internal static class TeleportLandmarkChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var skeleton = owner.Inventory.GetSkeleton()
                ?? throw new LiveCheckException("InventorySkeletonMissing");
            var rootId = skeleton.RootId;
            var trashId = skeleton.Folders
                .FirstOrDefault(folder => folder.PreferredType == 14 && folder.ParentId == rootId)?.Id;
            var origin = owner.Regions.Current ?? throw new LiveCheckException("LandmarkTeleportOriginNotReady");
            var marker = owner.Avatar.Location?.Position ?? throw new LiveCheckException("LandmarkTeleportPositionMissing");
            InventoryFolder? folder = null;
            try
            {
                folder = await owner.Inventory.CreateFolderAsync(
                    rootId, $"LibFopSLop landmark tp {DateTimeOffset.UtcNow:HHmmss}", token);
                var item = await owner.Inventory.CreateItemAsync(
                    folder.Id,
                    "LibFopSLop teleport landmark",
                    "Landmark teleport probe",
                    assetType: 3, // AT_LANDMARK
                    inventoryType: 3, // IT_LANDMARK
                    nextOwnerMask: 0x7FFFFFFF,
                    cancellationToken: token);
                var details = await owner.Inventory.FetchItemDetailsAsync(item.Id, InventorySource.Personal, token);
                if (details.AssetId is not { } landmarkAsset || landmarkAsset == Guid.Empty)
                {
                    throw new LiveCheckException("LandmarkAssetMissing");
                }

                var away = marker + new Vector3(12, 0, 0);
                await owner.Movement.TeleportWithinRegionAsync(away, cancellationToken: token);
                await Task.Delay(TimeSpan.FromSeconds(1), token);

                using var changes = observer.Subscribe<AvatarChangedEvent>();
                var arrival = await owner.Teleport.ToLandmarkAsync(landmarkAsset, token);
                if (arrival.RegionHandle != origin.Handle)
                {
                    throw new LiveCheckException("LandmarkTeleportWrongRegion");
                }

                var arrived = owner.Avatar.Location
                    ?? throw new LiveCheckException("LandmarkTeleportArrivalMissing");
                var distance = Vector3.Distance(arrived.Position, marker);
                if (distance > 3)
                {
                    throw new LiveCheckException("LandmarkTeleportPositionMismatch");
                }

                var peerSaw = false;
                using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token))
                {
                    await using var reader = changes.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                    try
                    {
                        while (await reader.MoveNextAsync() == true)
                        {
                            if (reader.Current.Change != SceneChange.Removed
                                && reader.Current.Entity.Id == owner.Avatar.Id
                                && reader.Current.Entity.ParentLocalId == 0
                                && reader.Current.Entity.Position is { } position
                                && Vector3.Distance(position, marker) <= 3)
                            {
                                peerSaw = true;
                                break;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (deadline.IsCancellationRequested && token.IsCancellationRequested == false)
                    {
                    }
                }

                if (peerSaw == false)
                {
                    throw new LiveCheckException("LandmarkTeleportNotObservedByPeer");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "teleport-landmark",
                    code = "LandmarkTeleportCompletedLocallyAndObserved",
                    landmark = item.Id,
                    asset = landmarkAsset,
                    marker = marker.ToString(),
                    arrived = arrived.Position.ToString(),
                    distance = Math.Round(distance, 2),
                }));
            }
            finally
            {
                if (trashId is not null && folder is not null)
                {
                    try
                    {
                        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                        await owner.Inventory.MoveFolderAsync(folder.Id, trashId.Value, stamp: false, cleanup.Token);
                    }
                    catch (Exception)
                    {
                        // Probe cleanup is best effort.
                    }
                }
            }
        }
    }
}
