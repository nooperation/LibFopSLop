using System.Text;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Persists mesh-asset headers and the LOD/skin blocks fetched through HTTP Range, so a warm visit
    /// does not re-download them. One binary file per asset; writes are atomic and the directory is
    /// trimmed oldest-first when it exceeds its byte budget.
    /// </summary>
    public sealed class MeshBlockDiskCache
    {
        private const long DefaultMaximumBytes = 512L * 1024 * 1024;
        private const int MaximumHeaderBytes = 64 * 1024;
        private const int MaximumBlockBytes = 32 * 1024 * 1024;
        private const int MaximumBlocks = 32;
        private const int MaximumFileBytes = MaximumHeaderBytes + (MaximumBlocks * MaximumBlockBytes);
        private static readonly byte[] s_magic = "LFMB1\0\0\0"u8.ToArray();
        private readonly SemaphoreSlim _trimGate = new(1, 1);
        private readonly string _directory;
        private long _lastTrimTicks;

        public MeshBlockDiskCache(string? directory = null)
        {
            _directory = directory
                ?? Environment.GetEnvironmentVariable("LIBFOPSLOP_MESH_BLOCK_CACHE_DIR")
                ?? Path.Combine(ViewerPaths.RootDirectory, "mesh-blocks", "v1");
        }

        public long MaximumBytes { get; init; } = DefaultMaximumBytes;

        public async Task<SecondLifeMeshBlockSet?> TryReadAsync(Guid assetId, CancellationToken token)
        {
            if (assetId == Guid.Empty)
            {
                return null;
            }

            var path = GetPath(assetId);
            // A miss is the common case on a cold visit: test for the file instead of letting the open throw,
            // since an exception per uncached mesh is slow on the load path.
            if (File.Exists(path) == false)
            {
                return null;
            }

            try
            {
                using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read | FileShare.Delete,
                    65536,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                if (stream.Length <= s_magic.Length || stream.Length > MaximumFileBytes)
                {
                    return null;
                }

                using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
                if (reader.ReadBytes(s_magic.Length).AsSpan().SequenceEqual(s_magic) == false)
                {
                    return null;
                }

                var headerLength = reader.ReadInt32();
                if (headerLength <= 0 || headerLength > MaximumHeaderBytes || headerLength > stream.Length)
                {
                    return null;
                }

                var header = reader.ReadBytes(headerLength);
                if (header.Length != headerLength)
                {
                    return null;
                }

                var count = reader.ReadInt32();
                if (count < 0 || count > MaximumBlocks)
                {
                    return null;
                }

                var blocks = new Dictionary<string, byte[]>(count, StringComparer.Ordinal);
                for (var index = 0; index < count; index++)
                {
                    var name = reader.ReadString();
                    var length = reader.ReadInt32();
                    if (string.IsNullOrEmpty(name) || length < 0 || length > MaximumBlockBytes || length > stream.Length)
                    {
                        return null;
                    }

                    var data = reader.ReadBytes(length);
                    if (data.Length != length)
                    {
                        return null;
                    }

                    blocks[name] = data;
                }

                await TouchAsync(path, token).ConfigureAwait(false);
                return new SecondLifeMeshBlockSet(header, blocks);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                DiagnosticsHub.Record("mesh-blocks", "Mesh block cache read failed.", new
                {
                    assetId,
                    type = exception.GetType().Name,
                    message = exception.Message,
                });
                return null;
            }
        }

        public async Task WriteAsync(Guid assetId, SecondLifeMeshBlockSet blockSet, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(blockSet);
            if (assetId == Guid.Empty || blockSet.Header.Length == 0 || blockSet.Header.Length > MaximumHeaderBytes)
            {
                return;
            }

            var blocks = blockSet.Blocks.Take(MaximumBlocks).ToArray();
            try
            {
                Directory.CreateDirectory(_directory);
                using var buffer = new MemoryStream();
                using (var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true))
                {
                    writer.Write(s_magic);
                    writer.Write(blockSet.Header.Length);
                    writer.Write(blockSet.Header);
                    writer.Write(blocks.Length);
                    foreach (var pair in blocks)
                    {
                        if (pair.Value.Length > MaximumBlockBytes)
                        {
                            return;
                        }

                        writer.Write(pair.Key);
                        writer.Write(pair.Value.Length);
                        writer.Write(pair.Value);
                    }
                }

                var temporary = GetPath(assetId) + ".tmp";
                await File.WriteAllBytesAsync(temporary, buffer.ToArray(), token).ConfigureAwait(false);
                File.Move(temporary, GetPath(assetId), overwrite: true);
                await TrimAsync(token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                DiagnosticsHub.Record("mesh-blocks", "Mesh block cache write failed.", new
                {
                    assetId,
                    type = exception.GetType().Name,
                    message = exception.Message,
                });
            }
        }

        private async Task TouchAsync(string path, CancellationToken token)
        {
            try
            {
                var now = DateTime.UtcNow;
                if (now - File.GetLastWriteTimeUtc(path) >= TimeSpan.FromMinutes(1))
                {
                    File.SetLastWriteTimeUtc(path, now);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        /// <summary>Trims the cache oldest-first, at most once a minute.</summary>
        private async Task TrimAsync(CancellationToken token)
        {
            var now = DateTime.UtcNow.Ticks;
            if (now - Interlocked.Read(ref _lastTrimTicks) < TimeSpan.TicksPerMinute)
            {
                return;
            }

            await _trimGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                now = DateTime.UtcNow.Ticks;
                if (now - _lastTrimTicks < TimeSpan.TicksPerMinute)
                {
                    return;
                }

                _lastTrimTicks = now;
                var files = new DirectoryInfo(_directory)
                    .EnumerateFiles("*.meshblocks", SearchOption.TopDirectoryOnly)
                    .Select(file => (File: file, Length: file.Length))
                    .OrderBy(entry => entry.File.LastWriteTimeUtc)
                    .ToArray();
                var total = files.Sum(entry => entry.Length);
                foreach (var entry in files)
                {
                    if (total <= MaximumBytes)
                    {
                        break;
                    }

                    try
                    {
                        entry.File.Delete();
                        total -= entry.Length;
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
            finally
            {
                _trimGate.Release();
            }
        }

        private string GetPath(Guid assetId)
        {
            return Path.Combine(_directory, assetId.ToString("N") + ".meshblocks");
        }
    }
}
