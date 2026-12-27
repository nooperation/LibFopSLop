using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class TakingObjectsTests
    {
        private const ObjectFlags Mine = ObjectFlags.CanMove | ObjectFlags.CanCopy | ObjectFlags.OwnedByYou;
        private const ObjectDeRezDestination Take = ObjectDeRezDestination.TakeIntoAgentInventory;
        private const ObjectDeRezDestination Copy = ObjectDeRezDestination.AcquireToAgentInventory;
        private const ObjectDeRezDestination Trash = ObjectDeRezDestination.Trash;

        [Fact]
        public void OrdinaryObjectsAreTakenCopiedAndDeletedWithoutAQuestion()
        {
            Assert.Null(MainViewModel.DescribeRemovalQuestion([Mine], Take, "Chair"));
            Assert.Null(MainViewModel.DescribeRemovalQuestion([Mine, Mine], Take, "2 objects"));
            Assert.Null(MainViewModel.DescribeRemovalQuestion([Mine], Trash, "Chair"));
            Assert.Null(MainViewModel.DescribeRemovalQuestion([ObjectFlags.None], Copy, "Chair"));
            Assert.Null(MainViewModel.DescribeRemovalQuestion([Mine & ~ObjectFlags.CanCopy], Take, "Chair"));
        }

        [Theory]
        [InlineData(Mine & ~ObjectFlags.CanMove, Take)]
        [InlineData(Mine & ~ObjectFlags.OwnedByYou, Take)]
        [InlineData(Mine & ~ObjectFlags.CanMove, Trash)]
        [InlineData(Mine & ~ObjectFlags.CanCopy, Trash)]
        [InlineData(Mine & ~ObjectFlags.OwnedByYou, Trash)]
        public void WhatSpeaksAgainstItIsAsked(ObjectFlags flags, ObjectDeRezDestination destination)
        {
            var question = MainViewModel.DescribeRemovalQuestion([flags], destination, "Chair");
            Assert.NotNull(question);
            Assert.Contains("Chair", question.Value.Title, StringComparison.Ordinal);
            Assert.Contains("This object", question.Value.Text, StringComparison.Ordinal);
        }

        [Fact]
        public void UnknownObjectsAndDeletingSeveralAreAsked()
        {
            Assert.NotNull(MainViewModel.DescribeRemovalQuestion([null], Take, "Chair"));
            Assert.NotNull(MainViewModel.DescribeRemovalQuestion([Mine, Mine], Trash, "2 objects"));
        }

        [Fact]
        public void ItemsAreToldApartByNameAndTrash()
        {
            var watch = new ObjectArrivalWatch();
            var chair = watch.Expect(["Chair"], 1, intoTrash: false);
            var tables = watch.Expect(["Table"], 2, intoTrash: false);
            var deleted = watch.Expect(["Chair"], 1, intoTrash: true);

            Assert.Null(watch.Arrive(Item("Lamp"), intoTrash: false));
            Assert.Null(watch.Arrive(Item("Chair", assetType: 7), intoTrash: false));
            Assert.Same(deleted, watch.Arrive(Item("Chair"), intoTrash: true));
            Assert.Same(chair, watch.Arrive(Item("Chair"), intoTrash: false));
            Assert.Null(watch.Arrive(Item("Chair"), intoTrash: false));

            var first = Item("Table");
            Assert.Same(tables, watch.Arrive(first, intoTrash: false));
            Assert.Null(watch.Arrive(first, intoTrash: false));
            Assert.Equal(1, tables.Missing);
            Assert.Same(tables, watch.Arrive(Item("Table"), intoTrash: false));
            Assert.Equal(0, tables.Missing);
        }

        [Fact]
        public void AnOrderWithoutNamesTakesWhatNobodyElseWaitsFor()
        {
            var watch = new ObjectArrivalWatch();
            var unnamed = watch.Expect([], 1, intoTrash: false);
            var chair = watch.Expect(["Chair"], 1, intoTrash: false);
            Assert.Same(chair, watch.Arrive(Item("Chair"), intoTrash: false));
            Assert.Same(unnamed, watch.Arrive(Item("Lamp"), intoTrash: false));
            var forgotten = watch.Expect([], 1, intoTrash: false);
            watch.Forget(forgotten);
            Assert.Null(watch.Arrive(Item("Lamp"), intoTrash: false));
        }

        [Fact]
        public void WhatDidNotComeIsTold()
        {
            Assert.Equal("No copy of Chair has come into your inventory. You may not be allowed to copy it.", MainViewModel.DescribeMissing(Copy, "Chair", 1, 1, 1));
            Assert.Equal("The region has not deleted Chair. You may not be allowed to do that here.", MainViewModel.DescribeMissing(Trash, "Chair", 1, 1, 1));
            Assert.Equal("The region has not given you Chair. You may not be allowed to do that here.", MainViewModel.DescribeMissing(Take, "Chair", 1, 1, 1));
            Assert.Equal("This object left the region, but nothing has come into your inventory yet. Look there again in a while.", MainViewModel.DescribeMissing(Take, "this object", 1, 1, 0));
            Assert.Null(MainViewModel.DescribeMissing(Trash, "Chair", 1, 1, 0));
        }

        [Fact]
        public void EveryObjectOfAnItemFindsItsOldPlace()
        {
            MainViewModel.RemovedPlace At(float x, float y, float z) => new(new Vector3(x, y, z), Quaternion.Identity);
            MainViewModel.RemovedPlace[] places = [At(100, 100, 30), At(102, 101, 30), At(100, 104, 33)];

            // Arranged alike, elsewhere and in another order, a little off
            Vector3[] roots = [new(50.1f, 24, 23), new(50, 20, 20.05f), new(52, 21, 20)];
            Assert.Equal([(0, 2), (1, 0), (2, 1)], MainViewModel.MatchPlaces(roots, places));
            Assert.Equal([(0, 0)], MainViewModel.MatchPlaces([new(1, 2, 3)], [places[0]]));
            Assert.Empty(MainViewModel.MatchPlaces([roots[0]], places));
        }

        private static InventoryItemNotifiedEvent Item(string name, int assetType = 6)
        {
            return new InventoryItemNotifiedEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, 0, Guid.Empty, false) { Name = name, AssetType = assetType };
        }
    }
}
