using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectInventoryChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, Guid objectId, CancellationToken token)
        {
            var inventory = await owner.Objects.GetInventoryAsync(objectId, token);
            if (inventory.ObjectId != objectId || inventory.Items.Count != 0)
            {
                throw new LiveCheckException("NewPrimitiveInventoryNotEmpty");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-inventory",
                objectId,
                serial = inventory.Serial,
                items = inventory.Items.Count,
                result = "SimulatorConfirmedEmpty",
            }));
        }
    }
}
