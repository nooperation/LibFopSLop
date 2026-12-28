using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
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
    /// Layout: magic, width, height, alpha flag, RGBA length, RGBA mip count, compression format,
    /// compressed level count, then the RGBA block, the RGBA mip blocks and the compressed level blocks.
    /// <para>
    /// An entry is a record of a <see cref="PackStore"/>. Up to 2026-12 it was a file of its own (<c>*.rgba</c>) with the same
    /// contents; those of versions 4 and 5 are taken over as they are read, older ones are deleted.
    /// </para>
    /// </summary>
    public sealed class DecodedTextureDiskCache : IDisposable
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

        private const int HeaderSizeV4 = 8 + 7 * 4;
        private const int HeaderSizeV5 = 8 + 7 * 4;
        private const int MaximumDimension = 4096;
        private const int MaximumMipCount = 16;

        private static ReadOnlySpan<byte> MagicV4 => "LFTEX004"u8;
        private static ReadOnlySpan<byte> MagicV5 => "LFTEX005"u8;

        /// <summary>Added to four times the dimension, an entry's kind in the store.</summary>
        private const int BakeKind = 1;
        private const int PreviewKind = 2;

        /// <summary>The kinds a world texture may be stored as, for <see cref="MayContain"/>.</summary>
        private static readonly int[] s_worldKinds = [.. new[] { 128, 256, 512, 1024, 2048, 4096 }.SelectMany(static size => new[] { KindOf(size, false, false), KindOf(size, false, true) })];

        private readonly PackStore _store;
        private readonly OldCacheFiles _oldFiles;

        public DecodedTextureDiskCache(string rootDirectory)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
            var directory = Path.Combine(rootDirectory, "decoded-textures-v1");
            _store = new PackStore(directory, s_environmentBytes ?? 4096L * 1024 * 1024);
            _oldFiles = new OldCacheFiles(_store, directory, "*.rgba", CacheFileKind.DecodedTexture, TryParseOldName, MoveOldFile);
            _ = Task.Run(() =>
            {
                _ = _store.Count;
                _oldFiles.List();
            });
        }

        public void Dispose() => _store.Dispose();

        /// <summary>
        /// True when some decoded entry (any dimension, whole or preview) of this world texture is on disk, so the texture
        /// service can route likely cache hits to their own lane instead of queueing them behind network loads. Never waits:
        /// false until the store has been opened in the background.
        /// </summary>
        public bool MayContain(Guid assetId)
        {
            return IsReady
                && (_store.ContainsAny(assetId, s_worldKinds)
                    || (_oldFiles.Bytes > 0 && Array.Exists(s_worldKinds, kind => _oldFiles.Contains(new PackKey(assetId, kind)))));
        }

        /// <summary>Entries on disk, skins and previews included.</summary>
        public int IndexedAssets => IsReady ? _store.Count + _oldFiles.Keys.Count : 0;

        private bool IsReady => _store.IsLoaded && _oldFiles.IsListed;

        private bool Contains(PackKey key) => _store.Contains(key) || _oldFiles.Contains(key);

        private static PackKey KeyFor(Guid assetId, int maximumDimension, bool bake, bool preview) =>
            new(assetId, KindOf(Math.Clamp(maximumDimension, 128, MaximumDimension), bake, preview));

        private static int KindOf(int dimension, bool bake, bool preview) => (dimension * 4) + (bake ? BakeKind : preview ? PreviewKind : 0);

        /// <summary>
        /// The key of a file of the older layout, <c>{id:N}-{dimension}[-bake|-start].rgba</c>; one with an empty id for a
        /// <c>-preview</c> of before 2026-12-27, to be deleted: the decoder dropped the blocks a file broke off in, so most of
        /// them have wrong colours.
        /// </summary>
        internal static bool TryParseOldName(string name, out PackKey key)
        {
            key = default;
            var parts = Path.GetFileNameWithoutExtension(name).Split('-');
            if (name.EndsWith(".rgba", StringComparison.Ordinal) == false
                || parts.Length is < 2 or > 3
                || Guid.TryParseExact(parts[0], "N", out var assetId) == false
                || int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var dimension) == false)
            {
                return false;
            }

            switch (parts.Length == 2 ? string.Empty : parts[2])
            {
                case "":
                    key = KeyFor(assetId, dimension, bake: false, preview: false);
                    return true;
                case "bake":
                    key = KeyFor(assetId, dimension, bake: true, preview: false);
                    return true;
                case "start":
                    key = KeyFor(assetId, dimension, bake: false, preview: true);
                    return true;
                case "preview":
                    return true;
                default:
                    return false;
            }
        }

        private bool MoveOldFile(PackKey key, byte[] contents) =>
            (contents.AsSpan().StartsWith(MagicV4) == false && contents.AsSpan().StartsWith(MagicV5) == false) || _store.TryWrite(key, contents);

        /// <param name="bake">
        /// True for a server-baked avatar texture. Bakes are fetched from the appearance service and kept in
        /// their own entries, so a bake and a world texture with the same id never replace each other.
        /// </param>
        /// <param name="preview">
        /// True for a progressive-prefix decode. Previews are softer than a whole-asset decode of the same
        /// size, so they have their own entries and are never returned for a whole-asset read.
        /// </param>
        /// <param name="pixelsRequired">
        /// False when the caller only uploads the texture: a version-4 entry whose compressed chain this host can
        /// upload then returns no RGBA. The pixels stream through a pooled buffer for the alpha-mask verdict and
        /// the 1-bit pick mask, which is all the scene keeps of them (it drops the RGBA of such textures at
        /// apply), so a warm read no longer puts megabytes of RGBA on the large-object heap per texture.
        /// </param>
        public WorldTextureAsset? TryRead(Guid assetId, int maximumDimension, bool bake = false, bool preview = false, bool pixelsRequired = true)
        {
            if (_readTooEarly.IsEmpty == false && WorldTextureCompressionSupport.HostCapabilitiesKnown)
            {
                SlimEarlyReads();
            }

            var key = KeyFor(assetId, maximumDimension, bake, preview);
            _oldFiles.TakeOver(key);
            var started = Stopwatch.GetTimestamp();
            if (_store.TryRent(key, out var buffer, out var record) == false)
            {
                Interlocked.Increment(ref _readNotFound);
                return null;
            }

            Interlocked.Add(ref _readBytes, record.Count);

            WorldTextureAsset? texture = null;
            var hasUnusedPixels = false;
            try
            {
                var rest = new EntryReader(record);
                if (rest.TryTake(8, out var magic) == false)
                {
                    // Not one of ours
                }
                else if (magic.SequenceEqual(MagicV5))
                {
                    // Slim entries have no pixels: a caller that needs them decodes the asset instead.
                    if (pixelsRequired)
                    {
                        Interlocked.Increment(ref _readSlimRejected);
                    }
                    else
                    {
                        texture = ReadSlim(ref rest, assetId, maximumDimension);
                    }
                }
                else if (magic.SequenceEqual(MagicV4))
                {
                    texture = ReadLayered(ref rest, assetId, maximumDimension, pixelsRequired);
                    hasUnusedPixels = texture is { Rgba.Length: 0 };
                }

                Interlocked.Increment(ref texture is null ? ref _readRejected : ref _readHits);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
                Interlocked.Add(ref _readTicks, Stopwatch.GetTimestamp() - started);
            }

            if (hasUnusedPixels)
            {
                // Four fifths of the entry were pixels nobody asked for: the next read finds it without them
                WriteWithoutPixels(key, texture!);
            }
            else if (pixelsRequired == false
                && texture is { Rgba.Length: > 0, Compressed: not null }
                && WorldTextureCompressionSupport.HostCapabilitiesKnown == false)
            {
                _readTooEarly.Enqueue((assetId, maximumDimension, bake, preview));
            }

            return texture;
        }

        // Entries read during sign-in, before the graphics card said which formats it takes: they had to keep their pixels
        private readonly ConcurrentQueue<(Guid Id, int Dimension, bool Bake, bool Preview)> _readTooEarly = new();
        private int _slimmingEarlyReads;

        /// <summary>Reads those once more in the background, which drops the pixels from the entries where it can.</summary>
        private void SlimEarlyReads()
        {
            if (Interlocked.Exchange(ref _slimmingEarlyReads, 1) != 0)
            {
                return;
            }

            _ = Task.Run(() =>
            {
                try
                {
                    while (_readTooEarly.TryDequeue(out var early))
                    {
                        TryRead(early.Id, early.Dimension, early.Bake, early.Preview, pixelsRequired: false);
                    }
                }
                finally
                {
                    Volatile.Write(ref _slimmingEarlyReads, 0);
                }
            });
        }

        /// <summary>Takes an entry apart. Every length comes from the disk, so each is checked against what is left.</summary>
        private ref struct EntryReader(ReadOnlySpan<byte> bytes)
        {
            private ReadOnlySpan<byte> _rest = bytes;

            public readonly bool IsAtEnd => _rest.IsEmpty;

            public bool TryTake(int length, out ReadOnlySpan<byte> taken)
            {
                if (length < 0 || length > _rest.Length)
                {
                    taken = default;
                    return false;
                }

                taken = _rest[..length];
                _rest = _rest[length..];
                return true;
            }

            /// <summary>Blocks with their length before each; null when one is missing or longer than it may be.</summary>
            public List<byte[]>? TakeBlocks(int count, int maximumLength)
            {
                var blocks = new List<byte[]>(count);
                for (var index = 0; index < count; index++)
                {
                    if (TryTake(4, out var prefix) == false
                        || BinaryPrimitives.ReadInt32LittleEndian(prefix) is var length && (length <= 0 || length > maximumLength)
                        || TryTake(length, out var block) == false)
                    {
                        return null;
                    }

                    blocks.Add(block.ToArray());
                }

                return blocks;
            }
        }

        /// <summary>
        /// The texture at <paramref name="maximumDimension"/> out of an entry stored larger, smallest first: a compressed chain
        /// holds every smaller size too, so the finest levels are left out. Without it a texture or avatar skin wanted smaller
        /// than last time was downloaded and decoded once more. Only for uploads; null when nothing larger is stored.
        /// </summary>
        public WorldTextureAsset? TryReadLarger(Guid assetId, int maximumDimension, bool bake = false)
        {
            var started = Stopwatch.GetTimestamp();
            for (var larger = maximumDimension * 2; larger <= MaximumLargerDimension; larger *= 2)
            {
                if (Contains(KeyFor(assetId, larger, bake, preview: false))
                    && TryRead(assetId, larger, bake, preview: false, pixelsRequired: false) is { } whole
                    && whole.WithoutFinestLevels(maximumDimension) is { } reduced)
                {
                    if (reduced.Width < whole.Width || reduced.Height < whole.Height)
                    {
                        // An entry of its own: the next visit does not read a megabyte for eleven kilobytes
                        WriteWithoutPixels(KeyFor(assetId, maximumDimension, bake, preview: false), reduced);
                    }

                    Interlocked.Increment(ref _readLarger);
                    Interlocked.Add(ref _readLargerTicks, Stopwatch.GetTimestamp() - started);
                    return reduced;
                }
            }

            return null;
        }

        /// <summary>Larger entries than this are not stored for uploads.</summary>
        private const int MaximumLargerDimension = 2048;

        private long _readLarger;
        private long _readLargerTicks;
        private long _slimmed;
        private long _readBytes;
        private long _readTicks;
        private long _readHits;
        private long _readNotFound;
        private long _readSlimRejected;
        private long _readRejected;

        /// <summary>Read outcomes: hits, missing entries, slim entries refused to pixel readers, unreadable ones; and the store.</summary>
        public object DescribeReads() => new
        {
            hits = Interlocked.Read(ref _readHits),
            fromLarger = Interlocked.Read(ref _readLarger),
            fromLargerMilliseconds = Math.Round(Stopwatch.GetElapsedTime(0, Interlocked.Read(ref _readLargerTicks)).TotalMilliseconds, 1),
            readMilliseconds = Math.Round(Stopwatch.GetElapsedTime(0, Interlocked.Read(ref _readTicks)).TotalMilliseconds, 1),
            readBytes = Interlocked.Read(ref _readBytes),
            slimmed = Interlocked.Read(ref _slimmed),
            notFound = Interlocked.Read(ref _readNotFound),
            slimRejected = Interlocked.Read(ref _readSlimRejected),
            rejected = Interlocked.Read(ref _readRejected),
            indexReady = IsReady,
            indexed = IndexedAssets,
            oldFiles = _oldFiles.IsListed ? _oldFiles.Keys.Count : 0,
            bytes = _store.IsLoaded ? _store.Bytes : 0,
            limit = _store.Limit,
            refreshed = _store.Refreshed,
            droppedSegments = _store.DroppedSegments,
            lastFailure = _store.LastFailure,
        };

        /// <summary>Diagnostics: the kinds stored of one asset, such as "512", "512 bake" and "256 start".</summary>
        public string[] ListEntries(Guid assetId)
        {
            return
            [
                .. _store.Keys().Concat(_oldFiles.Keys)
                    .Where(key => key.Id == assetId)
                    .Select(static key => (key.Kind >> 2) + ((key.Kind & 3) switch { BakeKind => " bake", PreviewKind => " start", _ => string.Empty })),
            ];
        }

        private static WorldTextureAsset? ReadLayered(ref EntryReader rest, Guid assetId, int maximumDimension, bool pixelsRequired)
        {
            if (rest.TryTake(HeaderSizeV4 - 8, out var header) == false)
            {
                return null;
            }

            var width = BinaryPrimitives.ReadInt32LittleEndian(header);
            var height = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
            var hasAlpha = BinaryPrimitives.ReadInt32LittleEndian(header[8..]) != 0;
            var rgbaLength = BinaryPrimitives.ReadInt32LittleEndian(header[12..]);
            var mipCount = BinaryPrimitives.ReadInt32LittleEndian(header[16..]);
            var compression = BinaryPrimitives.ReadInt32LittleEndian(header[20..]);
            var compressedLevelCount = BinaryPrimitives.ReadInt32LittleEndian(header[24..]);
            if (width <= 0
                || height <= 0
                || width > maximumDimension
                || height > maximumDimension
                || width > MaximumDimension
                || height > MaximumDimension
                || (long)width * height * 4 != rgbaLength
                || mipCount < 0
                || mipCount > MaximumMipCount
                || compression is < (int)WorldTextureCompression.None or > (int)WorldTextureCompression.Etc2RgbaEac
                || (compression == (int)WorldTextureCompression.None
                    ? compressedLevelCount != 0
                    : compressedLevelCount is < 1 or > MaximumMipCount + 1)
                || rest.TryTake(rgbaLength, out var rgba) == false)
            {
                return null;
            }

            // The scene keeps no pixels of a texture whose compressed chain it can upload: only the verdict and the pick mask
            var isUploadOnly = pixelsRequired == false
                && mipCount == 0
                && compression != (int)WorldTextureCompression.None
                && WorldTextureCompressionSupport.CanUpload((WorldTextureCompression)compression);
            var mipLevels = rest.TakeBlocks(mipCount, rgbaLength);
            var levels = rest.TakeBlocks(compressedLevelCount, rgbaLength);
            if (mipLevels is null || levels is null || rest.IsAtEnd == false)
            {
                return null;
            }

            var compressed = levels.Count == 0 ? null : new WorldCompressedTexture((WorldTextureCompression)compression, width, height, levels);
            return isUploadOnly
                ? new WorldTextureAsset(assetId, width, height, [], hasAlpha)
                {
                    IsAlphaMask = hasAlpha && WorldPixelAlpha.IsAlphaMask(rgba, width, height),
                    PickAlphaMask = hasAlpha ? WorldTextureAsset.BuildPickAlphaMask(width, height, rgba) : null,
                    Compressed = compressed,
                }
                : new WorldTextureAsset(assetId, width, height, rgba.ToArray(), hasAlpha)
                {
                    MipLevels = mipLevels.Count == 0 ? null : mipLevels,
                    Compressed = compressed,
                };
        }

        /// <summary>
        /// Reads a version-5 entry: header (width, height, has-alpha, alpha-mask verdict, compression, level count,
        /// pick-mask length), the packed pick mask, then the length-prefixed compressed levels. Null when the
        /// entry is malformed or this context cannot upload its format.
        /// </summary>
        private static WorldTextureAsset? ReadSlim(ref EntryReader rest, Guid assetId, int maximumDimension)
        {
            if (rest.TryTake(HeaderSizeV5 - 8, out var header) == false)
            {
                return null;
            }

            var width = BinaryPrimitives.ReadInt32LittleEndian(header);
            var height = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
            var hasAlpha = BinaryPrimitives.ReadInt32LittleEndian(header[8..]) != 0;
            var isAlphaMask = BinaryPrimitives.ReadInt32LittleEndian(header[12..]) != 0;
            var compression = BinaryPrimitives.ReadInt32LittleEndian(header[16..]);
            var levelCount = BinaryPrimitives.ReadInt32LittleEndian(header[20..]);
            var maskLength = BinaryPrimitives.ReadInt32LittleEndian(header[24..]);
            if (width <= 0
                || height <= 0
                || width > maximumDimension
                || height > maximumDimension
                || width > MaximumDimension
                || height > MaximumDimension
                || compression is <= (int)WorldTextureCompression.None or > (int)WorldTextureCompression.Etc2RgbaEac
                || WorldTextureCompressionSupport.CanUploadOrUnconfirmed((WorldTextureCompression)compression) == false
                || levelCount is < 1 or > MaximumMipCount + 1
                || (maskLength != 0
                    && (hasAlpha == false
                        || (maskLength != WorldTextureAsset.PickMaskByteCount(width, height) && maskLength != (width * height + 7) >> 3)))
                || rest.TryTake(maskLength, out var mask) == false
                || rest.TakeBlocks(levelCount, width * height * 4) is not { } levels
                || rest.IsAtEnd == false)
            {
                return null;
            }

            // Older entries have a bit for every texel. (With 8 texels or fewer both have one byte; taken for the new kind.)
            var pickAlphaMask = maskLength == 0
                ? null
                : maskLength == WorldTextureAsset.PickMaskByteCount(width, height)
                    ? mask.ToArray()
                    : WorldTextureAsset.HalvePickMask(mask, width, height);
            return new WorldTextureAsset(assetId, width, height, [], hasAlpha)
            {
                IsAlphaMask = isAlphaMask,
                PickAlphaMask = pickAlphaMask,
                Compressed = new WorldCompressedTexture((WorldTextureCompression)compression, width, height, levels),
            };
        }

        /// <summary>Writes a texture that has only its compressed chain in the slim layout; nothing when it has none this context takes.</summary>
        private void WriteWithoutPixels(PackKey key, WorldTextureAsset texture)
        {
            if (ValidCompressed(texture, out var levels) is not { } compressed || WorldTextureCompressionSupport.CanUpload(compressed.Format) == false)
            {
                return;
            }

            var mask = texture.HasAlpha ? texture.PickAlphaMask : null;
            var parts = new List<byte[]>(24) { SlimHeader(texture, compressed.Format, levels!.Count, mask) };
            if (mask is not null)
            {
                parts.Add(mask);
            }

            AddLevels(parts, levels);
            _store.TryWriteParts(key, parts);
            Interlocked.Increment(ref _slimmed);
        }

        private static byte[] SlimHeader(WorldTextureAsset texture, WorldTextureCompression format, int levels, byte[]? mask)
        {
            var header = new byte[HeaderSizeV5];
            MagicV5.CopyTo(header);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), texture.Width);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), texture.Height);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), texture.HasAlpha ? 1 : 0);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), texture.IsAlphaMask ? 1 : 0);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), (int)format);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), levels);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(32), mask?.Length ?? 0);
            return header;
        }

        private static void AddLevels(List<byte[]> parts, IEnumerable<byte[]> levels)
        {
            foreach (var level in levels)
            {
                var length = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(length, level.Length);
                parts.Add(length);
                parts.Add(level);
            }
        }

        /// <param name="keepPixels">
        /// False for upload-only loads: when this context can upload the compressed chain, the entry is written in
        /// the slim version-5 layout without RGBA (pixel readers then treat it as a miss and decode the asset).
        /// </param>
        public void Write(WorldTextureAsset texture, int maximumDimension, bool bake = false, bool preview = false, bool keepPixels = true)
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
            var parts = new List<byte[]>(24);
            if (slim)
            {
                parts.Add(SlimHeader(texture, compressed!.Format, compressedLevels!.Count, pickAlphaMask));
                if (pickAlphaMask is not null)
                {
                    parts.Add(pickAlphaMask);
                }
            }
            else
            {
                var header = new byte[HeaderSizeV4];
                MagicV4.CopyTo(header);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), texture.Width);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), texture.Height);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), texture.HasAlpha ? 1 : 0);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), texture.Rgba.Length);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), mips?.Count ?? 0);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), (int)(compressed?.Format ?? WorldTextureCompression.None));
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(32), compressedLevels?.Count ?? 0);
                parts.Add(header);
                parts.Add(texture.Rgba);
            }

            AddLevels(parts, (mips ?? []).Concat(compressedLevels ?? []));
            var key = KeyFor(texture.Id, maximumDimension, bake, preview);
            _oldFiles.Remove(key);
            _store.TryWriteParts(key, parts);
            _oldFiles.Trim();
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
                if (level.Length <= 0 || level.Length > texture.Width * texture.Height * 4)
                {
                    return null;
                }
            }

            levels = chain;
            return compressed;
        }

        /// <summary>A new limit; a smaller one deletes the oldest right away, in the background.</summary>
        public void SetLimit(long bytes)
        {
            if (s_environmentBytes is null)
            {
                _ = Task.Run(() =>
                {
                    _store.SetLimit(bytes);
                    _oldFiles.List();
                    _oldFiles.Trim();
                });
            }
        }

        public long Measure() => _store.Bytes + _oldFiles.Bytes;

        /// <summary>Deletes what is kept of one texture, so that it comes from the grid again.</summary>
        public void Remove(Guid assetId)
        {
            foreach (var kind in s_worldKinds.Concat(s_worldKinds.Where(static kind => (kind & PreviewKind) == 0).Select(static kind => kind + BakeKind)))
            {
                _oldFiles.Remove(new PackKey(assetId, kind));
                _store.Remove(new PackKey(assetId, kind));
            }
        }

        public long Clear() => _store.Clear() + _oldFiles.Clear();
    }
}
