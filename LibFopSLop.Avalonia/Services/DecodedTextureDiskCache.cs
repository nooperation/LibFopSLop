using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Second-tier asset cache holding decoded pixels for world textures. The client's asset cache stores the raw
    /// JPEG2000 bytes, so a warm start still pays the full decode for every texture; this cache skips both the
    /// network fetch and the decode. Entries are keyed by texture id and the decode dimension cap so the Low
    /// quality tier keeps its own smaller copies.
    /// Version 4 stores the base RGBA level and either the BC1/BC3 payload with its full mip chain or, when
    /// the encoder produced no compressed payload, the precomputed RGBA mip chain. The RGBA mips of a
    /// compressed entry are never written: the BC upload ignores them and the scene drops them at apply time,
    /// so they only cost disk (~1.3 MB of a 1024 px entry). The base RGBA level stays because pick masks, the
    /// alpha-mask verdict, sculpt maps and terrain PBR textures read it. A context without BC upload gets its
    /// RGBA mips rebuilt by the texture service after the read.
    /// Layout per file: magic, width, height, alpha flag, RGBA length, RGBA mip count, compression format,
    /// compressed level count, then the RGBA block, the RGBA mip blocks and the compressed level blocks.
    /// Version 3 (RGBA, RGBA mip chain and a compressed chain one level longer) is still read and, when it
    /// carries a compressed payload, rewritten once as version 4 so warm entries shed their redundant mips.
    /// Version-2 files are rejected: a decode conversion bug (Skia InstallPixels over a managed buffer)
    /// wrote all-zero RGBA into every entry, so reading them produced black/transparent textures. Version 1 files
    /// (RGBA only) are still readable and are rebuilt through the old path.
    /// </summary>
    public sealed class DecodedTextureDiskCache
    {
        // Version-4 entries are ~4.7 MB (BC1) / ~5.4 MB (BC3) for 1024 px and ~1.2-1.4 MB for 512 px, because
        // they keep the RGBA base level. Version-5 entries (upload-only loads) keep only the BC chain, the alpha
        // verdict and the 1-bit pick mask: ~0.7 MB (BC1) / ~1.4 MB (BC3, + 128 KB mask) for 1024 px and
        // ~175-390 KB for 512 px, so 1 GB holds a busy region's working set instead of thrashing (London City
        // decoded and rewrote ~190 textures a second with version 4).
        // 4 GB by default (LIBFOPSLOP_DECODED_TEXTURE_CACHE_MB overrides): at 1 GB a London City visit kept only ~4,500
        // of the 10-15k textures it demands, so a return visit fetched and decoded most of them again. The official
        // viewer reserves ~65% of its 6 GB CacheSize for textures (app_settings/settings.xml CacheSize,
        // DiskCachePercentOfTotal), stored as JPEG2000 that it decodes again on every load.
        private static readonly long? s_environmentBytes =
            long.TryParse(Environment.GetEnvironmentVariable("LIBFOPSLOP_DECODED_TEXTURE_CACHE_MB"), out var megabytes) && megabytes > 0
                ? megabytes * 1024 * 1024
                : null;

        private long _maximumBytes = s_environmentBytes ?? 4096L * 1024 * 1024;

        private long MaximumBytes => Volatile.Read(ref _maximumBytes);
        private const int HeaderSizeV1 = 8 + 4 + 4 + 4 + 4;
        private const int HeaderSizeV3 = 8 + 6 * 4;
        private const int HeaderSizeV4 = 8 + 7 * 4;
        private const int HeaderSizeV5 = 8 + 7 * 4;
        private const int MaximumDimension = 4096;
        private const int MaximumMipCount = 16;

        private static ReadOnlySpan<byte> MagicV1 => "LFTEX001"u8;
        private static ReadOnlySpan<byte> MagicV3 => "LFTEX003"u8;
        private static ReadOnlySpan<byte> MagicV4 => "LFTEX004"u8;
        private static ReadOnlySpan<byte> MagicV5 => "LFTEX005"u8;

        private readonly DiskCacheTrimSchedule _trimSchedule = new();
        private readonly string _directory;
        // Set once the cache directory exists; cleared when a write finds it gone.
        private volatile bool _directoryReady;

        public DecodedTextureDiskCache(string rootDirectory)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
            _directory = Path.Combine(rootDirectory, "decoded-textures-v1");
            _ = Task.Run(BuildIndex);
        }

        // World (non-bake) asset ids with at least one entry, so the texture service can route likely cache hits to
        // their own lane instead of queueing them behind network loads waiting for a decode slot. Built from the
        // directory listing in the background (empty until then) and updated on writes and trims; a stale id only
        // costs a cache-lane load that falls through to the network. Each value is a bitmask of the cached entries
        // (IndexBit: dimension 128-4096, whole or preview), so reads skip files that are not there: a warm London City
        // login otherwise opened ~67k missing files in 150 s probing dimensions.
        /// <summary>How stale an entry's file time may get before a read refreshes it (the trim order's precision).</summary>
        internal static readonly TimeSpan TouchInterval = TimeSpan.FromHours(12);

        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> _index = new();
        private volatile bool _indexReady;

        /// <summary>True when some decoded entry (any dimension, whole or preview) of this world texture is on disk.</summary>
        public bool MayContain(Guid assetId) => _index.ContainsKey(assetId);

        /// <summary>World asset ids in the index.</summary>
        public int IndexedAssets => _index.Count;

        private long _readSkipped;

        /// <summary>
        /// False only when the index is complete and has no entry for this world texture at this dimension and kind;
        /// true before the index is built and for dimensions it does not track.
        /// </summary>
        internal bool MightHave(Guid assetId, int dimension, bool preview)
        {
            var bit = IndexBit(dimension, preview);
            return _indexReady == false
                || bit == 0
                || (_index.TryGetValue(assetId, out var bits) && (bits & bit) != 0);
        }

        /// <summary>The index bit of a world entry: two per power-of-two dimension from 128 to 4096; 0 for others.</summary>
        internal static int IndexBit(int dimension, bool preview)
        {
            if (dimension < 128 || dimension > MaximumDimension || BitOperations.IsPow2(dimension) == false)
            {
                return 0;
            }

            return 1 << ((BitOperations.Log2((uint)dimension) - 7) * 2 + (preview ? 1 : 0));
        }

        private void IndexAdd(Guid assetId, int bit)
        {
            if (bit != 0)
            {
                _index.AddOrUpdate(assetId, bit, (_, bits) => bits | bit);
            }
        }

        private void IndexRemove(Guid assetId, int bit)
        {
            while (_index.TryGetValue(assetId, out var bits))
            {
                var remaining = bits & ~bit;
                if (remaining == 0
                    ? _index.TryRemove(new KeyValuePair<Guid, int>(assetId, bits))
                    : _index.TryUpdate(assetId, remaining, bits))
                {
                    return;
                }
            }
        }

        private void BuildIndex()
        {
            try
            {
                if (Directory.Exists(_directory) == false)
                {
                    return;
                }

                foreach (var path in Directory.EnumerateFiles(_directory, "*.rgba"))
                {
                    if (TryParseIndexName(Path.GetFileName(path.AsSpan()), out var assetId, out var bit))
                    {
                        IndexAdd(assetId, bit);
                    }
                }
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
            }
            finally
            {
                // Writes during the scan add their own bits, so the index is complete once the listing is done.
                _indexReady = true;
            }
        }

        private static FileStream OpenTimed(string path)
        {
            var start = LibFopSLop.Client.CacheFileOpenStats.Start();
            try
            {
                return new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read | FileShare.Delete,
                    // Small: the header and length prefixes are tiny reads/writes, the pixel blocks bypass the
                    // buffer, and a 64 KB buffer per file was 133 MB of churn in 21 s of streaming.
                    4096,
                    // A synchronous handle: these reads run on pool threads, and an overlapped read of a file the
                    // system has cached costs a completion-port round trip and a continuation for each block
                    // (five to ten a texture) where a plain read copies and returns.
                    FileOptions.SequentialScan);
            }
            finally
            {
                LibFopSLop.Client.CacheFileOpenStats.Opened(start, LibFopSLop.Client.CacheFileKind.DecodedTexture);
            }
        }

        /// <summary>The asset id of a world entry file name (<c>{id:N}-{dimension}[-preview].rgba</c>); bakes excluded.</summary>
        internal static bool TryParseIndexName(ReadOnlySpan<char> fileName, out Guid assetId) => TryParseIndexName(fileName, out assetId, out _);

        internal static bool TryParseIndexName(ReadOnlySpan<char> fileName, out Guid assetId, out int bit)
        {
            assetId = Guid.Empty;
            bit = 0;
            if (fileName.Length <= 33
                || fileName[32] != '-'
                || fileName.EndsWith(".rgba", StringComparison.Ordinal) == false
                || fileName.EndsWith("-bake.rgba", StringComparison.Ordinal) == true
                || Guid.TryParseExact(fileName[..32], "N", out assetId) == false)
            {
                return false;
            }

            var rest = fileName[33..^".rgba".Length];
            var preview = rest.EndsWith("-preview", StringComparison.Ordinal);
            if (preview)
            {
                rest = rest[..^"-preview".Length];
            }

            bit = int.TryParse(rest, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var dimension)
                ? IndexBit(dimension, preview)
                : 0;
            return true;
        }

        /// <param name="bake">
        /// True for a server-baked avatar texture. Bakes are fetched from the appearance service and kept in
        /// their own files, so a bake and a world texture with the same id never replace each other.
        /// </param>
        /// <param name="preview">
        /// True for a progressive-prefix decode. Previews are softer than a whole-asset decode of the same
        /// size, so they live in their own files and are never returned for a whole-asset read.
        /// </param>
        /// <param name="pixelsRequired">
        /// False when the caller only uploads the texture: a version-4 entry whose compressed chain this host can
        /// upload then returns no RGBA. The pixels stream through a pooled buffer for the alpha-mask verdict and
        /// the 1-bit pick mask, which is all the scene keeps of them (it drops the RGBA of such textures at
        /// apply), so a warm read no longer puts megabytes of RGBA on the large-object heap per texture.
        /// </param>
        public async Task<WorldTextureAsset?> TryReadAsync(
            Guid assetId,
            int maximumDimension,
            CancellationToken cancellationToken,
            bool bake = false,
            bool preview = false,
            bool pixelsRequired = true)
        {
            if (bake == false && MightHave(assetId, Math.Clamp(maximumDimension, 128, MaximumDimension), preview) == false)
            {
                Interlocked.Increment(ref _readSkipped);
                return null;
            }

            var path = PathFor(assetId, maximumDimension, bake, preview);
            try
            {
                WorldTextureAsset? texture;
                var legacyCompressed = false;
                DateTime lastWriteUtc;
                using (var stream = OpenTimed(path))
                {
                    if (stream.Length < HeaderSizeV1)
                    {
                        return null;
                    }

                    var magic = new byte[8];
                    stream.ReadExactly(magic);
                    if (magic.AsSpan().SequenceEqual(MagicV5))
                    {
                        // Slim entries have no pixels: a caller that needs them decodes the asset instead.
                        if (pixelsRequired == true)
                        {
                            Interlocked.Increment(ref _readSlimRejected);
                        }

                        texture = pixelsRequired == true
                            ? null
                            : ReadSlim(stream, assetId, maximumDimension, cancellationToken);
                    }
                    else if (magic.AsSpan().SequenceEqual(MagicV4))
                    {
                        texture = ReadLayered(stream, assetId, maximumDimension, legacyV3: false, cancellationToken, pixelsRequired);
                    }
                    else if (magic.AsSpan().SequenceEqual(MagicV3))
                    {
                        texture = ReadLayered(stream, assetId, maximumDimension, legacyV3: true, cancellationToken);
                        legacyCompressed = texture?.Compressed is not null;
                    }
                    else if (magic.AsSpan().SequenceEqual(MagicV1))
                    {
                        texture = ReadV1(stream, assetId, maximumDimension, cancellationToken);
                    }
                    else
                    {
                        texture = null;
                    }

                    // From the handle that is open anyway, after the reads (handing the handle out makes the
                    // stream re-check its position).
                    lastWriteUtc = texture is null ? default : File.GetLastWriteTimeUtc(stream.SafeFileHandle);
                }

                if (texture is null)
                {
                    Interlocked.Increment(ref _readRejected);
                    return null;
                }

                if (legacyCompressed == true)
                {
                    // One-time migration: rewrite the version-3 entry without its redundant RGBA mips. The
                    // returned texture keeps the mips it was read with, so this read behaves exactly as before.
                    await WriteAsync(texture, maximumDimension, CancellationToken.None, bake, preview).ConfigureAwait(false);
                    return texture;
                }

                // Keep the trim order roughly least-recently-used. The time is rewritten only when it is older
                // than TouchInterval: rewriting it on every read was a second open, a metadata write and a close
                // per texture, the largest single cost of a warm read. Failures only cost recency accuracy.
                var now = DateTime.UtcNow;
                if (now - lastWriteUtc >= TouchInterval)
                {
                    try
                    {
                        File.SetLastWriteTimeUtc(path, now);
                    }
                    catch (Exception exception) when (IsStorageFailure(exception))
                    {
                    }
                }

                Interlocked.Increment(ref _readHits);
                return texture;
            }
            catch (FileNotFoundException)
            {
                Interlocked.Increment(ref _readNotFound);
                return null;
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
                Interlocked.Increment(ref _readFailed);
                return null;
            }
        }

        private long _readHits;
        private long _readNotFound;
        private long _readSlimRejected;
        private long _readFailed;
        private long _readRejected;

        /// <summary>Read outcomes: hits, missing files, slim entries refused to pixel readers, other failures.</summary>
        public object DescribeReads() => new
        {
            hits = Interlocked.Read(ref _readHits),
            notFound = Interlocked.Read(ref _readNotFound),
            slimRejected = Interlocked.Read(ref _readSlimRejected),
            failed = Interlocked.Read(ref _readFailed),
            rejected = Interlocked.Read(ref _readRejected),
            skipped = Interlocked.Read(ref _readSkipped),
            indexReady = _indexReady,
            indexed = _index.Count,
        };

        /// <summary>Diagnostics: the entry file names on disk for one asset.</summary>
        public string[] ListEntries(Guid assetId)
        {
            try
            {
                return Directory.Exists(_directory)
                    ? Directory.EnumerateFiles(_directory, $"{assetId:N}-*").Select(Path.GetFileName).ToArray()!
                    : [];
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
                return [];
            }
        }

        private static WorldTextureAsset? ReadV1(
            FileStream stream,
            Guid assetId,
            int maximumDimension,
            CancellationToken cancellationToken)
        {
            var header = new byte[HeaderSizeV1 - 8];
            stream.ReadExactly(header);
            var width = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0));
            var height = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            var hasAlpha = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8)) != 0;
            var payloadLength = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12));
            if (width <= 0
                || height <= 0
                || width > maximumDimension
                || height > maximumDimension
                || width > MaximumDimension
                || height > MaximumDimension
                || payloadLength <= 0
                || (long)width * height * 4 != payloadLength
                || stream.Length != HeaderSizeV1 + payloadLength)
            {
                return null;
            }

            var rgba = new byte[payloadLength];
            stream.ReadExactly(rgba);
            return new WorldTextureAsset(assetId, width, height, rgba, hasAlpha);
        }

        /// <summary>
        /// Reads a version-3 or version-4 entry. Version 3 has no compressed level count: its compressed chain
        /// always ran one level past the RGBA mip chain. Version 4 records the count, because a compressed
        /// entry stores no RGBA mips at all.
        /// </summary>
        private static WorldTextureAsset? ReadLayered(
            FileStream stream,
            Guid assetId,
            int maximumDimension,
            bool legacyV3,
            CancellationToken cancellationToken,
            bool pixelsRequired = true)
        {
            var header = new byte[(legacyV3 == true ? HeaderSizeV3 : HeaderSizeV4) - 8];
            stream.ReadExactly(header);
            var width = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0));
            var height = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            var hasAlpha = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8)) != 0;
            var rgbaLength = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12));
            var mipCount = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(16));
            var compression = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(20));
            var compressedLevelCount = legacyV3 == true
                ? (compression == (int)WorldTextureCompression.None ? 0 : mipCount + 1)
                :BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(24));
            if (width <= 0
                || height <= 0
                || width > maximumDimension
                || height > maximumDimension
                || width > MaximumDimension
                || height > MaximumDimension
                || rgbaLength <= 0
                || (long)width * height * 4 != rgbaLength
                || mipCount < 0
                || mipCount > MaximumMipCount
                || compression is < (int)WorldTextureCompression.None or > (int)WorldTextureCompression.Etc2RgbaEac
                || (compression == (int)WorldTextureCompression.None
                    ? compressedLevelCount != 0
                    : compressedLevelCount is < 1 or > MaximumMipCount + 1))
            {
                return null;
            }

            if (pixelsRequired == false
                && legacyV3 == false
                && mipCount == 0
                && compression != (int)WorldTextureCompression.None
                && WorldTextureCompressionSupport.CanUpload((WorldTextureCompression)compression) == true)
            {
                return ReadUploadOnly(stream, assetId, width, height, hasAlpha, rgbaLength, compression, compressedLevelCount, cancellationToken);
            }

            var rgba = new byte[rgbaLength];
            stream.ReadExactly(rgba);

            List<byte[]>? mipLevels = null;
            if (mipCount > 0)
            {
                mipLevels = new List<byte[]>(mipCount);
                for (var index = 0; index < mipCount; index++)
                {
                    var level = ReadBlock(stream, rgbaLength, cancellationToken);
                    if (level is null)
                    {
                        return null;
                    }

                    mipLevels.Add(level);
                }
            }

            WorldCompressedTexture? compressed = null;
            if (compression != (int)WorldTextureCompression.None)
            {
                var levels = new List<byte[]>(compressedLevelCount);
                for (var index = 0; index < compressedLevelCount; index++)
                {
                    var level = ReadBlock(stream, rgbaLength, cancellationToken);
                    if (level is null)
                    {
                        return null;
                    }

                    levels.Add(level);
                }

                compressed = new WorldCompressedTexture(
                    (WorldTextureCompression)compression,
                    width,
                    height,
                    levels);
            }

            if (stream.Position != stream.Length)
            {
                return null;
            }

            return new WorldTextureAsset(assetId, width, height, rgba, hasAlpha)
            {
                MipLevels = mipLevels,
                Compressed = compressed,
            };
        }

        /// <summary>
        /// Reads a compressed version-4 entry for an upload-only caller: the RGBA passes through a pooled buffer
        /// for the alpha-mask verdict and the pick mask and is not kept (see <see cref="TryReadAsync"/>).
        /// </summary>
        private static WorldTextureAsset? ReadUploadOnly(
            FileStream stream,
            Guid assetId,
            int width,
            int height,
            bool hasAlpha,
            int rgbaLength,
            int compression,
            int compressedLevelCount,
            CancellationToken cancellationToken)
        {
            var isAlphaMask = false;
            byte[]? pickAlphaMask = null;
            if (hasAlpha == true)
            {
                var pixels = System.Buffers.ArrayPool<byte>.Shared.Rent(rgbaLength);
                try
                {
                    stream.ReadExactly(pixels.AsSpan(0, rgbaLength));
                    isAlphaMask = WorldPixelAlpha.IsAlphaMask(pixels.AsSpan(0, rgbaLength), width, height);
                    pickAlphaMask = WorldTextureAsset.BuildPickAlphaMask(width, height, pixels);
                }
                finally
                {
                    System.Buffers.ArrayPool<byte>.Shared.Return(pixels);
                }
            }
            else
            {
                // Opaque: nothing is derived from the pixels.
                stream.Seek(rgbaLength, SeekOrigin.Current);
            }

            var levels = new List<byte[]>(compressedLevelCount);
            for (var index = 0; index < compressedLevelCount; index++)
            {
                var level = ReadBlock(stream, rgbaLength, cancellationToken);
                if (level is null)
                {
                    return null;
                }

                levels.Add(level);
            }

            if (stream.Position != stream.Length)
            {
                return null;
            }

            return new WorldTextureAsset(assetId, width, height, [], hasAlpha)
            {
                IsAlphaMask = isAlphaMask,
                PickAlphaMask = pickAlphaMask,
                Compressed = new WorldCompressedTexture((WorldTextureCompression)compression, width, height, levels),
            };
        }

        /// <summary>
        /// Reads a version-5 entry: header (width, height, has-alpha, alpha-mask verdict, compression, level count,
        /// pick-mask length), the packed pick mask, then the length-prefixed compressed levels. Null when the
        /// entry is malformed or this context cannot upload its format.
        /// </summary>
        private static WorldTextureAsset? ReadSlim(
            FileStream stream,
            Guid assetId,
            int maximumDimension,
            CancellationToken cancellationToken)
        {
            var header = new byte[HeaderSizeV5 - 8];
            stream.ReadExactly(header);
            var width = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0));
            var height = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            var hasAlpha = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8)) != 0;
            var isAlphaMask = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12)) != 0;
            var compression = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(16));
            var levelCount = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(20));
            var maskLength = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(24));
            if (width <= 0
                || height <= 0
                || width > maximumDimension
                || height > maximumDimension
                || width > MaximumDimension
                || height > MaximumDimension
                || compression is <= (int)WorldTextureCompression.None or > (int)WorldTextureCompression.Etc2RgbaEac
                || WorldTextureCompressionSupport.CanUploadOrUnconfirmed((WorldTextureCompression)compression) == false
                || levelCount is < 1 or > MaximumMipCount + 1
                || (maskLength != 0 && (hasAlpha == false || maskLength != (width * height + 7) >> 3)))
            {
                return null;
            }

            byte[]? pickAlphaMask = null;
            if (maskLength > 0)
            {
                pickAlphaMask = new byte[maskLength];
                stream.ReadExactly(pickAlphaMask);
            }

            var levels = new List<byte[]>(levelCount);
            for (var index = 0; index < levelCount; index++)
            {
                var level = ReadBlock(stream, width * height * 4, cancellationToken);
                if (level is null)
                {
                    return null;
                }

                levels.Add(level);
            }

            if (stream.Position != stream.Length)
            {
                return null;
            }

            return new WorldTextureAsset(assetId, width, height, [], hasAlpha)
            {
                IsAlphaMask = isAlphaMask,
                PickAlphaMask = pickAlphaMask,
                Compressed = new WorldCompressedTexture((WorldTextureCompression)compression, width, height, levels),
            };
        }

        private static byte[]? ReadBlock(FileStream stream, int maximumLength, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Span<byte> lengthHeader = stackalloc byte[4];
            stream.ReadExactly(lengthHeader);
            var length = BinaryPrimitives.ReadInt32LittleEndian(lengthHeader);
            if (length <= 0
                || length > maximumLength
                || stream.Length - stream.Position < length)
            {
                return null;
            }

            var block = new byte[length];
            stream.ReadExactly(block);
            return block;
        }

        /// <param name="keepPixels">
        /// False for upload-only loads: when this context can upload the compressed chain, the entry is written in
        /// the slim version-5 layout without RGBA (pixel readers then treat it as a miss and decode the asset).
        /// </param>
        public async Task WriteAsync(
            WorldTextureAsset texture,
            int maximumDimension,
            CancellationToken cancellationToken,
            bool bake = false,
            bool preview = false,
            bool keepPixels = true)
        {
            if (texture.Width <= 0
                || texture.Height <= 0
                || texture.Width > maximumDimension
                || texture.Height > maximumDimension
                || texture.Rgba.Length != checked(texture.Width * texture.Height * 4))
            {
                return;
            }

            // A compressed payload makes the RGBA mips redundant: BC uploads never read them, and a context
            // without BC rebuilds them from the base level after the read.
            // The chain is read once: the scene drops it in place after the upload or an idle eviction, and a
            // second read here would then write empty levels under a header that promises full ones.
            var compressed = ValidCompressed(texture, out var compressedLevels);
            var slim = keepPixels == false
                && compressed is not null
                && WorldTextureCompressionSupport.CanUpload(compressed.Format);
            var mips = compressed is null ? ValidMipLevels(texture) : null;
            var pickAlphaMask = slim == true && texture.HasAlpha ? texture.PickAlphaMaskOrBuild() : null;
            var path = PathFor(texture.Id, maximumDimension, bake, preview);
            // Written to a unique temporary file and renamed over the entry. Writing in place with the magic as
            // a commit marker was tried and measured worse: opening an existing entry with CREATE_ALWAYS cost
            // more than the CreateNew + rename it saved (London City, 2026-12-17). The directory is created
            // once, and a successful rename skips the temporary-file cleanup check.
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var moved = false;
            long writtenBytes = 0;
            try
            {
                if (_directoryReady == false)
                {
                    Directory.CreateDirectory(_directory);
                    _directoryReady = true;
                }

                var header = new byte[slim == true ? HeaderSizeV5 : HeaderSizeV4];
                if (slim == true)
                {
                    MagicV5.CopyTo(header);
                    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), texture.Width);
                    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), texture.Height);
                    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), texture.HasAlpha ? 1 : 0);
                    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), texture.IsAlphaMask ? 1 : 0);
                    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), (int)compressed!.Format);
                    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), compressedLevels!.Count);
                    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(32), pickAlphaMask?.Length ?? 0);
                }
                else
                {
                    MagicV4.CopyTo(header);
                    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), texture.Width);
                    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), texture.Height);
                    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), texture.HasAlpha ? 1 : 0);
                    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), texture.Rgba.Length);
                    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), mips?.Count ?? 0);
                    BinaryPrimitives.WriteInt32LittleEndian(
                        header.AsSpan(28),
                        compressed is null ? (int)WorldTextureCompression.None : (int)compressed.Format);
                    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(32), compressedLevels?.Count ?? 0);
                }
                using (var stream = new FileStream(
                    temporary,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    // Small: the header and length prefixes are tiny reads/writes, the pixel blocks bypass the
                    // buffer, and a 64 KB buffer per file was 133 MB of churn in 21 s of streaming.
                    4096,
                    FileOptions.Asynchronous))
                {
                    LibFopSLop.Client.DiskRoom.ThrowIfPretendedFull();
                    await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
                    if (slim == true)
                    {
                        if (pickAlphaMask is not null)
                        {
                            await stream.WriteAsync(pickAlphaMask, cancellationToken).ConfigureAwait(false);
                        }
                    }
                    else
                    {
                        await stream.WriteAsync(texture.Rgba, cancellationToken).ConfigureAwait(false);
                    }
                    if (mips is not null)
                    {
                        foreach (var level in mips)
                        {
                            await WriteBlockAsync(stream, level, cancellationToken).ConfigureAwait(false);
                        }
                    }

                    if (compressedLevels is not null)
                    {
                        foreach (var level in compressedLevels)
                        {
                            await WriteBlockAsync(stream, level, cancellationToken).ConfigureAwait(false);
                        }
                    }

                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                    writtenBytes = stream.Position;
                }

                File.Move(temporary, path, overwrite: true);
                moved = true;
                if (bake == false)
                {
                    IndexAdd(texture.Id, IndexBit(Math.Clamp(maximumDimension, 128, MaximumDimension), preview));
                }
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
                if (exception is DirectoryNotFoundException)
                {
                    _directoryReady = false;
                }
            }
            finally
            {
                if (moved == false)
                {
                    try
                    {
                        File.Delete(temporary);
                    }
                    catch (Exception exception) when (IsStorageFailure(exception))
                    {
                    }
                }
            }

            TrimIfDue(writtenBytes);
        }

        private static List<byte[]>? ValidMipLevels(WorldTextureAsset texture)
        {
            if (texture.MipLevels is not { Count: > 0 and <= MaximumMipCount } mips)
            {
                return null;
            }

            foreach (var level in mips)
            {
                if (level.Length <= 0 || level.Length > texture.Rgba.Length)
                {
                    return null;
                }
            }

            return [.. mips];
        }

        private static WorldCompressedTexture? ValidCompressed(WorldTextureAsset texture, out IReadOnlyList<byte[]>? levels)
        {
            levels = null;
            if (texture.Compressed is not { } compressed
                || compressed.Width != texture.Width
                || compressed.Height != texture.Height
                || compressed.Format is not (WorldTextureCompression.Bc1
                    or WorldTextureCompression.Bc3
                    or WorldTextureCompression.Etc2Rgb
                    or WorldTextureCompression.Etc2RgbaEac)
                || compressed.Levels is not { Count: >= 1 and <= MaximumMipCount + 1 } chain)
            {
                return null;
            }

            foreach (var level in chain)
            {
                if (level.Length <= 0 || level.Length > texture.Rgba.Length)
                {
                    return null;
                }
            }

            levels = chain;
            return compressed;
        }

        private static async Task WriteBlockAsync(Stream stream, byte[] block, CancellationToken cancellationToken)
        {
            var length = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, block.Length);
            await stream.WriteAsync(length, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(block, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Directory listings made to check the cache's size (<see cref="DiskCacheTrimSchedule"/>).</summary>
        public long TrimScans => _trimSchedule.Scans;

        /// <summary>A new limit; a smaller one deletes the oldest files right away, in the background.</summary>
        public void SetLimit(long bytes)
        {
            if (s_environmentBytes is not null || Interlocked.Exchange(ref _maximumBytes, bytes) <= bytes)
            {
                return;
            }

            _ = Task.Run(Trim);
        }

        public long Measure() => DiskCacheFolder.Measure(_directory, "*.rgba");

        /// <summary>Deletes what is kept of one texture, so that it comes from the grid again.</summary>
        public void Remove(Guid assetId)
        {
            _index.TryRemove(assetId, out _);
            foreach (var name in ListEntries(assetId))
            {
                try
                {
                    File.Delete(Path.Combine(_directory, name));
                }
                catch (Exception exception) when (IsStorageFailure(exception))
                {
                }
            }
        }

        public long Clear()
        {
            // First, so that nothing is looked for that is about to go; what is written meanwhile adds itself again
            _index.Clear();
            return DiskCacheFolder.Clear(_directory, "*.rgba");
        }

        private void TrimIfDue(long writtenBytes)
        {
            if (_trimSchedule.ShouldScan(writtenBytes, DateTime.UtcNow))
            {
                Trim();
            }
        }

        private void Trim()
        {
            long bytes = 0;
            var limit = MaximumBytes;
            try
            {
                if (Directory.Exists(_directory) == false)
                {
                    return;
                }

                DiskCacheTrimSchedule.DeleteAbandonedTemporaryFiles(_directory, DateTime.UtcNow);
                var files = new DirectoryInfo(_directory).EnumerateFiles("*.rgba").ToArray();
                foreach (var file in files)
                {
                    bytes += file.Length;
                }

                limit = DiskRoom.LimitFor(limit, bytes, _directory);
                if (bytes <= limit)
                {
                    return;
                }

                if (limit < MaximumBytes)
                {
                    DiagnosticsHub.Record("disk-cache", "The disk is nearly full: fewer textures are kept.", new { bytes, limit });
                }

                var target = DiskCacheTrimSchedule.TrimTarget(limit);
                foreach (var file in files.OrderBy(candidate => candidate.LastWriteTimeUtc))
                {
                    bytes -= file.Length;
                    try
                    {
                        file.Delete();
                        if (TryParseIndexName(file.Name, out var trimmedId, out var trimmedBit))
                        {
                            IndexRemove(trimmedId, trimmedBit);
                        }
                    }
                    catch (Exception exception) when (IsStorageFailure(exception))
                    {
                    }

                    if (bytes <= target)
                    {
                        break;
                    }
                }
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
            }
            finally
            {
                _trimSchedule.Scanned(bytes, limit);
            }
        }

        private string PathFor(Guid assetId, int maximumDimension, bool bake, bool preview = false)
        {
            var dimension = Math.Clamp(maximumDimension, 128, MaximumDimension);
            var suffix = bake ? "-bake" : preview ? "-preview" : string.Empty;
            return Path.Combine(_directory, $"{assetId:N}-{dimension}{suffix}.rgba");
        }

        private static bool IsStorageFailure(Exception exception)
        {
            return exception is IOException
                or UnauthorizedAccessException
                or InvalidDataException
                or System.Security.SecurityException
                or NotSupportedException;
        }
    }
}
