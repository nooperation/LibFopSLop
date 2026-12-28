using System.Buffers.Binary;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Ultra-lite (not official behaviour): a texture that is nearly all solid or clear, such as leaves, fences and lettering, is cut out
    /// along its edge instead of blended. It then belongs to the opaque world: no sorting, one joined draw with others, and in the world
    /// layer. What is really see-through stays blended. docs/viewer.md, "Ultra-lite mode".
    /// </summary>
    public static class WorldAlphaCutout
    {
        /// <summary>The parts of a texture's texels whose alpha is above 0.8, below 0.2 and between, together 1.</summary>
        public readonly record struct Shares(float Solid, float Clear, float Soft);

        private const int ClearBelow = 48;
        private const int SolidFrom = 208;

        /// <summary>A finely drawn edge of a small texture is a large part of it.</summary>
        internal const float MostSoft = 0.25f;

        /// <summary>Less solid than this is dirt, light or a pane with a rim, which a cut would make vanish.</summary>
        internal const float LeastSolid = 0.15f;

        private static volatile bool s_isEnabled;

        /// <summary>On in ultra-lite. Whoever changes it has to have the materials resolved again.</summary>
        public static bool IsEnabled
        {
            get => s_isEnabled;
            set => s_isEnabled = value;
        }

        internal static bool IsNearlyMask(Shares shares)
        {
            return shares.Soft <= MostSoft && shares.Solid >= LeastSolid;
        }

        /// <summary>Whether a face that may be alpha-tested is, with this texture.</summary>
        public static bool DrawsAsMask(WorldTextureAsset texture)
        {
            return texture.IsAlphaMask || (s_isEnabled && texture.IsNearlyAlphaMask);
        }

        internal static Shares? Measure(WorldTextureAsset texture)
        {
            if (texture.HasAlpha == false)
            {
                return null;
            }

            if (texture.Rgba.Length > 0)
            {
                return Measure(texture.Rgba);
            }

            return texture.Compressed is { IsReleased: false, Levels.Count: > 0 } compressed ? Measure(compressed.Format, compressed.Levels[0]) : null;
        }

        internal static Shares? Measure(ReadOnlySpan<byte> rgba)
        {
            var solid = 0;
            var clear = 0;
            for (var offset = 3; offset < rgba.Length; offset += 4)
            {
                solid += rgba[offset] >= SolidFrom ? 1 : 0;
                clear += rgba[offset] < ClearBelow ? 1 : 0;
            }

            return From(solid, clear, rgba.Length / 4);
        }

        /// <summary>From the alpha halves of the blocks alone, as the cache keeps no pixels.</summary>
        internal static Shares? Measure(WorldTextureCompression format, ReadOnlySpan<byte> blocks)
        {
            if (format is not (WorldTextureCompression.Bc3 or WorldTextureCompression.Etc2RgbaEac))
            {
                return null;
            }

            var solid = 0;
            var clear = 0;
            Span<int> alphas = stackalloc int[8];
            for (var start = 0; start + 16 <= blocks.Length; start += 16)
            {
                var block = BinaryPrimitives.ReadUInt64LittleEndian(blocks[start..]);
                ulong indices;
                if (format == WorldTextureCompression.Bc3)
                {
                    ReadBc3Alphas((int)(block & 0xFF), (int)((block >> 8) & 0xFF), alphas);
                    indices = block >> 16;
                }
                else
                {
                    // Every index is three bits wide in both; which texel it is for does not matter here
                    block = BinaryPrimitives.ReverseEndianness(block);
                    WorldEtc2Encoder.ReadEacAlphas((int)(block >> 56), (int)((block >> 52) & 0xF), (int)((block >> 48) & 0xF), alphas);
                    indices = block;
                }

                for (var texel = 0; texel < 16; texel++, indices >>= 3)
                {
                    var alpha = alphas[(int)(indices & 7)];
                    solid += alpha >= SolidFrom ? 1 : 0;
                    clear += alpha < ClearBelow ? 1 : 0;
                }
            }

            return From(solid, clear, blocks.Length / 16 * 16);
        }

        private static void ReadBc3Alphas(int first, int second, Span<int> alphas)
        {
            alphas[0] = first;
            alphas[1] = second;
            if (first > second)
            {
                for (var step = 1; step < 7; step++)
                {
                    alphas[step + 1] = (((7 - step) * first) + (step * second)) / 7;
                }

                return;
            }

            for (var step = 1; step < 5; step++)
            {
                alphas[step + 1] = (((5 - step) * first) + (step * second)) / 5;
            }

            alphas[6] = 0;
            alphas[7] = 255;
        }

        private static Shares? From(int solid, int clear, int texels)
        {
            return texels == 0 ? null : new Shares(solid / (float)texels, clear / (float)texels, (texels - solid - clear) / (float)texels);
        }
    }
}
