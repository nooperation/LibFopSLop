using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventoryCachePersistenceTests
{
    [Fact]
    public async Task ABurstOfFolderStoresIsWrittenOnceAfterTheQuietPeriod()
    {
        var directory = NewDirectory();
        try
        {
            var agentId = Guid.NewGuid();
            var cache = new InventoryCacheService(directory, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(30));
            await cache.EnsureLoadedAsync(agentId, CancellationToken.None);
            var folderIds = new List<Guid>();
            for (var index = 0; index < 50; index++)
            {
                var folderId = Guid.NewGuid();
                folderIds.Add(folderId);
                cache.Store(Contents(folderId, version: index, $"Item {index}"), InventorySource.Personal);
            }

            Assert.Equal(0, cache.CompletedSaveCount);
            Assert.True(cache.HasUnsavedChanges);

            await WaitUntilAsync(() => cache.CompletedSaveCount >= 1, TimeSpan.FromSeconds(10));
            await Task.Delay(600);

            Assert.Equal(1, cache.CompletedSaveCount);
            Assert.False(cache.HasUnsavedChanges);

            var reloaded = new InventoryCacheService(directory);
            await reloaded.EnsureLoadedAsync(agentId, CancellationToken.None);
            for (var index = 0; index < folderIds.Count; index++)
            {
                Assert.True(reloaded.TryGetCachedFolder(folderIds[index], InventorySource.Personal, index, out var items, out _));
                Assert.Equal($"Item {index}", Assert.Single(items).Name);
            }
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task SustainedStoresStillSaveByTheMaximumDelay()
    {
        var directory = NewDirectory();
        try
        {
            var cache = new InventoryCacheService(directory, TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(600));
            await cache.EnsureLoadedAsync(Guid.NewGuid(), CancellationToken.None);
            var stores = 0;
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            while (stopwatch.Elapsed < TimeSpan.FromSeconds(2))
            {
                cache.Store(Contents(Guid.NewGuid(), version: 1, "Streaming"), InventorySource.Personal);
                stores++;
                await Task.Delay(50);
            }

            Assert.True(cache.CompletedSaveCount >= 1, "The maximum delay should force a save while stores keep arriving.");
            Assert.True(cache.CompletedSaveCount < stores / 2, $"{cache.CompletedSaveCount} saves for {stores} stores were not coalesced.");
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task FlushWritesPendingStoresAndSkipsWhenClean()
    {
        var directory = NewDirectory();
        try
        {
            var agentId = Guid.NewGuid();
            var folderId = Guid.NewGuid();
            var cache = new InventoryCacheService(directory, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
            await cache.EnsureLoadedAsync(agentId, CancellationToken.None);
            cache.Store(Contents(folderId, version: 3, "Hat"), InventorySource.Library);

            await cache.FlushAsync(CancellationToken.None);
            Assert.Equal(1, cache.CompletedSaveCount);
            await cache.FlushAsync(CancellationToken.None);
            Assert.Equal(1, cache.CompletedSaveCount);

            var reloaded = new InventoryCacheService(directory);
            await reloaded.EnsureLoadedAsync(agentId, CancellationToken.None);
            Assert.True(reloaded.TryGetCachedFolder(folderId, InventorySource.Library, 3, out var items, out _));
            Assert.Equal("Hat", Assert.Single(items).Name);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task DisposeFlushesPendingStores()
    {
        var directory = NewDirectory();
        try
        {
            var agentId = Guid.NewGuid();
            var folderId = Guid.NewGuid();
            var cache = new InventoryCacheService(directory, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
            await cache.EnsureLoadedAsync(agentId, CancellationToken.None);
            cache.Store(Contents(folderId, version: 9, "Boots"), InventorySource.Personal);

            cache.Dispose();

            Assert.Equal(1, cache.CompletedSaveCount);
            var reloaded = new InventoryCacheService(directory);
            await reloaded.EnsureLoadedAsync(agentId, CancellationToken.None);
            Assert.True(reloaded.TryGetCachedFolder(folderId, InventorySource.Personal, 9, out _, out _));
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task SnapshotListsAreIndependentOfLaterFolderChanges()
    {
        var directory = NewDirectory();
        try
        {
            var folderId = Guid.NewGuid();
            var cache = new InventoryCacheService(directory, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
            await cache.EnsureLoadedAsync(Guid.NewGuid(), CancellationToken.None);
            cache.Store(Contents(folderId, version: 1, "First"), InventorySource.Personal);

            var snapshot = cache.CaptureSnapshot();
            cache.RememberItemInFolder(
                folderId,
                new InventoryItem(Guid.NewGuid(), folderId, "Second", string.Empty, 7, 7, 0),
                InventorySource.Personal);

            Assert.NotNull(snapshot);
            Assert.Equal("First", Assert.Single(snapshot.Folders[folderId].Items).Name);
            Assert.Equal(2, cache.CaptureSnapshot()!.Folders[folderId].Items.Count);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task ConcurrentStoresDuringSavesKeepTheFileReadable()
    {
        var directory = NewDirectory();
        try
        {
            var agentId = Guid.NewGuid();
            var folderId = Guid.NewGuid();
            var cache = new InventoryCacheService(directory, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
            await cache.EnsureLoadedAsync(agentId, CancellationToken.None);
            cache.Store(Contents(folderId, version: 1, "Base"), InventorySource.Personal);

            var writer = Task.Run(() =>
            {
                for (var index = 0; index < 2000; index++)
                {
                    cache.RememberItemInFolder(
                        folderId,
                        new InventoryItem(Guid.NewGuid(), folderId, $"Added {index}", string.Empty, 7, 7, 0),
                        InventorySource.Personal);
                }
            });
            for (var index = 0; index < 20; index++)
            {
                await cache.SaveAsync(CancellationToken.None);
            }

            await writer;
            await cache.SaveAsync(CancellationToken.None);

            Assert.Equal(21, cache.CompletedSaveCount);
            var reloaded = new InventoryCacheService(directory);
            await reloaded.EnsureLoadedAsync(agentId, CancellationToken.None);
            Assert.True(reloaded.TryGetCachedFolder(folderId, InventorySource.Personal, 1, out var items, out _));
            Assert.Equal(2001, items.Count);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task TheCacheFileKeepsItsCamelCaseJsonFormatWithoutAByteOrderMark()
    {
        var directory = NewDirectory();
        try
        {
            var agentId = Guid.NewGuid();
            var cache = new InventoryCacheService(directory, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
            await cache.EnsureLoadedAsync(agentId, CancellationToken.None);
            cache.Store(Contents(Guid.NewGuid(), version: 2, "Format"), InventorySource.Personal);
            await cache.SaveAsync(CancellationToken.None);

            var path = Path.Combine(directory, $"inventory-cache-{agentId:D}.json");
            var bytes = await File.ReadAllBytesAsync(path);
            Assert.Equal((byte)'{', bytes[0]);
            var json = System.Text.Encoding.UTF8.GetString(bytes);
            Assert.StartsWith("{\"schemaVersion\":2,\"agentId\":", json, StringComparison.Ordinal);
            Assert.Contains("\"libraryFolders\":{}", json, StringComparison.Ordinal);
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    private static InventoryContents Contents(Guid folderId, int version, string itemName)
    {
        return new InventoryContents(
            new InventoryFolder(folderId, Guid.Empty, "Folder", 8, Version: version),
            Folders: [],
            Items: [new InventoryItem(Guid.NewGuid(), folderId, itemName, string.Empty, 7, 7, 0)],
            Links: []);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (condition() == false)
        {
            Assert.True(stopwatch.Elapsed < timeout, "Timed out waiting for the debounced save.");
            await Task.Delay(20);
        }
    }

    private static string NewDirectory()
    {
        return Path.Combine(Path.GetTempPath(), $"fopslop-cache-{Guid.NewGuid():D}");
    }

    private static void DeleteDirectory(string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
