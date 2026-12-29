using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Local-id lookup over one immutable snapshot object array: an open-addressed table of source positions
    /// in 64 KB chunks. A <c>Dictionary&lt;uint, WorldSceneObject&gt;</c> over a 15k-object scene put ~420 KB
    /// of entries on the large object heap for every published snapshot (39.5 MB in 21 s of London City
    /// streaming), which drove gen2 collections; this table is ~3x smaller and stays in gen0. Duplicate local
    /// ids keep the last object, like the dictionary indexer did. Read-only after construction, so any number
    /// of build and UI threads share it.
    /// </summary>
    internal sealed class WorldLocalIdIndex : IReadOnlyDictionary<uint, WorldSceneObject>
    {
        private const int ChunkShift = 14;
        private const int ChunkMask = (1 << ChunkShift) - 1;

        private readonly IReadOnlyList<WorldSceneObject> _source;
        private readonly WorldSceneObject[]? _array;
        // Source position + 1 per slot; 0 is empty.
        private readonly int[][] _slots;
        private readonly int _shift;
        private readonly int _mask;

        public WorldLocalIdIndex(IReadOnlyList<WorldSceneObject> source)
        {
            ArgumentNullException.ThrowIfNull(source);
            _source = source;
            _array = source as WorldSceneObject[];
            var bits = Math.Max(4, 32 - BitOperations.LeadingZeroCount((uint)Math.Max(1, source.Count * 2 - 1)));
            var capacity = 1 << bits;
            _shift = 32 - bits;
            _mask = capacity - 1;
            var chunkSize = Math.Min(capacity, 1 << ChunkShift);
            _slots = new int[capacity / chunkSize][];
            for (var chunk = 0; chunk < _slots.Length; chunk++)
            {
                _slots[chunk] = new int[chunkSize];
            }

            var count = 0;
            for (var position = 0; position < source.Count; position++)
            {
                var localId = ObjectAt(position).LocalId;
                var slot = Home(localId);
                while (true)
                {
                    ref var entry = ref _slots[slot >> ChunkShift][slot & ChunkMask];
                    if (entry == 0)
                    {
                        entry = position + 1;
                        count++;
                        break;
                    }

                    if (ObjectAt(entry - 1).LocalId == localId)
                    {
                        entry = position + 1;
                        break;
                    }

                    slot = (slot + 1) & _mask;
                }
            }

            Count = count;
        }

        public int Count { get; }

        /// <summary>Memoized parent-chain transforms and orphans for this snapshot (set when published).</summary>
        internal WorldSnapshotIndex.TransformCache? Transforms { get; set; }

        internal IReadOnlyList<WorldSceneObject> Source => _source;

        public WorldSceneObject this[uint key] => TryGetValue(key, out var value)
            ? value
            : throw new KeyNotFoundException($"Local id {key} is not in this snapshot.");

        public IEnumerable<uint> Keys
        {
            get
            {
                foreach (var pair in this)
                {
                    yield return pair.Key;
                }
            }
        }

        public IEnumerable<WorldSceneObject> Values
        {
            get
            {
                foreach (var pair in this)
                {
                    yield return pair.Value;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal WorldSceneObject ObjectAt(int position) => _array is not null ? _array[position] : _source[position];

        /// <summary>The source position of the object that owns <paramref name="localId"/>.</summary>
        internal bool TryGetPosition(uint localId, out int position)
        {
            var slot = Home(localId);
            while (true)
            {
                var entry = _slots[slot >> ChunkShift][slot & ChunkMask];
                if (entry == 0)
                {
                    position = -1;
                    return false;
                }

                if (ObjectAt(entry - 1).LocalId == localId)
                {
                    position = entry - 1;
                    return true;
                }

                slot = (slot + 1) & _mask;
            }
        }

        public bool TryGetValue(uint key, [MaybeNullWhen(false)] out WorldSceneObject value)
        {
            if (TryGetPosition(key, out var position))
            {
                value = ObjectAt(position);
                return true;
            }

            value = null;
            return false;
        }

        public bool ContainsKey(uint key) => TryGetPosition(key, out _);

        public IEnumerator<KeyValuePair<uint, WorldSceneObject>> GetEnumerator()
        {
            for (var position = 0; position < _source.Count; position++)
            {
                var worldObject = ObjectAt(position);
                // A duplicated local id enumerates once, as its winning (last) object.
                if (TryGetPosition(worldObject.LocalId, out var winner) && winner == position)
                {
                    yield return new KeyValuePair<uint, WorldSceneObject>(worldObject.LocalId, worldObject);
                }
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        // Fibonacci hashing: local ids are sequential per region, so the multiply spreads neighbours apart.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int Home(uint localId) => (int)((localId * 0x9E3779B9u) >> _shift) & _mask;
    }
}
