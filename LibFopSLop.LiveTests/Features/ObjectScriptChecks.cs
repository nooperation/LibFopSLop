using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectScriptChecks
    {
        public static async Task<ObjectInventoryItem> RunAsync(SecondLifeClient owner, Guid objectId, CancellationToken token)
        {
            var name = $"LibFopSLop script {Guid.NewGuid():N}";
            var script = await owner.Objects.CreateScriptAsync(objectId, name, "Disabled live verification script", cancellationToken: token);
            var inventory = await owner.Objects.GetInventoryAsync(objectId, token);
            var readback = inventory.Items.SingleOrDefault(item => item.Details.Item.Id == script.Details.Item.Id);
            var state = await owner.Objects.GetScriptStateAsync(objectId, script.Details.Item.Id, token);
            if (readback is null || readback.Details.Item.Name != name || state.Running != false)
            {
                throw new LiveCheckException("DisabledScriptInventoryReadbackUnconfirmed");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-script",
                objectId,
                itemId = script.Details.Item.Id,
                running = state.Running,
                mono = state.Mono,
                runtime = readback.Runtime,
                result = "CreatedAndDisabledConfirmed",
            }));
            return script;
        }
        public static async Task<ObjectScriptState> ReadStateAsync(SecondLifeClient owner, Guid objectId, Guid itemId, CancellationToken token)
        {
            return await owner.Objects.GetScriptStateAsync(objectId, itemId, token);
        }

        /// <summary>
        /// Uploads source and reads the resulting server state. The upload result intentionally carries only the
        /// uploader's compile answer, so checks that need running/runtime state query it explicitly.
        /// </summary>
        public static async Task<(ObjectScriptCompilationResult Compilation, ObjectScriptState State)> UploadAndObserveAsync(
            SecondLifeClient owner, Guid objectId, Guid itemId, string source, bool running, CancellationToken token)
        {
            var compilation = await owner.Objects.UploadScriptAsync(objectId, itemId, source, running, cancellationToken: token);
            var state = await owner.Objects.GetScriptStateAsync(objectId, itemId, token);
            return (compilation, state);
        }
    }
}
