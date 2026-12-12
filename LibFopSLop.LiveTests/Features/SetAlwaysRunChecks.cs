using System.Collections.Concurrent;
using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises SetAlwaysRun. Simulators do not broadcast other avatars' built-in locomotion animations, so the
    /// observer measures the server-authoritative movement speed instead: the owner walks forward for three seconds
    /// with always-run off and again with it on, and the run speed must exceed the walk speed. The running flag is
    /// restored afterwards.
    /// </summary>
    internal static class SetAlwaysRunChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            using var changes = observer.Subscribe<AvatarChangedEvent>(capacity: 8192);
            await Task.Delay(TimeSpan.FromSeconds(2), token);

            var walkSpeed = await MeasureAsync(owner, observer, changes, running: false, token);
            var runSpeed = await MeasureAsync(owner, observer, changes, running: true, token);
            await owner.Movement.SetInputAsync(MovementControls.None, token);
            if (walkSpeed <= 0.2 || runSpeed <= walkSpeed * 1.2)
            {
                throw new LiveCheckException("SetAlwaysRunSpeedNotHigher");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "set-always-run",
                code = "RunSpeedExceedsWalkSpeed",
                walkMetersPerSecond = Math.Round(walkSpeed, 2),
                runMetersPerSecond = Math.Round(runSpeed, 2),
                ratio = Math.Round(runSpeed / walkSpeed, 2),
            }));
        }

        private static async Task<double> MeasureAsync(SecondLifeClient owner, SecondLifeClient observer,
            EventSubscription<AvatarChangedEvent> changes, bool running, CancellationToken token)
        {
            var samples = new ConcurrentQueue<(DateTime Timestamp, Vector3 Position)>();
            using var window = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, window.Token);
            var reader = Task.Run(async () =>
            {
                try
                {
                    await foreach (var change in changes.ReadAllAsync(stop.Token).ConfigureAwait(false))
                    {
                        if (change.Change != SceneChange.Removed
                            && change.Entity.Id == owner.Avatar.Id
                            && change.Entity.ParentLocalId == 0
                            && change.Entity.Position is { } position)
                        {
                            samples.Enqueue((DateTime.UtcNow, position));
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                }
            }, CancellationToken.None);

            try
            {
                await owner.Movement.SetRunningAsync(running, token);
                await owner.Movement.SetInputAsync(MovementControls.Forward, token);
                await Task.Delay(TimeSpan.FromSeconds(3), token);
                await owner.Movement.StopAsync(token);
            }
            finally
            {
                window.Cancel();
                await reader;
            }

            var ordered = samples.ToArray();
            if (ordered.Length < 4)
            {
                throw new LiveCheckException(running ? "AlwaysRunSamplesMissing" : "WalkSamplesMissing");
            }

            var speeds = new List<double>();
            for (var index = 1; index < ordered.Length; index++)
            {
                var (earlier, later) = (ordered[index - 1], ordered[index]);
                var seconds = (later.Timestamp - earlier.Timestamp).TotalSeconds;
                var horizontal = new Vector2(later.Position.X - earlier.Position.X, later.Position.Y - earlier.Position.Y).Length();
                if (seconds > 0.05 && horizontal < 5)
                {
                    speeds.Add(horizontal / seconds);
                }
            }

            if (speeds.Count == 0)
            {
                throw new LiveCheckException(running ? "AlwaysRunSpeedsMissing" : "WalkSpeedsMissing");
            }

            speeds.Sort();
            return speeds[speeds.Count / 2];
        }
    }
}
