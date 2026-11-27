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

            await ObservePositionAsync(observer, objectId, position, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-drag",
                code = "OwnerAndObserverObservedGrabDrivenMovement",
                objectId,
                start = start.ToString(),
                destination = destination.ToString(),
                result = position.ToString(),
            }));
        }

        private static async Task ObservePositionAsync(SecondLifeClient observer, Guid objectId, Vector3 expected, CancellationToken token)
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
                        return;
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
