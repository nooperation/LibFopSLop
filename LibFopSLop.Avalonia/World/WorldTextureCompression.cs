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
            ArgumentNullException.ThrowIfNull(rgba);
            if (width <= 0
                || height <= 0
                || width > 16384
                || height > 16384
                || rgba.Length != checked(width * height * 4))
            {
                return null;
            }

            var format = hasAlpha ? WorldTextureCompression.Bc3 : WorldTextureCompression.Bc1;
            var levels = new List<byte[]>((mipLevels?.Count ?? 0) + 1)
            {
                CompressLevel(width, height, rgba, format),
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

                    levels.Add(CompressLevel(levelWidth, levelHeight, level, format));
                }
            }

            return new WorldCompressedTexture(format, width, height, levels);
        }

        private static byte[] CompressLevel(int width, int height, byte[] rgba, WorldTextureCompression format)
        {
            var blocksWide = (width + BlockSize - 1) / BlockSize;
            var blocksHigh = (height + BlockSize - 1) / BlockSize;
            var blockBytes = format == WorldTextureCompression.Bc3 ? 16 : 8;
            var destination = GC.AllocateUninitializedArray<byte>(blocksWide * blocksHigh * blockBytes);
            var destinationOffset = 0;
            Span<byte> block = stackalloc byte[64];
            for (var blockY = 0; blockY < blocksHigh; blockY++)
            {
                for (var blockX = 0; blockX < blocksWide; blockX++)
                {
                    LoadBlock(width, height, rgba, blockX, blockY, block);
                    if (format == WorldTextureCompression.Bc3)
                    {
                        EncodeBc3Block(block, destination.AsSpan(destinationOffset, 16));
                    }
                    else
                    {
                        EncodeBc1Block(block, destination.AsSpan(destinationOffset, 8));
                    }

                    destinationOffset += blockBytes;
                }
            }

            return destination;
        }

        private static void LoadBlock(
            int width,
            int height,
            byte[] rgba,
            int blockX,
            int blockY,
            Span<byte> block)
        {
            for (var y = 0; y < BlockSize; y++)
            {
                var sourceY = Math.Min(blockY * BlockSize + y, height - 1);
                for (var x = 0; x < BlockSize; x++)
                {
                    var sourceX = Math.Min(blockX * BlockSize + x, width - 1);
                    var sourceOffset = (sourceY * width + sourceX) * 4;
                    var destinationOffset = (y * BlockSize + x) * 4;
                    block[destinationOffset] = rgba[sourceOffset];
                    block[destinationOffset + 1] = rgba[sourceOffset + 1];
                    block[destinationOffset + 2] = rgba[sourceOffset + 2];
                    block[destinationOffset + 3] = rgba[sourceOffset + 3];
                }
            }
        }

        private static void EncodeBc1Block(ReadOnlySpan<byte> block, Span<byte> destination)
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

            uint indices = 0;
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

            destination[0] = (byte)color0;
            destination[1] = (byte)(color0 >> 8);
            destination[2] = (byte)color1;
            destination[3] = (byte)(color1 >> 8);
            destination[4] = (byte)indices;
            destination[5] = (byte)(indices >> 8);
            destination[6] = (byte)(indices >> 16);
            destination[7] = (byte)(indices >> 24);
        }

        private static void EncodeBc3Block(ReadOnlySpan<byte> block, Span<byte> destination)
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

            destination[0] = alpha0;
            destination[1] = alpha1;
            for (var index = 0; index < 6; index++)
            {
                destination[2 + index] = (byte)(alphaIndices >> (index * 8));
            }

            EncodeBc1Block(block, destination.Slice(8, 8));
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
