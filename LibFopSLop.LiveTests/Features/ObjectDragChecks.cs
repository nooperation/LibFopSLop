using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectDragChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var before = await owner.Objects.GetStateAsync(objectId, token);
            if (before.Position is not { } start)
            {
                throw new LiveCheckException("DragStartPositionUnavailable");
            }

            var destination = start + new Vector3(0.5f, 0.5f, 0);
            using var events = owner.Subscribe<ObjectDraggedEvent>();
            var confirmed = await owner.Objects.DragAsync(objectId, destination, token);
            if (confirmed.Position is not { } position || Vector3.DistanceSquared(position, destination) > 0.25f * 0.25f)
            {
                throw new LiveCheckException("DragOwnerReadbackMismatch");
            }

            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token))
            {
                await using var reader = events.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                if (await reader.MoveNextAsync() != true || reader.Current.ObjectId != objectId || reader.Current.Result.Position != position)
                {
                    throw new LiveCheckException("DragEventUnconfirmed");
                }
            }

            var observed = await ObservePositionAsync(observer, objectId, position, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-drag",
                code = "OwnerAndObserverObservedGrabDrivenMovement",
                objectId,
                start = start.ToString(),
                destination = destination.ToString(),
                result = observed.Position?.ToString(),
            }));

            await VerifyTerseMotionAsync(owner, observer, objectId, before.Flags & ObjectFlags.Physics, position, token);
            await VerifyStreamingGrabAsync(owner, observer, objectId, token);
            await VerifyLinkedChildDragAsync(owner, observer, objectId, token);
        }

        /// <summary>
        /// Streams the viewer's pointer grab (BeginGrab -> ObjectGrab, repeated ObjectGrabUpdate, EndGrab ->
        /// ObjectDeGrab) instead of the high-level DragAsync, and requires both bots to observe the movement.
        /// </summary>
        private static async Task VerifyStreamingGrabAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var before = await owner.Objects.GetStateAsync(objectId, token);
            var start = before.Position ?? throw new LiveCheckException("GrabStartPositionUnavailable");
            var target = start + new Vector3(0.5f, -0.5f, 0);
            var grabbed = await owner.Objects.BeginGrabAsync(objectId, cancellationToken: token);
            try
            {
                if (grabbed.ObjectId != objectId || Vector3.DistanceSquared(grabbed.GrabOffset, Vector3.Zero) >= 0.0001f)
                {
                    throw new LiveCheckException("GrabSessionShapeMismatch");
                }

                for (var step = 1; step <= 4; step++)
                {
                    await owner.Objects.UpdateGrabAsync(grabbed, Vector3.Lerp(start, target, step / 4f), token);
                    await Task.Delay(120, token);
                }
            }
            finally
            {
                await owner.Objects.EndGrabAsync(grabbed, token);
            }

            var ownerState = await ObservePositionAsync(owner, objectId, target, token);
            var observed = await ObservePositionAsync(observer, objectId, target, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-drag",
                code = "StreamingGrabObserverConfirmed",
                objectId,
                start = start.ToString(),
                target = target.ToString(),
                owner = ownerState.Position?.ToString(),
                observer = observed.Position?.ToString(),
            }));
        }

        /// <summary>The viewer's grab tool can pick a linked child in Edit Linked Parts; send its local id and root-relative offset.</summary>
        private static async Task VerifyLinkedChildDragAsync(SecondLifeClient owner, SecondLifeClient observer, Guid rootId, CancellationToken token)
        {
            Guid? childId = null;
            try
            {
                var root = await owner.Objects.GetStateAsync(rootId, token);
                var rootPosition = root.Position ?? throw new LiveCheckException("ChildDragRootPositionUnavailable");
                var near = rootPosition + new Vector3(1.5f, 0, 0);
                var child = await owner.Objects.CreateAsync(new ObjectCreation(near - new Vector3(0, 0, 10))
                {
                    Placement = ObjectPlacement.Raycast,
                    RayStart = near + new Vector3(0, 0, 2),
                }, token);
                childId = child.Id;
                await owner.Objects.LinkAsync(rootId, [child.Id], token);
                var linkedRoot = await owner.Objects.GetStateAsync(rootId, token);
                var linkedChild = await owner.Objects.GetStateAsync(child.Id, token);
                if (linkedRoot.Position is not { } linkedPosition
                    || linkedChild.ParentLocalId != linkedRoot.LocalId
                    || linkedChild.Position is not { } partPosition)
                {
                    throw new LiveCheckException("ChildDragHierarchyUnavailable");
                }

                var rotation = linkedRoot.Rotation ?? Quaternion.Identity;
                var childWorld = linkedPosition + Vector3.Transform(partPosition, rotation);
                var destination = childWorld + new Vector3(0.5f, 0.5f, 0);
                var confirmed = await owner.Objects.DragAsync(child.Id, destination, token);
                var movedRoot = await owner.Objects.GetStateAsync(rootId, token);
                var confirmedWorld = movedRoot.Position is { } movedPosition && confirmed.Position is { } confirmedPart
                    ? movedPosition + Vector3.Transform(confirmedPart, movedRoot.Rotation ?? Quaternion.Identity)
                    : throw new LiveCheckException("ChildDragReadbackUnavailable");
                if (confirmed.ParentLocalId != linkedRoot.LocalId || Vector3.DistanceSquared(confirmedWorld, destination) > 0.25f * 0.25f)
                {
                    throw new LiveCheckException("ChildDragOwnerReadbackMismatch");
                }

                var observedRoot = await observer.Objects.GetStateAsync(rootId, token);
                var observedChild = await observer.Objects.GetStateAsync(child.Id, token);
                var observedWorld = observedRoot.Position is { } observedPosition && observedChild.Position is { } observedPart
                    ? observedPosition + Vector3.Transform(observedPart, observedRoot.Rotation ?? Quaternion.Identity)
                    : throw new LiveCheckException("ChildDragObserverReadbackUnavailable");
                if (observedChild.ParentLocalId != observedRoot.LocalId
                    || Vector3.DistanceSquared(observedWorld, destination) > 0.25f * 0.25f)
                {
                    throw new LiveCheckException("ChildDragObserverReadbackMismatch");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-drag",
                    code = "LinkedChildGrabConfirmedByBothBots",
                    rootId,
                    childId = child.Id,
                    requestedWorld = destination.ToString(),
                    ownerWorld = confirmedWorld.ToString(),
                    observerWorld = observedWorld.ToString(),
                }));
            }
            finally
            {
                if (childId is { } id)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    try
                    {
                        var state = await owner.Objects.GetStateAsync(id, cleanup.Token);
                        if (state.ParentLocalId != 0)
                        {
                            await owner.Objects.UnlinkAsync([id], cleanup.Token);
                        }

                        await owner.Objects.DeleteAsync(id, cleanup.Token);
                        Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-drag", code = "LinkedChildRemoved", childId = id }));
                    }
                    catch (Exception error) when (error is ObjectException or LiveCheckException)
                    {
                        Console.Error.WriteLine("object-drag child cleanup: " + error.Message);
                        throw new LiveCheckException("ChildDragCleanupFailed");
                    }
                }
            }
        }

        /// <summary>Grab movement of a non-physical object reaches observers through full updates, so motion needs a falling physics object.</summary>
        private static async Task VerifyTerseMotionAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, ObjectFlags originalPhysics, Vector3 position, CancellationToken token)
        {
            using var events = observer.Subscribe<ObjectChangedEvent>();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            await using var reader = events.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
            await owner.Objects.SetBehaviorAsync(objectId, new ObjectBehavior(Physics: true), token);
            WorldObjectSnapshot moving;
            try
            {
                await owner.Objects.DragAsync(objectId, position + new Vector3(0, 0, 2f), token);
                moving = await ObserveMotionAsync(reader, objectId, token);
            }
            finally
            {
                await owner.Objects.SetBehaviorAsync(objectId, new ObjectBehavior(Physics: (originalPhysics & ObjectFlags.Physics) != 0), token);
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-drag",
                code = "ObserverDecodedTerseMotion",
                objectId,
                position = moving.Position?.ToString(),
                velocity = moving.Velocity?.ToString(),
                acceleration = moving.Acceleration?.ToString(),
                angularVelocity = moving.AngularVelocity?.ToString(),
            }));
        }

        /// <summary>Terse updates stream real motion, so the velocity reaches the observer without a state request.</summary>
        private static async Task<WorldObjectSnapshot> ObserveMotionAsync(IAsyncEnumerator<ObjectChangedEvent> reader, Guid objectId, CancellationToken token)
        {
            try
            {
                while (await reader.MoveNextAsync() == true)
                {
                    var snapshot = reader.Current.Object;
                    if (snapshot.Id == objectId && snapshot.Velocity is { } velocity && velocity.Length() > 0.5f
                        && snapshot.Acceleration is not null && snapshot.AngularVelocity is not null)
                    {
                        return snapshot;
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("ObserverTerseMotionMissing");
            }

            throw new LiveCheckException("ObserverTerseMotionMissing");
        }
        private static async Task<WorldObjectSnapshot> ObservePositionAsync(SecondLifeClient observer, Guid objectId, Vector3 expected, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    var state = await observer.Objects.GetStateAsync(objectId, stop.Token);
                    if (state.Position is { } position && Vector3.DistanceSquared(position, expected) <= 0.25f * 0.25f)
                    {
                        return state;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), stop.Token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("DragObserverReadbackTimeout");
            }
        }
    }
}
