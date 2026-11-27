using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectInventoryRemovalChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, Guid objectId, CancellationToken token)
        {
            var script = await ObjectScriptChecks.RunAsync(owner, objectId, token);
            var sibling = await owner.Objects.CreateScriptAsync(objectId, $"LibFopSLop retained {Guid.NewGuid():N}", enabled: false, cancellationToken: token);
            var inventory = await owner.Objects.RemoveInventoryItemAsync(objectId, script.Details.Item.Id, token);
            if (inventory.Items.Any(item => item.Details.Item.Id == script.Details.Item.Id) == true
                || inventory.Items.Any(item => item.Details.Item.Id == sibling.Details.Item.Id) == false)
            {
                throw new LiveCheckException("ObjectInventoryRemovalUnconfirmed");
            }

            var retained = await owner.Objects.GetScriptStateAsync(objectId, sibling.Details.Item.Id, token);
            if (retained.Running != false)
            {
                throw new LiveCheckException("RetainedScriptStateUnexpected");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-inventory-removal",
                code = "ExactItemAbsenceAndSiblingPreservationConfirmed",
                objectId,
                itemId = script.Details.Item.Id,
                serial = inventory.Serial,
            }));
        }
    }
}
