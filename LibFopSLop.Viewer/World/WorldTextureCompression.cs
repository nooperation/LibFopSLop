using System.Buffers.Binary;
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
        /// <summary><c>GL_COMPRESSED_RGB8_ETC2</c>: 8 bytes per 4×4 block, like BC1.</summary>
        Etc2Rgb,
        /// <summary><c>GL_COMPRESSED_RGBA8_ETC2_EAC</c>: EAC alpha + ETC2 colour, 16 bytes per block, like BC3.</summary>
        Etc2RgbaEac,
    }

    /// <summary>Which block-compression family a decode worker produces for the current host.</summary>
    public enum WorldTextureCompressionFamily
    {
        Bc,
        Etc2,
    }

    /// <summary>One compressed texture ready for <c>glCompressedTexImage2D</c>, base level and mip chain.</summary>
    public sealed record WorldCompressedTexture(
        WorldTextureCompression Format,
        int Width,
        int Height,
        IReadOnlyList<byte[]> Levels)
    {
        private volatile IReadOnlyList<byte[]> _levels = Levels;

        /// <summary>
        /// The mip chain, largest first. After <see cref="ReleaseLevels"/> every level is an empty array:
        /// the dimensions, format and level count stay readable so upload decisions still work.
        /// </summary>
        public IReadOnlyList<byte[]> Levels
        {
            get => _levels;
            init => _levels = value;
        }

        /// <summary>True once the payload was dropped after its GPU upload (<see cref="ReleaseLevels"/>).</summary>
        public bool IsReleased
        {
            get
            {
                var levels = _levels;
                return levels.Count > 0 && levels[0].Length == 0;
            }
        }

        /// <summary>
        /// Drops the payload in place, for every record that shares this instance (scene, mesh snapshots,
        /// service cache), and returns the bytes released. The GPU copy is then the only one; a re-upload
        /// has to reload the texture through the texture service.
        /// </summary>
        public long ReleaseLevels()
        {
            var levels = _levels;
            if (levels.Count == 0 || levels[0].Length == 0)
            {
                return 0;
            }

            long bytes = 0;
            var empty = new byte[levels.Count][];
            for (var index = 0; index < empty.Length; index++)
            {
                bytes += levels[index].LongLength;
                empty[index] = [];
            }

            _levels = empty;
            return bytes;
        }

        public long ByteCount
        {
            get
            {
                long bytes = 0;
                foreach (var level in _levels)
                {
                    bytes += level.LongLength;
                }

                return bytes;
            }
        }

        public int LevelCount => Levels.Count;

        public int SelectFirstLevel(int maximumDimension)
        {
            var level = 0;
            var longestSide = Math.Max(Width, Height);
            // The level uploaded as the GL base must stay block aligned (WorldTextureCompressionSupport.IsBlockAligned).
            while (level + 1 < LevelCount
                && (longestSide >> level) > maximumDimension
                && WorldTextureCompressionSupport.IsBlockAligned(Math.Max(1, Width >> (level + 1)), Math.Max(1, Height >> (level + 1))))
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
    /// Compressed-format capabilities read from one GL context's extension, renderer and version strings.
    /// <see cref="Etc2Available"/> means the context accepts ETC2/EAC uploads; <see cref="Etc2Native"/>
    /// additionally means the hardware is expected to sample ETC2 directly instead of the driver decompressing
    /// it to RGBA on upload (ANGLE on Direct3D and most desktop GL drivers emulate ETC2 that way).
    /// </summary>
    public readonly record struct WorldTextureCompressionCapabilities(
        bool Bc,
        bool Etc2Available,
        bool Etc2Native,
        bool Angle);

    /// <summary>Why the decode worker did or did not BC-compress one texture.</summary>
    public enum WorldBcCompressionDecision
    {
        Compress,
        /// <summary>A GL context already reported no S3TC support, so the BC payload would never upload.</summary>
        SkipNoBcHost,
        /// <summary>The level-0 BC payload would not be smaller than the RGBA it replaces (sub-block textures).</summary>
        SkipNotSmaller,
        /// <summary>Dimensions the compressor rejects.</summary>
        SkipInvalid,
        /// <summary>
        /// A base level that is not a multiple of 4 on both axes: ANGLE (D3D11) rejects it with INVALID_OPERATION
        /// (compressed level 0 must be block aligned; smaller mips may be partial blocks).
        /// </summary>
        SkipNotBlockAligned,
    }

    /// <summary>
    /// Process-wide availability of GPU compressed formats, set by the renderer after the GL context is initialized.
    /// Decode workers consult it so they only pay the compression cost when the GPU will consume the result.
    /// </summary>
    public static class WorldTextureCompressionSupport
    {
        // GL internal formats for the future ETC2 upload path (GLES 3.0 core; GL 4.3 / ARB_ES3_compatibility).
        public const int GlCompressedRgb8Etc2 = 0x9274;
        public const int GlCompressedRgba8Etc2Eac = 0x9278;

        private const int HostUnknown = -1;
        private const int HostWithoutBc = 0;
        private const int HostWithBc = 1;

        private static int s_bcAvailable;
        private static int s_etc2Available;
        private static int s_etc2Preferred;
        // Last verdict a live GL context gave for S3TC. Unlike BcAvailable it survives context deinit/loss
        // (which clear BcAvailable), so a World tab toggle on a BC host keeps compressing while a host that
        // reported no S3TC stops paying the encode cost.
        private static int s_hostBc = HostUnknown;

        /// <summary>True while a live GL context accepts BC1/BC3 uploads.</summary>
        public static bool BcAvailable
        {
            get => Volatile.Read(ref s_bcAvailable) != 0;
            set => Volatile.Write(ref s_bcAvailable, value ? 1 : 0);
        }

        /// <summary>The last configured context accepts ETC2/EAC uploads (possibly emulated by the driver).</summary>
        public static bool Etc2Available => Volatile.Read(ref s_etc2Available) != 0;

        /// <summary>
        /// ETC2 is accepted, expected to be hardware-native, and BC is unavailable: decode workers then produce
        /// ETC2/EAC chains (<see cref="WorldEtc2Encoder"/>) and the renderer uploads them. Desktop hosts never set
        /// it (ANGLE on Direct3D and desktop drivers emulate ETC2), so it only takes effect on a native GLES host.
        /// </summary>
        public static bool Etc2Preferred => Volatile.Read(ref s_etc2Preferred) != 0;

        /// <summary>A GL context has reported its S3TC support at least once this process.</summary>
        public static bool HostCapabilitiesKnown => Volatile.Read(ref s_hostBc) != HostUnknown;

        /// <summary>
        /// True when decode workers should BC-compress: before any context reports (textures stream in during
        /// login before the World view initializes GL, and the scene releases their RGBA once BC is confirmed)
        /// and on hosts whose context reported S3TC. False once a context reported no S3TC.
        /// </summary>
        public static bool ShouldCompressBc =>
            BcAvailable == true || Volatile.Read(ref s_hostBc) != HostWithoutBc;

        /// <summary>
        /// Reads compressed-format support from one context. <paramref name="extensions"/> is the
        /// space-separated GL_EXTENSIONS string, <paramref name="renderer"/> GL_RENDERER.
        /// </summary>
        public static WorldTextureCompressionCapabilities Detect(
            string? extensions,
            string? renderer,
            bool isOpenGlEs,
            int majorVersion,
            bool compressedUploadAvailable)
        {
            extensions ??= string.Empty;
            renderer ??= string.Empty;
            var bc = compressedUploadAvailable == true
                && (HasExtension(extensions, "GL_EXT_texture_compression_s3tc")
                    || HasExtension(extensions, "GL_NV_texture_compression_s3tc")
                    || HasExtension(extensions, "GL_ANGLE_texture_compression_dxt5"));
            var angle = renderer.Contains("ANGLE", StringComparison.OrdinalIgnoreCase);
            var angleD3D = angle == true
                && (renderer.Contains("Direct3D", StringComparison.OrdinalIgnoreCase)
                    || renderer.Contains("D3D", StringComparison.OrdinalIgnoreCase));
            // ETC2/EAC is mandatory in GLES 3.0 and desktop GL 4.3 (ARB_ES3_compatibility); ES 2 contexts can
            // expose it through OES_compressed_ETC2_RGB8_texture.
            var etc2 = compressedUploadAvailable == true
                && ((isOpenGlEs == true && majorVersion >= 3)
                    || HasExtension(extensions, "GL_OES_compressed_ETC2_RGB8_texture")
                    || HasExtension(extensions, "GL_ARB_ES3_compatibility"));
            // Native only on a real (non-ANGLE) GLES driver, or ANGLE advertising its native-ETC extension
            // on a non-D3D backend. ANGLE on D3D11 and desktop GL drivers decompress ETC2 to RGBA on upload,
            // which costs upload time and saves no VRAM.
            var etc2Native = etc2 == true
                && angleD3D == false
                && ((isOpenGlEs == true && angle == false)
                    || (angle == true && HasExtension(extensions, "GL_ANGLE_compressed_texture_etc")));
            return new WorldTextureCompressionCapabilities(bc, etc2, etc2Native, angle);
        }

        /// <summary>
        /// The live context went away (deinit, loss or failed init): nothing compressed can upload until the next
        /// <see cref="Configure"/>. The host verdict that steers decode workers is kept.
        /// </summary>
        public static void ContextLost()
        {
            BcAvailable = false;
            Volatile.Write(ref s_etc2Preferred, 0);
        }

        // LIBFOPSLOP_ETC2=0 leaves textures uncompressed on a phone, to compare the picture.
        private static readonly bool s_etc2Allowed = Environment.GetEnvironmentVariable("LIBFOPSLOP_ETC2") != "0";

        /// <summary>Publishes a freshly initialized context's capabilities to the decode workers.</summary>
        public static void Configure(WorldTextureCompressionCapabilities capabilities)
        {
            BcAvailable = capabilities.Bc;
            Volatile.Write(ref s_etc2Available, capabilities.Etc2Available ? 1 : 0);
            Volatile.Write(ref s_etc2Preferred, capabilities.Etc2Native == true && capabilities.Bc == false && s_etc2Allowed ? 1 : 0);
            Volatile.Write(ref s_hostBc, capabilities.Bc ? HostWithBc : HostWithoutBc);
        }

        /// <summary>Uses the process-wide host state; see <see cref="Decide(int, int, bool, bool)"/>.</summary>
        public static WorldBcCompressionDecision Decide(int width, int height, bool hasAlpha)
        {
            // A native-ETC2 host without S3TC compresses ETC2 (same block sizes, so the size test holds).
            return Decide(width, height, hasAlpha, ShouldCompressBc || Etc2Preferred);
        }

        /// <summary>
        /// Whether one decoded texture is worth BC-compressing. Sub-block textures (1x1, 2x1, BC3 2x2/4x1)
        /// are skipped because a 4x4 block is at least as large as their RGBA; the renderer uploads them as
        /// RGBA and the scene keeps their few bytes.
        /// </summary>
        public static WorldBcCompressionDecision Decide(int width, int height, bool hasAlpha, bool hostWantsBc)
        {
            if (width <= 0 || height <= 0 || width > 16384 || height > 16384)
            {
                return WorldBcCompressionDecision.SkipInvalid;
            }

            if (hostWantsBc == false)
            {
                return WorldBcCompressionDecision.SkipNoBcHost;
            }

            var blockBytes = hasAlpha == true ? 16L : 8L;
            var bcBytes = (long)((width + 3) / 4) * ((height + 3) / 4) * blockBytes;
            var rgbaBytes = (long)width * height * 4;
            if (bcBytes >= rgbaBytes)
            {
                return WorldBcCompressionDecision.SkipNotSmaller;
            }

            if (IsBlockAligned(width, height) == false)
            {
                // Live London City: 128x1 and 128x2 BC1 gradients failed every upload retry and never drew.
                return WorldBcCompressionDecision.SkipNotBlockAligned;
            }

            return WorldBcCompressionDecision.Compress;
        }

        /// <summary>
        /// Whether a compressed base level can be uploaded: ANGLE validates compressed images with
        /// <c>level &gt; 0 || size % blockSize == 0</c>, so the level bound as GL level 0 needs both sides a multiple of 4.
        /// </summary>
        public static bool IsBlockAligned(int width, int height) => (width & 3) == 0 && (height & 3) == 0;

        /// <summary>Bytes per 4×4 block: 16 for the alpha formats (BC3, RGBA8 ETC2 EAC), else 8.</summary>
        public static int BlockBytes(WorldTextureCompression format)
        {
            return format is WorldTextureCompression.Bc3 or WorldTextureCompression.Etc2RgbaEac ? 16 : 8;
        }

        /// <summary>The family a decode worker should produce now: ETC2 on a native-ETC2 host without S3TC.</summary>
        public static WorldTextureCompressionFamily PreferredFamily =>
            Etc2Preferred == true ? WorldTextureCompressionFamily.Etc2 : WorldTextureCompressionFamily.Bc;

        /// <summary>The family a compressed payload belongs to.</summary>
        public static WorldTextureCompressionFamily FamilyOf(WorldTextureCompression format)
        {
            return format is WorldTextureCompression.Etc2Rgb or WorldTextureCompression.Etc2RgbaEac
                ? WorldTextureCompressionFamily.Etc2
                : WorldTextureCompressionFamily.Bc;
        }

        /// <summary>True while a live GL context accepts uploads of this payload format.</summary>
        public static bool CanUpload(WorldTextureCompression format)
        {
            return format switch
            {
                WorldTextureCompression.Bc1 or WorldTextureCompression.Bc3 => BcAvailable,
                WorldTextureCompression.Etc2Rgb or WorldTextureCompression.Etc2RgbaEac => Etc2Preferred,
                _ => false,
            };
        }

        /// <summary>
        /// <see cref="CanUpload"/>, or for BC also before any GL context has reported (the same assumption as
        /// <see cref="ShouldCompressBc"/>): slim cache entries read during login, before the World view creates its
        /// context, then count as hits instead of being fetched and decoded again (~1,000 per warm London City login).
        /// </summary>
        public static bool CanUploadOrUnconfirmed(WorldTextureCompression format)
        {
            return format is WorldTextureCompression.Bc1 or WorldTextureCompression.Bc3
                ? ShouldCompressBc
                : CanUpload(format);
        }

        /// <summary>GL internal format for a compressed payload.</summary>
        public static int GlInternalFormat(WorldTextureCompression format)
        {
            return format switch
            {
                WorldTextureCompression.Bc1 => 0x83F0, // GL_COMPRESSED_RGB_S3TC_DXT1_EXT
                WorldTextureCompression.Bc3 => 0x83F3, // GL_COMPRESSED_RGBA_S3TC_DXT5_EXT
                WorldTextureCompression.Etc2Rgb => GlCompressedRgb8Etc2,
                WorldTextureCompression.Etc2RgbaEac => GlCompressedRgba8Etc2Eac,
                _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Not a compressed format."),
            };
        }

        // Substring match, exactly as the renderer's original S3TC check did, so BC detection is unchanged.
        private static bool HasExtension(string extensions, string name)
        {
            return extensions.Contains(name, StringComparison.Ordinal);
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
            IReadOnlyList<byte[]>? mipLevels,
            WorldTextureCompressionFamily family = WorldTextureCompressionFamily.Bc)
        {
            return CompressCore(width, height, rgba, hasAlpha, mipLevels, useSimd: true, family);
        }

        /// <summary>The block format <see cref="Compress"/> picks for a texture.</summary>
        internal static WorldTextureCompression SelectFormat(bool hasAlpha, WorldTextureCompressionFamily family)
        {
            return family == WorldTextureCompressionFamily.Etc2
                ? (hasAlpha ? WorldTextureCompression.Etc2RgbaEac : WorldTextureCompression.Etc2Rgb)
                : (hasAlpha ? WorldTextureCompression.Bc3 : WorldTextureCompression.Bc1);
        }

        /// <summary>
        /// Compresses one level. <paramref name="rgba"/> may be longer than <paramref name="width"/> ×
        /// <paramref name="height"/> × 4 (a pooled buffer); only that prefix is read.
        /// </summary>
        internal static byte[] CompressSingleLevel(int width, int height, byte[] rgba, WorldTextureCompression format, bool useSimd = true)
        {
            return CompressLevel(width, height, rgba, format, useSimd && Vector128.IsHardwareAccelerated);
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
            bool useSimd,
            WorldTextureCompressionFamily family = WorldTextureCompressionFamily.Bc)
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
            var format = family == WorldTextureCompressionFamily.Etc2
                ? (hasAlpha ? WorldTextureCompression.Etc2RgbaEac : WorldTextureCompression.Etc2Rgb)
                : (hasAlpha ? WorldTextureCompression.Bc3 : WorldTextureCompression.Bc1);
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
            var blockBytes = WorldTextureCompressionSupport.BlockBytes(format);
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
                switch (format)
                {
                    case WorldTextureCompression.Bc3:
                        EncodeBc3Block(block, destination.AsSpan(destinationOffset, 16), simd);
                        break;
                    case WorldTextureCompression.Etc2Rgb:
                        WorldEtc2Encoder.EncodeColorBlock(block, destination.AsSpan(destinationOffset, 8));
                        break;
                    case WorldTextureCompression.Etc2RgbaEac:
                        // RGBA8_ETC2_EAC: the EAC alpha block comes first, then the ETC2 colour block.
                        WorldEtc2Encoder.EncodeAlphaBlock(block, destination.AsSpan(destinationOffset, 8));
                        WorldEtc2Encoder.EncodeColorBlock(block, destination.AsSpan(destinationOffset + 8, 8));
                        break;
                    default:
                        EncodeBc1Block(block, destination.AsSpan(destinationOffset, 8), simd);
                        break;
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
            if (simd)
            {
                EncodeBc1BlockSimd(block, destination);
                return;
            }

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
            {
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

            WriteBc1Block(destination, color0, color1, indices);
        }

        private static void WriteBc1Block(Span<byte> destination, ushort color0, ushort color1, uint indices)
        {
            destination[0] = (byte)color0;
            destination[1] = (byte)(color0 >> 8);
            destination[2] = (byte)color1;
            destination[3] = (byte)(color1 >> 8);
            destination[4] = (byte)indices;
            destination[5] = (byte)(indices >> 8);
            destination[6] = (byte)(indices >> 16);
            destination[7] = (byte)(indices >> 24);
        }

        /// <summary>
        /// The scalar encoder's output, four pixels per vector: one 32-bit lane per pixel, so channels are a mask
        /// and a shift away (no shuffles or widening), the endpoint pixels are the first lanes holding the minimum
        /// and maximum luma (the scalar loop's strict comparisons keep the first), and palette distances use
        /// per-block broadcasts with ties going to the lower entry.
        /// </summary>
        private static void EncodeBc1BlockSimd(ReadOnlySpan<byte> block, Span<byte> destination)
        {
            ref byte blockRef = ref MemoryMarshal.GetReference(block);
            var byteMask = Vector128.Create(0xFF);
            var row0 = Vector128.LoadUnsafe(ref blockRef).AsInt32();
            var row1 = Vector128.LoadUnsafe(ref blockRef, 16).AsInt32();
            var row2 = Vector128.LoadUnsafe(ref blockRef, 32).AsInt32();
            var row3 = Vector128.LoadUnsafe(ref blockRef, 48).AsInt32();
            var luma0 = Luma(row0, byteMask);
            var luma1 = Luma(row1, byteMask);
            var luma2 = Luma(row2, byteMask);
            var luma3 = Luma(row3, byteMask);
            var minimum = HorizontalMinimum(Vector128.Min(Vector128.Min(luma0, luma1), Vector128.Min(luma2, luma3)));
            var maximum = HorizontalMaximum(Vector128.Max(Vector128.Max(luma0, luma1), Vector128.Max(luma2, luma3)));
            var minimumPixel = FirstLane(luma0, luma1, luma2, luma3, minimum);
            var maximumPixel = FirstLane(luma0, luma1, luma2, luma3, maximum);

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

            var entries = new Bc1PaletteVectors(palette);
            var indices = Bc1RowIndices(row0, byteMask, entries)
                | (Bc1RowIndices(row1, byteMask, entries) << 8)
                | (Bc1RowIndices(row2, byteMask, entries) << 16)
                | (Bc1RowIndices(row3, byteMask, entries) << 24);
            WriteBc1Block(destination, color0, color1, indices);
        }

        private readonly struct Bc1PaletteVectors
        {
            public readonly Vector128<int> Red0, Green0, Blue0, Red1, Green1, Blue1, Red2, Green2, Blue2, Red3, Green3, Blue3;

            public Bc1PaletteVectors(ReadOnlySpan<byte> palette)
            {
                Red0 = Vector128.Create((int)palette[0]);
                Green0 = Vector128.Create((int)palette[1]);
                Blue0 = Vector128.Create((int)palette[2]);
                Red1 = Vector128.Create((int)palette[4]);
                Green1 = Vector128.Create((int)palette[5]);
                Blue1 = Vector128.Create((int)palette[6]);
                Red2 = Vector128.Create((int)palette[8]);
                Green2 = Vector128.Create((int)palette[9]);
                Blue2 = Vector128.Create((int)palette[10]);
                Red3 = Vector128.Create((int)palette[12]);
                Green3 = Vector128.Create((int)palette[13]);
                Blue3 = Vector128.Create((int)palette[14]);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<int> Luma(Vector128<int> pixels, Vector128<int> byteMask)
        {
            var red = pixels & byteMask;
            var green = Vector128.ShiftRightLogical(pixels, 8) & byteMask;
            var blue = Vector128.ShiftRightLogical(pixels, 16) & byteMask;
            // 3r + 6g + b, as in the scalar endpoint search.
            return red + (red << 1) + (green << 2) + (green << 1) + blue;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<int> HorizontalMinimum(Vector128<int> value)
        {
            value = Vector128.Min(value, Vector128.Shuffle(value, Vector128.Create(2, 3, 0, 1)));
            return Vector128.Min(value, Vector128.Shuffle(value, Vector128.Create(1, 0, 3, 2)));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<int> HorizontalMaximum(Vector128<int> value)
        {
            value = Vector128.Max(value, Vector128.Shuffle(value, Vector128.Create(2, 3, 0, 1)));
            return Vector128.Max(value, Vector128.Shuffle(value, Vector128.Create(1, 0, 3, 2)));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int FirstLane(Vector128<int> row0, Vector128<int> row1, Vector128<int> row2, Vector128<int> row3, Vector128<int> value)
        {
            var mask = Vector128.Equals(row0, value).ExtractMostSignificantBits()
                | (Vector128.Equals(row1, value).ExtractMostSignificantBits() << 4)
                | (Vector128.Equals(row2, value).ExtractMostSignificantBits() << 8)
                | (Vector128.Equals(row3, value).ExtractMostSignificantBits() << 12);
            return System.Numerics.BitOperations.TrailingZeroCount(mask);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint Bc1RowIndices(Vector128<int> pixels, Vector128<int> byteMask, in Bc1PaletteVectors entries)
        {
            var red = pixels & byteMask;
            var green = Vector128.ShiftRightLogical(pixels, 8) & byteMask;
            var blue = Vector128.ShiftRightLogical(pixels, 16) & byteMask;
            var bestDistance = Distance(red, green, blue, entries.Red0, entries.Green0, entries.Blue0);
            var bestIndex = Vector128<int>.Zero;
            var distance = Distance(red, green, blue, entries.Red1, entries.Green1, entries.Blue1);
            var less = Vector128.LessThan(distance, bestDistance);
            bestDistance = Vector128.Min(distance, bestDistance);
            bestIndex = Vector128.ConditionalSelect(less, Vector128.Create(1), bestIndex);
            distance = Distance(red, green, blue, entries.Red2, entries.Green2, entries.Blue2);
            less = Vector128.LessThan(distance, bestDistance);
            bestDistance = Vector128.Min(distance, bestDistance);
            bestIndex = Vector128.ConditionalSelect(less, Vector128.Create(2), bestIndex);
            distance = Distance(red, green, blue, entries.Red3, entries.Green3, entries.Blue3);
            less = Vector128.LessThan(distance, bestDistance);
            bestIndex = Vector128.ConditionalSelect(less, Vector128.Create(3), bestIndex);
            // Lane i holds a 2-bit index; scaling by 4^i and summing packs the row's byte.
            return (uint)Vector128.Sum(bestIndex * Vector128.Create(1, 4, 16, 64));

            static Vector128<int> Distance(
                Vector128<int> red,
                Vector128<int> green,
                Vector128<int> blue,
                Vector128<int> paletteRed,
                Vector128<int> paletteGreen,
                Vector128<int> paletteBlue)
            {
                var redDelta = red - paletteRed;
                var greenDelta = green - paletteGreen;
                var blueDelta = blue - paletteBlue;
                return (redDelta * redDelta) + (greenDelta * greenDelta) + (blueDelta * blueDelta);
            }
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

        /// <summary>
        /// True when every texel of one level decodes to opaque white (255, 255, 255, 255) in BC1 or BC3: such a base
        /// texture samples exactly like no texture. Interpolated palette entries count only when both endpoints are
        /// white. ETC2, released payloads and levels above <paramref name="maximumPixels"/> report false.
        /// </summary>
        public static bool IsOpaqueWhite(WorldCompressedTexture texture, int level, int maximumPixels)
        {
            var levels = texture.Levels;
            if ((uint)level >= (uint)levels.Count)
            {
                return false;
            }

            var width = Math.Max(1, texture.Width >> level);
            var height = Math.Max(1, texture.Height >> level);
            var blockBytes = texture.Format switch
            {
                WorldTextureCompression.Bc1 => 8,
                WorldTextureCompression.Bc3 => 16,
                _ => 0,
            };
            var data = levels[level];
            var blockCount = ((width + BlockSize - 1) / BlockSize) * ((height + BlockSize - 1) / BlockSize);
            if (blockBytes == 0 || (long)width * height > maximumPixels || data.Length < blockCount * blockBytes)
            {
                return false;
            }

            for (var block = 0; block < blockCount; block++)
            {
                var span = data.AsSpan(block * blockBytes, blockBytes);
                if (blockBytes == 16)
                {
                    if (IsOpaqueAlphaBlock(span[..8]) == false || IsWhiteColorBlock(span[8..], fourColor: true) == false)
                    {
                        return false;
                    }
                }
                else if (IsWhiteColorBlock(span, fourColor: BinaryPrimitives.ReadUInt16LittleEndian(span) > BinaryPrimitives.ReadUInt16LittleEndian(span[2..])) == false)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsWhiteColorBlock(ReadOnlySpan<byte> block, bool fourColor)
        {
            var white0 = BinaryPrimitives.ReadUInt16LittleEndian(block) == ushort.MaxValue;
            var white1 = BinaryPrimitives.ReadUInt16LittleEndian(block[2..]) == ushort.MaxValue;
            // Entry 2 interpolates (or averages) the endpoints; entry 3 is transparent black in BC1's three-colour mode.
            var whiteEntries = (white0 ? 1 : 0) | (white1 ? 2 : 0) | (white0 && white1 ? 4 : 0) | (fourColor && white0 && white1 ? 8 : 0);
            var indices = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);
            for (var pixel = 0; pixel < BlockSize * BlockSize; pixel++)
            {
                if ((whiteEntries & (1 << (int)((indices >> (pixel * 2)) & 3))) == 0)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsOpaqueAlphaBlock(ReadOnlySpan<byte> block)
        {
            var alpha0 = block[0];
            var alpha1 = block[1];
            // Entries 2-5 interpolate both endpoints (white only when both are 255); 6 is interpolated or 0, and 7 is
            // interpolated or 255 (the six-entry mode, alpha0 <= alpha1).
            var both = alpha0 == 255 && alpha1 == 255;
            var opaqueEntries = (alpha0 == 255 ? 1 : 0) | (alpha1 == 255 ? 2 : 0) | (both ? 0x3C : 0) | (alpha0 <= alpha1 ? 0x80 : 0);
            ulong indices = 0;
            for (var index = 0; index < 6; index++)
            {
                indices |= (ulong)block[2 + index] << (index * 8);
            }

            for (var pixel = 0; pixel < BlockSize * BlockSize; pixel++)
            {
                if ((opaqueEntries & (1 << (int)((indices >> (pixel * 3)) & 7))) == 0)
                {
                    return false;
                }
            }

            return true;
        }
    }
}
