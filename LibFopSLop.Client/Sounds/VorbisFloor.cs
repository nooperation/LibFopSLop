using System.Numerics;

namespace LibFopSLop.Client.Sounds
{
    /// <summary>
    /// Floor type 1 (Vorbis I, section 7): the size of the steps the spectrum is rounded to, as straight lines in decibels between
    /// posts. Heights go from 0 to 63 in steps of 2.19 dB. The posts stand in an order that halves the gaps, so each is
    /// predicted from its neighbours; one that lies on the line between them costs next to nothing.
    /// </summary>
    internal sealed class VorbisFloor
    {
        public const int PostsPerPartition = 4;
        private const int Range = 64;
        private const int RangeBits = 6;
        private const int Multiplier = 4;
        private const double NearEnough = 0.75;

        /// <summary>Decibels between two of the 256 heights a decoder knows; the highest is 1.0.</summary>
        private const double TableStep = 140.0 / 256;

        private static readonly float[] s_heights = [.. Enumerable.Range(0, 256).Select(index => (float)Math.Pow(10, (index - 255) * TableStep / 20))];

        private readonly int _bins;
        private readonly int[] _posts;
        private readonly int[] _low;
        private readonly int[] _high;
        private readonly int[] _sorted;
        private readonly int[] _final;
        private readonly bool[] _used;

        public VorbisFloor(int bins, ReadOnlySpan<int> posts)
        {
            _bins = bins;
            _posts = [0, bins, .. Halving(posts.ToArray())];
            _low = new int[_posts.Length];
            _high = new int[_posts.Length];
            for (var post = 2; post < _posts.Length; post++)
            {
                _low[post] = 0;
                _high[post] = 1;
                for (var earlier = 0; earlier < post; earlier++)
                {
                    if (_posts[earlier] < _posts[post] && _posts[earlier] > _posts[_low[post]])
                    {
                        _low[post] = earlier;
                    }

                    if (_posts[earlier] > _posts[post] && _posts[earlier] < _posts[_high[post]])
                    {
                        _high[post] = earlier;
                    }
                }
            }

            _sorted = [.. Enumerable.Range(0, _posts.Length).OrderBy(post => _posts[post])];
            _final = new int[_posts.Length];
            _used = new bool[_posts.Length];
            Books = [.. Enumerable.Range(0, (_posts.Length - 2) / PostsPerPartition).Select(static _ => new VorbisCodebook(Range, 1))];
        }

        /// <summary>One for each group of four posts.</summary>
        public VorbisCodebook[] Books { get; }

        /// <summary>
        /// Fits the posts to the wished step sizes and says what is written: the first two heights as they are, then one number
        /// for each post. <paramref name="curve"/> gets the steps a decoder will use.
        /// </summary>
        public (int First, int Second, int[] Values) Fit(ReadOnlySpan<float> wished, Span<float> curve)
        {
            Span<double> targets = stackalloc double[_posts.Length];
            for (var position = 0; position < _sorted.Length; position++)
            {
                var here = _posts[_sorted[position]];
                var from = position == 0 ? 0 : (_posts[_sorted[position - 1]] + here + 1) / 2;
                var to = position == _sorted.Length - 1 ? _bins : (_posts[_sorted[position + 1]] + here + 1) / 2;
                var sum = 0.0;
                for (var bin = from; bin < to; bin++)
                {
                    sum += Math.Log10(Math.Max(wished[bin], 1e-7f));
                }

                var decibels = 20 * sum / Math.Max(1, to - from);
                targets[_sorted[position]] = Math.Clamp((255 + (decibels / TableStep)) / Multiplier, 0, Range - 1);
            }

            var values = new int[_posts.Length - 2];
            _final[0] = (int)Math.Round(targets[0]);
            _final[1] = (int)Math.Round(targets[1]);
            _used[0] = _used[1] = true;
            for (var post = 2; post < _posts.Length; post++)
            {
                var low = _low[post];
                var high = _high[post];
                var predicted = PointOnLine(_posts[low], _final[low], _posts[high], _final[high], _posts[post]);
                _used[post] = Math.Abs(targets[post] - predicted) >= NearEnough;
                _final[post] = _used[post] ? (int)Math.Round(targets[post]) : predicted;
                if (_final[post] == predicted)
                {
                    _used[post] = false;
                    continue;
                }

                _used[low] = _used[high] = true;
                values[post - 2] = Wrap(_final[post] - predicted, predicted);
            }

            Draw(curve);
            return (_final[0], _final[1], values);
        }

        public void Write(VorbisBits bits, int first, int second, int[] values)
        {
            bits.Write((uint)first, RangeBits);
            bits.Write((uint)second, RangeBits);
            for (var index = 0; index < values.Length; index++)
            {
                Books[index / PostsPerPartition].Write(bits, values[index]);
            }
        }

        public void Count(int[] values)
        {
            for (var index = 0; index < values.Length; index++)
            {
                Books[index / PostsPerPartition].Count(values[index]);
            }
        }

        /// <summary>Section 7.2.2; every partition has a class of its own, which has one book.</summary>
        public void WriteHeader(VorbisBits bits, int firstBook)
        {
            bits.Write(1, 16);
            bits.Write((uint)Books.Length, 5);
            for (var partition = 0; partition < Books.Length; partition++)
            {
                bits.Write((uint)partition, 4);
            }

            for (var partition = 0; partition < Books.Length; partition++)
            {
                bits.Write(PostsPerPartition - 1, 3);
                bits.Write(0, 2);
                bits.Write((uint)(firstBook + partition + 1), 8);
            }

            bits.Write(Multiplier - 1, 2);
            var positionBits = BitOperations.Log2((uint)_bins);
            bits.Write((uint)positionBits, 4);
            foreach (var post in _posts.AsSpan(2))
            {
                bits.Write((uint)post, positionBits);
            }
        }

        /// <summary>The difference from the prediction as one number from 1: near ones alternate, far ones go on to the wider side.</summary>
        private static int Wrap(int difference, int predicted)
        {
            var above = Range - predicted;
            var near = Math.Min(above, predicted);
            if (difference > 0)
            {
                return difference < near ? 2 * difference : difference + near;
            }

            return -difference <= near ? (-2 * difference) - 1 : near - difference - 1;
        }

        private static int PointOnLine(int x0, int y0, int x1, int y1, int x)
        {
            var offset = Math.Abs(y1 - y0) * (x - x0) / (x1 - x0);
            return y1 < y0 ? y0 - offset : y0 + offset;
        }

        /// <summary>render_line (section 9.2.7), to the integer what a decoder draws.</summary>
        private void Draw(Span<float> curve)
        {
            var before = 0;
            foreach (var post in _sorted.AsSpan(1))
            {
                if (_used[post] == false)
                {
                    continue;
                }

                var (x0, y0) = (_posts[before], _final[before] * Multiplier);
                var (x1, y1) = (_posts[post], _final[post] * Multiplier);
                var width = x1 - x0;
                var slope = (y1 - y0) / width;
                var steeper = y1 < y0 ? slope - 1 : slope + 1;
                var rest = Math.Abs(y1 - y0) - (Math.Abs(slope) * width);
                var error = 0;
                var y = y0;
                for (var x = x0; x < x1; x++)
                {
                    curve[x] = s_heights[y];
                    error += rest;
                    if (error >= width)
                    {
                        error -= width;
                        y += steeper;
                    }
                    else
                    {
                        y += slope;
                    }
                }

                before = post;
            }
        }

        private static IEnumerable<int> Halving(int[] posts)
        {
            var ranges = new Queue<(int From, int To)>([(0, posts.Length)]);
            while (ranges.TryDequeue(out var range))
            {
                if (range.From >= range.To)
                {
                    continue;
                }

                var middle = (range.From + range.To) / 2;
                yield return posts[middle];
                ranges.Enqueue((range.From, middle));
                ranges.Enqueue((middle + 1, range.To));
            }
        }
    }
}
