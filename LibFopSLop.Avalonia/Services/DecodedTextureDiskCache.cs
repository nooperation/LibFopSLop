using System.Buffers.Binary;
using LibFopSLop.Avalonia.World;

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
        // Version-4 entries are ~4.7 MB (BC1) / ~5.4 MB (BC3) for 1024 px and ~1.2-1.4 MB for 512 px, down from
        // 6.1-6.7 MB / 1.5-1.7 MB with the RGBA mips. 1 GB keeps roughly 190 full-size 1024 px or 750 512 px
        // textures, enough for the working set of a busy region plus its neighbours on a warm start.
        private const long MaximumBytes = 1024L * 1024 * 1024;
        private const int HeaderSizeV1 = 8 + 4 + 4 + 4 + 4;
        private const int HeaderSizeV3 = 8 + 6 * 4;
        private const int HeaderSizeV4 = 8 + 7 * 4;
        private const int MaximumDimension = 4096;
        private const int MaximumMipCount = 16;

        private static ReadOnlySpan<byte> MagicV1 => "LFTEX001"u8;
        private static ReadOnlySpan<byte> MagicV3 => "LFTEX003"u8;
        private static ReadOnlySpan<byte> MagicV4 => "LFTEX004"u8;

        private readonly Lock _trimGate = new();
        private readonly string _directory;
        private DateTime _nextTrimUtc = DateTime.MinValue;

        public DecodedTextureDiskCache(string rootDirectory)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
            _directory = Path.Combine(rootDirectory, "decoded-textures-v1");
        }

        /// <param name="bake">
        /// True for a server-baked avatar texture. Bakes are fetched from the appearance service and kept in
        /// their own files, so a bake and a world texture with the same id never replace each other.
        /// </param>
        /// <param name="preview">
        /// True for a progressive-prefix decode. Previews are softer than a whole-asset decode of the same
        /// size, so they live in their own files and are never returned for a whole-asset read.
        /// </param>
        public async Task<WorldTextureAsset?> TryReadAsync(Guid assetId, int maximumDimension, CancellationToken cancellationToken, bool bake = false, bool preview = false)
        {
            var path = PathFor(assetId, maximumDimension, bake, preview);
            try
            {
                WorldTextureAsset? texture;
                var legacyCompressed = false;
                using (var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read | FileShare.Delete,
                    65536,
                    FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    if (stream.Length < HeaderSizeV1)
                    {
                        return null;
                    }

                    var magic = new byte[8];
                    await stream.ReadExactlyAsync(magic, cancellationToken).ConfigureAwait(false);
                    if (magic.AsSpan().SequenceEqual(MagicV4))
                    {
                        texture = await ReadLayeredAsync(stream, assetId, maximumDimension, legacyV3: false, cancellationToken).ConfigureAwait(false);
                    }
                    else if (magic.AsSpan().SequenceEqual(MagicV3))
                    {
                        texture = await ReadLayeredAsync(stream, assetId, maximumDimension, legacyV3: true, cancellationToken).ConfigureAwait(false);
                        legacyCompressed = texture?.Compressed is not null;
                    }
                    else if (magic.AsSpan().SequenceEqual(MagicV1))
                    {
                        texture = await ReadV1Async(stream, assetId, maximumDimension, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        texture = null;
                    }
                }

                if (texture is null)
                {
                    return null;
                }

                if (legacyCompressed == true)
                {
                    // One-time migration: rewrite the version-3 entry without its redundant RGBA mips. The
                    // returned texture keeps the mips it was read with, so this read behaves exactly as before.
                    await WriteAsync(texture, maximumDimension, CancellationToken.None, bake, preview).ConfigureAwait(false);
                    return texture;
                }

                try
                {
                    // Keep the trim order roughly LRU; failures only cost recency accuracy.
                    File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
                }
                catch (Exception exception) when (IsStorageFailure(exception))
                {
                }

                return texture;
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
                return null;
            }
        }

        private static async Task<WorldTextureAsset?> ReadV1Async(
            FileStream stream,
            Guid assetId,
            int maximumDimension,
            CancellationToken cancellationToken)
        {
            var header = new byte[HeaderSizeV1 - 8];
            await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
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
            await stream.ReadExactlyAsync(rgba, cancellationToken).ConfigureAwait(false);
            return new WorldTextureAsset(assetId, width, height, rgba, hasAlpha);
        }

        /// <summary>
        /// Reads a version-3 or version-4 entry. Version 3 has no compressed level count: its compressed chain
        /// always ran one level past the RGBA mip chain. Version 4 records the count, because a compressed
        /// entry stores no RGBA mips at all.
        /// </summary>
        private static async Task<WorldTextureAsset?> ReadLayeredAsync(
            FileStream stream,
            Guid assetId,
            int maximumDimension,
            bool legacyV3,
            CancellationToken cancellationToken)
        {
            var header = new byte[(legacyV3 == true ? HeaderSizeV3 : HeaderSizeV4) - 8];
            await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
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

            var rgba = new byte[rgbaLength];
            await stream.ReadExactlyAsync(rgba, cancellationToken).ConfigureAwait(false);

            List<byte[]>? mipLevels = null;
            if (mipCount > 0)
            {
                mipLevels = new List<byte[]>(mipCount);
                for (var index = 0; index < mipCount; index++)
                {
                    var level = await ReadBlockAsync(stream, rgbaLength, cancellationToken).ConfigureAwait(false);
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
                    var level = await ReadBlockAsync(stream, rgbaLength, cancellationToken).ConfigureAwait(false);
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

        private static async Task<byte[]?> ReadBlockAsync(FileStream stream, int maximumLength, CancellationToken cancellationToken)
        {
            var lengthHeader = new byte[4];
            await stream.ReadExactlyAsync(lengthHeader, cancellationToken).ConfigureAwait(false);
            var length = BinaryPrimitives.ReadInt32LittleEndian(lengthHeader);
            if (length <= 0
                || length > maximumLength
                || stream.Length - stream.Position < length)
            {
                return null;
            }

            var block = new byte[length];
            await stream.ReadExactlyAsync(block, cancellationToken).ConfigureAwait(false);
            return block;
        }

        public async Task WriteAsync(WorldTextureAsset texture, int maximumDimension, CancellationToken cancellationToken, bool bake = false, bool preview = false)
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
            var compressed = ValidCompressed(texture);
            var mips = compressed is null ? ValidMipLevels(texture) : null;
            var path = PathFor(texture.Id, maximumDimension, bake, preview);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(_directory);
                var header = new byte[HeaderSizeV4];
                MagicV4.CopyTo(header);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), texture.Width);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), texture.Height);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), texture.HasAlpha ? 1 : 0);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), texture.Rgba.Length);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), mips?.Count ?? 0);
                BinaryPrimitives.WriteInt32LittleEndian(
                    header.AsSpan(28),
                    compressed is null ? (int)WorldTextureCompression.None : (int)compressed.Format);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(32), compressed?.Levels.Count ?? 0);
                using (var stream = new FileStream(
                    temporary,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    65536,
                    FileOptions.Asynchronous))
                {
                    await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
                    await stream.WriteAsync(texture.Rgba, cancellationToken).ConfigureAwait(false);
                    if (mips is not null)
                    {
                        foreach (var level in mips)
                        {
                            await WriteBlockAsync(stream, level, cancellationToken).ConfigureAwait(false);
                        }
                    }

                    if (compressed is not null)
                    {
                        foreach (var level in compressed.Levels)
                        {
                            await WriteBlockAsync(stream, level, cancellationToken).ConfigureAwait(false);
                        }
                    }

                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }

                File.Move(temporary, path, overwrite: true);
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
            }
            finally
            {
                try
                {
                    if (File.Exists(temporary))
                    {
                        File.Delete(temporary);
                    }
                }
                catch (Exception exception) when (IsStorageFailure(exception))
                {
                }
            }

            TrimIfDue();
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

        private static WorldCompressedTexture? ValidCompressed(WorldTextureAsset texture)
        {
            if (texture.Compressed is not { } compressed
                || compressed.Width != texture.Width
                || compressed.Height != texture.Height
                || compressed.Format is not (WorldTextureCompression.Bc1
                    or WorldTextureCompression.Bc3
                    or WorldTextureCompression.Etc2Rgb
                    or WorldTextureCompression.Etc2RgbaEac)
                || compressed.Levels.Count is < 1 or > MaximumMipCount + 1)
            {
                return null;
            }

            foreach (var level in compressed.Levels)
            {
                if (level.Length <= 0 || level.Length > texture.Rgba.Length)
                {
                    return null;
                }
            }

            return compressed;
        }

        private static async Task WriteBlockAsync(Stream stream, byte[] block, CancellationToken cancellationToken)
        {
            var length = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, block.Length);
            await stream.WriteAsync(length, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(block, cancellationToken).ConfigureAwait(false);
        }

        private void TrimIfDue()
        {
            var now = DateTime.UtcNow;
            lock (_trimGate)
            {
                if (now < _nextTrimUtc)
                {
                    return;
                }

                _nextTrimUtc = now.AddMinutes(1);
            }

            try
            {
                if (Directory.Exists(_directory) == false)
                {
                    return;
                }

                var files = new DirectoryInfo(_directory).EnumerateFiles("*.rgba").ToArray();
                long bytes = 0;
                foreach (var file in files)
                {
                    bytes += file.Length;
                }
                if (bytes <= MaximumBytes)
                {
                    return;
                }

                foreach (var file in files.OrderBy(candidate => candidate.LastWriteTimeUtc))
                {
                    bytes -= file.Length;
                    try
                    {
                        file.Delete();
                    }
                    catch (Exception exception) when (IsStorageFailure(exception))
                    {
                    }

                    if (bytes <= MaximumBytes)
                    {
                        break;
                    }
                }
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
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
