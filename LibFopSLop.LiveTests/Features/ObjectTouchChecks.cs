using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectTouchChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient actor, Guid objectId, CancellationToken token)
        {
            using var messages = owner.Subscribe<ObjectInstantMessageEvent>();
            var script = await ObjectScriptChecks.RunAsync(owner, objectId, token);
            var nonce = $"LibFopSLop touch {Guid.NewGuid():N}";
            var source = $$"""
                default
                {
                    touch_start(integer count)
                    {
                        llInstantMessage(llGetOwner(), "{{nonce}} start " + (string)llDetectedKey(0));
                    }
                    touch_end(integer count)
                    {
                        llInstantMessage(llGetOwner(), "{{nonce}} end " + (string)llDetectedKey(0));
                    }
                }
                """;
            var (compilation, compiledState) = await ObjectScriptChecks.UploadAndObserveAsync(owner, objectId, script.Details.Item.Id, source, true, token);
            if (compilation.Compiled != true || compiledState.Running != true)
            {
                throw new LiveCheckException("TouchScriptCompilationUnconfirmed");
            }

            await actor.Objects.RequestTouchAsync(objectId, token);
            var expectedStart = $"{nonce} start {actor.Avatar.Id:D}";
            var expectedEnd = $"{nonce} end {actor.Avatar.Id:D}";
            var started = false;
            var ended = false;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await foreach (var message in messages.ReadAllAsync(stop.Token))
                {
                    if (message.ObjectId != objectId || message.OwnerId != owner.Avatar.Id)
                    {
                        continue;
                    }

                    started |= message.Text == expectedStart;
                    ended |= message.Text == expectedEnd;
                    if (started == true && ended == true)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "object-touch",
                            code = "ScriptConfirmedStartAndEndFromSecondBot",
                            objectId,
                        }));
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("ObjectTouchResponseTimeout");
            }

            throw new LiveCheckException("ObjectTouchObserverEnded");
        }
    }
}
