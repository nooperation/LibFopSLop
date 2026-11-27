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
    }
}
