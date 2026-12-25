using System.Numerics;

namespace LibFopSLop.Client.Sounds
{
    /// <summary>
    /// The forward transform of Vorbis: <c>X[k] = 4/N * sum x[n] cos(2 pi / N (n + 1/2 + N/4) (k + 1/2))</c> for a block of N samples,
    /// folded into a cosine transform of N/2 points, which is done with a complex Fourier transform of N/4.
    /// </summary>
    internal sealed class VorbisMdct
    {
        private readonly int _size;
        private readonly Complex[] _turns;
        private readonly Complex[] _roots;
        private readonly Complex[] _work;
        private readonly double[] _folded;

        public VorbisMdct(int size)
        {
            _size = size;
            var half = size / 2;
            var points = size / 4;
            _folded = new double[half];
            _work = new Complex[points];
            _turns = [.. Enumerable.Range(0, points).Select(index => Complex.FromPolarCoordinates(1, -Math.PI * ((4 * index) + 1) / (4 * half)))];
            _roots = [.. Enumerable.Range(0, points / 2).Select(index => Complex.FromPolarCoordinates(1, -2 * Math.PI * index / points))];
        }

        public void Forward(ReadOnlySpan<float> block, Span<float> spectrum)
        {
            var quarter = _size / 4;
            var half = _size / 2;
            for (var index = 0; index < quarter; index++)
            {
                // The block as quarters a, b, c, d becomes (-c reversed - d, a - b reversed)
                _folded[index] = -block[(3 * quarter) - 1 - index] - block[(3 * quarter) + index];
                _folded[quarter + index] = block[index] - block[half - 1 - index];
            }

            for (var index = 0; index < quarter; index++)
            {
                _work[index] = new Complex(_folded[2 * index], _folded[half - 1 - (2 * index)]) * _turns[index];
            }

            Transform(_work);
            var scale = 4.0 / _size;
            for (var index = 0; index < quarter; index++)
            {
                var value = _work[index] * _turns[index];
                spectrum[2 * index] = (float)(value.Real * scale);
                spectrum[half - 1 - (2 * index)] = (float)(-value.Imaginary * scale);
            }
        }

        private void Transform(Complex[] values)
        {
            var count = values.Length;
            for (int index = 1, mirrored = 0; index < count; index++)
            {
                var bit = count >> 1;
                for (; (mirrored & bit) != 0; bit >>= 1)
                {
                    mirrored ^= bit;
                }

                mirrored |= bit;
                if (index < mirrored)
                {
                    (values[index], values[mirrored]) = (values[mirrored], values[index]);
                }
            }

            for (var length = 2; length <= count; length <<= 1)
            {
                var step = count / length;
                for (var start = 0; start < count; start += length)
                {
                    for (var index = 0; index < length / 2; index++)
                    {
                        var even = values[start + index];
                        var odd = values[start + index + (length / 2)] * _roots[index * step];
                        values[start + index] = even + odd;
                        values[start + index + (length / 2)] = even - odd;
                    }
                }
            }
        }
    }
}
