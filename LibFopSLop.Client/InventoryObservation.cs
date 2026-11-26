using System.Runtime.CompilerServices;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public enum InventoryItemChange { Added, Moved, Updated, LeftScope }

    public sealed record InventoryItemChangedEvent(InventoryItemChange Change, InventoryItem Item, InventoryItem? Previous) : ClientEvent;

    public sealed record InventoryItemRemovedEvent(Guid ItemId) : ClientEvent;

    internal static class InventoryObservation
    {
        public static async IAsyncEnumerable<InventoryItemChangedEvent> WatchAsync(
            ClientSession session,
            Guid[] folders,
            TimeSpan interval,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var (connectionToken, clock) = session.GetInventoryObservationContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(connectionToken, cancellationToken);
            var previous = new Dictionary<Guid, InventoryItem>();
            while (true)
            {
                stop.Token.ThrowIfCancellationRequested();
                var current = new Dictionary<Guid, InventoryItem>();
                var inconsistent = false;
                foreach (var id in folders)
                {
                    var folder = await session.FetchInventoryFolderAsync(id, InventorySource.Personal, stop.Token).ConfigureAwait(false);
                    foreach (var item in folder.Items)
                    {
                        if (item.ParentId != id || current.TryAdd(item.Id, item) == false)
                        {
                            inconsistent = true;
                        }
                    }
                }

                // One item can appear in two responses if it moves while folders are being read.
                if (inconsistent == false)
                {
                    foreach (var change in Compare(previous, current))
                    {
                        yield return change;
                    }

                    previous = current;
                }

                await Task.Delay(interval, clock, stop.Token).ConfigureAwait(false);
            }
        }

        internal static IEnumerable<InventoryItemChangedEvent> Compare(IReadOnlyDictionary<Guid, InventoryItem> previous, IReadOnlyDictionary<Guid, InventoryItem> current)
        {
            foreach (var (id, item) in current)
            {
                if (previous.TryGetValue(id, out var old) == false)
                {
                    yield return new(InventoryItemChange.Added, item, null);
                    continue;
                }

                if (old.ParentId != item.ParentId)
                {
                    yield return new(InventoryItemChange.Moved, item, old);
                }

                if ((old with { ParentId = item.ParentId }) != item)
                {
                    yield return new(InventoryItemChange.Updated, item, old);
                }
            }

            foreach (var (id, item) in previous)
            {
                if (current.ContainsKey(id) == false)
                {
                    yield return new(InventoryItemChange.LeftScope, item, item);
                }
            }
        }
    }

    internal sealed partial class ClientSession
    {
        internal (CancellationToken, TimeProvider) GetInventoryObservationContext()
        {
            return (GetRegionContext().Token, _services.Time);
        }

        private void PublishInventoryRemovals(Packet packet, Guid agent, Guid session)
        {
            var body = packet.Body.AsSpan();
            if (body.Length < 33 || body.Length != 33 + 16 * body[32] || new Guid(body[..16], bigEndian: true) != agent
                || new Guid(body.Slice(16, 16), bigEndian: true) != session)
            {
                return;
            }

            for (var offset = 33; offset < body.Length; offset += 16)
            {
                var id = new Guid(body.Slice(offset, 16), bigEndian: true);
                if (id != Guid.Empty)
                {
                    _events.TryWrite(new InventoryItemRemovedEvent(id));
                }
            }
        }
    }
}
