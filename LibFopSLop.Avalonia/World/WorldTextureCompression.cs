using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>GPU texture compression families the renderer can upload.</summary>
    public enum WorldTextureCompression
    {
        None,
        Bc1,
        Bc3,
    }

    /// <summary>One compressed texture ready for <c>glCompressedTexImage2D</c>, base level and mip chain.</summary>
    public sealed record WorldCompressedTexture(
        WorldTextureCompression Format,
        int Width,
        int Height,
        IReadOnlyList<byte[]> Levels)
    {
        public long ByteCount => Levels.Sum(level => (long)level.Length);

        public int LevelCount => Levels.Count;

        public int SelectFirstLevel(int maximumDimension)
        {
            var level = 0;
            var longestSide = Math.Max(Width, Height);
            while (level + 1 < LevelCount && (longestSide >> level) > maximumDimension)
            {
                level++;
            }

            return level;
        }

        public long GetByteCount(int firstLevel)
        {
            long bytes = 0;
            for (var level = firstLevel; level < LevelCount; level++)
            {
                bytes += Levels[level].LongLength;
            }

            return bytes;
        }
    }

    /// <summary>
    /// Process-wide availability of S3TC/BC compression, set by the renderer after the GL context is initialized.
    /// Decode workers consult it so they only pay the compression cost when the GPU will consume the result.
    /// </summary>
    public static class WorldTextureCompressionSupport
    {
        private static int s_bcAvailable;

        public static bool BcAvailable
        {
            get => Volatile.Read(ref s_bcAvailable) != 0;
            set => Volatile.Write(ref s_bcAvailable, value ? 1 : 0);
        }
    }

    /// <summary>
    /// Managed BC1/BC3 block compressor for world textures. Colors use a min/max 565 endpoint pair with a
    /// nearest-palette search; alpha uses BC3's 8-value interpolation. Compression runs on the texture decode
    /// workers, never on the render thread.
    /// </summary>
    public static class WorldTextureCompressor
    {
        private const int BlockSize = 4;
        // Below this many blocks, forking helper rows costs more than it saves; the base level and
        // large mips of 512px+ textures clear it.
        private const int ParallelBlockThreshold = 8 * 1024;

        /// <summary>
        /// Compresses the base level and any mip levels at once, so the renderer can upload a full compressed
        /// chain without generating mips on the GPU.
        /// </summary>
        public static WorldCompressedTexture? Compress(
            int width,
            int height,
            byte[] rgba,
            bool hasAlpha,
            IReadOnlyList<byte[]>? mipLevels)
        {
            return CompressCore(width, height, rgba, hasAlpha, mipLevels, useSimd: true);
        }

        internal static WorldCompressedTexture? CompressScalar(
            int width,
            int height,
            byte[] rgba,
            bool hasAlpha,
            IReadOnlyList<byte[]>? mipLevels)
        {
            return CompressCore(width, height, rgba, hasAlpha, mipLevels, useSimd: false);
        }

        private static WorldCompressedTexture? CompressCore(
            int width,
            int height,
            byte[] rgba,
            bool hasAlpha,
            IReadOnlyList<byte[]>? mipLevels,
            bool useSimd)
        {
            ArgumentNullException.ThrowIfNull(rgba);
            if (width <= 0
                || height <= 0
                || width > 16384
                || height > 16384
                || rgba.Length != checked(width * height * 4))
            {
                return null;
            }

            var simd = useSimd && Vector128.IsHardwareAccelerated;
            var format = hasAlpha ? WorldTextureCompression.Bc3 : WorldTextureCompression.Bc1;
            var levels = new List<byte[]>((mipLevels?.Count ?? 0) + 1)
            {
                CompressLevel(width, height, rgba, format, simd),
            };
            if (mipLevels is not null)
            {
                var levelWidth = width;
                var levelHeight = height;
                foreach (var level in mipLevels)
                {
                    levelWidth = Math.Max(1, levelWidth / 2);
                    levelHeight = Math.Max(1, levelHeight / 2);
                    if (level.Length != checked(levelWidth * levelHeight * 4))
                    {
                        break;
                    }

                    levels.Add(CompressLevel(levelWidth, levelHeight, level, format, simd));
                }
            }

            return new WorldCompressedTexture(format, width, height, levels);
        }

        private static byte[] CompressLevel(
            int width,
            int height,
            byte[] rgba,
            WorldTextureCompression format,
            bool simd)
        {
            var blocksWide = (width + BlockSize - 1) / BlockSize;
            var blocksHigh = (height + BlockSize - 1) / BlockSize;
            var blockBytes = format == WorldTextureCompression.Bc3 ? 16 : 8;
            var destination = GC.AllocateUninitializedArray<byte>(blocksWide * blocksHigh * blockBytes);
            if (simd && blocksWide * blocksHigh >= ParallelBlockThreshold && blocksHigh > 1)
            {
                // Block rows are independent and write disjoint ranges, so splitting them keeps the
                // output byte-identical while letting an isolated decode use otherwise-idle budget slots.
                WorldWorkBudget.RunIndexed(
                    blocksHigh,
                    blockY => CompressBlockRow(width, height, rgba, blocksWide, blockBytes, blockY, format, simd, destination),
                    maximumHelpers: 3);
                return destination;
            }

            for (var blockY = 0; blockY < blocksHigh; blockY++)
            {
                CompressBlockRow(width, height, rgba, blocksWide, blockBytes, blockY, format, simd, destination);
            }

            return destination;
        }

        private static void CompressBlockRow(
            int width,
            int height,
            byte[] rgba,
            int blocksWide,
            int blockBytes,
            int blockY,
            WorldTextureCompression format,
            bool simd,
            byte[] destination)
        {
            var destinationOffset = blockY * blocksWide * blockBytes;
            Span<byte> block = stackalloc byte[64];
            for (var blockX = 0; blockX < blocksWide; blockX++)
            {
                LoadBlock(width, height, rgba, blockX, blockY, block);
                if (format == WorldTextureCompression.Bc3)
                {
                    EncodeBc3Block(block, destination.AsSpan(destinationOffset, 16), simd);
                }
                else
                {
                    EncodeBc1Block(block, destination.AsSpan(destinationOffset, 8), simd);
                }

                destinationOffset += blockBytes;
            }
        }

        private static void LoadBlock(
            int width,
            int height,
            byte[] rgba,
            int blockX,
            int blockY,
            Span<byte> block)
        {
            var sourceX = blockX * BlockSize;
            var sourceY = blockY * BlockSize;
            if (sourceX + BlockSize <= width && sourceY + BlockSize <= height)
            {
                // Interior blocks are four contiguous 16-byte rows; a bulk copy beats per-pixel clamping.
                var rowBytes = width * 4;
                var sourceOffset = (sourceY * width + sourceX) * 4;
                ref byte source = ref rgba[sourceOffset];
                ref byte target = ref MemoryMarshal.GetReference(block);
                for (var y = 0; y < BlockSize; y++)
                {
                    Unsafe.CopyBlockUnaligned(
                        ref Unsafe.Add(ref target, y * 16),
                        ref Unsafe.Add(ref source, y * rowBytes),
                        16);
                }

                return;
            }

            for (var y = 0; y < BlockSize; y++)
            {
                var clampedY = Math.Min(sourceY + y, height - 1);
                for (var x = 0; x < BlockSize; x++)
                {
                    var clampedX = Math.Min(sourceX + x, width - 1);
                    var sourceOffset = (clampedY * width + clampedX) * 4;
                    var destinationOffset = (y * BlockSize + x) * 4;
                    block[destinationOffset] = rgba[sourceOffset];
                    block[destinationOffset + 1] = rgba[sourceOffset + 1];
                    block[destinationOffset + 2] = rgba[sourceOffset + 2];
                    block[destinationOffset + 3] = rgba[sourceOffset + 3];
                }
            }
        }

        private static void EncodeBc1Block(ReadOnlySpan<byte> block, Span<byte> destination, bool simd)
        {
            // Farthest-luminance endpoints track anti-correlated channels far better than independent
            // per-channel min/max, which can put both endpoints off the block's actual color line.
            var minimumLuma = int.MaxValue;
            var maximumLuma = -1;
            var minimumPixel = 0;
            var maximumPixel = 0;
            for (var pixel = 0; pixel < BlockSize * BlockSize; pixel++)
            {
                var offset = pixel * 4;
                var luma = 3 * block[offset] + 6 * block[offset + 1] + block[offset + 2];
                if (luma < minimumLuma)
                {
                    minimumLuma = luma;
                    minimumPixel = pixel;
                }
                if (luma > maximumLuma)
                {
                    maximumLuma = luma;
                    maximumPixel = pixel;
                }
            }

            var minimumOffset = minimumPixel * 4;
            var maximumOffset = maximumPixel * 4;
            var color0 = Pack565(block[maximumOffset], block[maximumOffset + 1], block[maximumOffset + 2]);
            var color1 = Pack565(block[minimumOffset], block[minimumOffset + 1], block[minimumOffset + 2]);
            if (color0 < color1)
            {
                (color0, color1) = (color1, color0);
            }
            else if (color0 == color1)
            {
                // Four-color mode requires color0 > color1; a one-step nudge avoids the transparent/black
                // fourth palette entry on flat blocks.
                color0 = color0 < ushort.MaxValue ? (ushort)(color0 + 1) : (ushort)(color0 - 1);
                if (color0 < color1)
                {
                    (color0, color1) = (color1, color0);
                }
            }

            Span<byte> palette = stackalloc byte[16];
            Decode565(color0, palette, 0);
            Decode565(color1, palette, 4);
            for (var channel = 0; channel < 3; channel++)
            {
                palette[8 + channel] = (byte)((2 * palette[channel] + palette[4 + channel] + 1) / 3);
                palette[12 + channel] = (byte)((palette[channel] + 2 * palette[4 + channel] + 1) / 3);
            }

            uint indices;
            if (simd)
            {
                indices = FindBc1IndicesSimd(block, palette);
            }
            else
            {
                indices = 0;
                for (var pixel = 0; pixel < BlockSize * BlockSize; pixel++)
                {
                    var offset = pixel * 4;
                    var best = 0;
                    var bestDistance = int.MaxValue;
                    for (var entry = 0; entry < 4; entry++)
                    {
                        var paletteOffset = entry * 4;
                        var red = block[offset] - palette[paletteOffset];
                        var green = block[offset + 1] - palette[paletteOffset + 1];
                        var blue = block[offset + 2] - palette[paletteOffset + 2];
                        var distance = red * red + green * green + blue * blue;
                        if (distance < bestDistance)
                        {
                            bestDistance = distance;
                            best = entry;
                        }
                    }

                    indices |= (uint)best << (pixel * 2);
                }
            }

            destination[0] = (byte)color0;
            destination[1] = (byte)(color0 >> 8);
            destination[2] = (byte)color1;
            destination[3] = (byte)(color1 >> 8);
            destination[4] = (byte)indices;
            destination[5] = (byte)(indices >> 8);
            destination[6] = (byte)(indices >> 16);
            destination[7] = (byte)(indices >> 24);
        }

        private static uint FindBc1IndicesSimd(ReadOnlySpan<byte> block, ReadOnlySpan<byte> palette)
        {
            // One lane per pixel in a row; RGB are deinterleaved so four pixels' distances to a
            // palette entry evaluate in parallel.
            var redShuffle = Vector128.Create(
                (byte)0, 4, 8, 12, 0, 0, 0, 0,
                0, 0, 0, 0, 0, 0, 0, 0);
            var greenShuffle = Vector128.Create(
                (byte)1, 5, 9, 13, 0, 0, 0, 0,
                0, 0, 0, 0, 0, 0, 0, 0);
            var blueShuffle = Vector128.Create(
                (byte)2, 6, 10, 14, 0, 0, 0, 0,
                0, 0, 0, 0, 0, 0, 0, 0);
            ref byte blockRef = ref MemoryMarshal.GetReference(block);
            uint indices = 0;
            for (var row = 0; row < BlockSize; row++)
            {
                var bytes = Vector128.LoadUnsafe(ref blockRef, (nuint)(row * 16));
                var red = ChannelVector(bytes, redShuffle);
                var green = ChannelVector(bytes, greenShuffle);
                var blue = ChannelVector(bytes, blueShuffle);
                var bestDistance = Bc1Distance(red, green, blue, palette, 0);
                var bestIndex = Vector128<int>.Zero;
                for (var entry = 1; entry < 4; entry++)
                {
                    var distance = Bc1Distance(red, green, blue, palette, entry);
                    var less = Vector128.LessThan(distance, bestDistance);
                    bestDistance = Vector128.ConditionalSelect(less, distance, bestDistance);
                    bestIndex = Vector128.ConditionalSelect(less, Vector128.Create(entry), bestIndex);
                }

                var firstPixel = row * 4;
                indices |= (uint)bestIndex.GetElement(0) << (firstPixel * 2);
                indices |= (uint)bestIndex.GetElement(1) << ((firstPixel + 1) * 2);
                indices |= (uint)bestIndex.GetElement(2) << ((firstPixel + 2) * 2);
                indices |= (uint)bestIndex.GetElement(3) << ((firstPixel + 3) * 2);
            }

            return indices;
        }

        private static Vector128<int> ChannelVector(Vector128<byte> bytes, Vector128<byte> shuffle)
        {
            var channel = Vector128.Shuffle(bytes, shuffle);
            return Vector128.WidenLower(Vector128.WidenLower(channel)).AsInt32();
        }

        private static Vector128<int> Bc1Distance(
            Vector128<int> red,
            Vector128<int> green,
            Vector128<int> blue,
            ReadOnlySpan<byte> palette,
            int entry)
        {
            var offset = entry * 4;
            var redDelta = Vector128.Subtract(red, Vector128.Create((int)palette[offset]));
            var greenDelta = Vector128.Subtract(green, Vector128.Create((int)palette[offset + 1]));
            var blueDelta = Vector128.Subtract(blue, Vector128.Create((int)palette[offset + 2]));
            return Vector128.Add(
                Vector128.Add(Vector128.Multiply(redDelta, redDelta), Vector128.Multiply(greenDelta, greenDelta)),
                Vector128.Multiply(blueDelta, blueDelta));
        }

        private static void EncodeBc3Block(ReadOnlySpan<byte> block, Span<byte> destination, bool simd)
        {
            byte minimumAlpha = byte.MaxValue;
            byte maximumAlpha = 0;
            for (var pixel = 0; pixel < BlockSize * BlockSize; pixel++)
            {
                var alpha = block[pixel * 4 + 3];
                minimumAlpha = Math.Min(minimumAlpha, alpha);
                maximumAlpha = Math.Max(maximumAlpha, alpha);
            }

            var alpha0 = maximumAlpha;
            var alpha1 = minimumAlpha;
            if (alpha0 == alpha1)
            {
                alpha0 = alpha0 < byte.MaxValue ? (byte)(alpha0 + 1) : (byte)(alpha0 - 1);
                if (alpha0 < alpha1)
                {
                    (alpha0, alpha1) = (alpha1, alpha0);
                }
            }

            Span<int> palette = stackalloc int[8];
            palette[0] = alpha0;
            palette[1] = alpha1;
            if (alpha0 > alpha1)
            {
                for (var entry = 2; entry < 8; entry++)
                {
                    palette[entry] = ((8 - entry) * alpha0 + (entry - 1) * alpha1 + 3) / 7;
                }
            }
            else
            {
                for (var entry = 2; entry < 6; entry++)
                {
                    palette[entry] = ((6 - entry) * alpha0 + (entry - 1) * alpha1 + 2) / 5;
                }
                palette[6] = 0;
                palette[7] = 255;
            }

            var alphaIndices = simd
                ? FindBc3AlphaIndicesSimd(block, palette)
                : FindBc3AlphaIndicesScalar(block, palette);

            destination[0] = alpha0;
            destination[1] = alpha1;
            for (var index = 0; index < 6; index++)
            {
                destination[2 + index] = (byte)(alphaIndices >> (index * 8));
            }

            EncodeBc1Block(block, destination.Slice(8, 8), simd);
        }

        private static ulong FindBc3AlphaIndicesScalar(ReadOnlySpan<byte> block, ReadOnlySpan<int> palette)
        {
            ulong alphaIndices = 0;
            for (var pixel = 0; pixel < BlockSize * BlockSize; pixel++)
            {
                var alpha = block[pixel * 4 + 3];
                var best = 0;
                var bestDistance = int.MaxValue;
                for (var entry = 0; entry < 8; entry++)
                {
                    var distance = Math.Abs(alpha - palette[entry]);
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        best = entry;
                    }
                }

                alphaIndices |= (ulong)best << (pixel * 3);
            }

            return alphaIndices;
        }

        private static ulong FindBc3AlphaIndicesSimd(ReadOnlySpan<byte> block, ReadOnlySpan<int> palette)
        {
            var alphaShuffle = Vector128.Create(
                (byte)3, 7, 11, 15, 0, 0, 0, 0,
                0, 0, 0, 0, 0, 0, 0, 0);
            var entry0 = Vector128.Create((short)palette[0]);
            var entry1 = Vector128.Create((short)palette[1]);
            var entry2 = Vector128.Create((short)palette[2]);
            var entry3 = Vector128.Create((short)palette[3]);
            var entry4 = Vector128.Create((short)palette[4]);
            var entry5 = Vector128.Create((short)palette[5]);
            var entry6 = Vector128.Create((short)palette[6]);
            var entry7 = Vector128.Create((short)palette[7]);
            ref byte blockRef = ref MemoryMarshal.GetReference(block);
            ulong alphaIndices = 0;
            for (var row = 0; row < BlockSize; row++)
            {
                var bytes = Vector128.LoadUnsafe(ref blockRef, (nuint)(row * 16));
                var alphas = Vector128.WidenLower(Vector128.Shuffle(bytes, alphaShuffle)).AsInt16();
                var bestDistance = Vector128.Abs(Vector128.Subtract(alphas, entry0));
                var bestIndex = Vector128<short>.Zero;
                UpdateAlphaDistance(alphas, entry1, 1, ref bestDistance, ref bestIndex);
                UpdateAlphaDistance(alphas, entry2, 2, ref bestDistance, ref bestIndex);
                UpdateAlphaDistance(alphas, entry3, 3, ref bestDistance, ref bestIndex);
                UpdateAlphaDistance(alphas, entry4, 4, ref bestDistance, ref bestIndex);
                UpdateAlphaDistance(alphas, entry5, 5, ref bestDistance, ref bestIndex);
                UpdateAlphaDistance(alphas, entry6, 6, ref bestDistance, ref bestIndex);
                UpdateAlphaDistance(alphas, entry7, 7, ref bestDistance, ref bestIndex);
                var firstPixel = row * 4;
                alphaIndices |= (ulong)bestIndex.GetElement(0) << (firstPixel * 3);
                alphaIndices |= (ulong)bestIndex.GetElement(1) << ((firstPixel + 1) * 3);
                alphaIndices |= (ulong)bestIndex.GetElement(2) << ((firstPixel + 2) * 3);
                alphaIndices |= (ulong)bestIndex.GetElement(3) << ((firstPixel + 3) * 3);
            }

            return alphaIndices;
        }

        private static void UpdateAlphaDistance(
            Vector128<short> alphas,
            Vector128<short> entry,
            short entryIndex,
            ref Vector128<short> bestDistance,
            ref Vector128<short> bestIndex)
        {
            var distance = Vector128.Abs(Vector128.Subtract(alphas, entry));
            var less = Vector128.LessThan(distance, bestDistance);
            bestDistance = Vector128.ConditionalSelect(less, distance, bestDistance);
            bestIndex = Vector128.ConditionalSelect(less, Vector128.Create(entryIndex), bestIndex);
        }

        private static ushort Pack565(byte red, byte green, byte blue)
        {
            return (ushort)(((red >> 3) << 11) | ((green >> 2) << 5) | (blue >> 3));
        }

        private static void Decode565(ushort color, Span<byte> destination, int offset)
        {
            var red = (color >> 11) & 0x1F;
            var green = (color >> 5) & 0x3F;
            var blue = color & 0x1F;
            destination[offset] = (byte)((red << 3) | (red >> 2));
            destination[offset + 1] = (byte)((green << 2) | (green >> 4));
            destination[offset + 2] = (byte)((blue << 3) | (blue >> 2));
        }
    }
}
