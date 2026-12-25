namespace LibFopSLop.Client.Sounds
{
    /// <summary>
    /// Residue type 1 (Vorbis I, section 8): the rounded spectrum in partitions, each written with the smallest books that hold
    /// its largest value. The books for the values serve both block sizes.
    /// </summary>
    internal sealed class VorbisResidueBooks
    {
        /// <summary>The largest value written; the step sizes keep the spectrum far below it.</summary>
        public const int LargestValue = (CoarseReach * CoarseStep) + FineReach;

        public const int Classes = 7;
        private const int Largest = Classes - 1;
        private const int CoarseReach = 100;
        private const int CoarseStep = 15;
        private const int FineReach = 7;

        // Class 0 is silence. The last class is written in two passes: multiples of 15, then the rest
        private readonly VorbisCodebook?[] _books =
        [
            null,
            new(dimensions: 4, reach: 1, step: 1),
            new(dimensions: 4, reach: 1, step: 1),
            new(dimensions: 2, reach: 2, step: 1),
            new(dimensions: 2, reach: 4, step: 1),
            new(dimensions: 2, reach: FineReach, step: 1),
            new(dimensions: 1, reach: CoarseReach, step: CoarseStep),
            new(dimensions: 2, reach: FineReach, step: 1),
        ];

        public IEnumerable<VorbisCodebook> Books => _books.OfType<VorbisCodebook>();

        public static int ClassOf(ReadOnlySpan<int> values)
        {
            var largest = 0;
            var used = 0;
            foreach (var value in values)
            {
                largest = Math.Max(largest, Math.Abs(value));
                used += value == 0 ? 0 : 1;
            }

            return largest switch
            {
                0 => 0,
                1 => used * 6 <= values.Length ? 1 : 2,
                2 => 3,
                <= 4 => 4,
                <= FineReach => 5,
                _ => Largest,
            };
        }

        /// <summary>Calls back with each book and entry of a partition in one of the two passes.</summary>
        public void Visit(int kind, int pass, ReadOnlySpan<int> values, Action<VorbisCodebook, int> visit)
        {
            if (kind == 0 || (pass == 1 && kind != Largest))
            {
                return;
            }

            var book = _books[kind + pass]!;
            Span<int> part = stackalloc int[book.Dimensions];
            for (var start = 0; start < values.Length; start += part.Length)
            {
                for (var index = 0; index < part.Length; index++)
                {
                    var value = values[start + index];
                    var coarse = kind == Largest ? (int)Math.Round(value / (double)CoarseStep) : 0;
                    part[index] = kind != Largest ? value : pass == 0 ? coarse : value - (coarse * CoarseStep);
                }

                visit(book, book.EntryFor(part));
            }
        }

        /// <summary>Section 8.6.1, for the lines from 0 to <paramref name="end"/>.</summary>
        public static void WriteHeader(VorbisBits bits, int end, int partitionSize, int classBook, int firstValueBook)
        {
            bits.Write(1, 16);
            bits.Write(0, 24);
            bits.Write((uint)end, 24);
            bits.Write((uint)partitionSize - 1, 24);
            bits.Write(Classes - 1, 6);
            bits.Write((uint)classBook, 8);
            for (var kind = 0; kind < Classes; kind++)
            {
                bits.Write(kind == 0 ? 0u : kind == Largest ? 3u : 1u, 3);
                bits.Write(0, 1);
            }

            for (var book = 0; book < Classes; book++)
            {
                bits.Write((uint)(firstValueBook + book), 8);
            }
        }
    }
}
