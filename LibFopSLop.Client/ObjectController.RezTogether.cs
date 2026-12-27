using System.Numerics;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>Rezzing an item that holds several objects ("Take as combined item", II_FLAGS_OBJECT_HAS_MULTIPLE_ITEMS).</summary>
    internal sealed partial class ObjectController
    {
        /// <summary>The region says neither how many objects an item holds nor when the last one stands.</summary>
        private static readonly TimeSpan s_rezTogetherQuiet = TimeSpan.FromSeconds(1.5);

        /// <summary>An item cannot hold objects that stood further apart than this from each other.</summary>
        private const float RezTogetherReach = 256;

        private List<WorldObjectSnapshot>? _createdTogether;
        private bool _rezTogetherRefused;

        /// <summary>Sends the same RezObject as for one object and returns every own root that appears after it.</summary>
        internal async Task<IReadOnlyList<WorldObjectSnapshot>> RezTogetherWithinMutationAsync(
            SimInventoryItem item, InventoryObjectPlacement placement, bool removeItem, CancellationToken token)
        {
            var start = placement.RayStart ?? placement.Position + new Vector3(0, 0, 1);
            var bypass = placement.Placement == ObjectPlacement.SurfacePoint;
            var end = bypass ? placement.Position : 2 * placement.Position - start;
            var created = new List<WorldObjectSnapshot>();
            lock (_gate)
            {
                _creationRegion = placement.RegionHandle;
                _createdTogether = created;
                _rezTogetherRefused = false;
            }

            try
            {
                var agent = login();
                var body = SimMessages.RezInventoryObject(agent.Agent, agent.Session, GroupOf(placement), start, end, bypass, item, placement.RayTargetId, removeItem, placement.SelectOnRez);
                await sendToRegion(placement.RegionHandle, MessageId.RezObject, body, true, token).ConfigureAwait(false);

                var sent = time.GetTimestamp();
                var count = 0;
                var lastArrival = sent;
                while (true)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(100), time, token).ConfigureAwait(false);
                    int now;
                    lock (_gate)
                    {
                        if (_rezTogetherRefused)
                        {
                            throw new ObjectException("ObjectRezRefused");
                        }

                        now = created.Count;
                    }

                    if (now != count)
                    {
                        count = now;
                        lastArrival = time.GetTimestamp();
                    }
                    else if (count > 0 && time.GetElapsedTime(lastArrival) >= s_rezTogetherQuiet)
                    {
                        break;
                    }
                    else if (count == 0 && time.GetElapsedTime(sent) >= s_timeout)
                    {
                        throw new ObjectException("ObjectCreationTimeout");
                    }
                }

                lock (_gate)
                {
                    return [.. created
                        .Where(root => Vector3.Distance(root.Position ?? placement.Position, placement.Position) <= RezTogetherReach)
                        .Select(root => _objects.TryGetValue(root.Id, out var latest) ? latest : root)];
                }
            }
            finally
            {
                lock (_gate)
                {
                    _createdTogether = null;
                }
            }
        }

        /// <summary>Call under <see cref="_gate"/> for every root that was not known before.</summary>
        private void NoteRootCreatedTogether(WorldObjectSnapshot root, ulong region)
        {
            if (_createdTogether is not null
                && (root.Flags & ObjectFlags.OwnedByYou) != 0
                && (root.AttachmentState ?? 0) == 0
                && (_creationRegion == 0 || region == _creationRegion))
            {
                _createdTogether.Add(root);
            }
        }
    }
}
