using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests;

public sealed class AssetDiskCacheTests
{
    [Fact]
    public async Task ARemovedAssetIsDownloadedAgain()
    {
        var folder = Path.Combine(Path.GetTempPath(), "fopslop-asset-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var cache = new AssetDiskCache(new AssetCacheOptions { DirectoryPath = folder }, static _ => { });
            var (id, other) = (Guid.NewGuid(), Guid.NewGuid());
            cache.Remove(ViewerAssetType.Texture, id);
            var downloads = 0;
            Task<byte[]> DownloadAsync(CancellationToken token)
            {
                downloads++;
                return Task.FromResult(new[] { (byte)downloads });
            }

            await cache.GetOrDownloadAsync(ViewerAssetType.Texture, id, DownloadAsync, CancellationToken.None);
            await cache.GetOrDownloadAsync(ViewerAssetType.Texture, other, DownloadAsync, CancellationToken.None);
            cache.Remove(ViewerAssetType.Texture, id);

            Assert.Equal([3], await cache.GetOrDownloadAsync(ViewerAssetType.Texture, id, DownloadAsync, CancellationToken.None));
            Assert.Equal([2], await cache.GetOrDownloadAsync(ViewerAssetType.Texture, other, DownloadAsync, CancellationToken.None));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task AnUnusableFolderIsAMissAndTheAssetIsDownloaded()
    {
        // The cache folder's path is a file, so it can be neither created nor listed.
        var blocked = Path.Combine(Path.GetTempPath(), "fopslop-asset-cache-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(blocked, "not a folder");
        try
        {
            var reports = new List<AssetCacheDiagnosticEvent>();
            using var cache = new AssetDiskCache(new AssetCacheOptions { DirectoryPath = blocked }, reports.Add);
            var downloads = 0;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var bytes = await cache.GetOrDownloadAsync(
                    ViewerAssetType.Texture,
                    Guid.NewGuid(),
                    _ =>
                    {
                        downloads++;
                        return Task.FromResult(new byte[] { 1, 2, 3 });
                    },
                    CancellationToken.None);
                Assert.Equal([1, 2, 3], bytes);
            }

            Assert.Equal(2, downloads);
            Assert.NotEmpty(reports);
        }
        finally
        {
            File.Delete(blocked);
        }
    }

    [Fact]
    public async Task AFileOfTheOldLayoutIsTakenOver()
    {
        var folder = Path.Combine(Path.GetTempPath(), "fopslop-asset-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (id, foreign) = (Guid.NewGuid(), Guid.NewGuid());
            Directory.CreateDirectory(Path.Combine(folder, "v1"));
            var path = Path.Combine(folder, "v1", $"txtr_tga-{id:N}.asset");
            await File.WriteAllBytesAsync(path, [.. "LFASSET1"u8, .. new byte[32], 1, 2, 3], TestContext.Current.CancellationToken);
            await File.WriteAllBytesAsync(Path.Combine(folder, "v1", $"texture-{foreign:N}.asset"), new byte[50], TestContext.Current.CancellationToken);
            for (var start = 0; start < 2; start++)
            {
                using var cache = new AssetDiskCache(new AssetCacheOptions { DirectoryPath = folder }, static _ => { });
                Assert.Null(cache.TryRead(ViewerAssetType.Texture, id));
                Assert.Null(cache.TryRead(ViewerAssetType.Texture, foreign));
                Assert.Equal([1, 2, 3], cache.TryRead(ViewerAssetType.TextureTga, id));
                Assert.Single(Directory.GetFiles(Path.Combine(folder, "v1")));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
