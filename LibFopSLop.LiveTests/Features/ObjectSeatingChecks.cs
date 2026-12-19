using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectSeatingChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient sitter, Guid objectId, CancellationToken token)
        {
            await RunAsync(owner, sitter, objectId, true, token);
        }

        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient sitter, Guid objectId, bool scripted, CancellationToken token)
        {
            using var messages = owner.Subscribe<ObjectInstantMessageEvent>();
            // Every client event in a busy region overruns a bounded queue; keep the overflow so the seat outcome survives.
            using var outcomes = sitter.Subscribe<ClientEvent>(4096).BufferOnOverflow();
            var nonce = $"LibFopSLop seat {Guid.NewGuid():N}";
            if (scripted == true)
            {
                await PrepareScriptAsync(owner, objectId, nonce, token);
            }
            else
            {
                var original = await owner.Objects.GetStateAsync(objectId, token);
                var position = original.Position ?? throw new LiveCheckException("SeatPositionUnavailable");
                await owner.Objects.SetTransformAsync(objectId, new ObjectTransform(Position: position + new Vector3(4, 0, 0)), token);
            }

            var seat = await owner.Objects.GetStateAsync(objectId, token);
            using var observer = owner.Subscribe<AvatarChangedEvent>();
            try
            {
                var seated = await sitter.Movement.SitOnAsync(objectId, token);
                if (seated.Id != sitter.Avatar.Id || seated.ParentLocalId != seat.LocalId)
                {
                    throw new LiveCheckException("SeatParentMismatch");
                }

                await WaitForParentAsync(observer, sitter.Avatar.Id, seat.LocalId, token);
                if (scripted == true)
                {
                    await WaitForScriptAsync(messages, objectId, owner.Avatar.Id, $"{nonce} seated {sitter.Avatar.Id:D}", token);
                    Write("SeatingConfirmedBySitterObserverAndScript", objectId);
                }
                else
                {
                    var approached = await WaitForSeatOutcomeAsync(outcomes, objectId, token);
                    Write(approached == true ? "ApproachReachedAndSeatingConfirmedByBothBots" : "ServerSeatingConfirmedWithoutLocalApproach", objectId);
                }
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                using var ownStand = sitter.Subscribe<AvatarChangedEvent>();
                using var peerStand = owner.Subscribe<AvatarChangedEvent>();
                await sitter.Movement.StandAsync(cleanup.Token);
                await Task.WhenAll(WaitForParentAsync(ownStand, sitter.Avatar.Id, 0, cleanup.Token), WaitForParentAsync(peerStand, sitter.Avatar.Id, 0, cleanup.Token));
                Write("StandingConfirmedByBothBots", objectId);
            }

            await VerifyLinkedChildSeatAsync(owner, sitter, objectId, token);
        }

        /// <summary>The viewer sends the picked child's UUID in AgentRequestSit and the seat transform composes through the linkset.</summary>
        private static async Task VerifyLinkedChildSeatAsync(SecondLifeClient owner, SecondLifeClient sitter, Guid rootId, CancellationToken token)
        {
            var root = await owner.Objects.GetStateAsync(rootId, token);
            var rootPosition = root.Position ?? throw new LiveCheckException("ChildSeatRootPositionUnavailable");
            Guid? childId = null;
            try
            {
                var near = rootPosition + new Vector3(1.5f, 0, 0);
                var child = await owner.Objects.CreateAsync(new ObjectCreation(near - new Vector3(0, 0, 10))
                {
                    Placement = ObjectPlacement.Raycast,
                    RayStart = near + new Vector3(0, 0, 2),
                }, token);
                childId = child.Id;
                await owner.Objects.LinkAsync(rootId, [child.Id], token);
                var linkedRoot = await owner.Objects.GetStateAsync(rootId, token);
                var seat = await owner.Objects.GetStateAsync(child.Id, token);
                if (seat.ParentLocalId != linkedRoot.LocalId)
                {
                    throw new LiveCheckException("ChildSeatHierarchyUnavailable");
                }

                using var observer = owner.Subscribe<AvatarChangedEvent>();
                var seated = await sitter.Movement.SitOnAsync(child.Id, token);
                if (seated.Id != sitter.Avatar.Id
                    || (seated.ParentLocalId != seat.LocalId && seated.ParentLocalId != linkedRoot.LocalId))
                {
                    throw new LiveCheckException("ChildSeatParentMismatch");
                }

                var expectedParent = seated.ParentLocalId;
                await WaitForParentAsync(observer, sitter.Avatar.Id, expectedParent, token);
                Write("LinkedChildSeatConfirmedByBothBots", child.Id);
                using var ownStand = sitter.Subscribe<AvatarChangedEvent>();
                using var peerStand = owner.Subscribe<AvatarChangedEvent>();
                await sitter.Movement.StandAsync(token);
                await Task.WhenAll(WaitForParentAsync(ownStand, sitter.Avatar.Id, 0, token), WaitForParentAsync(peerStand, sitter.Avatar.Id, 0, token));
                Write("ChildSeatStandingConfirmedByBothBots", child.Id);
            }
            finally
            {
                if (childId is { } id)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    var child = await owner.Objects.GetStateAsync(id, cleanup.Token);
                    if (child.ParentLocalId != 0)
                    {
                        await owner.Objects.UnlinkAsync([id], cleanup.Token);
                    }

                    await owner.Objects.DeleteAsync(id, cleanup.Token);
                    Write("ChildSeatObjectRemoved", id);
                }
            }
        }

        private static async Task PrepareScriptAsync(SecondLifeClient owner, Guid objectId, string nonce, CancellationToken token)
        {
            var script = await ObjectScriptChecks.RunAsync(owner, objectId, token);
            var source = $$"""
                default
                {
                    state_entry()
                    {
                        llSitTarget(<0.0, 0.0, 0.75>, ZERO_ROTATION);
                        llSetObjectDesc("{{nonce}} ready");
                    }
                    changed(integer changes)
                    {
                        if (changes & CHANGED_LINK)
                        {
                            key sitter = llAvatarOnSitTarget();
                            if (sitter != NULL_KEY)
                            {
                                llInstantMessage(llGetOwner(), "{{nonce}} seated " + (string)sitter);
                            }
                            else
                            {
                                llInstantMessage(llGetOwner(), "{{nonce}} stood");
                            }
                        }
                    }
                }
                """;
            var (compiled, compiledState) = await ObjectScriptChecks.UploadAndObserveAsync(owner, objectId, script.Details.Item.Id, source, true, token);
            if (compiled.Compiled != true || compiledState.Running != true)
            {
                throw new LiveCheckException("SeatScriptCompilationUnconfirmed");
            }

            using var readiness = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var readyStop = CancellationTokenSource.CreateLinkedTokenSource(token, readiness.Token);
            try
            {
                while ((await owner.Objects.GetPropertiesAsync(objectId, readyStop.Token)).Description != $"{nonce} ready")
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(200), readyStop.Token);
                }
            }
            catch (OperationCanceledException) when (readiness.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("SeatScriptExecutionUnconfirmed");
            }

        }

        private static async Task WaitForParentAsync(EventSubscription<AvatarChangedEvent> events, Guid agentId, uint parentId, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await foreach (var update in events.ReadAllAsync(stop.Token))
                {
                    if (update.Change != SceneChange.Removed && update.Entity.Id == agentId && update.Entity.ParentLocalId == parentId)
                    {
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("SeatParentObservationTimeout");
            }

            throw new LiveCheckException("SeatParentObservationEnded");
        }

        private static async Task<bool> WaitForSeatOutcomeAsync(EventSubscription<ClientEvent> events, Guid objectId, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            var approached = false;
            try
            {
                await foreach (var update in events.ReadAllAsync(stop.Token))
                {
                    if (update is AvatarSitApproachReachedEvent approach && approach.ObjectId == objectId)
                    {
                        approached = true;
                    }
                    else if (update is AvatarSeatedEvent seated && seated.ObjectId == objectId)
                    {
                        return approached;
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("SeatOutcomeNotObserved");
            }

            throw new LiveCheckException("SeatOutcomeObservationEnded");
        }

        private static async Task WaitForScriptAsync(EventSubscription<ObjectInstantMessageEvent> messages, Guid objectId, Guid ownerId, string expected, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await foreach (var message in messages.ReadAllAsync(stop.Token))
                {
                    if (message.ObjectId == objectId && message.OwnerId == ownerId && message.Text == expected)
                    {
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("SeatScriptObservationTimeout");
            }

            throw new LiveCheckException("SeatScriptObservationEnded");
        }

        private static void Write(string code, Guid objectId)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-seating", code, objectId }));
        }
    }
}
