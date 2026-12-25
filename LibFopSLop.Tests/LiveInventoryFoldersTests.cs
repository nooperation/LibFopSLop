using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class LiveInventoryFoldersTests
    {
        private static readonly Guid Root = Id(1);
        private static readonly Guid Clothing = Id(2);
        private static readonly Guid Shirts = Id(3);
        private static readonly Guid Trash = Id(4);
        private int _announced;

        private static Guid Id(int value) => Guid.Parse($"00000000-0000-0000-0000-{value:D12}");

        private LiveInventoryFolders Create() => new(
            new LoginInventory(Root,
            [
                new LoginInventoryFolder(Root, Guid.Empty, "My Inventory", 8, 10),
                new LoginInventoryFolder(Clothing, Root, "Clothing", 5, 20),
                new LoginInventoryFolder(Shirts, Clothing, "Shirts", -1, 3),
                new LoginInventoryFolder(Trash, Root, "Trash", 14, -1),
            ]),
            () => _announced++);

        private static InventoryFolder? Find(LiveInventoryFolders folders, Guid id) => folders.Snapshot().Folders.FirstOrDefault(folder => folder.Id == id);

        [Fact]
        public void StartsAsTheLoginListAndReturnsTheSameObjectUntilSomethingChanges()
        {
            var folders = Create();
            var first = folders.Snapshot();
            Assert.Equal(Root, first.RootId);
            Assert.Equal(4, first.Folders.Count);
            Assert.Null(Find(folders, Trash)!.Version);
            Assert.Same(first, folders.Snapshot());
            folders.SetVersions(new Dictionary<Guid, int> { [Clothing] = 21, [Id(99)] = 1 });
            Assert.NotSame(first, folders.Snapshot());
            Assert.Equal(21, Find(folders, Clothing)!.Version);
            Assert.Equal(4, folders.Snapshot().Folders.Count);
            Assert.Equal(0, _announced);
        }

        [Fact]
        public void AReadFolderAddsItsChildrenAndAnOlderAnswerChangesNothing()
        {
            var folders = Create();
            var clothing = new InventoryFolder(Clothing, Root, "Clothing", 5, 22);
            folders.Observe(new InventoryContents(clothing, [new InventoryFolder(Id(5), Clothing, "Hats", -1, 1)], [], []));
            Assert.Equal("Hats", Find(folders, Id(5))!.Name);
            Assert.Equal(22, Find(folders, Clothing)!.Version);
            folders.Observe(new InventoryContents(clothing with { Name = "Old name", Version = 21 }, [], [], []));
            Assert.Equal("Clothing", Find(folders, Clothing)!.Name);
        }

        [Fact]
        public void ANoticeKeepsWhatItDoesNotCarryAndMakesTheVersionsUnknown()
        {
            var folders = Create();
            folders.Put(new InventoryFolder(Shirts, Clothing, "Shirts", -1, 4, Id(50), true));
            folders.Notify(Shirts, Root, -1, "Blouses");
            Assert.Equal(new InventoryFolder(Shirts, Root, "Blouses", -1, null, Id(50), true), Find(folders, Shirts));
            Assert.Null(Find(folders, Root)!.Version);
            Assert.Null(Find(folders, Clothing)!.Version);
        }

        [Fact]
        public void AMovedFolderStaysMovedWhenAnAnswerFromBeforeArrives()
        {
            var folders = Create();
            folders.Move(Shirts, Trash);
            folders.Put(new InventoryFolder(Shirts, Clothing, "Shirts", -1, 3));
            Assert.Equal(Trash, Find(folders, Shirts)!.ParentId);
            Assert.True(folders.IsWithin(Shirts, Trash));
            folders.Put(new InventoryFolder(Shirts, Trash, "Shirts", -1, 3));
            folders.Put(new InventoryFolder(Shirts, Clothing, "Shirts", -1, 3));
            Assert.Equal(Clothing, Find(folders, Shirts)!.ParentId);
            Assert.False(folders.IsWithin(Shirts, Trash));
        }

        [Fact]
        public void RemovingAFolderTakesWhatIsBelowItButNeverTheRoot()
        {
            var folders = Create();
            folders.Remove([Id(77), Clothing, Root]);
            Assert.Equal([Root, Trash], folders.Snapshot().Folders.Select(folder => folder.Id));
        }

        [Fact]
        public void AnnouncesOnceUntilTheListIsReadAgain()
        {
            var folders = Create();
            folders.Notify(Id(5), Root, -1, "One");
            folders.Notify(Id(6), Root, -1, "Two");
            Assert.Equal(1, _announced);
            folders.Snapshot();
            folders.Remove([Id(5)]);
            Assert.Equal(2, _announced);
            folders.Snapshot();
            folders.ForgetVersion(Clothing);
            Assert.Equal(2, _announced);
            folders.SetThumbnail(Clothing, Id(60));
            Assert.Equal(3, _announced);
            Assert.Equal(Id(60), Find(folders, Clothing)!.ThumbnailId);
        }
    }
}
