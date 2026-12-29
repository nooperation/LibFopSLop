using System.Collections.Concurrent;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Process-wide interning of object ids into 4-byte handles, so <see cref="WorldVertex"/> stores two ints
    /// instead of two 16-byte <see cref="Guid"/>s (112 → 84 bytes per vertex; vertex arrays were ~60% of the live
    /// heap in a crowded region). Handle 0 is <see cref="Guid.Empty"/>. Handles are never reused, so equal handles
    /// mean equal ids and a stale handle still resolves; the table grows by ~48 bytes per distinct object id seen
    /// (a million objects over a long session is ~48 MB, against ~28 bytes saved per vertex).
    /// </summary>
    internal static class WorldObjectIdTable
    {
        private static readonly ConcurrentDictionary<Guid, int> s_handles = new();
        private static readonly object s_gate = new();
        private static Guid[] s_ids = new Guid[4096];
        private static int s_count = 1;

        // Tessellation stamps the same id on every vertex of an object in a row: one comparison instead of a lookup.
        [ThreadStatic]
        private static Guid t_lastId;

        [ThreadStatic]
        private static int t_lastHandle;

        /// <summary>Distinct non-empty ids interned so far.</summary>
        public static int Count => Volatile.Read(ref s_count) - 1;

        public static int Intern(Guid id)
        {
            if (id == Guid.Empty)
            {
                return 0;
            }

            if (t_lastHandle != 0 && id == t_lastId)
            {
                return t_lastHandle;
            }

            if (s_handles.TryGetValue(id, out var handle) == false)
            {
                lock (s_gate)
                {
                    if (s_handles.TryGetValue(id, out handle) == false)
                    {
                        handle = s_count;
                        var ids = s_ids;
                        if (handle == ids.Length)
                        {
                            var grown = new Guid[ids.Length * 2];
                            Array.Copy(ids, grown, ids.Length);
                            ids = grown;
                        }

                        // Write the slot before the handle can be observed through the dictionary.
                        ids[handle] = id;
                        Volatile.Write(ref s_ids, ids);
                        Volatile.Write(ref s_count, handle + 1);
                        s_handles[id] = handle;
                    }
                }
            }

            t_lastId = id;
            t_lastHandle = handle;
            return handle;
        }

        public static Guid Get(int handle)
        {
            return handle == 0 ? Guid.Empty : Volatile.Read(ref s_ids)[handle];
        }
    }
}
