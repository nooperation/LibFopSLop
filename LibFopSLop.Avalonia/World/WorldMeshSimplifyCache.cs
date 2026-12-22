using System.Numerics;
using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Lite mode: remembers what <see cref="WorldMeshClusterSimplifier"/> made of an attachment, keyed by the
    /// attachment's exact input (vertices, skins, triangle list and cell size). An avatar's fragment is rebuilt
    /// whole whenever one of its parts changes, and without this every rebuild clustered all the unchanged parts
    /// again (about a sixth of a core in a crowd). Two generations bound the memory: when the current one is full
    /// it becomes the previous one, whose entries are dropped unless they are used again.
    /// </summary>
    internal sealed class WorldMeshSimplifyCache
    {
        private readonly object _gate = new();
        private readonly int _generationVertexBudget;
        private Dictionary<Key, Entry> _current = new();
        private Dictionary<Key, Entry> _previous = new();
        private int _currentVertices;
        private long _hits;
        private long _misses;

        public WorldMeshSimplifyCache(int generationVertexBudget)
        {
            _generationVertexBudget = Math.Max(1, generationVertexBudget);
        }

        /// <summary>Identity of one simplifier input: two independent 64-bit hashes and the element counts.</summary>
        public readonly record struct Key(ulong First, ulong Second, int Vertices, int Indices);

        /// <summary>
        /// A stored result. <see cref="Vertices"/> is null when the simplifier left the input as it was;
        /// <see cref="Indices"/> count from the attachment's first vertex.
        /// </summary>
        public sealed record Entry(WorldVertex[]? Vertices, WorldVertexSkin[]? Skins, uint[]? Indices);

        public long Hits => Interlocked.Read(ref _hits);

        public long Misses => Interlocked.Read(ref _misses);

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _current.Count + _previous.Count;
                }
            }
        }

        public static Key KeyOf(
            ReadOnlySpan<WorldVertex> vertices,
            ReadOnlySpan<WorldVertexSkin> skins,
            ReadOnlySpan<uint> indices,
            uint vertexBase,
            float cell)
        {
            var first = 0x9E3779B97F4A7C15UL ^ BitConverter.SingleToUInt32Bits(cell);
            var second = 0xC2B2AE3D27D4EB4FUL + (ulong)indices.Length;
            Mix(MemoryMarshal.AsBytes(vertices), ref first, ref second);
            Mix(MemoryMarshal.AsBytes(skins), ref first, ref second);
            // Indices are hashed from the attachment's first vertex: where the attachment sits in a build varies.
            var index = 0;
            for (; index + 1 < indices.Length; index += 2)
            {
                Mix((ulong)(indices[index] - vertexBase) | ((ulong)(indices[index + 1] - vertexBase) << 32), ref first, ref second);
            }

            if (index < indices.Length)
            {
                Mix(indices[index] - vertexBase, ref first, ref second);
            }

            return new Key(first, second, vertices.Length, indices.Length);
        }

        public bool TryGet(Key key, out Entry entry)
        {
            lock (_gate)
            {
                if (_current.TryGetValue(key, out entry!))
                {
                    _hits++;
                    return true;
                }

                if (_previous.Remove(key, out entry!))
                {
                    // Still in use: carry it into the current generation.
                    Add(key, entry);
                    _hits++;
                    return true;
                }

                _misses++;
                return false;
            }
        }

        /// <summary>Stores a simplified result; <paramref name="indices"/> hold <paramref name="vertexBase"/> + a vertex index.</summary>
        public void Store(Key key, ReadOnlySpan<WorldVertex> vertices, ReadOnlySpan<WorldVertexSkin> skins, ReadOnlySpan<uint> indices, uint vertexBase)
        {
            var relative = new uint[indices.Length];
            for (var index = 0; index < relative.Length; index++)
            {
                relative[index] = indices[index] - vertexBase;
            }

            var entry = new Entry(vertices.ToArray(), skins.ToArray(), relative);
            lock (_gate)
            {
                Add(key, entry);
            }
        }

        /// <summary>Remembers that the simplifier leaves this input unchanged.</summary>
        public void StoreUnchanged(Key key)
        {
            lock (_gate)
            {
                Add(key, new Entry(null, null, null));
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _current = new Dictionary<Key, Entry>();
                _previous = new Dictionary<Key, Entry>();
                _currentVertices = 0;
            }
        }

        private void Add(Key key, Entry entry)
        {
            // An unchanged marker costs next to nothing; count it as a few vertices so markers alone still rotate.
            var cost = entry.Vertices?.Length ?? 4;
            if (_currentVertices + cost > _generationVertexBudget && _current.Count > 0)
            {
                _previous = _current;
                _current = new Dictionary<Key, Entry>();
                _currentVertices = 0;
            }

            if (_current.TryAdd(key, entry))
            {
                _currentVertices += cost;
            }
        }

        private static void Mix(ReadOnlySpan<byte> bytes, ref ulong first, ref ulong second)
        {
            var words = MemoryMarshal.Cast<byte, ulong>(bytes);
            foreach (var word in words)
            {
                Mix(word, ref first, ref second);
            }

            var tail = 0UL;
            var shift = 0;
            foreach (var value in bytes[(words.Length * sizeof(ulong))..])
            {
                tail |= (ulong)value << shift;
                shift += 8;
            }

            Mix(tail ^ ((ulong)bytes.Length << 56), ref first, ref second);
        }

        private static void Mix(ulong word, ref ulong first, ref ulong second)
        {
            first = BitOperations.RotateLeft((first ^ word) * 0x9E3779B97F4A7C15UL, 27) + 0x165667B19E3779F9UL;
            second = (BitOperations.RotateLeft(second, 31) + word) * 0xC2B2AE3D27D4EB4FUL;
            second ^= second >> 29;
        }
    }
}
