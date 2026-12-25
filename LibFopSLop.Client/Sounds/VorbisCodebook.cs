using System.Numerics;

namespace LibFopSLop.Client.Sounds
{
    /// <summary>
    /// A codebook made for one sound: the entries are counted first, then get the shortest codes for it (Huffman). The books
    /// travel in the stream, so they need not be known ones. With <c>valuesPerDimension</c> an entry stands for a vector on a
    /// grid around zero (lookup type 1), without it for a plain number.
    /// </summary>
    internal sealed class VorbisCodebook
    {
        private const int LongestCode = 24;

        private readonly int _dimensions;
        private readonly int _valuesPerDimension;
        private readonly int _step;
        private readonly long[] _counts;
        private readonly int[] _lengths;
        private readonly uint[] _codes;

        /// <summary>For plain numbers; <paramref name="dimensions"/> is what a decoder takes one entry for.</summary>
        public VorbisCodebook(int entries, int dimensions)
        {
            _dimensions = dimensions;
            _counts = new long[entries];
            _lengths = new int[entries];
            _codes = new uint[entries];
        }

        /// <summary>For vectors of whole numbers from -reach to reach, times <paramref name="step"/>.</summary>
        public VorbisCodebook(int dimensions, int reach, int step)
            : this(Power((2 * reach) + 1, dimensions), dimensions)
        {
            _valuesPerDimension = (2 * reach) + 1;
            _step = step;
        }

        public int Dimensions => _dimensions;

        public int Reach => _valuesPerDimension / 2;

        /// <summary>The entry for the vector at the start of <paramref name="values"/>, given in steps.</summary>
        public int EntryFor(ReadOnlySpan<int> values)
        {
            var entry = 0;
            for (var dimension = _dimensions - 1; dimension >= 0; dimension--)
            {
                entry = (entry * _valuesPerDimension) + values[dimension] + Reach;
            }

            return entry;
        }

        public void Count(int entry) => _counts[entry]++;

        /// <summary>Gives out the codes. A decoder wants a full tree, so there are always at least two of them.</summary>
        public void Finish()
        {
            for (var entry = 0; entry < _counts.Length && _counts.Count(static count => count > 0) < 2; entry++)
            {
                _counts[entry] = Math.Max(1, _counts[entry]);
            }

            var counts = (long[])_counts.Clone();
            while (AssignLengths(counts) > LongestCode)
            {
                // Rare entries become relatively more frequent until the longest code is short enough
                for (var entry = 0; entry < counts.Length; entry++)
                {
                    counts[entry] = (counts[entry] + 1) / 2;
                }
            }

            AssignCodes();
        }

        public void Write(VorbisBits bits, int entry)
        {
            for (var bit = 0; bit < _lengths[entry]; bit++)
            {
                bits.Write((_codes[entry] >> (31 - bit)) & 1, 1);
            }
        }

        /// <summary>Vorbis I, section 3.2.1.</summary>
        public void WriteHeader(VorbisBits bits)
        {
            bits.Write(0x564342, 24);
            bits.Write((uint)_dimensions, 16);
            bits.Write((uint)_lengths.Length, 24);
            bits.Write(0, 1);
            var hasGaps = Array.IndexOf(_lengths, 0) >= 0;
            bits.Write(hasGaps ? 1u : 0, 1);
            foreach (var length in _lengths)
            {
                if (hasGaps)
                {
                    bits.Write(length > 0 ? 1u : 0, 1);
                }

                if (length > 0)
                {
                    bits.Write((uint)length - 1, 5);
                }
            }

            if (_valuesPerDimension == 0)
            {
                bits.Write(0, 4);
                return;
            }

            bits.Write(1, 4);
            WriteWhole(bits, -Reach * _step);
            WriteWhole(bits, _step);
            var valueBits = BitOperations.Log2((uint)_valuesPerDimension - 1) + 1;
            bits.Write((uint)valueBits - 1, 4);
            bits.Write(0, 1);
            for (var value = 0; value < _valuesPerDimension; value++)
            {
                bits.Write((uint)value, valueBits);
            }
        }

        /// <summary>A whole number in the packed float format of section 9.2.2.</summary>
        private static void WriteWhole(VorbisBits bits, int value)
        {
            const uint ExponentOfOne = 788;
            bits.Write((uint)Math.Abs(value) | (ExponentOfOne << 21) | (value < 0 ? 0x8000_0000 : 0), 32);
        }

        private int AssignLengths(long[] counts)
        {
            var queue = new PriorityQueue<int, (long Weight, int Order)>();
            var parents = new List<int>();
            var weights = new List<long>();
            var leaves = new List<int>();
            for (var entry = 0; entry < counts.Length; entry++)
            {
                if (counts[entry] > 0)
                {
                    queue.Enqueue(weights.Count, (counts[entry], weights.Count));
                    weights.Add(counts[entry]);
                    parents.Add(-1);
                    leaves.Add(entry);
                }
            }

            while (queue.Count > 1)
            {
                var first = queue.Dequeue();
                var second = queue.Dequeue();
                parents[first] = parents[second] = weights.Count;
                weights.Add(weights[first] + weights[second]);
                parents.Add(-1);
                queue.Enqueue(weights.Count - 1, (weights[^1], weights.Count - 1));
            }

            // A parent always comes after its children
            var depths = new int[weights.Count];
            for (var node = weights.Count - 2; node >= 0; node--)
            {
                depths[node] = depths[parents[node]] + 1;
            }

            var longest = 0;
            for (var leaf = 0; leaf < leaves.Count; leaf++)
            {
                _lengths[leaves[leaf]] = depths[leaf];
                longest = Math.Max(longest, depths[leaf]);
            }

            return longest;
        }

        /// <summary>
        /// Each entry in turn takes the lowest code of its length that is still free. Codes stand at the top of the 32 bits;
        /// <c>free[n]</c> is the start of the one open subtree at depth n, or 0.
        /// </summary>
        private void AssignCodes()
        {
            var free = new uint[33];
            var isFirst = true;
            for (var entry = 0; entry < _lengths.Length; entry++)
            {
                var length = _lengths[entry];
                if (length == 0)
                {
                    continue;
                }

                var from = 0;
                if (isFirst == false)
                {
                    from = length;
                    while (free[from] == 0)
                    {
                        from--;
                    }
                }

                isFirst = false;
                var code = free[from];
                free[from] = 0;
                _codes[entry] = code;
                for (var depth = from + 1; depth <= length; depth++)
                {
                    free[depth] = code + (1u << (32 - depth));
                }
            }
        }

        private static int Power(int value, int exponent)
        {
            var result = 1;
            for (var index = 0; index < exponent; index++)
            {
                result *= value;
            }

            return result;
        }
    }
}
