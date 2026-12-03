using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventoryCacheServiceTests
{
    [Fact]
    public async Task CachedFolderRoundTripsAndRequiresTheExactFolderVersion()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"fopslop-cache-{Guid.NewGuid():D}");
        try
        {
            var agentId = Guid.NewGuid();
            var folderId = Guid.NewGuid();
            var targetId = Guid.NewGuid();
            var target = new InventoryItem(
                targetId,
                folderId,
                "Red Shirt",
                "A shirt",
                5,
                18,
                0)
            {
                AssetId = Guid.NewGuid(),
                CreatorId = Guid.NewGuid(),
                OwnerId = agentId,
                OwnerMask = 0x7FFF,
            };
            var link = new InventoryLink(
                Guid.NewGuid(),
                folderId,
                "Worn Shirt",
                string.Empty,
                targetId,
                IsFolderLink: false,
                target,
                Folder: null);

            var cache = new InventoryCacheService(directory);
            await cache.EnsureLoadedAsync(agentId, CancellationToken.None);
            cache.Store(new InventoryContents(
                new InventoryFolder(folderId, Guid.Empty, "Clothing", 5, Version: 12),
                Folders: [],
                Items: [target],
                Links: [link]));
            await cache.SaveAsync(CancellationToken.None);

            var reloaded = new InventoryCacheService(directory);
            await reloaded.EnsureLoadedAsync(agentId, CancellationToken.None);

            Assert.True(reloaded.TryGetCachedFolder(folderId, 12, out var items, out var links));
            Assert.Equal("Red Shirt", Assert.Single(items).Name);
            var cachedLink = Assert.Single(links);
            Assert.Equal("Worn Shirt", cachedLink.Name);
            Assert.Equal("Red Shirt", cachedLink.Item?.Name);
            Assert.True(reloaded.TryGetItem(targetId, out var cachedItem));
            Assert.Equal(target.AssetId, cachedItem.AssetId);
            Assert.Equal(target.OwnerMask, cachedItem.OwnerMask);

            Assert.False(reloaded.TryGetCachedFolder(folderId, 13, out _, out _));
            Assert.False(reloaded.TryGetCachedFolder(folderId, null, out _, out _));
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
    public async Task AnItemRememberedWithoutItsFolderIsAvailableForLinkResolution()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"fopslop-cache-{Guid.NewGuid():D}");
        try
        {
            var cache = new InventoryCacheService(directory);
            var item = new InventoryItem(
                Guid.NewGuid(),
                Guid.NewGuid(),
                "Gesture",
                string.Empty,
                21,
                20,
                0);

            cache.RememberItem(item);

            Assert.True(cache.TryGetItem(item.Id, out var cached));
            Assert.Equal(21, cached.AssetType);
            await Task.CompletedTask;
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
