using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventoryGalleryLayoutTests
{
    private static readonly Guid Picture = Guid.NewGuid();

    [Fact]
    public void CombinationPutsThumbnailRowsInTheGalleryAndTheRestInTheList()
    {
        var rows = SampleRows();
        var list = new List<InventoryTreeNodeViewModel>();
        var tiles = new List<InventoryTreeNodeViewModel>();

        InventoryGalleryLayout.Split(rows, InventoryFolderViewMode.Combination, list, tiles);

        // FILTER_ONLY_THUMBNAILS in the gallery, FILTER_EXCLUDE_THUMBNAILS in the list; folders count too. The list keeps
        // the folder's (already sorted) row order.
        Assert.Equal(["Album", "Hat"], tiles.Select(row => row.Name));
        Assert.Equal(["Boxes", "Trash", "Clothing", "Note", "Apple"], list.Select(row => row.Name));
    }

    [Fact]
    public void GalleryTilesEveryRowInTheOfficialOrder()
    {
        var rows = SampleRows();
        var list = new List<InventoryTreeNodeViewModel>();
        var tiles = new List<InventoryTreeNodeViewModel>();

        InventoryGalleryLayout.Split(rows, InventoryFolderViewMode.Gallery, list, tiles);

        // compareGalleryItem: system folders, Trash, other folders by name, then items with a thumbnail before the
        // default images, each by name.
        Assert.Empty(list);
        Assert.Equal(["Clothing", "Trash", "Album", "Boxes", "Hat", "Apple", "Note"], tiles.Select(row => row.Name));
    }

    [Fact]
    public void ListKeepsEveryRowInItsOrder()
    {
        var rows = SampleRows();
        var list = new List<InventoryTreeNodeViewModel>();
        var tiles = new List<InventoryTreeNodeViewModel>();

        InventoryGalleryLayout.Split(rows, InventoryFolderViewMode.List, list, tiles);

        Assert.Empty(tiles);
        Assert.Equal(rows.Select(row => row.Name), list.Select(row => row.Name));
    }

    [Fact]
    public void ThumbnailChangesMoveARowBetweenPanes()
    {
        var hat = Item("Hat", Picture);
        var rows = new List<InventoryTreeNodeViewModel> { hat };
        var list = new List<InventoryTreeNodeViewModel>();
        var tiles = new List<InventoryTreeNodeViewModel>();

        Assert.True(hat.SetThumbnail(null));
        InventoryGalleryLayout.Split(rows, InventoryFolderViewMode.Combination, list, tiles);
        Assert.Equal([hat], list);
        Assert.False(hat.SetThumbnail(null));

        hat.SetThumbnail(Picture);
        InventoryGalleryLayout.Split(rows, InventoryFolderViewMode.Combination, list, tiles);
        Assert.Equal([hat], tiles);
        Assert.Equal(Picture, hat.Item!.ThumbnailId);
    }

    [Fact]
    public void TilesLoadTheirThumbnailOncePerIdWhileARowShowsThem()
    {
        var requests = new List<(Guid Id, CancellationToken Token)>();
        var pending = new TaskCompletionSource<global::Avalonia.Media.Imaging.Bitmap?>();
        var hat = Item("Hat", Picture);
        var tile = new InventoryGalleryTileViewModel(hat, (id, token) =>
        {
            requests.Add((id, token));
            return pending.Task;
        });

        // Not realized: nothing loads.
        tile.RefreshThumbnail();
        Assert.Empty(requests);

        // Two rows overlap during a re-cut: one request, and the first row leaving keeps the tile on screen.
        tile.AddScreenReference();
        tile.AddScreenReference();
        Assert.Single(requests);
        tile.RemoveScreenReference();
        Assert.True(tile.IsOnScreen);
        Assert.False(requests[0].Token.IsCancellationRequested);

        // The last row leaving cancels the pending load.
        tile.RemoveScreenReference();
        Assert.False(tile.IsOnScreen);
        Assert.True(requests[0].Token.IsCancellationRequested);

        // A failed load (null bitmap) is not retried while the tile stays realized; a new thumbnail id is.
        tile.AddScreenReference();
        Assert.Equal(2, requests.Count);
        pending.SetResult(null);
        tile.RefreshThumbnail();
        Assert.Equal(2, requests.Count);
        Assert.True(tile.ShowsGlyph);
        hat.SetThumbnail(Guid.NewGuid());
        tile.RefreshThumbnail();
        Assert.Equal(3, requests.Count);
    }

    [Fact]
    public void TilesWithoutAThumbnailNeverRequestOne()
    {
        var requests = 0;
        var tile = new InventoryGalleryTileViewModel(Item("Plain", null), (_, _) =>
        {
            requests++;
            return Task.FromResult<global::Avalonia.Media.Imaging.Bitmap?>(null);
        });

        tile.AddScreenReference();
        Assert.Equal(0, requests);
        Assert.True(tile.ShowsGlyph);
    }

    private static List<InventoryTreeNodeViewModel> SampleRows() =>
    [
        Folder("Album", -1, Picture),
        Folder("Boxes", -1, null),
        Folder("Trash", 14, null),
        Folder("Clothing", 5, null),
        Item("Note", null),
        Item("Hat", Picture),
        Item("Apple", null),
    ];

    private static InventoryTreeNodeViewModel Folder(string name, int preferredType, Guid? thumbnail) =>
        InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), Guid.NewGuid(), name, InventorySource.Personal, preferredType, thumbnailId: thumbnail);

    private static InventoryTreeNodeViewModel Item(string name, Guid? thumbnail) =>
        InventoryTreeNodeViewModel.ItemNode(
            null!,
            new InventoryItem(Guid.NewGuid(), Guid.NewGuid(), name, string.Empty, 7, 7, 0, thumbnail),
            InventorySource.Personal,
            isLink: false,
            linkId: Guid.Empty);
}
