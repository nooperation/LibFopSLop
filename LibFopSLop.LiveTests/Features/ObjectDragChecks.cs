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
        }

        /// <summary>Grab movement of a non-physical object reaches observers through full updates, so motion needs a falling physics object.</summary>
        private static async Task VerifyTerseMotionAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId,
            ObjectFlags originalPhysics, Vector3 position, CancellationToken token)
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
        private static async Task<WorldObjectSnapshot> ObserveMotionAsync(
            IAsyncEnumerator<ObjectChangedEvent> reader, Guid objectId, CancellationToken token)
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
