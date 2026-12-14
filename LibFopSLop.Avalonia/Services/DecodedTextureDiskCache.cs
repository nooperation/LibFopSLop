using System.Buffers.Binary;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Second-tier asset cache holding decoded pixels for world textures. The client's asset cache stores the raw
    /// JPEG2000 bytes, so a warm start still pays the full decode for every texture; this cache skips both the
    /// network fetch and the decode. Entries are keyed by texture id and the decode dimension cap so the Low
    /// quality tier keeps its own smaller copies.
    /// Version 3 stores the RGBA payload, the precomputed mip chain and the BC1/BC3 payload when the encoder
    /// produced one; a warm start therefore skips mip generation and recompression too. It reuses the version-2
    /// layout. Version-2 files are rejected: a decode conversion bug (Skia InstallPixels over a managed buffer)
    /// wrote all-zero RGBA into every entry, so reading them produced black/transparent textures. Version 1 files
    /// (RGBA only) are still readable and are rebuilt through the old path. Layout per file: magic, width, height,
    /// alpha flag, payload lengths, compression format, then the blocks.
    /// </summary>
    public sealed class DecodedTextureDiskCache
    {
        private const long MaximumBytes = 512L * 1024 * 1024;
        private const int HeaderSizeV1 = 8 + 4 + 4 + 4 + 4;
        private const int HeaderSizeV2 = 8 + 6 * 4;
        private const int MaximumDimension = 4096;
        private const int MaximumMipCount = 16;

        private static ReadOnlySpan<byte> MagicV1 => "LFTEX001"u8;
        private static ReadOnlySpan<byte> MagicV3 => "LFTEX003"u8;

        private readonly Lock _trimGate = new();
        private readonly string _directory;
        private DateTime _nextTrimUtc = DateTime.MinValue;

        public DecodedTextureDiskCache(string rootDirectory)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
            _directory = Path.Combine(rootDirectory, "decoded-textures-v1");
        }

        public async Task<WorldTextureAsset?> TryReadAsync(Guid assetId, int maximumDimension, CancellationToken cancellationToken)
        {
            var path = PathFor(assetId, maximumDimension);
            try
            {
                using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read | FileShare.Delete,
                    65536,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                if (stream.Length < HeaderSizeV1)
                {
                    return null;
                }

                var magic = new byte[8];
                await stream.ReadExactlyAsync(magic, cancellationToken).ConfigureAwait(false);
                var texture = magic.AsSpan().SequenceEqual(MagicV3)
                    ? await ReadV2Async(stream, assetId, maximumDimension, cancellationToken).ConfigureAwait(false)
                    : magic.AsSpan().SequenceEqual(MagicV1)
                        ? await ReadV1Async(stream, assetId, maximumDimension, cancellationToken).ConfigureAwait(false)
                        : null;
                if (texture is null)
                {
                    return null;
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

        private static async Task<WorldTextureAsset?> ReadV2Async(
            FileStream stream,
            Guid assetId,
            int maximumDimension,
            CancellationToken cancellationToken)
        {
            var header = new byte[HeaderSizeV2 - 8];
            await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
            var width = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0));
            var height = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            var hasAlpha = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8)) != 0;
            var rgbaLength = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12));
            var mipCount = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(16));
            var compression = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(20));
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
                || compression is < (int)WorldTextureCompression.None or > (int)WorldTextureCompression.Bc3)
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
                var levels = new List<byte[]>(mipCount + 1);
                for (var index = 0; index <= mipCount; index++)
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

        public async Task WriteAsync(WorldTextureAsset texture, int maximumDimension, CancellationToken cancellationToken)
        {
            if (texture.Width <= 0
                || texture.Height <= 0
                || texture.Width > maximumDimension
                || texture.Height > maximumDimension
                || texture.Rgba.Length != checked(texture.Width * texture.Height * 4))
            {
                return;
            }

            var mips = ValidMipLevels(texture);
            var compressed = ValidCompressed(texture, mips);
            var path = PathFor(texture.Id, maximumDimension);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(_directory);
                var header = new byte[HeaderSizeV2];
                MagicV3.CopyTo(header);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), texture.Width);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), texture.Height);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), texture.HasAlpha ? 1 : 0);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), texture.Rgba.Length);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), mips?.Count ?? 0);
                BinaryPrimitives.WriteInt32LittleEndian(
                    header.AsSpan(28),
                    compressed is null ? (int)WorldTextureCompression.None : (int)compressed.Format);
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

        private static WorldCompressedTexture? ValidCompressed(WorldTextureAsset texture, List<byte[]>? mips)
        {
            if (texture.Compressed is not { } compressed
                || compressed.Width != texture.Width
                || compressed.Height != texture.Height
                || compressed.Format is not (WorldTextureCompression.Bc1 or WorldTextureCompression.Bc3)
                || compressed.Levels.Count != (mips?.Count ?? 0) + 1)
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

        private string PathFor(Guid assetId, int maximumDimension)
        {
            return Path.Combine(_directory, $"{assetId:N}-{Math.Clamp(maximumDimension, 128, MaximumDimension)}.rgba");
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
