using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Pool for the large arrays a static cell assembly produces (packed vertices, pick tags, raw pick
    /// indices and batched local indices). An array handed out may be longer than asked for: the cell types
    /// carry their vertex and index counts beside the arrays (<see cref="WorldStaticCellGeometry.VertexCount"/>,
    /// <see cref="WorldStaticCellGeometry.IndexCount"/>, <see cref="WorldPickTable.IndexCount"/>), and whatever
    /// lies behind the count is left over from an earlier cell. New arrays are rounded up with
    /// <see cref="RoundUp"/>, because a cell that is still loading grows with every build and would otherwise
    /// never find an array of its next size.
    /// <para>
    /// Ownership is explicit. When a cell's cached assembly is replaced, the arrays only it referenced are
    /// <see cref="Retire">retired</see> under the build sequence that replaced them. They are still
    /// referenced by meshes built before that sequence (the active mesh, pending GPU uploads, picking),
    /// so they stay pending and are never rented until the owner calls <see cref="Release"/> with a
    /// sequence at least as new, which asserts that every older mesh and upload has been dropped.
    /// Without a release call nothing is ever rented and the assembler allocates exactly as before.
    /// </para>
    /// Only large-object-heap arrays are pooled: smaller arrays are cheap gen0 allocations.
    /// </summary>
    internal sealed class StaticCellBufferPool
    {
        /// <summary>Arrays under the large-object-heap threshold are not worth pooling.</summary>
        public const int MinimumPooledBytes = 85_000;

        /// <summary>Upper bound on released arrays waiting to be rented.</summary>
        public const long MaximumPooledBytes = 128L * 1024 * 1024;

        /// <summary>Upper bound on retired arrays waiting for a release; the oldest are dropped first.</summary>
        public const long MaximumPendingBytes = 256L * 1024 * 1024;

        /// <summary>Released arrays not rented within this many build sequences are dropped.</summary>
        public const long MaximumIdleSequences = 8;

        /// <summary>With no array taken or given back for this long the scene has settled, and everything held is let go.</summary>
        public const long RestMilliseconds = 10_000;

        private sealed class PooledBuffer(Array buffer, long bytes, long sequence)
        {
            public Array Buffer { get; } = buffer;

            public long Bytes { get; } = bytes;

            /// <summary>Retire sequence while pending; release sequence once free.</summary>
            public long Sequence { get; set; } = sequence;
        }

        private readonly object _gate = new();
        private readonly List<PooledBuffer> _pending = [];
        private readonly List<PooledBuffer> _freeBytes = [];
        private readonly List<PooledBuffer> _freeUInts = [];
        private readonly HashSet<object> _members = new(ReferenceEqualityComparer.Instance);
        private long _pendingBytes;
        private long _lastUse = Environment.TickCount64;
        private long _pooledBytes;
        private long _rents;
        private long _rentedBytes;
        private long _retiredBytes;
        private long _droppedBytes;

        /// <summary>Retired bytes still waiting for a release.</summary>
        public long PendingBytes
        {
            get
            {
                lock (_gate)
                {
                    return _pendingBytes;
                }
            }
        }

        /// <summary>Released bytes available to rent.</summary>
        public long PooledBytes
        {
            get
            {
                lock (_gate)
                {
                    return _pooledBytes;
                }
            }
        }

        /// <summary>Arrays handed out by <see cref="RentBytes"/>/<see cref="RentUInts"/> since the last clear.</summary>
        public long Rents => Interlocked.Read(ref _rents);

        /// <summary>Bytes handed out by rentals since the last clear (allocation avoided).</summary>
        public long RentedBytes => Interlocked.Read(ref _rentedBytes);

        /// <summary>Bytes retired since the last clear.</summary>
        public long RetiredBytes => Interlocked.Read(ref _retiredBytes);

        /// <summary>Bytes dropped to the GC because a cap or idle limit was hit.</summary>
        public long DroppedBytes => Interlocked.Read(ref _droppedBytes);

        /// <summary>Test hook: whether the array is currently pending or free in this pool.</summary>
        internal bool Contains(Array buffer)
        {
            lock (_gate)
            {
                return _members.Contains(buffer);
            }
        }

        /// <summary>
        /// The length to allocate for a large array of <paramref name="length"/> elements: the next of eight steps
        /// between two powers of two, so at most an eighth more. Lengths too small to pool are returned as they are.
        /// </summary>
        public static int RoundUp(int length, int elementSize)
        {
            if ((long)length * elementSize < MinimumPooledBytes)
            {
                return length;
            }

            var step = 1L << (BitOperations.Log2((uint)length) - 3);
            var rounded = (length + step - 1) / step * step;
            return rounded * elementSize > Array.MaxLength ? length : (int)rounded;
        }

        /// <summary>The shortest released byte array with room for <paramref name="length"/> elements and at most half as many again, or null.</summary>
        public byte[]? RentBytes(int length)
        {
            if (length < MinimumPooledBytes)
            {
                return null;
            }

            return Rent(_freeBytes, length) as byte[];
        }

        /// <summary>The shortest released uint array with room for <paramref name="length"/> elements and at most half as many again, or null.</summary>
        public uint[]? RentUInts(int length)
        {
            if ((long)length * sizeof(uint) < MinimumPooledBytes)
            {
                return null;
            }

            return Rent(_freeUInts, length) as uint[];
        }

        private Array? Rent(List<PooledBuffer> free, int length)
        {
            var longest = length + (length / 2L);
            lock (_gate)
            {
                var best = -1;
                for (var index = 0; index < free.Count; index++)
                {
                    var candidate = free[index].Buffer.Length;
                    if (candidate >= length && candidate <= longest && (best < 0 || candidate < free[best].Buffer.Length))
                    {
                        best = index;
                    }
                }

                if (best < 0)
                {
                    return null;
                }

                _lastUse = Environment.TickCount64;
                var entry = free[best];
                free[best] = free[^1];
                free.RemoveAt(free.Count - 1);
                _members.Remove(entry.Buffer);
                _pooledBytes -= entry.Bytes;
                Interlocked.Increment(ref _rents);
                Interlocked.Add(ref _rentedBytes, entry.Bytes);
                return entry.Buffer;
            }
        }

        /// <summary>
        /// Queues an array that no cached assembly references any more. It may still be read by meshes
        /// built before <paramref name="sequence"/>, so it only becomes rentable after
        /// <see cref="Release"/> is called with <paramref name="sequence"/> or later.
        /// </summary>
        public void Retire(long sequence, Array? buffer)
        {
            if (buffer is not (byte[] or uint[]))
            {
                return;
            }

            var bytes = buffer is byte[] ? (long)buffer.Length : (long)buffer.Length * sizeof(uint);
            if (bytes < MinimumPooledBytes)
            {
                return;
            }

            lock (_gate)
            {
                if (_members.Add(buffer) == false)
                {
                    return;
                }

                _lastUse = Environment.TickCount64;
                _pending.Add(new PooledBuffer(buffer, bytes, sequence));
                _pendingBytes += bytes;
                Interlocked.Add(ref _retiredBytes, bytes);
                var drop = 0;
                while (_pendingBytes > MaximumPendingBytes && drop < _pending.Count)
                {
                    var dropped = _pending[drop++];
                    _members.Remove(dropped.Buffer);
                    _pendingBytes -= dropped.Bytes;
                    Interlocked.Add(ref _droppedBytes, dropped.Bytes);
                }

                if (drop > 0)
                {
                    _pending.RemoveRange(0, drop);
                }
            }
        }

        /// <summary>
        /// Makes arrays retired at or before <paramref name="sequence"/> rentable. The caller asserts that
        /// the mesh produced by build <paramref name="sequence"/> (or a newer one) is the only static mesh
        /// still in use and that every GPU upload of an older mesh has completed or been abandoned.
        /// </summary>
        public void Release(long sequence)
        {
            lock (_gate)
            {
                var kept = 0;
                for (var index = 0; index < _pending.Count; index++)
                {
                    var entry = _pending[index];
                    if (entry.Sequence > sequence)
                    {
                        _pending[kept++] = entry;
                        continue;
                    }

                    _pendingBytes -= entry.Bytes;
                    if (_pooledBytes + entry.Bytes > MaximumPooledBytes)
                    {
                        _members.Remove(entry.Buffer);
                        Interlocked.Add(ref _droppedBytes, entry.Bytes);
                        continue;
                    }

                    entry.Sequence = sequence;
                    (entry.Buffer is byte[] ? _freeBytes : _freeUInts).Add(entry);
                    _pooledBytes += entry.Bytes;
                }

                _pending.RemoveRange(kept, _pending.Count - kept);
                DropIdle(_freeBytes, sequence);
                DropIdle(_freeUInts, sequence);
            }
        }

        private void DropIdle(List<PooledBuffer> free, long sequence)
        {
            for (var index = free.Count - 1; index >= 0; index--)
            {
                var entry = free[index];
                if (sequence - entry.Sequence <= MaximumIdleSequences)
                {
                    continue;
                }

                free[index] = free[^1];
                free.RemoveAt(free.Count - 1);
                _members.Remove(entry.Buffer);
                _pooledBytes -= entry.Bytes;
                Interlocked.Add(ref _droppedBytes, entry.Bytes);
            }
        }

        /// <summary>
        /// Leaves everything to the garbage collector once nothing was rented or retired for <see cref="RestMilliseconds"/>:
        /// up to hundreds of megabytes are worth holding only while cells are being rebuilt. Safe for pending arrays
        /// too, which their last readers simply keep. True when something was let go.
        /// </summary>
        public bool DropAfterRest(long now)
        {
            lock (_gate)
            {
                if (_members.Count == 0 || now - _lastUse < RestMilliseconds)
                {
                    return false;
                }

                Interlocked.Add(ref _droppedBytes, _pendingBytes + _pooledBytes);
                Clear();
                return true;
            }
        }

        /// <summary>Drops every pending and free array (scene reset or new generation).</summary>
        public void Clear()
        {
            lock (_gate)
            {
                _pending.Clear();
                _freeBytes.Clear();
                _freeUInts.Clear();
                _members.Clear();
                _pendingBytes = 0;
                _pooledBytes = 0;
            }
        }
    }
}
