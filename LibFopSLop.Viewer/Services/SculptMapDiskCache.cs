using System.Buffers;
using System.Buffers.Binary;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Finished sculpt maps on disk, as <see cref="SecondLifeAssetMeshDecoder.DecodeSculptMap"/> returns them. The asset cache has
    /// the JPEG 2000 file they come from; decoding 474 of them took 1.1 s of processor time in a process just started, reading them
    /// finished 0.03 s. One record per asset (a header and the pixels, 16 kB for the usual 64 x 64) in a <see cref="PackStore"/>.
    /// </summary>
    public sealed class SculptMapDiskCache : IDisposable
    {
        private const int HeaderBytes = 16;
        private const int MaximumDimension = 2048;

        /// <summary>A larger map is decoded each time; a sculpted prim has at most some 1,000 points.</summary>
        internal const int MaximumPixelBytes = 512 * 512 * 4;

        private static ReadOnlySpan<byte> Magic => "LFSCM001"u8;

        private readonly PackStore _store;
        private readonly OldCacheFiles _oldFiles;
        private long _hits;
        private long _writes;

        public SculptMapDiskCache(string? directory = null, long maximumBytes = 128L * 1024 * 1024)
        {
            directory ??= Environment.GetEnvironmentVariable("LIBFOPSLOP_SCULPT_MAP_CACHE_DIR")
                ?? (Environment.GetEnvironmentVariable("LIBFOPSLOP_MESH_BLOCK_CACHE_DIR") is { Length: > 0 } meshes
                    ? Path.Combine(meshes, "sculpt-maps")
                    : Path.Combine(ViewerPaths.RootDirectory, "sculpt-maps", "v1"));
            _store = new PackStore(directory, maximumBytes);
            _oldFiles = new OldCacheFiles(_store, directory, "*.sculptmap", CacheFileKind.Asset, ReadOldName, (key, contents) => _store.TryWrite(key, contents));
        }

        public long Hits => Interlocked.Read(ref _hits);

        public long Writes => Interlocked.Read(ref _writes);

        public long Measure() => _store.Bytes + _oldFiles.Bytes;

        public long Clear() => _store.Clear() + _oldFiles.Clear();

        public void Dispose() => _store.Dispose();

        /// <summary>The map of an asset, or null. Blocks on the disk, so not for the UI thread.</summary>
        public WorldSculptMap? TryRead(Guid assetId, byte sculptType)
        {
            var key = new PackKey(assetId, 0);
            _oldFiles.TakeOver(key);
            if (_store.TryRent(key, out var buffer, out var rented) == false)
            {
                return null;
            }

            try
            {
                var record = rented.AsSpan();
                if (record.Length > HeaderBytes && record[..8].SequenceEqual(Magic))
                {
                    var width = BinaryPrimitives.ReadInt32LittleEndian(record[8..]);
                    var height = BinaryPrimitives.ReadInt32LittleEndian(record[12..]);
                    if (width is > 0 and <= MaximumDimension
                        && height is > 0 and <= MaximumDimension
                        && record.Length == HeaderBytes + ((long)width * height * 4))
                    {
                        Interlocked.Increment(ref _hits);
                        return new WorldSculptMap(record[HeaderBytes..].ToArray(), width, height, sculptType);
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            _store.Remove(key);
            return null;
        }

        public void Write(Guid assetId, WorldSculptMap map)
        {
            ArgumentNullException.ThrowIfNull(map);
            if (assetId == Guid.Empty
                || map.Width is <= 0 or > MaximumDimension
                || map.Height is <= 0 or > MaximumDimension
                || map.Rgba.Length != map.Width * map.Height * 4
                || map.Rgba.Length > MaximumPixelBytes)
            {
                return;
            }

            var header = new byte[HeaderBytes];
            Magic.CopyTo(header);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), map.Width);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), map.Height);
            if (_store.TryWriteParts(new PackKey(assetId, 0), [header, map.Rgba]))
            {
                Interlocked.Increment(ref _writes);
                _oldFiles.Trim();
            }
            else
            {
                DiagnosticsHub.Record("geometry", "A sculpt map could not be cached.", new { assetId, message = _store.LastFailure });
            }
        }

        private static bool ReadOldName(string name, out PackKey key)
        {
            var isAsset = Guid.TryParseExact(Path.GetFileNameWithoutExtension(name.AsSpan()), "N", out var assetId);
            key = new PackKey(assetId, 0);
            return isAsset;
        }
    }
}
