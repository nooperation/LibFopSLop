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
        /// <summary>How stale a file's time may get before a read refreshes it (the trim order's precision).</summary>
        internal static readonly TimeSpan TouchInterval = TimeSpan.FromHours(12);

        private readonly SemaphoreSlim _trimGate = new(1, 1);
        // Writes of one asset run one at a time (each merges with the entry on disk); stripes bound the count.
        private readonly SemaphoreSlim[] _writeGates = Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
        private readonly Lock _indexGate = new();
        private readonly string _directory;
        private HashSet<Guid>? _index;
        private readonly DiskCacheTrimSchedule _trimSchedule = new();

        public MeshBlockDiskCache(string? directory = null)
        {
            _directory = directory
                ?? Environment.GetEnvironmentVariable("LIBFOPSLOP_MESH_BLOCK_CACHE_DIR")
                ?? Path.Combine(ViewerPaths.RootDirectory, "mesh-blocks", "v1");
        }

        public long MaximumBytes { get; init; } = DefaultMaximumBytes;

        public long Measure() => DiskCacheFolder.Measure(_directory, "*.meshblocks");

        public long Clear()
        {
            lock (_indexGate)
            {
                _index?.Clear();
            }

            return DiskCacheFolder.Clear(_directory, "*.meshblocks");
        }

        /// <summary>
        /// Reads an asset's cached blocks, or null. One file open on a hit and none on a miss: the entries
        /// present are indexed by one directory listing, the file is read through a synchronous handle, and its
        /// recency is refreshed only when it is older than <see cref="TouchInterval"/> (the handle already open
        /// gives the time). The version before tested for the file, opened it for overlapped I/O, read its time
        /// and rewrote it on every read: four file-system round trips a mesh, each through whatever file filter
        /// the machine runs, on pool threads at normal priority. Moving through a part of a city not yet seen in
        /// the session, the three disk caches together spent 6 s of processor time in 19 s that way, on the two
        /// processors the frame needed.
        /// </summary>
        public Task<SecondLifeMeshBlockSet?> TryReadAsync(Guid assetId, CancellationToken token) =>
            TryReadAsync(assetId, meshLod: null, token);

        /// <summary>
        /// As <see cref="TryReadAsync(Guid, CancellationToken)"/>, but with <paramref name="meshLod"/> given only
        /// the blocks a decode at that LOD uses are read (the LOD's block and the skin); the others are skipped
        /// in the file and absent from the result. A file gathers the block of every LOD an object was seen at,
        /// and reading them all for each decode was 140 MB of arrays in a 20 s walk through a city, most of it
        /// on the large-object heap. A caller that writes the set back must read it whole.
        /// </summary>
        public Task<SecondLifeMeshBlockSet?> TryReadAsync(Guid assetId, int? meshLod, CancellationToken token)
        {
            if (assetId == Guid.Empty || MayContain(assetId) == false)
            {
                return Task.FromResult<SecondLifeMeshBlockSet?>(null);
            }

            var path = GetPath(assetId);
            try
            {
                var blockSet = ReadFile(path, meshLod, out var lastWrite);
                if (blockSet is null)
                {
                    // Entries are renamed into place whole, so one that does not parse never will.
                    DeleteInvalid(assetId, path);
                }
                else
                {
                    Touch(path, lastWrite);
                }

                return Task.FromResult(blockSet);
            }
            catch (FileNotFoundException)
            {
                // Trimmed since it was indexed (by this process or another one sharing the directory).
                Forget(assetId);
                return Task.FromResult<SecondLifeMeshBlockSet?>(null);
            }
            catch (Exception exception) when (exception is EndOfStreamException or FormatException or ArgumentException or InvalidDataException)
            {
                // A damaged name prefix (BinaryReader.ReadString) or a file that ends early.
                DeleteInvalid(assetId, path);
                return Task.FromResult<SecondLifeMeshBlockSet?>(null);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                DiagnosticsHub.Record("mesh-blocks", "Mesh block cache read failed.", new
                {
                    assetId,
                    type = exception.GetType().Name,
                    message = exception.Message,
                });
                return Task.FromResult<SecondLifeMeshBlockSet?>(null);
            }
        }

        private void DeleteInvalid(Guid assetId, string path)
        {
            Forget(assetId);
            try
            {
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }

            DiagnosticsHub.Record("mesh-blocks", "Deleted an unreadable mesh block cache entry.", new { assetId });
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
                    4096,
                    FileOptions.SequentialScan);
            }
            finally
            {
                LibFopSLop.Client.CacheFileOpenStats.Opened(start, LibFopSLop.Client.CacheFileKind.MeshBlocks);
            }
        }

        private static SecondLifeMeshBlockSet? ReadFile(string path, int? meshLod, out DateTime lastWriteUtc)
        {
            lastWriteUtc = default;
            // Small buffer: it only serves the length prefixes and names; a block larger than it is read
            // straight into its own array.
            using var stream = OpenTimed(path);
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

            // With a LOD given: the first of its candidate blocks the asset has, as the decoder chooses it.
            string? wantedLod = null;
            if (meshLod is { } lod
                && SecondLifeAssetMeshDecoder.TryReadLayout(header, out var layout) == true
                && layout is not null)
            {
                foreach (var candidate in SecondLifeAssetMeshDecoder.GetLodBlockNames(lod))
                {
                    if (layout.Blocks.ContainsKey(candidate) == true)
                    {
                        wantedLod = candidate;
                        break;
                    }
                }
            }

            var blocks = new Dictionary<string, byte[]>(wantedLod is null ? count : Math.Min(count, 2), StringComparer.Ordinal);
            for (var index = 0; index < count; index++)
            {
                var name = reader.ReadString();
                var length = reader.ReadInt32();
                if (string.IsNullOrEmpty(name) || length < 0 || length > MaximumBlockBytes || length > stream.Length)
                {
                    return null;
                }

                if (wantedLod is not null
                    && string.Equals(name, wantedLod, StringComparison.Ordinal) == false
                    && string.Equals(name, "skin", StringComparison.Ordinal) == false)
                {
                    if (length > stream.Length - stream.Position)
                    {
                        return null;
                    }

                    stream.Seek(length, SeekOrigin.Current);
                    continue;
                }

                var data = reader.ReadBytes(length);
                if (data.Length != length)
                {
                    return null;
                }

                blocks[name] = data;
            }

            lastWriteUtc = File.GetLastWriteTimeUtc(stream.SafeFileHandle);
            return new SecondLifeMeshBlockSet(header, blocks);
        }

        /// <summary>True when the directory held this asset's file when it was listed, or it was written since.</summary>
        private bool MayContain(Guid assetId)
        {
            lock (_indexGate)
            {
                _index ??= ListDirectory();
                return _index.Contains(assetId);
            }
        }

        private void Forget(Guid assetId)
        {
            lock (_indexGate)
            {
                _index?.Remove(assetId);
            }
        }

        private HashSet<Guid> ListDirectory()
        {
            var index = new HashSet<Guid>();
            try
            {
                if (Directory.Exists(_directory) == true)
                {
                    foreach (var path in Directory.EnumerateFiles(_directory, "*.meshblocks", SearchOption.TopDirectoryOnly))
                    {
                        if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path.AsSpan()), "N", out var assetId) == true)
                        {
                            index.Add(assetId);
                        }
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }

            return index;
        }

        /// <summary>
        /// Adds the given blocks to the asset's entry. Two levels of detail of one mesh load at the same time and each
        /// brings its own blocks, so the entry on disk is read again under the asset's gate and kept.
        /// </summary>
        public async Task WriteAsync(Guid assetId, SecondLifeMeshBlockSet blockSet, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(blockSet);
            if (assetId == Guid.Empty || blockSet.Header.Length == 0 || blockSet.Header.Length > MaximumHeaderBytes)
            {
                return;
            }

            var gate = _writeGates[(uint)assetId.GetHashCode() % (uint)_writeGates.Length];
            await gate.WaitAsync(token).ConfigureAwait(false);
            string? temporary = null;
            try
            {
                Directory.CreateDirectory(_directory);
                var merged = new Dictionary<string, byte[]>(blockSet.Blocks, StringComparer.Ordinal);
                if (await TryReadAsync(assetId, token).ConfigureAwait(false) is { } existing
                    && existing.Header.AsSpan().SequenceEqual(blockSet.Header) == true)
                {
                    foreach (var pair in existing.Blocks)
                    {
                        merged.TryAdd(pair.Key, pair.Value);
                    }

                    if (merged.Count == existing.Blocks.Count)
                    {
                        // An asset never changes, so there is nothing new to write.
                        return;
                    }
                }

                var blocks = merged.Take(MaximumBlocks).ToArray();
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

                temporary = GetPath(assetId) + "." + Guid.NewGuid().ToString("N") + ".tmp";
                LibFopSLop.Client.DiskRoom.ThrowIfPretendedFull();
                await File.WriteAllBytesAsync(temporary, buffer.ToArray(), token).ConfigureAwait(false);
                File.Move(temporary, GetPath(assetId), overwrite: true);
                temporary = null;
                lock (_indexGate)
                {
                    _index?.Add(assetId);
                }

                await TrimAsync(buffer.Length, token).ConfigureAwait(false);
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
            finally
            {
                gate.Release();
                if (temporary is not null)
                {
                    try
                    {
                        File.Delete(temporary);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                    }
                }
            }
        }

        /// <summary>
        /// Keeps the trim order roughly least-recently-used: the file's time is rewritten when it is older than
        /// <see cref="TouchInterval"/>, which is all a trim of the oldest files needs.
        /// </summary>
        private static void Touch(string path, DateTime lastWriteUtc)
        {
            var now = DateTime.UtcNow;
            if (now - lastWriteUtc < TouchInterval)
            {
                return;
            }

            try
            {
                File.SetLastWriteTimeUtc(path, now);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        /// <summary>Directory listings made to check the cache's size (<see cref="DiskCacheTrimSchedule"/>).</summary>
        public long TrimScans => _trimSchedule.Scans;

        /// <summary>
        /// Trims the cache oldest-first when what was written since the last listing may have filled it
        /// (<see cref="DiskCacheTrimSchedule"/>), at most once a minute.
        /// </summary>
        private async Task TrimAsync(long writtenBytes, CancellationToken token)
        {
            if (_trimSchedule.ShouldScan(writtenBytes, DateTime.UtcNow) == false)
            {
                return;
            }

            long total = 0;
            await _trimGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                DiskCacheTrimSchedule.DeleteAbandonedTemporaryFiles(_directory, DateTime.UtcNow);
                var files = new DirectoryInfo(_directory)
                    .EnumerateFiles("*.meshblocks", SearchOption.TopDirectoryOnly)
                    .Select(file => (File: file, Length: file.Length))
                    .OrderBy(entry => entry.File.LastWriteTimeUtc)
                    .ToArray();
                total = files.Sum(entry => entry.Length);
                var target = total > MaximumBytes ? DiskCacheTrimSchedule.TrimTarget(MaximumBytes) : MaximumBytes;
                foreach (var entry in files)
                {
                    if (total <= target)
                    {
                        break;
                    }

                    try
                    {
                        entry.File.Delete();
                        total -= entry.Length;
                        if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(entry.File.Name.AsSpan()), "N", out var trimmed) == true)
                        {
                            Forget(trimmed);
                        }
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
                _trimSchedule.Scanned(total, MaximumBytes);
                _trimGate.Release();
            }
        }

        private string GetPath(Guid assetId)
        {
            return Path.Combine(_directory, assetId.ToString("N") + ".meshblocks");
        }
    }
}
