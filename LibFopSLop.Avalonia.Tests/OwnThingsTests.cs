using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class OwnThingsTests
    {
        private static readonly Guid s_root = Guid.NewGuid();

        [Fact]
        public void WhatCanBeReadComesFirst()
        {
            var objects = Folder("Objects", 6);
            var landmarks = Folder("Landmarks", 3);
            var notecards = Folder("Notecards", 7);
            var deeper = Folder("Old notecards", 7) with { ParentId = notecards.Id };
            var skeleton = new InventorySkeleton(s_root, [new InventoryFolder(s_root, Guid.Empty, "My Inventory", 8, 1), objects, deeper, landmarks, notecards]);
            Assert.Equal([notecards, landmarks], OwnThings.FirstFolders(skeleton));
            Assert.Equal([landmarks, notecards, objects], OwnThings.FoldersIn(skeleton, s_root));
            Assert.Equal([deeper], OwnThings.FoldersIn(skeleton, notecards.Id));
            Assert.Equal([(notecards, string.Empty), (deeper, "Notecards")], OwnThings.FindFolders(skeleton, "note"));
            Assert.Empty(OwnThings.FindFolders(skeleton, "inventory"));
        }

        [Fact]
        public void NewestFirstAndLinksAsTheirTargets()
        {
            var old = Item("Rules", 10);
            var fresh = Item("Club rules", 30);
            var linked = Item("House", 20) with { Description = "the rules of the house" };
            var other = Item("Poem", 40);
            var contents = new InventoryContents(Folder("Notecards", 7), [], [old, fresh, other],
            [
                new InventoryLink(Guid.NewGuid(), s_root, "House", string.Empty, linked.Id, false, linked, null),
                new InventoryLink(Guid.NewGuid(), s_root, "Rules", string.Empty, old.Id, false, old, null),
                new InventoryLink(Guid.NewGuid(), s_root, "Gone", string.Empty, Guid.NewGuid(), false, null, null),
            ]);
            Assert.Equal([fresh, linked, old], OwnThings.ItemsOf(contents, "rules"));
            Assert.Equal(4, OwnThings.ItemsOf(contents, string.Empty).Count);
        }

        [Fact]
        public void ItemsAreFoundInAllFoldersButNotInTheTrash()
        {
            var notecards = Folder("Notecards", 7);
            var club = Folder("Club", -1) with { ParentId = notecards.Id };
            var trash = Folder("Trash", 14);
            var thrownAway = Folder("Old club", -1) with { ParentId = trash.Id };
            var skeleton = new InventorySkeleton(s_root, [new InventoryFolder(s_root, Guid.Empty, "My Inventory", 8, 1), notecards, club, trash, thrownAway]);
            var old = Item("Rules of the club", 10) with { ParentId = club.Id };
            var fresh = Item("Club rules", 30) with { ParentId = s_root };
            var described = Item("House", 40) with { ParentId = notecards.Id, Description = "the rules of a club" };
            var other = Item("Club poem", 50) with { ParentId = club.Id };
            var gone = Item("Club rules 1", 60) with { ParentId = thrownAway.Id };
            using var cache = new InventoryCacheService(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
            foreach (var item in new[] { old, fresh, described, other, gone })
            {
                cache.RememberItem(item);
            }

            Assert.Equal([(fresh, string.Empty), (old, "Club"), (described, "Notecards")], OwnThings.FindItems(skeleton, cache, "club RULES"));
            Assert.Empty(OwnThings.FindItems(skeleton, cache, " "));
            Assert.Equal([(club, "Notecards")], OwnThings.FindFolders(skeleton, "club"));
        }

        [Fact]
        public void TheTrashIsKnownAtAnyDepthAndLinksInItDoNotCount()
        {
            var trash = Folder("Trash", 14);
            var thrownAway = Folder("Old", -1) with { ParentId = trash.Id };
            var outfit = Folder("Evening", 47);
            var worn = Folder("Current Outfit", 46);
            var skeleton = new InventorySkeleton(s_root, [new InventoryFolder(s_root, Guid.Empty, "My Inventory", 8, 1), trash, thrownAway, outfit, worn]);
            Assert.True(OwnThings.IsInTrash(skeleton, trash.Id));
            Assert.True(OwnThings.IsInTrash(skeleton, thrownAway.Id));
            Assert.False(OwnThings.IsInTrash(skeleton, outfit.Id));

            var hat = Item("Hat", 10);
            using var cache = new InventoryCacheService(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
            foreach (var folder in new[] { outfit, thrownAway, worn })
            {
                cache.Store(new InventoryContents(folder, [], [], [new InventoryLink(Guid.NewGuid(), folder.Id, "Hat", string.Empty, hat.Id, false, null, null)]), InventorySource.Personal);
            }

            Assert.Equal(["Evening"], OwnThings.FoldersLinkingTo(skeleton, cache, hat.Id));
            Assert.Empty(OwnThings.FoldersLinkingTo(skeleton, cache, Guid.NewGuid()));
        }

        [Theory]
        [InlineData(7, 0x7FFFFFFFu, true)]
        [InlineData(7, null, true)]
        [InlineData(7, 0x8000u, false)]
        [InlineData(2, 0x7FFFFFFFu, false)]
        public void OnlyWhatMayBeChangedCanHaveAnotherName(int assetType, uint? mask, bool expected) =>
            Assert.Equal(expected, OwnThings.CanRename(Item("Hat", 10) with { AssetType = assetType, OwnerMask = mask }));

        [Fact]
        public void TheLinkAfterAcceptingLeadsToTheItem()
        {
            var id = Guid.NewGuid();
            Assert.Equal(id, OwnThings.ItemOf($"secondlife:///app/inventory/{id:D}/select?name=Club%20rules"));
            Assert.Null(OwnThings.ItemOf($"secondlife:///app/agent/{id:D}/about"));
            Assert.Null(OwnThings.ItemOf("secondlife:///app/inventory/show"));
            Assert.Null(OwnThings.ItemOf("https://example.com/"));
        }

        [Theory]
        [InlineData("(No Description)", "")]
        [InlineData("none", "")]
        [InlineData(null, "")]
        [InlineData(" Nonesuch ", "Nonesuch")]
        [InlineData("(with sleeves)", "(with sleeves)")]
        public void AnEmptyDescriptionIsNotShown(string? description, string expected) => Assert.Equal(expected, OwnThings.DescriptionOf(description));

        private static InventoryFolder Folder(string name, int type) => new(Guid.NewGuid(), s_root, name, type, 1);

        private static InventoryItem Item(string name, uint created) => new(Guid.NewGuid(), s_root, name, string.Empty, 7, 7, 0) { CreatedAt = created };
    }
}
