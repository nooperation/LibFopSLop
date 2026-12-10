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
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
