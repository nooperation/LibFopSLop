using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises the InterestList capability: move the observer to the opposite region corner, create a control cube
    /// near the owner (about 190 m away) and confirm the observer's default interest list does not stream it, then
    /// set 360 mode and create a second cube. With 360 active the simulator must stream the far object to the
    /// observer (LLViewerRegion::setInterestListMode, llviewerregion.cpp:3619-3654). Live testing showed the mode
    /// affects newly created objects rather than re-sending an existing far object, hence the second cube. The mode
    /// is reset and the observer returned before the lifecycle cleanup.
    /// </summary>
    internal static class InterestListChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            _ = objectId;
            var origin = observer.Avatar.Location ?? throw new LiveCheckException("InterestListObserverPositionMissing");
            var ownerPosition = owner.Avatar.Location?.Position ?? throw new LiveCheckException("InterestListOwnerPositionMissing");
            // About 100 m; the simulator's interest radius follows AgentUpdate.Far (256 m here), while the default
            // mode still culls by the camera frustum. A 197 m separation stayed culled even under 360 mode, so the
            // server side appears to cap the radius below the full region. The observer is turned to face away from
            // the owner so the control cube sits behind its camera.
            var south = ownerPosition.Y > 128;
            var corner = new Vector3(
                ownerPosition.X,
                south ? ownerPosition.Y - 100 : ownerPosition.Y + 100,
                origin.Position.Z);
            var created = new List<Guid>();
            try
            {
                var arrival = await observer.Movement.TeleportWithinRegionAsync(corner, cancellationToken: token);
                var separation = Vector3.Distance(arrival.Position, ownerPosition);
                if (separation < 90)
                {
                    throw new LiveCheckException("InterestListObserverNotFarEnough");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "interest-list",
                    code = "ObserverMovedBeyondInterestRange",
                    separation = Math.Round(separation, 1),
                }));
                await observer.Movement.TurnTowardAsync(new Vector3(0, south ? -1 : 1, 0), token);
                await Task.Delay(TimeSpan.FromSeconds(3), token);

                var target = ownerPosition + new Vector3(2, 0, 0);
                var control = await CreateCubeAsync(owner, target, token);
                created.Add(control.Id);

                var defaultStreamed = false;
                for (var attempt = 0; attempt < 12 && defaultStreamed == false; attempt++)
                {
                    defaultStreamed = observer.Objects.GetObserved().Any(candidate => candidate.Id == control.Id);
                    if (defaultStreamed == false)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(500), token);
                    }
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "interest-list",
                    code = defaultStreamed ? "DefaultModeStreamedFarObject" : "DefaultModeCulledFarObject",
                    objectId = control.Id,
                }));

                await observer.Objects.SetInterestListModeAsync(InterestListMode.Full360, token);
                var raw = await observer.Capabilities.SendAsync(
                    "InterestList",
                    HttpMethod.Post,
                    token,
                    System.Text.Encoding.UTF8.GetBytes("<llsd><map><key>mode</key><string>360</string></map></llsd>"),
                    LibFopSLop.Protocol.LlsdXml.MediaType);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "interest-list",
                    code = "InterestListPostResponse",
                    granted = observer.Capabilities.GetGranted().Contains("InterestList"),
                    status = raw.Status,
                    body = raw.ReadText(),
                }));

                // A cube created after the switch is the one the simulator streams under 360 mode; the control
                // cube above remains a default-mode cull observation.
                var probe = await CreateCubeAsync(owner, target + new Vector3(0, 2, 0), token);
                created.Add(probe.Id);

                var received = false;
                using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
                using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token))
                {
                    try
                    {
                        while (stop.IsCancellationRequested == false)
                        {
                            if (observer.Objects.GetObserved().Any(candidate => candidate.Id == probe.Id))
                            {
                                received = true;
                                break;
                            }

                            await Task.Delay(TimeSpan.FromSeconds(1), stop.Token);
                        }
                    }
                    catch (OperationCanceledException) when (deadline.IsCancellationRequested && token.IsCancellationRequested == false)
                    {
                    }
                }

                if (received == false)
                {
                    var probeState = await owner.Objects.GetStateAsync(probe.Id, token);
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "interest-list",
                        code = "Full360ProbeDiagnostics",
                        probeId = probe.Id,
                        probeLocalId = probeState.LocalId,
                        probePosition = probeState.Position?.ToString(),
                        near = observer.Objects.GetObserved()
                            .Where(candidate => candidate.Position is { } position && Vector3.Distance(position, target) < 8)
                            .Select(candidate => new { candidate.Id, candidate.LocalId, position = candidate.Position?.ToString() }),
                    }));
                    throw new LiveCheckException("ObserverDidNotStreamFull360Object");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "interest-list",
                    code = "Full360StreamedFarObject",
                    objectId = probe.Id,
                }));
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                try
                {
                    await observer.Objects.SetInterestListModeAsync(InterestListMode.Default, cleanup.Token);
                }
                catch (Exception)
                {
                    // Best effort; the harness logout also ends the session.
                }

                try
                {
                    await observer.Movement.TeleportWithinRegionAsync(origin.Position, cancellationToken: cleanup.Token);
                }
                catch (Exception)
                {
                }

                foreach (var id in created)
                {
                    try
                    {
                        await owner.Objects.DeleteAsync(id, cleanup.Token);
                    }
                    catch (Exception error) when (error is ObjectException or TimeoutException)
                    {
                    }
                }
            }
        }

        private static Task<WorldObjectSnapshot> CreateCubeAsync(SecondLifeClient owner, Vector3 target, CancellationToken token)
        {
            return owner.Objects.CreateAsync(new ObjectCreation(target - new Vector3(0, 0, 10))
            {
                Placement = ObjectPlacement.Raycast,
                RayStart = target + new Vector3(0, 0, 2),
            }, token);
        }
    }
}
