using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectScriptUploadChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token, bool verifyControl = false)
        {
            using var messages = observer.Subscribe<ObjectInstantMessageEvent>();
            var script = await ObjectScriptChecks.RunAsync(owner, objectId, token);
            var itemId = script.Details.Item.Id;
            var invalid = await owner.Objects.UploadScriptAsync(objectId, itemId, "default { this is deliberately invalid LSL; }", false, token);
            var invalidState = await owner.Objects.GetScriptStateAsync(objectId, itemId, token);
            if (invalid.Compiled != false || invalid.Errors.Count == 0 || invalid.State is not null || invalidState.Running != false)
            {
                throw new LiveCheckException("ScriptCompileFailureNotReported");
            }

            Write("CompilerRejectionAndStoppedStateConfirmed", objectId, itemId, invalid, invalidState);
            var nonce = $"LibFopSLop script verification {Guid.NewGuid():N}";
            var source = $$"""
                default
                {
                    state_entry()
                    {
                        string message = "{{nonce}}";
                        string marker = llGetObjectDesc();
                        if (llSubStringIndex(marker, "LibFopSLop reset ") == 0)
                        {
                            message = marker + " complete";
                        }
                        llSetObjectDesc(message);
                        llInstantMessage((key)"{{observer.Avatar.Id:D}}", message);
                    }
                }
                """;
            var compiled = await owner.Objects.UploadScriptAsync(objectId, itemId, source, true, token);
            var compiledState = await owner.Objects.GetScriptStateAsync(objectId, itemId, token);
            if (compiled.Compiled != true || compiled.State is not null || compiledState.Running != true || compiledState.Mono != true)
            {
                throw new LiveCheckException("ScriptCompilationOrRunningStateUnconfirmed");
            }

            Write("CompilationAssetAndRunningStateConfirmed", objectId, itemId, compiled, compiledState);
            await VerifyExecutionAsync(owner, observer, objectId, itemId, compiled, nonce, messages, token);
            if (verifyControl == true)
            {
                var stopped = await owner.Objects.SetScriptRunningAsync(objectId, itemId, false, token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-script-control", code = "StoppedStateConfirmed", stopped.Running }));
                var started = await owner.Objects.SetScriptRunningAsync(objectId, itemId, true, token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-script-control", code = "StartedStateConfirmed", started.Running }));
                var marker = $"LibFopSLop reset {Guid.NewGuid():N}";
                await owner.Objects.SetDescriptionAsync(objectId, marker, token);
                var baseline = await observer.Objects.GetPropertiesAsync(objectId, token);
                if (baseline.Description != marker)
                {
                    throw new LiveCheckException("ScriptResetBaselineUnconfirmed");
                }

                using var resetMessages = observer.Subscribe<ObjectInstantMessageEvent>();
                await owner.Objects.RequestScriptResetAsync(objectId, itemId, token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-script-control", code = "ResetRequestedExecutionNotYetConfirmed" }));
                await VerifyExecutionAsync(owner, observer, objectId, itemId, compiled, marker + " complete", resetMessages, token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-script-control", code = "ResetExecutionConfirmedBySecondBot" }));
            }
        }

        private static async Task VerifyExecutionAsync(
            SecondLifeClient owner,
            SecondLifeClient observer,
            Guid objectId,
            Guid itemId,
            ObjectScriptCompilationResult compiled,
            string nonce,
            EventSubscription<ObjectInstantMessageEvent> messages,
            CancellationToken token)
        {
            using var propertyDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var propertyStop = CancellationTokenSource.CreateLinkedTokenSource(token, propertyDeadline.Token);
            try
            {
                while (true)
                {
                    var properties = await observer.Objects.GetPropertiesAsync(objectId, propertyStop.Token);
                    if (properties.Description == nonce)
                    {
                        Write("ExecutionDescriptionObservedBySecondBot", objectId, itemId, compiled, null);
                        break;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), propertyStop.Token);
                }
            }
            catch (OperationCanceledException) when (propertyDeadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("ScriptExecutionDescriptionTimeout");
            }

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await foreach (var message in messages.ReadAllAsync(stop.Token))
                {
                    if (message.Text == nonce)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "script-message-correlation",
                            objectMatches = message.ObjectId == objectId,
                            ownerMatches = message.OwnerId == owner.Avatar.Id,
                            hasObjectId = message.ObjectId is not null,
                            alert = message.IsAlert,
                        }));
                    }

                    if (message.ObjectId == objectId && message.OwnerId == owner.Avatar.Id && message.Text == nonce)
                    {
                        Write("ExecutionObservedBySecondBot", objectId, itemId, compiled, null);
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("ScriptExecutionObserverTimeout");
            }

            throw new LiveCheckException("ScriptExecutionObserverEnded");
        }

        private static void Write(string code, Guid objectId, Guid itemId, ObjectScriptCompilationResult result, ObjectScriptState? state)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-script-upload",
                code,
                objectId,
                itemId,
                compiled = result.Compiled,
                errors = result.Errors.Count,
                uploadState = result.State,
                running = state?.Running,
                mono = state?.Mono,
            }));
        }
    }
}
