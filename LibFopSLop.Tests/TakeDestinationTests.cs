using LibFopSLop.Client;

namespace LibFopSLop.Tests
{
    public sealed class TakeDestinationTests
    {
        private static readonly Guid s_root = Guid.NewGuid();
        private static readonly InventoryFolder s_objects = Folder(s_root, 6);
        private static readonly InventoryFolder s_trash = Folder(s_root, 14);
        private static readonly InventoryFolder s_inbox = Folder(s_root, 50);
        private static readonly InventoryFolder s_furniture = Folder(s_root, -1);
        private static readonly InventoryFolder s_chairs = Folder(s_furniture.Id, -1);
        private static readonly InventoryFolder s_thrownAway = Folder(s_trash.Id, -1);
        private static readonly InventoryFolder s_received = Folder(s_inbox.Id, -1);
        private static readonly InventorySkeleton s_inventory = new(s_root, [s_objects, s_trash, s_inbox, s_furniture, s_chairs, s_thrownAway, s_received]);

        [Fact]
        public void AnObjectGoesBackToTheFolderItCameFrom()
        {
            Assert.Equal(s_chairs.Id, TakeDestination.ForTaking([s_chairs.Id], s_inventory));
            Assert.Equal(s_chairs.Id, TakeDestination.ForTaking([s_chairs.Id, Guid.Empty, s_chairs.Id], s_inventory));
            Assert.Equal(s_root, TakeDestination.ForTaking([s_root], s_inventory));
        }

        [Fact]
        public void ItGoesToObjectsWhenThatFolderIsUnknownGoneOrNotOne()
        {
            foreach (var sources in new Guid[][] { [], [Guid.Empty], [Guid.NewGuid()], [s_chairs.Id, s_furniture.Id], [s_trash.Id], [s_thrownAway.Id], [s_received.Id] })
            {
                Assert.Equal(s_objects.Id, TakeDestination.ForTaking(sources, s_inventory));
            }
        }

        [Fact]
        public void CopiesGoToObjectsAndDeletedOnesToTrash()
        {
            Assert.Equal(s_objects.Id, TakeDestination.ForCopies(s_inventory));
            Assert.Equal(s_trash.Id, TakeDestination.ForDeleting(s_inventory));
            Assert.Null(TakeDestination.ForDeleting(new InventorySkeleton(s_root, [s_thrownAway])));
        }

        [Fact]
        public void FoldersThatHoldEachOtherEndTheSearch()
        {
            var first = Guid.NewGuid();
            var second = Guid.NewGuid();
            var inventory = new InventorySkeleton(s_root, [s_objects, Folder(second, -1, first), Folder(first, -1, second)]);
            Assert.Equal(s_objects.Id, TakeDestination.ForTaking([first], inventory));
        }

        private static InventoryFolder Folder(Guid parent, int type, Guid? id = null) => new(id ?? Guid.NewGuid(), parent, "Folder", type, 1);
    }
}
