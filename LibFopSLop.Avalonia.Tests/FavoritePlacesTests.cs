using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class FavoritePlacesTests
    {
        private static readonly Guid s_folder = Guid.NewGuid();

        [Fact]
        public void LandmarksAndLinksToThemAreListedByNameOnce()
        {
            var beach = Item("beach", 3);
            var club = Item("Club", 3);
            var contents = new InventoryContents(
                new InventoryFolder(s_folder, Guid.NewGuid(), "Favorites", 23, 4),
                [],
                [club, Item("A notecard", 7), beach],
                [Link(Item("Attic", 3)), Link(beach), Link(null)]);

            Assert.Equal(["Attic", "beach", "Club"], MainViewModel.CollectFavoritePlaces(contents).Select(place => place.Name));
        }

        [Fact]
        public void APlaceKnowsWhetherOnlyALinkToItLiesInTheFolder()
        {
            var own = Item("Beach", 3);
            var link = Link(Item("Club", 3));
            var contents = new InventoryContents(new InventoryFolder(s_folder, Guid.NewGuid(), "Favorites", 23, 4), [], [own], [link, Link(own)]);

            Assert.Equal(
                [new FavoritePlace(own.Id, own.Name, own.Description), new FavoritePlace(link.TargetId, "Club", link.Item!.Description, link.Id)],
                MainViewModel.CollectFavoritePlaces(contents));
        }

        private static InventoryItem Item(string name, int assetType)
        {
            return new InventoryItem(Guid.NewGuid(), s_folder, name, name + ", Region (1, 2, 3)", assetType, assetType, 0, null, false);
        }

        private static InventoryLink Link(InventoryItem? target)
        {
            return new InventoryLink(Guid.NewGuid(), s_folder, "link", string.Empty, target?.Id ?? Guid.NewGuid(), false, target, null);
        }
    }
}
