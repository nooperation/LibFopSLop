namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// The Perlin noise the official tree generator uses to perturb branch radii
    /// (indra/newview/noise.cpp: <c>noise3</c>, <c>turbulence3</c>, and the <c>init</c> seeded with
    /// <c>srand(42)</c>). The gradient tables are rebuilt here from the same MSVC <c>rand()</c> sequence
    /// so a species' gnarled branch silhouette matches the reference mesh the official viewer builds.
    /// </summary>
    internal static class WorldFoliageNoise
    {
        private const int TableSize = 0x100;
        private const float NoiseOffset = 4096f;

        private static readonly int[] s_p = new int[TableSize * 2 + 2];
        private static readonly float[][] s_g3 = new float[TableSize * 2 + 2][];
        private static uint s_randState;

        static WorldFoliageNoise()
        {
            for (var i = 0; i < TableSize; i++)
            {
                s_p[i] = i;
                // g1 and g2 are unused by noise3, but their rand() draws come first in noise.cpp's
                // init(); consuming them here keeps the g3 stream identical to the official one.
                _ = Gradient();
                _ = Gradient();
                _ = Gradient();
                var gradient = new float[3];
                for (var j = 0; j < 3; j++)
                {
                    gradient[j] = Gradient();
                }

                Normalize3(gradient);
                s_g3[i] = gradient;
            }

            // Shuffle the permutation table exactly like noise.cpp: while (--i) { ... rand() % B ... }.
            for (var i = TableSize; --i > 0;)
            {
                var swap = (int)(NextRand() % TableSize);
                (s_p[i], s_p[swap]) = (s_p[swap], s_p[i]);
            }

            for (var i = 0; i < TableSize + 2; i++)
            {
                s_p[TableSize + i] = s_p[i];
                s_g3[TableSize + i] = s_g3[i];
            }
        }

        /// <summary><c>turbulence3</c>: three octaves of <c>noise3</c> at the given starting frequency.</summary>
        public static float Turbulence3(float x, float y, float z, float frequency)
        {
            var total = 0f;
            for (var freq = frequency; freq >= 1f; freq *= 0.5f)
            {
                total += Noise3(freq * x, freq * y, freq * z) / freq;
            }

            return total;
        }

        private static float Noise3(float x, float y, float z)
        {
            Setup(x, out var bx0, out var bx1, out var rx0, out var rx1);
            Setup(y, out var by0, out var by1, out var ry0, out var ry1);
            Setup(z, out var bz0, out var bz1, out var rz0, out var rz1);

            var i = s_p[bx0];
            var j = s_p[bx1];
            var b00 = s_p[i + by0];
            var b10 = s_p[j + by0];
            var b01 = s_p[i + by1];
            var b11 = s_p[j + by1];

            var t = SCurve(rx0);
            var sy = SCurve(ry0);
            var sz = SCurve(rz0);

            var u = At3(s_g3[b00 + bz0], rx0, ry0, rz0);
            var v = At3(s_g3[b10 + bz0], rx1, ry0, rz0);
            var a = Lerp(t, u, v);

            u = At3(s_g3[b01 + bz0], rx0, ry1, rz0);
            v = At3(s_g3[b11 + bz0], rx1, ry1, rz0);
            var b = Lerp(t, u, v);
            var c = Lerp(sy, a, b);

            u = At3(s_g3[b00 + bz1], rx0, ry0, rz1);
            v = At3(s_g3[b10 + bz1], rx1, ry0, rz1);
            a = Lerp(t, u, v);

            u = At3(s_g3[b01 + bz1], rx0, ry1, rz1);
            v = At3(s_g3[b11 + bz1], rx1, ry1, rz1);
            b = Lerp(t, u, v);

            return Lerp(sz, c, Lerp(sy, a, b));
        }

        /// <summary>The <c>fast_setup</c> helper: hash lattice cell and the fractional distances.</summary>
        private static void Setup(float value, out int b0, out int b1, out float r0, out float r1)
        {
            var shifted = value + NoiseOffset;
            var truncated = (int)shifted; // lltrunc: positive here, so truncation is the floor
            b0 = unchecked((byte)truncated);
            b1 = unchecked((byte)(b0 + 1));
            r0 = shifted - truncated;
            r1 = r0 - 1f;
        }

        /// <summary>One MSVC <c>rand()</c> step (state * 214013 + 2531011, bits 16..30).</summary>
        private static uint NextRand()
        {
            unchecked
            {
                s_randState = (s_randState * 214013u) + 2531011u;
                return (s_randState >> 16) & 0x7fffu;
            }
        }

        /// <summary><c>(rand() % (B + B)) - B) / B</c> from noise.cpp's gradient fill.</summary>
        private static float Gradient()
        {
            return ((int)(NextRand() % (TableSize * 2)) - TableSize) / (float)TableSize;
        }

        private static void Normalize3(float[] v)
        {
            var scale = 1f / MathF.Sqrt((v[0] * v[0]) + (v[1] * v[1]) + (v[2] * v[2]));
            v[0] *= scale;
            v[1] *= scale;
            v[2] *= scale;
        }

        private static float SCurve(float t)
        {
            return t * t * (3f - (2f * t));
        }

        private static float Lerp(float t, float a, float b)
        {
            return a + (t * (b - a));
        }

        private static float At3(float[] gradient, float rx, float ry, float rz)
        {
            return (rx * gradient[0]) + (ry * gradient[1]) + (rz * gradient[2]);
        }
    }
}
