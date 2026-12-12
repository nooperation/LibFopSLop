using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises AgentPause/AgentResume. The fixture owner (bot A) is paused, bot B moves a probe cube it owns for
    /// several seconds, and A must receive no ObjectChangedEvent for that probe while paused; after AgentResume the
    /// next move must reach A. The probe is deleted afterwards; the lifecycle harness deletes its own cube.
    /// </summary>
    internal static class AgentPauseChecks
    {
        public static async Task RunAsync(SecondLifeClient paused, SecondLifeClient mover, Guid objectId, CancellationToken token)
        {
            _ = objectId;
            var position = mover.Avatar.Location?.Position ?? throw new LiveCheckException("AgentPauseMoverPositionMissing");
            Guid? probeId = null;
            try
            {
                var target = position + new Vector3(2, 0, 0);
                var probe = await mover.Objects.CreateAsync(new ObjectCreation(target - new Vector3(0, 0, 10))
                {
                    Placement = ObjectPlacement.Raycast,
                    RayStart = target + new Vector3(0, 0, 2),
                }, token);
                probeId = probe.Id;
                var start = probe.Position ?? target;
                _ = await WaitForProbeAsync(paused, probe.Id, token, 15)
                    ?? throw new LiveCheckException("AgentPauseProbeNotObservedBeforePause");

                using var changes = paused.Subscribe<ObjectChangedEvent>(capacity: 8192);
                await paused.Agent.PauseAsync(token);
                await Task.Delay(TimeSpan.FromSeconds(2), token);

                // Drain anything already queued, then move the probe repeatedly while paused.
                await DrainAsync(changes, TimeSpan.FromMilliseconds(500), token);
                var receivedWhilePaused = 0;
                using (var window = new CancellationTokenSource(TimeSpan.FromSeconds(6)))
                using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token, window.Token))
                {
                    _ = Task.Run(async () =>
                    {
                        for (var index = 0; index < 20 && stop.IsCancellationRequested == false; index++)
                        {
                            try
                            {
                                await mover.Objects.SetTransformAsync(probe.Id,
                                    new ObjectTransform(Position: start + new Vector3(0, 0, index % 2 == 0 ? 0.05f : -0.05f)), stop.Token);
                            }
                            catch (Exception)
                            {
                                return;
                            }

                            try
                            {
                                await Task.Delay(TimeSpan.FromMilliseconds(250), stop.Token);
                            }
                            catch (OperationCanceledException)
                            {
                                return;
                            }
                        }
                    }, stop.Token);
                    try
                    {
                        await using var reader = changes.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                        while (await reader.MoveNextAsync() == true)
                        {
                            if (reader.Current.Object.Id == probe.Id)
                            {
                                receivedWhilePaused++;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (window.IsCancellationRequested && token.IsCancellationRequested == false)
                    {
                    }
                }

                if (receivedWhilePaused != 0)
                {
                    throw new LiveCheckException("AgentPauseDidNotStopUpdates");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "agent-pause",
                    code = "PausedAgentReceivedNoProbeUpdates",
                    probe = probe.Id,
                }));

                await paused.Agent.ResumeAsync(token);
                var afterResume = false;
                using (var window = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
                using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token, window.Token))
                {
                    _ = Task.Run(async () =>
                    {
                        for (var index = 0; index < 24 && stop.IsCancellationRequested == false; index++)
                        {
                            try
                            {
                                await mover.Objects.SetTransformAsync(probe.Id,
                                    new ObjectTransform(Position: start + new Vector3(0, 0, index % 2 == 0 ? 0.1f : -0.1f)), stop.Token);
                            }
                            catch (Exception)
                            {
                                return;
                            }

                            try
                            {
                                await Task.Delay(TimeSpan.FromMilliseconds(250), stop.Token);
                            }
                            catch (OperationCanceledException)
                            {
                                return;
                            }
                        }
                    }, stop.Token);
                    try
                    {
                        await using var reader = changes.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                        while (await reader.MoveNextAsync() == true)
                        {
                            if (reader.Current.Object.Id == probe.Id)
                            {
                                afterResume = true;
                                break;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (window.IsCancellationRequested && token.IsCancellationRequested == false)
                    {
                    }
                }

                if (afterResume == false)
                {
                    throw new LiveCheckException("AgentResumeDidNotRestoreUpdates");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "agent-pause",
                    code = "ResumedAgentReceivedProbeUpdates",
                    probe = probe.Id,
                }));
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                try
                {
                    await paused.Agent.ResumeAsync(cleanup.Token);
                }
                catch (Exception)
                {
                    // Resume is idempotent; the session closes anyway.
                }

                if (probeId is { } id && mover.Objects.GetObserved().Any(candidate => candidate.Id == id))
                {
                    try
                    {
                        await mover.Objects.DeleteAsync(id, cleanup.Token);
                    }
                    catch (Exception error) when (error is ObjectException or TimeoutException)
                    {
                    }
                }
            }
        }

        private static async Task<WorldObjectSnapshot?> WaitForProbeAsync(SecondLifeClient client, Guid probeId, CancellationToken token, int seconds)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            while (true)
            {
                var observed = client.Objects.GetObserved().FirstOrDefault(candidate => candidate.Id == probeId);
                if (observed is not null)
                {
                    return observed;
                }

                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(250), stop.Token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested == false)
                {
                    return null;
                }
            }
        }

        /// <summary>Reads and discards events until the channel has been quiet for the given gap.</summary>
        private static async Task DrainAsync(EventSubscription<ObjectChangedEvent> changes, TimeSpan quiet, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            while (true)
            {
                using var gap = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                gap.CancelAfter(quiet);
                try
                {
                    await using var reader = changes.ReadAllAsync(gap.Token).GetAsyncEnumerator(gap.Token);
                    if (await reader.MoveNextAsync() == false)
                    {
                        return;
                    }
                }
                catch (OperationCanceledException) when (gap.IsCancellationRequested && stop.IsCancellationRequested == false)
                {
                    return;
                }
            }
        }
    }
}
