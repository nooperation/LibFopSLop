namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// First-fit sub-allocator over a linear range of units (vertices or indices) for a shared GPU
    /// buffer arena. Free ranges are kept sorted by start and coalesced with their neighbours on
    /// release, so cells that are rebuilt at similar sizes reuse the space they gave back. Growing adds
    /// the new tail as free space; existing allocations never move (their offsets are baked into
    /// uploaded indices and draw ranges).
    /// </summary>
    internal sealed class WorldRangeAllocator
    {
        private readonly List<(long Start, long Length)> _free = [];

        public WorldRangeAllocator(long capacity)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(capacity);
            Capacity = capacity;
            if (capacity > 0)
            {
                _free.Add((0, capacity));
            }
        }

        public long Capacity { get; private set; }

        public long Used { get; private set; }

        public int FreeRangeCount => _free.Count;

        public long LargestFree
        {
            get
            {
                long largest = 0;
                foreach (var range in _free)
                {
                    largest = Math.Max(largest, range.Length);
                }

                return largest;
            }
        }

        /// <summary>Allocates <paramref name="length"/> contiguous units at the lowest fitting start.</summary>
        public bool TryAllocate(long length, out long start)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(length);
            if (length == 0)
            {
                start = 0;
                return true;
            }

            for (var index = 0; index < _free.Count; index++)
            {
                var range = _free[index];
                if (range.Length < length)
                {
                    continue;
                }

                start = range.Start;
                if (range.Length == length)
                {
                    _free.RemoveAt(index);
                }
                else
                {
                    _free[index] = (range.Start + length, range.Length - length);
                }

                Used += length;
                return true;
            }

            start = -1;
            return false;
        }

        /// <summary>Returns a previously allocated range and merges it with adjacent free space.</summary>
        public void Free(long start, long length)
        {
            if (length <= 0)
            {
                return;
            }

            if (start < 0 || start + length > Capacity)
            {
                throw new ArgumentOutOfRangeException(nameof(start), "The range is outside the allocator.");
            }

            var index = 0;
            while (index < _free.Count && _free[index].Start < start)
            {
                index++;
            }

            if ((index > 0 && _free[index - 1].Start + _free[index - 1].Length > start)
                || (index < _free.Count && start + length > _free[index].Start))
            {
                throw new InvalidOperationException("The range overlaps free space; it was freed twice or never allocated.");
            }

            _free.Insert(index, (start, length));
            Used -= length;
            if (index + 1 < _free.Count && start + length == _free[index + 1].Start)
            {
                _free[index] = (start, length + _free[index + 1].Length);
                _free.RemoveAt(index + 1);
            }

            if (index > 0 && _free[index - 1].Start + _free[index - 1].Length == start)
            {
                _free[index - 1] = (_free[index - 1].Start, _free[index - 1].Length + _free[index].Length);
                _free.RemoveAt(index);
            }
        }

        /// <summary>Extends the capacity; the added tail joins a trailing free range when there is one.</summary>
        public void Grow(long capacity)
        {
            if (capacity <= Capacity)
            {
                return;
            }

            var added = capacity - Capacity;
            if (_free.Count > 0 && _free[^1].Start + _free[^1].Length == Capacity)
            {
                _free[^1] = (_free[^1].Start, _free[^1].Length + added);
            }
            else
            {
                _free.Add((Capacity, added));
            }

            Capacity = capacity;
        }

        /// <summary>Where the last allocation ends.</summary>
        public long End => _free.Count > 0 && _free[^1].Start + _free[^1].Length == Capacity ? _free[^1].Start : Capacity;

        /// <summary>Gives free space at the end back; allocations never move.</summary>
        public void Shrink(long capacity)
        {
            var end = End;
            capacity = Math.Max(capacity, end);
            if (capacity >= Capacity)
            {
                return;
            }

            if (capacity == end)
            {
                _free.RemoveAt(_free.Count - 1);
            }
            else
            {
                _free[^1] = (end, capacity - end);
            }

            Capacity = capacity;
        }

        /// <summary>Forgets every allocation (the arena was cleared).</summary>
        public void Reset()
        {
            _free.Clear();
            Used = 0;
            if (Capacity > 0)
            {
                _free.Add((0, Capacity));
            }
        }

        /// <summary>
        /// Capacity to grow to so <paramref name="length"/> more units fit even when the tail is fully
        /// used: geometric growth (1.5x) bounds the number of GPU copies over a session.
        /// </summary>
        public long GrowthTarget(long length)
        {
            var trailingFree = _free.Count > 0 && _free[^1].Start + _free[^1].Length == Capacity
                ? _free[^1].Length
                : 0;
            var required = Capacity + Math.Max(0, length - trailingFree);
            return Math.Max(required, Capacity + (Capacity / 2));
        }
    }
}
