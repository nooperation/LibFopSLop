using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectInventoryChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, Guid objectId, CancellationToken token)
        {
            using var reads = owner.Subscribe<ObjectInventoryReadEvent>();
            await using var reader = reads.ReadAllAsync(token).GetAsyncEnumerator(token);
            var inventory = await owner.Objects.GetInventoryAsync(objectId, token);
            if (inventory.ObjectId != objectId || inventory.Items.Count != 0)
            {
                throw new LiveCheckException("NewPrimitiveInventoryNotEmpty");
            }

            if (await reader.MoveNextAsync() != true || reader.Current.Conditional != false)
            {
                throw new LiveCheckException("FirstInventoryReadWasNotUnconditional");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-inventory",
                objectId,
                serial = inventory.Serial,
                items = inventory.Items.Count,
                result = "SimulatorConfirmedEmpty",
            }));

            var second = await owner.Objects.GetInventoryAsync(objectId, token);
            if (await reader.MoveNextAsync() != true || reader.Current.Conditional != true)
            {
                throw new LiveCheckException("SecondInventoryReadWasNotConditional");
            }

            var conditional = reader.Current;
            if (conditional.Serial != second.Serial)
            {
                throw new LiveCheckException("ConditionalReadSerialMismatch");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-inventory",
                code = conditional.NotModified ? "ConditionalReadNotModified" : "ConditionalReadFullBody",
                objectId,
                serial = second.Serial,
                items = second.Items.Count,
                notModified = conditional.NotModified,
            }));
        }
    }
}
