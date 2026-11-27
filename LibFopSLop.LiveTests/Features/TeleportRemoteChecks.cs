using System.Numerics;
using System.Text.Json;
using LibFopSLop.Cli;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class TeleportRemoteChecks
    {
        // The viewer sends look_at (0,1,0) unless a camera axis is supplied.
        private static readonly Vector3 DefaultLookAt = new(0, 1, 0);
        private static readonly (int X, int Y)[] FourNeighborOffsets = [(0, 1), (1, 0), (0, -1), (-1, 0)];
        private static readonly (int X, int Y)[] EightNeighborOffsets = [(0, 1), (1, 1), (1, 0), (1, -1), (0, -1), (-1, -1), (-1, 0), (-1, 1)];

        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, IReadOnlyList<SmokeSimulatorProfile> simulators, CancellationToken token)
        {
            if (simulators.Count == 0)
            {
                throw new LiveCheckException("TeleportRouteNeedsConfiguredSimulators");
            }

            var current = owner.Regions.Current ?? throw new LiveCheckException("TeleportRouteOriginNotReady");
            var configuredOrigin = simulators.Select(simulator => ParseLocation(simulator.Location)).FirstOrDefault(location =>
                string.Equals(location.Name, current.Name, StringComparison.OrdinalIgnoreCase));
            (string Name, float X, float Y, float Z) origin = configuredOrigin.Name is null
                ? (current.Name, 128f, 128f, 25f)
                : configuredOrigin;
            var originRegion = new MapRegion((ushort)((current.Handle >> 32) / 256), (ushort)((current.Handle & 0xFFFF_FFFF) / 256), current.Name, 0, 0, 0, 0, Guid.Empty);

            using var teleportProgress = owner.Subscribe<RemoteTeleportStartedEvent>();
            using var neighborEvents = owner.Subscribe<NeighborRegionAnnouncedEvent>();
            using var neighborReady = owner.Subscribe<NeighborRegionReadyEvent>();
            using var transitionEvents = owner.Subscribe<RegionTransitionStartedEvent>();
            StartLogging(teleportProgress, neighborEvents, neighborReady, transitionEvents, token);

            var destinations = new List<Destination>();
            var handles = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase) { [origin.Name] = originRegion.RegionHandle };
            var seen = new HashSet<ulong> { originRegion.RegionHandle };
            foreach (var simulator in simulators.Skip(1))
            {
                var location = ParseLocation(simulator.Location);
                var region = await owner.Map.GetRegionAsync(location.Name, token);
                if (region.Exists == false)
                {
                    continue;
                }

                handles[location.Name] = region.RegionHandle;
                if (seen.Add(region.RegionHandle) == true)
                {
                    destinations.Add(new Destination(location.Name, region.RegionHandle, location.X, location.Y, location.Z, region.Agents));
                }
            }

            // Neighbour handles are simple grid-cell offsets from the configured simulator that lists them.
            foreach (var simulator in simulators)
            {
                var ownerLocation = ParseLocation(simulator.Location);
                if (handles.TryGetValue(ownerLocation.Name, out var ownerHandle) == false)
                {
                    continue;
                }

                // One listed neighbour has no direction, so every orthogonal side is a candidate.
                var offsets = simulator.Neighbors.Count == 8 ? EightNeighborOffsets
                    : simulator.Neighbors.Count == 1 ? FourNeighborOffsets
                    : FourNeighborOffsets;
                var nameCount = simulator.Neighbors.Count == 1 ? 1 : simulator.Neighbors.Count;
                for (var index = 0; index < nameCount; index++)
                {
                    var listed = simulator.Neighbors[index];
                    for (var side = 0; side < offsets.Length; side++)
                    {
                        if (simulator.Neighbors.Count != 1 && side != index)
                        {
                            continue;
                        }

                        var handle = Offset(ownerHandle, offsets[side].X, offsets[side].Y);
                        if (handle is { } neighborHandle && seen.Add(neighborHandle) == true)
                        {
                            destinations.Add(new Destination(listed, neighborHandle, 128, 128, 25, null));
                        }
                    }
                }
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "teleport-remote",
                code = "RouteResolved",
                origin = origin.Name,
                originHandle = originRegion.RegionHandle,
                destinations = destinations.Select(destination => new { destination.Name, destination.Handle }).ToArray(),
            }));

            // The viewer keeps sending AgentUpdate during a teleport; the simulator may require a live agent body.
            using var keepAlive = CancellationTokenSource.CreateLinkedTokenSource(token);
            var keepAliveTask = Task.Run(async () =>
            {
                try
                {
                    while (keepAlive.IsCancellationRequested == false)
                    {
                        await owner.Movement.SetInputAsync(MovementControls.None, keepAlive.Token).ConfigureAwait(false);
                        await Task.Delay(TimeSpan.FromMilliseconds(500), keepAlive.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (keepAlive.IsCancellationRequested)
                {
                }
                catch (InvalidOperationException)
                {
                }
            });

            RegionEnteredEvent? arrived = null;
            string? lastFailure = null;
            // Six teleports per minute is the documented grid limit; keep one slot for the return trip.
            var attempts = 0;
            foreach (var destination in destinations)
            {
                if (attempts == 3)
                {
                    break;
                }

                attempts++;
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "teleport-remote",
                    code = "TryingDestination",
                    destination = destination.Name,
                    handle = destination.Handle,
                    agents = destination.Agents,
                }));

                try
                {
                    arrived = await owner.Teleport.ToRegionAsync(destination.Handle,
                        new Vector3(destination.X, destination.Y, destination.Z), DefaultLookAt, token);
                }
                catch (TimeoutException)
                {
                    lastFailure = "TeleportTimeout";
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "teleport-remote",
                        code = "DestinationDidNotFinish",
                        destination = destination.Name,
                    }));
                    continue;
                }
                catch (RemoteTeleportException error)
                {
                    lastFailure = error.Code;
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "teleport-remote",
                        code = error.Code,
                        detail = error.Detail,
                        destination = destination.Name,
                    }));
                    continue;
                }

                if (arrived.RegionHandle != destination.Handle
                    || string.Equals(arrived.Name, destination.Name, StringComparison.OrdinalIgnoreCase) == false)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "teleport-remote",
                        code = "ArrivedAtAnotherRegion",
                        expected = destination.Name,
                        expectedHandle = destination.Handle,
                        arrived = arrived.Name,
                        arrivedHandle = arrived.RegionHandle,
                    }));
                    lastFailure = "TeleportArrivedAtAnotherRegion";
                    arrived = null;
                    continue;
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "teleport-remote",
                    code = "ArrivedAtDestination",
                    region = arrived.Name,
                    handle = arrived.RegionHandle,
                }));
                break;
            }

            await keepAlive.CancelAsync();
            await keepAliveTask;

            if (arrived is null)
            {
                throw new LiveCheckException(lastFailure ?? "NoTeleportDestinationConfigured");
            }

            var back = await owner.Teleport.ToRegionAsync(originRegion.RegionHandle,
                new Vector3(origin.X, origin.Y, origin.Z), DefaultLookAt, token);
            if (back.RegionHandle != originRegion.RegionHandle
                || string.Equals(back.Name, origin.Name, StringComparison.OrdinalIgnoreCase) == false)
            {
                throw new LiveCheckException("TeleportDidNotReturnToTheOrigin");
            }

            var peerProfile = await observer.Avatar.GetProfileAsync(owner.Avatar.Id, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "teleport-remote",
                code = "ReturnedToOrigin",
                region = back.Name,
                handle = back.RegionHandle,
                peerGroupCount = peerProfile.Groups?.Count ?? 0,
            }));
        }

        private static ulong? Offset(ulong handle, int deltaX, int deltaY)
        {
            // A region handle packs global metres, so one region is 256 metres in each cell index.
            var x = (long)(handle >> 32) + (deltaX * 256L);
            var y = (long)(handle & 0xFFFF_FFFF) + (deltaY * 256L);
            if (x is < 0 or > 0xFFFF_FFFF || y is < 0 or > 0xFFFF_FFFF)
            {
                return null;
            }

            return ((ulong)x << 32) | (ulong)y;
        }

        private static (string Name, float X, float Y, float Z) ParseLocation(string location)
        {
            var parts = location.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4
                || float.TryParse(parts[^3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) == false
                || float.TryParse(parts[^2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var y) == false
                || float.TryParse(parts[^1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var z) == false)
            {
                throw new LiveCheckException("TeleportRouteLocationMalformed");
            }

            var name = Uri.UnescapeDataString(string.Join('/', parts[..^3]));
            return (name, x, y, z);
        }

        private static void StartLogging(EventSubscription<RemoteTeleportStartedEvent> teleportProgress,
            EventSubscription<NeighborRegionAnnouncedEvent> neighborEvents,
            EventSubscription<NeighborRegionReadyEvent> neighborReady,
            EventSubscription<RegionTransitionStartedEvent> transitionEvents,
            CancellationToken token)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await foreach (var update in teleportProgress.ReadAllAsync(token))
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new { kind = "teleport-remote", code = "TeleportStarted", flags = update.TeleportFlags }));
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
            });
            _ = Task.Run(async () =>
            {
                try
                {
                    await foreach (var update in neighborEvents.ReadAllAsync(token))
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new { kind = "teleport-remote", code = "NeighborAnnounced", handle = update.RegionHandle }));
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
            });
            _ = Task.Run(async () =>
            {
                try
                {
                    await foreach (var update in neighborReady.ReadAllAsync(token))
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new { kind = "teleport-remote", code = "NeighborReady", name = update.RegionName, handle = update.RegionHandle }));
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
            });
            _ = Task.Run(async () =>
            {
                try
                {
                    await foreach (var update in transitionEvents.ReadAllAsync(token))
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new { kind = "teleport-remote", code = "TransitionStarted", reason = update.Kind, handle = update.RegionHandle }));
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
            });
        }

        private sealed record Destination(string Name, ulong Handle, float X, float Y, float Z, byte? Agents);
    }
}
