using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventoryCacheLinkTests
{
    [Fact]
    public void FindLinksToReturnsCachedItemAndFolderLinksByTargetKind()
    {
        var cache = new InventoryCacheService(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var folder = new InventoryFolder(Guid.NewGuid(), Guid.NewGuid(), "Links", -1, 7);
        var itemTarget = new InventoryItem(Guid.NewGuid(), Guid.NewGuid(), "Target", string.Empty, 7, 7, 0);
        var folderTarget = new InventoryFolder(Guid.NewGuid(), Guid.NewGuid(), "Target folder", -1, 3);
        var itemLink = new InventoryLink(Guid.NewGuid(), folder.Id, "Target", string.Empty, itemTarget.Id, false, itemTarget, null);
        var folderLink = new InventoryLink(Guid.NewGuid(), folder.Id, "Target folder", string.Empty, folderTarget.Id, true, null, folderTarget);
        cache.Store(
            new InventoryContents(folder, [], [itemTarget], [itemLink, folderLink]),
            InventorySource.Personal);

        var itemLinks = cache.FindLinksTo(itemTarget.Id, isFolderLink: false, InventorySource.Personal);
        var folderLinks = cache.FindLinksTo(folderTarget.Id, isFolderLink: true, InventorySource.Personal);

        Assert.Equal(itemLink.Id, Assert.Single(itemLinks).Id);
        Assert.Equal(folderLink.Id, Assert.Single(folderLinks).Id);
        Assert.Empty(cache.FindLinksTo(itemTarget.Id, isFolderLink: true, InventorySource.Personal));
    }
}
