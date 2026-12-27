using System.Numerics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Puts back what was taken or deleted by mistake, where it stood. The official viewer's own entry for this is commented
    /// out (llinventorybridge.cpp:7421) and its message retired, so the item is rezzed and then moved to its old place.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private const int RemovedObjectsKept = 10;

        private readonly List<RemovedObjects> _removedObjects = [];
        private bool _isPuttingBack;

        /// <summary>Objects that became one inventory item, with the places they had in their region.</summary>
        internal sealed record RemovedObjects(Guid ItemId, string What, ulong Region, IReadOnlyList<RemovedPlace> Places, bool WasTaken);

        internal readonly record struct RemovedPlace(Vector3 Position, Quaternion Rotation);

        /// <summary>What <see cref="PutBackAsync"/> would put back; null when nothing was taken or deleted in this region.</summary>
        public string? PutBackName => LastRemovedHere()?.What;

        /// <summary>Puts the last taken or deleted objects back; again for the ones before.</summary>
        public async Task PutBackAsync()
        {
            if (_session.Client is not { } client || _isPuttingBack)
            {
                return;
            }

            if (LastRemovedHere() is not { } removed)
            {
                AddSystemMessage("Nothing was taken or deleted in this region since you signed in.", ChatMessageKind.System);
                return;
            }

            _isPuttingBack = true;
            try
            {
                var roots = await RezNearAsync(client, removed, _sessionLifetime.Token).ConfigureAwait(true);
                _removedObjects.Remove(removed);
                await MoveToOldPlacesAsync(client, removed, roots, _sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("object-removal", "Objects put back.", new
                {
                    removed.ItemId,
                    places = removed.Places.Select(static place => place.Position.ToString()).ToArray(),
                    roots = roots.Select(static root => root.Id).ToArray(),
                });
                AddSystemMessage(roots.Count == removed.Places.Count
                    ? $"Put {removed.What} back."
                    : $"Put {removed.What} back, but {roots.Count} of {removed.Places.Count} objects came.", ChatMessageKind.System);
                // When some objects did not come, the item is all that is left of them
                if (removed.WasTaken && roots.Count >= removed.Places.Count)
                {
                    // The item that taking made would stay in its folder as a second one
                    await TrashLeftoverItemAsync(client, removed.ItemId).ConfigureAwait(true);
                }
            }
            catch (ObjectException error) when (error.Code == "ObjectCreationTimeout")
            {
                DiagnosticsHub.Record("object-removal", "No answer to putting objects back.", new { removed.ItemId });
                AddSystemMessage($"The region did not answer when putting {removed.What} back. It may still appear; look first, then choose Put back again if it does not.", ChatMessageKind.Notice);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("object-removal", "Objects not put back.", new { removed.ItemId, error = exception.Message });
                AddSystemMessage($"Could not put {removed.What} back. {ErrorText.Describe(exception)}", ChatMessageKind.Notice);
            }
            finally
            {
                _isPuttingBack = false;
            }
        }

        /// <summary>Remembers where the objects of an order stood, once their items have come.</summary>
        private void RememberRemoved(ObjectArrivalWatch.Order order, WorldObjectSnapshot?[] roots, string what, bool separate, bool wasTaken)
        {
            if (order.Missing > 0 || roots.Any(static root => root?.Position is null))
            {
                return;
            }

            var region = roots[0]!.RegionHandle;
            if (separate == false)
            {
                Remember(new RemovedObjects(order.Arrived[0].ItemId, what, region, [.. roots.Select(static root => PlaceOf(root!))], wasTaken));
                return;
            }

            // Items of the same name cannot be told apart, so it is not known which stood where
            foreach (var root in roots)
            {
                var name = root!.Properties?.Name;
                var items = order.Arrived.Where(item => item.Name == name).ToArray();
                if (items.Length == 1)
                {
                    Remember(new RemovedObjects(items[0].ItemId, NameOrThis(name ?? string.Empty), region, [PlaceOf(root)], wasTaken));
                }
            }

            static RemovedPlace PlaceOf(WorldObjectSnapshot root) => new(root.Position!.Value, root.Rotation ?? Quaternion.Identity);
        }

        private void Remember(RemovedObjects removed)
        {
            _removedObjects.Add(removed);
            if (_removedObjects.Count > RemovedObjectsKept)
            {
                _removedObjects.RemoveAt(0);
            }
        }

        private RemovedObjects? LastRemovedHere()
        {
            var region = _session.Client?.Avatar.Location?.RegionHandle;
            return _removedObjects.LastOrDefault(removed => removed.Region == region);
        }

        /// <summary>
        /// Rezzes the item on what is below its old place. What hung in the air has nothing there, and the region refuses then;
        /// the ground under the avatar serves instead. Only then: after silence the first try may still arrive, and a second
        /// one would leave a copy.
        /// </summary>
        private static async Task<IReadOnlyList<WorldObjectSnapshot>> RezNearAsync(SecondLifeClient client, RemovedObjects removed, CancellationToken token)
        {
            var center = CenterOf(removed.Places.Select(static place => place.Position));
            try
            {
                return await RezBelowAsync(client, removed.ItemId, center, token).ConfigureAwait(true);
            }
            catch (ObjectException error) when (error.Code == "ObjectRezRefused" && client.Avatar.Location is not null)
            {
                return await RezBelowAsync(client, removed.ItemId, client.Avatar.Location!.Position + new Vector3(1.5f, 0, 0), token).ConfigureAwait(true);
            }
        }

        private static Task<IReadOnlyList<WorldObjectSnapshot>> RezBelowAsync(SecondLifeClient client, Guid itemId, Vector3 point, CancellationToken token)
        {
            return client.Objects.RezInventoryObjectsAsync(itemId, new InventoryObjectPlacement(point - Vector3.UnitZ * 5)
            {
                Placement = ObjectPlacement.Raycast,
                RayStart = point + Vector3.UnitZ,
            }, token);
        }

        private static async Task MoveToOldPlacesAsync(SecondLifeClient client, RemovedObjects removed, IReadOnlyList<WorldObjectSnapshot> roots, CancellationToken token)
        {
            foreach (var (root, place) in MatchPlaces([.. roots.Select(static root => root.Position ?? default)], removed.Places)
                .Select(pair => (roots[pair.Root], removed.Places[pair.Place])))
            {
                await client.Objects.SetTransformAsync(root.Id, new ObjectTransform(place.Position, place.Rotation), token).ConfigureAwait(true);
            }
        }

        /// <summary>
        /// Which object belongs to which place. The region puts the objects of one item down arranged as they were, so each
        /// belongs to the place that lies the same way from the middle.
        /// </summary>
        internal static IReadOnlyList<(int Root, int Place)> MatchPlaces(IReadOnlyList<Vector3> roots, IReadOnlyList<RemovedPlace> places)
        {
            // Some that did not come would shift the middle
            if (roots.Count != places.Count)
            {
                return [];
            }

            var shift = CenterOf(places.Select(static place => place.Position)) - CenterOf(roots);
            var free = Enumerable.Range(0, places.Count).ToList();
            var pairs = new List<(int, int)>(roots.Count);
            for (var index = 0; index < roots.Count; index++)
            {
                var nearest = free.MinBy(place => Vector3.DistanceSquared(roots[index] + shift, places[place].Position));
                free.Remove(nearest);
                pairs.Add((index, nearest));
            }

            return pairs;
        }

        private static Vector3 CenterOf(IEnumerable<Vector3> points)
        {
            var sum = Vector3.Zero;
            var count = 0;
            foreach (var point in points)
            {
                sum += point;
                count++;
            }

            return count == 0 ? sum : sum / count;
        }

        private async Task TrashLeftoverItemAsync(SecondLifeClient client, Guid itemId)
        {
            try
            {
                // One that cannot be copied has gone into the world
                var item = await client.Inventory.FetchItemAsync(itemId, cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                await client.Inventory.TrashItemAsync(itemId, _sessionLifetime.Token).ConfigureAwait(true);
                NoteChangedInventoryFolder(item.ParentId);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("object-removal", "No item was left over.", new { itemId, error = exception.Message });
            }
        }
    }
}
