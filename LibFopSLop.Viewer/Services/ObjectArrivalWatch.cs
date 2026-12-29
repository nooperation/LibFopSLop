using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Finds the inventory items that taking, copying or deleting objects brought. The grid answers such an order with nothing
    /// but the items, and names no order in them, so they are told apart by name and by whether they went to the Trash.
    /// </summary>
    internal sealed class ObjectArrivalWatch
    {
        private const int ObjectAsset = 6;

        private readonly List<Order> _orders = [];

        /// <param name="names">What the objects are called; empty when that is not known.</param>
        /// <param name="items">How many items are to come.</param>
        public Order Expect(IReadOnlyCollection<string> names, int items, bool intoTrash)
        {
            var order = new Order(names, items, intoTrash);
            _orders.Add(order);
            return order;
        }

        /// <summary>The order an item belongs to, or null when it came for another reason.</summary>
        public Order? Arrive(InventoryItemNotifiedEvent item, bool intoTrash)
        {
            if (item.AssetType != ObjectAsset)
            {
                return null;
            }

            var order = _orders.FirstOrDefault(waiting => waiting.IntoTrash == intoTrash && waiting.Names.Contains(item.Name))
                ?? _orders.FirstOrDefault(waiting => waiting.IntoTrash == intoTrash && waiting.Names.Count == 0);
            if (order is null || order.Arrived.Any(earlier => earlier.ItemId == item.ItemId))
            {
                return null;
            }

            order.Arrived.Add(item);
            if (order.Missing == 0)
            {
                _orders.Remove(order);
            }

            return order;
        }

        public void Forget(Order order) => _orders.Remove(order);

        internal sealed record Order(IReadOnlyCollection<string> Names, int Items, bool IntoTrash)
        {
            public List<InventoryItemNotifiedEvent> Arrived { get; } = [];
            public int Missing => Math.Max(0, Items - Arrived.Count);
        }
    }
}
