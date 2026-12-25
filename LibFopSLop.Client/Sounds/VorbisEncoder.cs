using System.Buffers.Binary;

namespace LibFopSLop.Client.Sounds
{
    /// <summary>
    /// Makes an Ogg Vorbis file of a short mono sound, the form the grid keeps sounds in. Written from the Vorbis I specification.
    /// The official viewer uses libvorbis at quality 0.05 (<c>llvorbisencode.cpp</c>); this one spends a little more on noise and
    /// saves on the books, which it makes for each sound.
    /// </summary>
    public static class VorbisEncoder
    {
        public const int SampleRate = 44_100;

        private const int ShortSize = 256;
        private const int LongSize = 2048;
        private const int ClassesPerCode = 2;
        private const int TransientSegment = 64;

        /// <summary>Short blocks stand where loud meets quiet, and their noise reaches into the quiet; there are few of them.</summary>
        private const double ShortExtraDistance = 4;

        // Up to 16.5 kHz
        private static readonly int[] s_shortPosts = [1, 2, 4, 6, 9, 13, 19, 27, 38, 53, 72, 96];
        private static readonly int[] s_longPosts =
        [
            2, 4, 8, 12, 16, 20, 25, 30, 36, 43, 51, 60, 71, 84,
            99, 117, 138, 163, 192, 227, 268, 316, 373, 440, 520, 614, 690, 768,
        ];

        public static byte[] Encode(ReadOnlySpan<float> samples)
        {
            var layouts = new[] { new Layout(ShortSize, s_shortPosts, 16, ShortExtraDistance), new Layout(LongSize, s_longPosts, 32, 0) };
            var residue = new VorbisResidueBooks();
            var blocks = new List<Block>();
            foreach (var (center, isLong, afterLong, beforeLong) in Arrange(samples))
            {
                blocks.Add(Analyse(samples, layouts[isLong ? 1 : 0], center, isLong, afterLong, beforeLong));
            }

            // The books can only be made when everything that goes through them has been counted
            var books = new List<VorbisCodebook>();
            foreach (var layout in layouts)
            {
                books.AddRange(layout.Floor.Books);
                books.Add(layout.ClassBook);
            }

            var firstValueBook = books.Count;
            books.AddRange(residue.Books);
            foreach (var block in blocks)
            {
                if (block.IsSilent == false)
                {
                    block.Layout.Floor.Count(block.Heights);
                    VisitResidue(block, residue, static (book, entry) => book.Count(entry));
                }
            }

            foreach (var book in books)
            {
                book.Finish();
            }

            var ogg = new OggStreamWriter((uint)Random.Shared.Next());
            ogg.Add(Identification(), 0, endsPage: true);
            ogg.Add(Comment(), 0);
            ogg.Add(Setup(layouts, books, firstValueBook), 0, endsPage: true);
            for (var index = 0; index < blocks.Count; index++)
            {
                // A block completes the samples up to its middle; the last one is cut to the length of the sound
                var isLast = index == blocks.Count - 1;
                ogg.Add(WriteBlock(blocks[index], residue), Math.Min(blocks[index].Center, samples.Length), endsStream: isLast);
            }

            return ogg.ToArray();
        }

        /// <summary>
        /// The blocks from the start of the sound to its end, by their middle. Long ones, but short ones around a sudden start
        /// or stop, whose rounding noise would otherwise be heard before or after it.
        /// </summary>
        private static List<(int Center, bool IsLong, bool AfterLong, bool BeforeLong)> Arrange(ReadOnlySpan<float> samples)
        {
            // What a long block reaches at least, with short ones on both sides
            const int Reach = (LongSize / 4) + (ShortSize / 4);
            var sudden = SuddenChanges(samples);
            var places = new List<(int Center, bool IsLong)>();
            var center = 0;
            var isLong = IsCalm(0);
            while (true)
            {
                places.Add((center, isLong));
                if (center >= samples.Length && places.Count > 1)
                {
                    break;
                }

                // The next one stands where the two slopes meet, which depends on its own size
                var quarter = (isLong ? LongSize : ShortSize) / 4;
                var far = center + quarter + (LongSize / 4);
                isLong = IsCalm(far);
                center = isLong ? far : center + quarter + (ShortSize / 4);
            }

            var result = new List<(int, bool, bool, bool)>(places.Count);
            for (var index = 0; index < places.Count; index++)
            {
                result.Add((places[index].Center, places[index].IsLong, index == 0 || places[index - 1].IsLong, index == places.Count - 1 || places[index + 1].IsLong));
            }

            return result;

            bool IsCalm(int middle) => sudden.Exists(start => start >= middle - Reach && start < middle + Reach) == false;
        }

        private static List<int> SuddenChanges(ReadOnlySpan<float> samples)
        {
            // The ear forgives more after a loud sound than before it
            const double Rise = 10;
            const double Fall = 30;
            var energies = new double[(samples.Length + TransientSegment - 1) / TransientSegment];
            for (var segment = 0; segment < energies.Length; segment++)
            {
                var start = segment * TransientSegment;
                var energy = 0.0;
                for (var index = start; index < Math.Min(samples.Length, start + TransientSegment); index++)
                {
                    // Differences favour the high tones, where a start is sharp
                    var change = samples[index] - (index > 0 ? samples[index - 1] : 0);
                    energy += change * change;
                }

                energies[segment] = energy / TransientSegment;
            }

            var changes = new List<int>();
            var before = 0.0;
            var after = 0.0;
            for (var segment = 0; segment < energies.Length; segment++)
            {
                if (Jumps(energies[segment], ref before, Rise))
                {
                    changes.Add(segment * TransientSegment);
                }

                var last = energies.Length - 1 - segment;
                if (Jumps(energies[last], ref after, Fall))
                {
                    changes.Add((last + 1) * TransientSegment);
                }
            }

            return changes;
        }

        private static bool Jumps(double energy, ref double recent, double factor)
        {
            const double TooQuietToHear = 1e-6;
            var jumps = energy > TooQuietToHear && energy > factor * recent;
            recent = Math.Max(energy, recent * 0.8);
            return jumps;
        }

        private static Block Analyse(ReadOnlySpan<float> samples, Layout layout, int center, bool isLong, bool afterLong, bool beforeLong)
        {
            var size = layout.Size;
            var first = center - (size / 2);
            for (var index = 0; index < size; index++)
            {
                var place = first + index;
                layout.Input[index] = place >= 0 && place < samples.Length ? samples[place] : 0;
            }

            Slope(layout.Input.AsSpan(0, size / 2), isLong && afterLong ? LongSize : ShortSize, rises: true);
            Slope(layout.Input.AsSpan(size / 2), isLong && beforeLong ? LongSize : ShortSize, rises: false);
            layout.Transform.Forward(layout.Input, layout.Spectrum);
            layout.Masking.Steps(layout.Spectrum, layout.Steps);
            var (low, high, heights) = layout.Floor.Fit(layout.Steps, layout.Curve);
            var values = new int[layout.End];
            var isSilent = true;
            for (var bin = 0; bin < values.Length; bin++)
            {
                var value = Math.Clamp(Math.Round(layout.Spectrum[bin] / layout.Curve[bin]), -VorbisResidueBooks.LargestValue, VorbisResidueBooks.LargestValue);
                values[bin] = (int)value;
                isSilent &= value == 0;
            }

            return new Block(layout, center, isLong, afterLong, beforeLong, isSilent, low, high, heights, values);
        }

        /// <summary>One side of the window (section 4.3.1): the slope lies in the middle, silence outside, all of it inside.</summary>
        private static void Slope(Span<float> side, int neighbourSize, bool rises)
        {
            var length = neighbourSize / 2;
            var before = (side.Length - length) / 2;
            for (var index = 0; index < side.Length; index++)
            {
                var place = (rises ? index : side.Length - 1 - index) - before;
                if (place < 0)
                {
                    side[index] = 0;
                }
                else if (place < length)
                {
                    var sine = Math.Sin((place + 0.5) / length * Math.PI / 2);
                    side[index] *= (float)Math.Sin(Math.PI / 2 * sine * sine);
                }
            }
        }

        private static void VisitResidue(Block block, VorbisResidueBooks books, Action<VorbisCodebook, int> visit)
        {
            var size = block.Layout.PartitionSize;
            var kinds = new int[block.Values.Length / size];
            for (var partition = 0; partition < kinds.Length; partition++)
            {
                kinds[partition] = VorbisResidueBooks.ClassOf(block.Values.AsSpan(partition * size, size));
            }

            for (var pass = 0; pass < 2; pass++)
            {
                for (var partition = 0; partition < kinds.Length; partition++)
                {
                    if (pass == 0 && partition % ClassesPerCode == 0)
                    {
                        visit(block.Layout.ClassBook, (kinds[partition] * VorbisResidueBooks.Classes) + kinds[partition + 1]);
                    }

                    books.Visit(kinds[partition], pass, block.Values.AsSpan(partition * size, size), visit);
                }
            }
        }

        private static byte[] WriteBlock(Block block, VorbisResidueBooks residue)
        {
            var bits = new VorbisBits();
            bits.Write(0, 1);
            bits.Write(block.IsLong ? 1u : 0, 1);
            if (block.IsLong)
            {
                bits.Write(block.AfterLong ? 1u : 0, 1);
                bits.Write(block.BeforeLong ? 1u : 0, 1);
            }

            bits.Write(block.IsSilent ? 0u : 1, 1);
            if (block.IsSilent == false)
            {
                block.Layout.Floor.Write(bits, block.Low, block.High, block.Heights);
                VisitResidue(block, residue, (book, entry) => book.Write(bits, entry));
            }

            return bits.ToArray();
        }

        private static byte[] Identification()
        {
            var packet = new byte[30];
            packet[0] = 1;
            "vorbis"u8.CopyTo(packet.AsSpan(1));
            packet[11] = 1;
            BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(12), SampleRate);
            packet[28] = (byte)(int.Log2(ShortSize) | (int.Log2(LongSize) << 4));
            packet[29] = 1;
            return packet;
        }

        private static byte[] Comment()
        {
            var bits = new VorbisBits();
            var name = "LibFopSLop"u8;
            bits.Write(3, 8);
            bits.Write("vorbis"u8);
            bits.Write((uint)name.Length, 32);
            bits.Write(name);
            bits.Write(0, 32);
            bits.Write(1, 1);
            return bits.ToArray();
        }

        /// <summary>Section 4.2.4: the books, then a floor, a residue, a mapping and a mode for each block size.</summary>
        private static byte[] Setup(Layout[] layouts, List<VorbisCodebook> books, int firstValueBook)
        {
            var bits = new VorbisBits();
            bits.Write(5, 8);
            bits.Write("vorbis"u8);
            bits.Write((uint)books.Count - 1, 8);
            foreach (var book in books)
            {
                book.WriteHeader(bits);
            }

            // Time domain transforms, a placeholder
            bits.Write(0, 6);
            bits.Write(0, 16);

            var most = (uint)layouts.Length - 1;
            bits.Write(most, 6);
            foreach (var layout in layouts)
            {
                layout.Floor.WriteHeader(bits, books.IndexOf(layout.Floor.Books[0]));
            }

            bits.Write(most, 6);
            foreach (var layout in layouts)
            {
                VorbisResidueBooks.WriteHeader(bits, layout.End, layout.PartitionSize, books.IndexOf(layout.ClassBook), firstValueBook);
            }

            bits.Write(most, 6);
            for (var mapping = 0u; mapping <= most; mapping++)
            {
                // Type 0, one submap, no channel coupling, two reserved bits, then time (unused), floor and residue
                bits.Write(0, 16 + 1 + 1 + 2);
                bits.Write(0, 8);
                bits.Write(mapping, 8);
                bits.Write(mapping, 8);
            }

            bits.Write(most, 6);
            for (var mode = 0u; mode <= most; mode++)
            {
                bits.Write(mode, 1);
                bits.Write(0, 32);
                bits.Write(mode, 8);
            }

            bits.Write(1, 1);
            return bits.ToArray();
        }

        /// <summary>What belongs to one of the two block sizes, with its work space.</summary>
        private sealed class Layout(int size, int[] posts, int partitionSize, double extraDistance)
        {
            public int Size { get; } = size;
            public int End { get; } = posts[^1];
            public int PartitionSize { get; } = partitionSize;
            public VorbisFloor Floor { get; } = new(size / 2, posts);
            public VorbisMdct Transform { get; } = new(size);
            public VorbisMasking Masking { get; } = new(size / 2, SampleRate, extraDistance);
            public VorbisCodebook ClassBook { get; } = new(VorbisResidueBooks.Classes * VorbisResidueBooks.Classes, ClassesPerCode);
            public float[] Input { get; } = new float[size];
            public float[] Spectrum { get; } = new float[size / 2];
            public float[] Steps { get; } = new float[size / 2];
            public float[] Curve { get; } = new float[size / 2];
        }

        private sealed record Block(Layout Layout, int Center, bool IsLong, bool AfterLong, bool BeforeLong, bool IsSilent, int Low, int High, int[] Heights, int[] Values);
    }
}
