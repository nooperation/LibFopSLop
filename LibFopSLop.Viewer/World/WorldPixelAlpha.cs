using System.Numerics;
using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Vectorized alpha-channel scans and fills over tightly packed RGBA8 pixels. Read as little-endian
    /// <see cref="uint"/>s, alpha is the top byte, so "alpha &lt; t" is the unsigned compare "pixel &lt; t &lt;&lt; 24"
    /// and an alpha fill is a mask-and-or; both run 4 (NEON/SSE) or 8 (AVX2) pixels per step. A trailing
    /// partial pixel (length not a multiple of four) has no alpha byte and is ignored, as the strided byte
    /// loops this replaces ignored it.
    /// </summary>
    internal static class WorldPixelAlpha
    {
        /// <summary>True when any pixel's alpha byte (every fourth byte from index 3) is below <paramref name="threshold"/>.</summary>
        public static bool HasAlphaBelow(ReadOnlySpan<byte> rgba, byte threshold)
        {
            if (threshold == 0)
            {
                return false;
            }

            if (BitConverter.IsLittleEndian == false)
            {
                return HasAlphaBelowScalar(rgba, threshold);
            }

            var pixels = MemoryMarshal.Cast<byte, uint>(rgba[..(rgba.Length & ~3)]);
            var limit = (uint)threshold << 24;
            var index = 0;
            if (Vector.IsHardwareAccelerated && pixels.Length >= Vector<uint>.Count)
            {
                var limits = new Vector<uint>(limit);
                for (; index <= pixels.Length - Vector<uint>.Count; index += Vector<uint>.Count)
                {
                    if (Vector.LessThanAny(new Vector<uint>(pixels[index..]), limits))
                    {
                        return true;
                    }
                }
            }

            for (; index < pixels.Length; index++)
            {
                if (pixels[index] < limit)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Sets every pixel's alpha byte to <paramref name="alpha"/>, leaving RGB untouched.</summary>
        public static void FillAlpha(Span<byte> rgba, byte alpha)
        {
            if (BitConverter.IsLittleEndian == false)
            {
                for (var alphaIndex = 3; alphaIndex < rgba.Length; alphaIndex += 4)
                {
                    rgba[alphaIndex] = alpha;
                }

                return;
            }

            var pixels = MemoryMarshal.Cast<byte, uint>(rgba[..(rgba.Length & ~3)]);
            const uint ColorMask = 0x00FF_FFFF;
            var alphaBits = (uint)alpha << 24;
            var index = 0;
            if (Vector.IsHardwareAccelerated && pixels.Length >= Vector<uint>.Count)
            {
                var mask = new Vector<uint>(ColorMask);
                var bits = new Vector<uint>(alphaBits);
                for (; index <= pixels.Length - Vector<uint>.Count; index += Vector<uint>.Count)
                {
                    var slice = pixels[index..];
                    ((new Vector<uint>(slice) & mask) | bits).CopyTo(slice);
                }
            }

            for (; index < pixels.Length; index++)
            {
                pixels[index] = (pixels[index] & ColorMask) | alphaBits;
            }
        }

        /// <summary>Sets every float RGBA pixel's alpha to <paramref name="alpha"/>, one 16-byte pixel per step.</summary>
        public static void FillAlpha(Span<float> rgba, float alpha)
        {
            var pixels = MemoryMarshal.Cast<float, Vector4>(rgba[..(rgba.Length & ~3)]);
            foreach (ref var pixel in pixels)
            {
                pixel.W = alpha;
            }
        }

        /// <summary>
        /// The share of RGBA8 texels whose alpha is neither clear nor solid (48 to 207 of 255), with the mean
        /// alpha in 0-1: how much of a texture a hard cutoff would misrepresent.
        /// </summary>
        public static float SoftAlphaShare(ReadOnlySpan<byte> rgba, out float meanAlpha)
        {
            var pixels = rgba.Length / 4;
            if (pixels == 0)
            {
                meanAlpha = 0f;
                return 0f;
            }

            long soft = 0;
            long total = 0;
            for (var offset = 3; offset < rgba.Length; offset += 4)
            {
                int alpha = rgba[offset];
                total += alpha;
                if (alpha >= 48 && alpha < 208)
                {
                    soft++;
                }
            }

            meanAlpha = total / (255f * pixels);
            return soft / (float)pixels;
        }

        /// <summary>
        /// LLImageGL::analyzeAlphaData for RGBA8: true when the alpha channel is effectively a 1-bit mask,
        /// so faces using the texture may render in the alpha-mask (alpha-tested opaque) pass instead of
        /// the sorted blend pass (LLFace::canRenderAsMask). The histogram of quantized alpha also counts a
        /// 2x2 box-filtered copy (weight 4), which pushes high-frequency alpha that would alias badly as a
        /// mask into the mid range. More than 1/48 of the samples in the mid range, or every sample in one
        /// half without touching the extreme, means "not a mask".
        /// </summary>
        public static bool IsAlphaMask(ReadOnlySpan<byte> rgba, int width, int height)
        {
            if (width <= 0 || height <= 0 || rgba.Length < (long)width * height * 4)
            {
                return false;
            }

            Span<long> sample = stackalloc long[16];
            long length = (long)width * height;
            long alphaTotal = 0;
            if (width >= 2 && height >= 2 && (width & 1) == 0 && (height & 1) == 0)
            {
                var stride = width * 4;
                for (var y = 0; y < height; y += 2)
                {
                    var row = rgba.Slice(y * stride);
                    var below = rgba.Slice((y + 1) * stride);
                    for (var x = 0; x < width; x += 2)
                    {
                        var offset = (x * 4) + 3;
                        int s1 = row[offset];
                        int s2 = below[offset];
                        int s3 = row[offset + 4];
                        int s4 = below[offset + 4];
                        sample[s1 >> 4]++;
                        sample[s2 >> 4]++;
                        sample[s3 >> 4]++;
                        sample[s4 >> 4]++;
                        var sum = s1 + s2 + s3 + s4;
                        // The official loop adds each sample once and the 2x2 sum again.
                        alphaTotal += sum * 2;
                        sample[sum / 64] += 4;
                    }
                }

                length *= 2;
            }
            else
            {
                for (var index = 3; index < length * 4; index += 4)
                {
                    int alpha = rgba[index];
                    alphaTotal += alpha;
                    sample[alpha >> 4]++;
                }
            }

            long midRange = 0;
            for (var bucket = 2; bucket < 13; bucket++)
            {
                midRange += sample[bucket];
            }

            long lowerHalf = 0;
            long upperHalf = 0;
            for (var bucket = 0; bucket < 8; bucket++)
            {
                lowerHalf += sample[bucket];
                upperHalf += sample[bucket + 8];
            }

            return midRange <= length / 48
                && (lowerHalf != length || alphaTotal == 0)
                && (upperHalf != length || alphaTotal == 255 * length);
        }

        internal static bool HasAlphaBelowScalar(ReadOnlySpan<byte> rgba, byte threshold)
        {
            for (var index = 3; index < rgba.Length; index += 4)
            {
                if (rgba[index] < threshold)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
