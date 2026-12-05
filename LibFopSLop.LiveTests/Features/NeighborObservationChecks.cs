using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class NeighborObservationChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient peer, CancellationToken token)
        {
            var ownerRegion = owner.Regions.Current ?? throw new LiveCheckException("OwnerRegionMissing");
            var ownerLocation = owner.Avatar.Location ?? throw new LiveCheckException("OwnerLocationMissing");
            var peerId = peer.Avatar.Id;
            using var coarseLocations = owner.Subscribe<CoarseLocationsUpdatedEvent>(4096);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(60));
            await using var reader = coarseLocations.ReadAllAsync(deadline.Token).GetAsyncEnumerator(deadline.Token);

            var target = await TeleportToNearestNeighborAsync(peer, ownerRegion.Handle, ownerLocation.Position, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "neighbor-observation",
                code = "PeerEntered",
                region = target.Name,
                handle = target.RegionHandle,
            }));

            var neighborRows = 0;
            try
            {
                while (await reader.MoveNextAsync().ConfigureAwait(false))
                {
                    var update = reader.Current;
                    if (update.Locations.RegionHandle == ownerRegion.Handle)
                    {
                        continue;
                    }

                    neighborRows++;
                    var peerRow = update.Locations.Avatars.FirstOrDefault(avatar => avatar.AgentId == peerId);
                    if (peerRow is not null)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "neighbor-observation",
                            code = "NeighborCoarseAvatar",
                            regionHandle = update.Locations.RegionHandle,
                            avatarCount = update.Locations.Avatars.Count,
                            position = FormattableString.Invariant($"{peerRow.X},{peerRow.Y},{peerRow.Z * 4}"),
                            neighbors = owner.Regions.Neighbors.Count,
                        }));
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && token.IsCancellationRequested == false)
            {
            }

            throw new LiveCheckException($"NeighborCoarseAvatarNotObserved:{neighborRows}");
        }

        private static async Task<RegionEnteredEvent> TeleportToNearestNeighborAsync(
            SecondLifeClient peer,
            ulong currentHandle,
            Vector3 ownerPosition,
            CancellationToken token)
        {
            var candidates = new (ulong Handle, Vector3 Position, double Distance)[]
            {
                (currentHandle + (256UL << 32), new Vector3(4, 128, 25), 256 - ownerPosition.X),
                (currentHandle - (256UL << 32), new Vector3(252, 128, 25), ownerPosition.X),
                (currentHandle + 256UL, new Vector3(128, 4, 25), 256 - ownerPosition.Y),
                (currentHandle - 256UL, new Vector3(128, 252, 25), ownerPosition.Y),
            };

            var errors = new List<string>();
            foreach (var candidate in candidates.OrderBy(item => item.Distance))
            {
                try
                {
                    return await peer.Teleport
                        .ToRegionAsync(candidate.Handle, candidate.Position, Vector3.UnitX, token)
                        .ConfigureAwait(false);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    errors.Add(error.Message);
                }
            }

            throw new LiveCheckException("NeighborRegionTeleportFailed:" + string.Join("; ", errors));
        }
    }
}
