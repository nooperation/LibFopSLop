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
            using var outcomes = sitter.Subscribe<ClientEvent>();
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
                await Task.WhenAll(WaitForParentAsync(ownStand, sitter.Avatar.Id, 0, cleanup.Token),
                    WaitForParentAsync(peerStand, sitter.Avatar.Id, 0, cleanup.Token));
                Write("StandingConfirmedByBothBots", objectId);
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
            var compiled = await owner.Objects.UploadScriptAsync(objectId, script.Details.Item.Id, source, running: true, cancellationToken: token);
            if (compiled.Compiled != true || compiled.State.Running != true)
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
