using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>
    /// The inventory-model deltas an AIS response carries, mirroring <c>AISUpdate::parseMeta</c>
    /// (llaisapi.cpp:1115-1195). The viewer applies them to its local inventory cache; this client keeps no
    /// persistent cache, so they are published for callers that mirror one.
    /// </summary>
    public sealed record InventoryAisDelta(
        IReadOnlyList<Guid> RemovedIds,
        IReadOnlyList<Guid> CreatedItemIds,
        IReadOnlyList<Guid> CreatedCategoryIds,
        IReadOnlyDictionary<Guid, int> UpdatedCategoryVersions)
    {
        public bool IsEmpty => RemovedIds.Count == 0 && CreatedItemIds.Count == 0 && CreatedCategoryIds.Count == 0
            && UpdatedCategoryVersions.Count == 0;
    }

    /// <summary>Published for every non-GET InventoryAPIv3/LibraryAPIv3 reply that carries AIS delta keys.</summary>
    public sealed record InventoryAisDeltaEvent(InventoryAisDelta Delta) : ClientEvent;

    internal static partial class InventoryAis
    {
        internal static InventoryAisDelta ReadDelta(LlsdXml.Value value)
        {
            if (value is not LlsdXml.Map map)
            {
                return new InventoryAisDelta(Array.Empty<Guid>(), Array.Empty<Guid>(), Array.Empty<Guid>(), new Dictionary<Guid, int>());
            }

            // The viewer merges categories, category items, ordinary removals and broken links into one deleted set.
            var removed = new List<Guid>();
            var seen = new HashSet<Guid>();
            AddIds(map, "_categories_removed", removed, seen);
            AddIds(map, "_category_items_removed", removed, seen);
            AddIds(map, "_removed_items", removed, seen);
            AddIds(map, "_broken_links_removed", removed, seen);

            var versions = new Dictionary<Guid, int>();
            if (Field(map, "_updated_category_versions") is LlsdXml.Map updated)
            {
                foreach (var (key, entry) in updated.Entries)
                {
                    if (Guid.TryParseExact(key, "D", out var id) && entry is LlsdXml.Scalar<int> number)
                    {
                        versions[id] = number.Data;
                    }
                }
            }

            return new InventoryAisDelta(removed.AsReadOnly(), ReadIds(map, "_created_items"), ReadIds(map, "_created_categories"), versions);
        }

        private static IReadOnlyList<Guid> ReadIds(LlsdXml.Map map, string key)
        {
            var ids = new List<Guid>();
            var seen = new HashSet<Guid>();
            AddIds(map, key, ids, seen);
            return ids.AsReadOnly();
        }

        private static void AddIds(LlsdXml.Map map, string key, List<Guid> ids, HashSet<Guid> seen)
        {
            if (Field(map, key) is not LlsdXml.Array array)
            {
                return;
            }

            foreach (var entry in array.Items)
            {
                var id = entry switch
                {
                    LlsdXml.Scalar<Guid> uuid => uuid.Data,
                    LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var parsed) => parsed,
                    _ => Guid.Empty,
                };
                if (id != Guid.Empty && seen.Add(id))
                {
                    ids.Add(id);
                }
            }
        }
    }

    internal sealed partial class ClientSession
    {
        private void ObserveInventoryAisDelta(string capability, HttpMethod method, CapabilityResponse response)
        {
            if (method == HttpMethod.Get || capability is not (AgentInventoryCapability or "LibraryAPIv3")
                || response.Status is < 200 or >= 300 || response.Body.IsEmpty)
            {
                return;
            }

            try
            {
                var delta = InventoryAis.ReadDelta(response.ReadLlsdXml());
                if (delta.IsEmpty == false)
                {
                    if (capability == AgentInventoryCapability)
                    {
                        _personalFolders?.Remove(delta.RemovedIds);
                        _personalFolders?.SetVersions(delta.UpdatedCategoryVersions);
                    }

                    _events.TryWrite(new InventoryAisDeltaEvent(delta));
                }
            }
            catch (GridException)
            {
                // A body the caller cannot consume remains the caller's error; observation is best-effort.
            }
        }
    }
}
