using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class CrossRegionWalkChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient peer, CancellationToken token)
        {
            // Use the open Ahern welcome area instead of the sandbox's void-edged border.
            var ahern = RegionsClient.HandleFromGlobal(997 * 256.0, 1002 * 256.0);
            await owner.Teleport.ToRegionAsync(ahern, new Vector3(128, 128, 40), Vector3.UnitY, token).ConfigureAwait(false);
            await peer.Teleport.ToRegionAsync(ahern, new Vector3(140, 140, 40), Vector3.UnitY, token).ConfigureAwait(false);
            await WaitForRegionHandleAsync(owner, ahern, TimeSpan.FromSeconds(20), token).ConfigureAwait(false);
            await WaitForRegionHandleAsync(peer, ahern, TimeSpan.FromSeconds(20), token).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);

            var current = owner.Regions.Current ?? throw new LiveCheckException("CrossRegionOwnerRegionMissing");
            var ownerStart = owner.Avatar.Location ?? throw new LiveCheckException("CrossRegionOwnerLocationMissing");
            var neighbor = await FindAdjacentNeighborAsync(owner, current.Handle, ownerStart.Position, token);
            var currentOriginX = (double)(current.Handle >> 32);
            var currentOriginY = (double)(current.Handle & 0xFFFF_FFFF);
            var neighborOriginX = (double)(neighbor >> 32);
            var neighborOriginY = (double)(neighbor & 0xFFFF_FFFF);
            var deltaX = neighborOriginX - currentOriginX;
            var deltaY = neighborOriginY - currentOriginY;

            var (peerPosition, heading) = BorderPeerPosition(deltaX, deltaY);
            var peerEntered = await peer.Teleport
                .ToRegionAsync(neighbor, peerPosition, heading, token)
                .ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "cross-region-walk",
                code = "PeerPlaced",
                region = peerEntered.Name,
                handle = peerEntered.RegionHandle,
                position = Format(peerPosition),
                actual = Format(peer.Avatar.Location?.Position),
            }));

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "cross-region-walk",
                code = "OwnerPlaced",
                position = Format(owner.Avatar.Location?.Position),
            }));

            // Normal held movement must cross the border without any special walk-to handling.
            await owner.Movement.TurnTowardAsync(heading, token).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromMilliseconds(400), token).ConfigureAwait(false);
            await owner.Movement.SetInputAsync(MovementControls.Forward, token).ConfigureAwait(false);
            var normalCrossed = await WaitForRegionChangeAsync(owner, current.Handle, TimeSpan.FromSeconds(25), token).ConfigureAwait(false);
            await ReleaseInputAsync(owner, token).ConfigureAwait(false);
            if (normalCrossed == false)
            {
                var stuck = owner.Avatar.Location;
                throw new LiveCheckException(
                    $"NormalMovementDidNotCrossRegion:handle={stuck?.RegionHandle ?? 0}:position={Format(stuck?.Position)}");
            }

            var crossedRegion = owner.Avatar.Location?.RegionHandle ?? 0;
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "cross-region-walk",
                code = "NormalMovementCrossed",
                handle = crossedRegion,
            }));

            await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "cross-region-walk",
                code = "NeighborsAfterCrossing",
                neighbors = owner.Regions.Neighbors,
            }));
            await WaitForNeighborAsync(owner, current.Handle, TimeSpan.FromSeconds(15), token).ConfigureAwait(false);

            // Put the owner back in the original region and walk to the peer, who stayed across the border.
            await owner.Teleport.ToRegionAsync(current.Handle, ownerStart.Position, heading, token).ConfigureAwait(false);
            await WaitForRegionHandleAsync(owner, current.Handle, TimeSpan.FromSeconds(20), token).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "cross-region-walk",
                code = "NeighborsAfterReturn",
                neighbors = owner.Regions.Neighbors,
            }));
            await WaitForNeighborAsync(owner, neighbor, TimeSpan.FromSeconds(15), token).ConfigureAwait(false);

            var peerLocation = peer.Avatar.Location ?? throw new LiveCheckException("CrossRegionPeerLocationMissing");
            var peerTarget = new Vector3(
                (float)((double)(peerLocation.RegionHandle >> 32) + peerLocation.Position.X),
                (float)((double)(peerLocation.RegionHandle & 0xFFFF_FFFF) + peerLocation.Position.Y),
                peerLocation.Position.Z);

            using var walkDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            walkDeadline.CancelAfter(TimeSpan.FromSeconds(60));
            var walk = owner.Movement.WalkToAsync(peerTarget, walkDeadline.Token);
            var walkCrossed = false;
            try
            {
                while (walk.IsCompleted == false)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(250), walkDeadline.Token).ConfigureAwait(false);
                    if (owner.Avatar.Location is { } location && location.RegionHandle == neighbor)
                    {
                        walkCrossed = true;
                    }
                }

                await walk.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (walkDeadline.IsCancellationRequested && token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("WalkToDidNotFinishAcrossRegion");
            }

            var finalLocation = owner.Avatar.Location ?? throw new LiveCheckException("CrossRegionFinalLocationMissing");
            if (walkCrossed == false || finalLocation.RegionHandle != neighbor)
            {
                throw new LiveCheckException("WalkToDidNotCrossRegion");
            }

            var finalTarget = new Vector3(
                (float)((double)(finalLocation.RegionHandle >> 32) + finalLocation.Position.X),
                (float)((double)(finalLocation.RegionHandle & 0xFFFF_FFFF) + finalLocation.Position.Y),
                0);
            var distance = Vector2.Distance(new Vector2(finalTarget.X, finalTarget.Y), new Vector2(peerTarget.X, peerTarget.Y));
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "cross-region-walk",
                code = "WalkToCrossed",
                handle = finalLocation.RegionHandle,
                distance,
                position = Format(finalLocation.Position),
            }));

            if (distance > 3)
            {
                throw new LiveCheckException("WalkToStoppedShortAcrossRegion");
            }
        }

        private static async Task<ulong> FindAdjacentNeighborAsync(
            SecondLifeClient owner,
            ulong currentHandle,
            Vector3 ownerPosition,
            CancellationToken token)
        {
            var currentOriginX = (double)(currentHandle >> 32);
            var currentOriginY = (double)(currentHandle & 0xFFFF_FFFF);
            var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(20);
            while (DateTimeOffset.UtcNow < deadline)
            {
                ulong? best = null;
                var bestDistance = float.MaxValue;
                foreach (var candidate in owner.Regions.Neighbors)
                {
                    var candidateX = (double)(candidate >> 32);
                    var candidateY = (double)(candidate & 0xFFFF_FFFF);
                    var deltaX = candidateX - currentOriginX;
                    var deltaY = candidateY - currentOriginY;
                    if (Math.Abs(deltaX) + Math.Abs(deltaY) != 256)
                    {
                        continue;
                    }

                    var borderDistance = deltaX > 0
                        ? 256 - ownerPosition.X
                        : deltaX < 0
                            ? ownerPosition.X
                            : deltaY > 0 ? 256 - ownerPosition.Y : ownerPosition.Y;
                    if (borderDistance < bestDistance)
                    {
                        bestDistance = borderDistance;
                        best = candidate;
                    }
                }

                if (best is { } found)
                {
                    return found;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(300), token).ConfigureAwait(false);
            }

            throw new LiveCheckException("NoAdjacentRegionConnected");
        }

        private static (Vector3 Peer, Vector3 Heading) BorderPeerPosition(double deltaX, double deltaY)
        {
            const float margin = 40;
            const float height = 60;
            var near = 256 - margin;
            if (deltaX > 0)
            {
                return (new Vector3(margin, 128, height), Vector3.UnitX);
            }

            if (deltaX < 0)
            {
                return (new Vector3(near, 128, height), -Vector3.UnitX);
            }

            if (deltaY > 0)
            {
                return (new Vector3(128, margin, height), Vector3.UnitY);
            }

            return (new Vector3(128, near, height), -Vector3.UnitY);
        }

        private static async Task WaitForNeighborAsync(
            SecondLifeClient client,
            ulong regionHandle,
            TimeSpan timeout,
            CancellationToken token)
        {
            var deadline = DateTimeOffset.UtcNow + timeout;
            while (DateTimeOffset.UtcNow < deadline)
            {
                if (client.Regions.Neighbors.Contains(regionHandle) == true)
                {
                    return;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(250), token).ConfigureAwait(false);
            }

            throw new LiveCheckException("NeighborRegionNotRestored:" + regionHandle);
        }

        private static async Task WaitForRegionHandleAsync(
            SecondLifeClient client,
            ulong regionHandle,
            TimeSpan timeout,
            CancellationToken token)
        {
            var deadline = DateTimeOffset.UtcNow + timeout;
            while (DateTimeOffset.UtcNow < deadline)
            {
                if (client.Avatar.Location is { } location && location.RegionHandle == regionHandle)
                {
                    return;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(250), token).ConfigureAwait(false);
            }

            throw new LiveCheckException("RegionHandleNotReached:" + Format(client.Avatar.Location?.Position));
        }

        /// <summary>
        /// Releases held movement once the session accepts it. The avatar's region handle changes when the crossing
        /// is observed, a moment before the promoted region is ready for movement again.
        /// </summary>
        private static async Task ReleaseInputAsync(SecondLifeClient client, CancellationToken token)
        {
            var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(15);
            while (true)
            {
                try
                {
                    await client.Movement.SetInputAsync(MovementControls.None, token).ConfigureAwait(false);
                    return;
                }
                catch (InvalidOperationException) when (DateTimeOffset.UtcNow < deadline)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(250), token).ConfigureAwait(false);
                }
            }
        }

        private static async Task<bool> WaitForRegionChangeAsync(
            SecondLifeClient client,
            ulong originalHandle,
            TimeSpan timeout,
            CancellationToken token)
        {
            var deadline = DateTimeOffset.UtcNow + timeout;
            while (DateTimeOffset.UtcNow < deadline)
            {
                if (client.Avatar.Location is { } location && location.RegionHandle != originalHandle)
                {
                    return true;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(250), token).ConfigureAwait(false);
            }

            return false;
        }

        private static string Format(Vector3? position)
        {
            return position is { } value
                ? FormattableString.Invariant($"{value.X:0},{value.Y:0},{value.Z:0}")
                : string.Empty;
        }
    }
}
