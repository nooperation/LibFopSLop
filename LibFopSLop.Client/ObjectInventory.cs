using LibFopSLop.Protocol;

namespace LibFopSLop.Client
{
    public sealed record ObjectInventoryItem(InventoryItemDetails Details, bool? Running, bool? Faulted, string? Runtime);

    public sealed record ObjectInventorySnapshot(Guid ObjectId, short Serial, IReadOnlyList<ObjectInventoryItem> Items);

    internal static class ObjectInventory
    {
        internal static ObjectInventorySnapshot Read(LlsdXml.Value value, Guid objectId)
        {
            var map = InventoryAis.Map(value);
            var serial = InventoryAis.Number(map, "inventory_serial");
            if (serial is null or < short.MinValue or > ushort.MaxValue || InventoryAis.Field(map, "contents") is not LlsdXml.Array contents)
            {
                throw InventoryAis.Invalid();
            }

            var ids = new HashSet<Guid>();
            var items = new List<ObjectInventoryItem>();
            foreach (var entry in contents.Items)
            {
                var itemMap = InventoryAis.Map(entry);
                var item = InventoryAis.ReadItem(itemMap);
                if (item.ParentId != objectId || ids.Add(item.Id) == false)
                {
                    throw InventoryAis.Invalid();
                }

                string? runtime = null;
                if (InventoryAis.Field(itemMap, "script") is { } scriptValue)
                {
                    var script = InventoryAis.Map(scriptValue);
                    runtime = InventoryAis.Field(script, "runtime") switch
                    {
                        null or LlsdXml.Undefined => null,
                        LlsdXml.Scalar<string> text => text.Data,
                        _ => throw InventoryAis.Invalid(),
                    };
                }

                items.Add(new ObjectInventoryItem(InventoryAis.ReadDetails(item, itemMap), ReadBoolean(itemMap, "running"), ReadBoolean(itemMap, "faulted"), runtime));
            }

            // The viewer treats the serial as a wrapping 16-bit counter, not an absolute revision.
            return new ObjectInventorySnapshot(objectId, unchecked((short)serial.Value), items.AsReadOnly());
        }

        private static bool? ReadBoolean(LlsdXml.Map map, string key) => InventoryAis.Field(map, key) switch
        {
            null or LlsdXml.Undefined => null,
            LlsdXml.Scalar<bool> boolean => boolean.Data,
            _ => throw InventoryAis.Invalid(),
        };
    }
}
