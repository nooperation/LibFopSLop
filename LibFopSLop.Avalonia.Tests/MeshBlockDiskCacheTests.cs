using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class MeshBlockDiskCacheTests
{
    [Fact]
    public async Task RoundTripsHeaderAndFetchedBlocks()
    {
        var directory = Path.Combine(Path.GetTempPath(), "fopslop-mesh-blocks-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new MeshBlockDiskCache(directory);
            var assetId = Guid.NewGuid();
            var header = new byte[] { 1, 2, 3, 4 };
            var blocks = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                ["high_lod"] = [10, 20, 30],
                ["skin"] = [40, 50],
            };

            await cache.WriteAsync(assetId, new SecondLifeMeshBlockSet(header, blocks), CancellationToken.None);
            var read = await cache.TryReadAsync(assetId, CancellationToken.None);

            Assert.NotNull(read);
            Assert.Equal(header, read.Header);
            Assert.Equal(blocks["high_lod"], read.Blocks["high_lod"]);
            Assert.Equal(blocks["skin"], read.Blocks["skin"]);
            Assert.Null(await cache.TryReadAsync(Guid.NewGuid(), CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task AReadOpensOnlyIndexedFilesAndRefreshesOnlyAStaleTime()
    {
        var directory = Path.Combine(Path.GetTempPath(), "fopslop-mesh-blocks-" + Guid.NewGuid().ToString("N"));
        try
        {
            var written = Guid.NewGuid();
            var blockSet = new SecondLifeMeshBlockSet([1, 2, 3, 4], new Dictionary<string, byte[]> { ["high_lod"] = [5, 6] });
            await new MeshBlockDiskCache(directory).WriteAsync(written, blockSet, CancellationToken.None);
            var path = Path.Combine(directory, written.ToString("N") + ".meshblocks");

            // A second cache finds the file through its directory listing.
            var cache = new MeshBlockDiskCache(directory);
            var recent = DateTime.UtcNow - TimeSpan.FromHours(1);
            File.SetLastWriteTimeUtc(path, recent);
            Assert.NotNull(await cache.TryReadAsync(written, CancellationToken.None));
            Assert.True((File.GetLastWriteTimeUtc(path) - recent).Duration() < TimeSpan.FromSeconds(5));

            var stale = DateTime.UtcNow - MeshBlockDiskCache.TouchInterval - TimeSpan.FromHours(1);
            File.SetLastWriteTimeUtc(path, stale);
            Assert.NotNull(await cache.TryReadAsync(written, CancellationToken.None));
            Assert.True(DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromMinutes(5));

            // A file that disappears is a miss, and stays one without another open.
            File.Delete(path);
            Assert.Null(await cache.TryReadAsync(written, CancellationToken.None));
            Assert.Null(await cache.TryReadAsync(written, CancellationToken.None));

            // What this cache writes is readable at once.
            var later = Guid.NewGuid();
            await cache.WriteAsync(later, blockSet, CancellationToken.None);
            Assert.NotNull(await cache.TryReadAsync(later, CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task RejectsEmptyHeaderAndForeignFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), "fopslop-mesh-blocks-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new MeshBlockDiskCache(directory);
            var assetId = Guid.NewGuid();
            await cache.WriteAsync(
                assetId,
                new SecondLifeMeshBlockSet([], new Dictionary<string, byte[]>()),
                CancellationToken.None);
            Assert.Null(await cache.TryReadAsync(assetId, CancellationToken.None));

            Directory.CreateDirectory(directory);
            await File.WriteAllBytesAsync(Path.Combine(directory, assetId.ToString("N") + ".meshblocks"), [1, 2, 3, 4, 5, 6, 7, 8, 9]);
            Assert.Null(await cache.TryReadAsync(assetId, CancellationToken.None));
            // A cache that lists the directory afterwards finds the file and rejects its content.
            Assert.Null(await new MeshBlockDiskCache(directory).TryReadAsync(assetId, CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ConcurrentLevelsOfDetailOfOneMeshAreAllKept()
    {
        var directory = Path.Combine(Path.GetTempPath(), "fopslop-mesh-blocks-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new MeshBlockDiskCache(directory);
            string[] names = ["lowest_lod", "low_lod", "medium_lod", "high_lod"];
            for (var round = 0; round < 20; round++)
            {
                var assetId = Guid.NewGuid();
                await Task.WhenAll(names.Select((name, index) => Task.Run(() => cache.WriteAsync(
                    assetId,
                    new SecondLifeMeshBlockSet([1, 2, 3], new Dictionary<string, byte[]> { [name] = [(byte)index] }),
                    CancellationToken.None))));

                var read = await cache.TryReadAsync(assetId, CancellationToken.None);
                Assert.NotNull(read);
                Assert.Equal(names.Order(), read.Blocks.Keys.Order());
            }

            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ADamagedEntryIsAMissAndIsDeleted()
    {
        var directory = Path.Combine(Path.GetTempPath(), "fopslop-mesh-blocks-" + Guid.NewGuid().ToString("N"));
        try
        {
            var assetId = Guid.NewGuid();
            var blockSet = new SecondLifeMeshBlockSet([1, 2, 3, 4], new Dictionary<string, byte[]> { ["high_lod"] = [5, 6] });
            await new MeshBlockDiskCache(directory).WriteAsync(assetId, blockSet, CancellationToken.None);
            var path = Path.Combine(directory, assetId.ToString("N") + ".meshblocks");
            var bytes = await File.ReadAllBytesAsync(path);
            // The name's length prefix follows the magic, the header and the count: an endless 7-bit number.
            bytes.AsSpan(8 + 4 + 4 + 4, 6).Fill(0xFF);
            await File.WriteAllBytesAsync(path, bytes);

            Assert.Null(await new MeshBlockDiskCache(directory).TryReadAsync(assetId, CancellationToken.None));
            Assert.False(File.Exists(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
