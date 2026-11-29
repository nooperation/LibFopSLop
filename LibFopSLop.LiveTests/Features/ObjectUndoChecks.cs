using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectUndoChecks
    {
        public static async Task RunAsync(SecondLifeClient first, SecondLifeClient observer, Guid id, CancellationToken token)
        {
            var original = await first.Objects.GetStateAsync(id, token);
            if (original.Position is not { } start)
            {
                throw new LiveCheckException("UndoStartPositionUnavailable");
            }

            var moved = start + new Vector3(0, 0, 1);
            await first.Objects.SetTransformAsync(id, new ObjectTransform(Position: moved), token);
            await ObserveAsync(first, id, start, moved, "Moved", token);
            await ObserveAsync(observer, id, start, moved, "ObserverMoved", token);

            await first.Objects.UndoAsync([id], cancellationToken: token);
            await ObserveAsync(first, id, moved, start, "Undo", token);
            await ObserveAsync(observer, id, moved, start, "ObserverUndo", token);

            await first.Objects.RedoAsync([id], cancellationToken: token);
            await ObserveAsync(first, id, start, moved, "Redo", token);
            await ObserveAsync(observer, id, start, moved, "ObserverRedo", token);
        }

        private static async Task ObserveAsync(SecondLifeClient client, Guid id, Vector3 previous, Vector3 expected, string operation,
            CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    var state = await client.Objects.GetStateAsync(id, linked.Token);
                    if (state.Position is { } position && Vector3.Distance(position, expected) <= 0.05f)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "object-undo-check",
                            code = $"{operation}Confirmed",
                            objectId = id,
                            previous = previous.ToString(),
                            expected = expected.ToString(),
                            observed = position.ToString(),
                        }));
                        return;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), linked.Token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw new LiveCheckException($"{operation}PositionTimeout");
            }
            catch (ObjectException error) when (error.Code is "ObjectStateTimeout" or "ObjectNotObserved")
            {
                throw new LiveCheckException($"{operation}PositionTimeout");
            }
        }
    }
}
