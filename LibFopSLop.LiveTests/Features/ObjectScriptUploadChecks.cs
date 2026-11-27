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
            var invalid = await UploadCheckedAsync(owner, objectId, itemId, "default { this is deliberately invalid LSL; }", false, script.Details.AssetId, token);
            if (invalid.Compiled != false || invalid.Errors.Count == 0 || invalid.State.Running != false)
            {
                throw new LiveCheckException("ScriptCompileFailureNotReported");
            }

            Write("CompilerRejectionAndStoppedStateConfirmed", objectId, itemId, invalid);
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
            var compiled = await UploadCheckedAsync(owner, objectId, itemId, source, true, script.Details.AssetId, token);
            if (compiled.Compiled != true || compiled.State.Running != true || compiled.State.Mono != true)
            {
                throw new LiveCheckException("ScriptCompilationOrRunningStateUnconfirmed");
            }

            Write("CompilationAssetAndRunningStateConfirmed", objectId, itemId, compiled);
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
                        Write("ExecutionDescriptionObservedBySecondBot", objectId, itemId, compiled);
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
                        Write("ExecutionObservedBySecondBot", objectId, itemId, compiled);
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

        private static void Write(string code, Guid objectId, Guid itemId, ObjectScriptCompilationResult result)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-script-upload",
                code,
                objectId,
                itemId,
                compiled = result.Compiled,
                errors = result.Errors.Count,
                running = result.State.Running,
                mono = result.State.Mono,
            }));
        }

        private static async Task<ObjectScriptCompilationResult> UploadCheckedAsync(
            SecondLifeClient owner,
            Guid objectId,
            Guid itemId,
            string source,
            bool running,
            Guid? originalAsset,
            CancellationToken token)
        {
            using var responses = owner.Subscribe<ObjectScriptUploadResponseEvent>();
            try
            {
                return await owner.Objects.UploadScriptAsync(objectId, itemId, source, running, token);
            }
            catch (ObjectException error) when (error.Code == "ObjectScriptCompilationReadbackTimeout")
            {
                await using var reader = responses.ReadAllAsync(token).GetAsyncEnumerator(token);
                ObjectScriptUploadResponseEvent? upload = null;
                while (await reader.MoveNextAsync() == true)
                {
                    if (reader.Current.ObjectId == objectId && reader.Current.ItemId == itemId)
                    {
                        upload = reader.Current;
                        break;
                    }
                }

                var inventory = await owner.Objects.GetInventoryAsync(objectId, token);
                var item = inventory.Items.SingleOrDefault(entry => entry.Details.Item.Id == itemId);
                var state = await owner.Objects.GetScriptStateAsync(objectId, itemId, token);
                var raw = await owner.Capabilities.SendAsync("RequestTaskInventory", HttpMethod.Get, token, resource: $"?task_id={objectId:D}");
                var map = raw.ReadLlsdXml() as LlsdXml.Map;
                var contents = map?.Entries.GetValueOrDefault("contents") as LlsdXml.Array;
                var fields = contents?.Items.OfType<LlsdXml.Map>().SelectMany(entry => entry.Entries.Keys).Distinct().Order(StringComparer.Ordinal).ToArray();
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "script-upload-readback-mismatch",
                    compiled = upload?.Response.Compiled,
                    assetIdAvailable = item?.Details.AssetId is not null,
                    assetMatches = upload is not null && item?.Details.AssetId == upload.Response.AssetId,
                    assetChanged = item?.Details.AssetId != originalAsset,
                    running = state.Running,
                    mono = state.Mono,
                    luau = state.Luau,
                    luauLanguage = state.LuauLanguage,
                    itemFields = fields,
                }));
                throw;
            }
        }
    }
}
