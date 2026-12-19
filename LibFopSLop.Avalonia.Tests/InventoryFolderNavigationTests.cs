using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class InventoryFolderNavigationTests
    {
        private static readonly Guid A = Guid.NewGuid();
        private static readonly Guid B = Guid.NewGuid();
        private static readonly Guid C = Guid.NewGuid();

        [Fact]
        public void TheFirstRootLeavesNoHistory()
        {
            var navigation = new InventoryFolderNavigation();

            Assert.True(navigation.ChangeRoot(A));

            Assert.Equal(A, navigation.Current);
            Assert.False(navigation.CanGoBack);
            Assert.False(navigation.CanGoForward);
        }

        [Fact]
        public void ChangingToTheSameRootDoesNothing()
        {
            var navigation = new InventoryFolderNavigation();
            navigation.ChangeRoot(A);

            Assert.False(navigation.ChangeRoot(A));
            Assert.Empty(navigation.Backward);
        }

        [Fact]
        public void BackAndForwardMoveTheRootBetweenTheStacks()
        {
            var navigation = new InventoryFolderNavigation();
            navigation.ChangeRoot(A);
            navigation.ChangeRoot(B);
            navigation.ChangeRoot(C);

            Assert.True(navigation.GoBack());
            Assert.Equal(B, navigation.Current);
            Assert.True(navigation.GoBack());
            Assert.Equal(A, navigation.Current);
            Assert.False(navigation.CanGoBack);
            Assert.False(navigation.GoBack());

            Assert.True(navigation.GoForward());
            Assert.Equal(B, navigation.Current);
            Assert.True(navigation.GoForward());
            Assert.Equal(C, navigation.Current);
            Assert.False(navigation.CanGoForward);
        }

        [Fact]
        public void ChangingTheRootKeepsTheForwardStackLikeTheOfficialPanel()
        {
            // LLInventorySingleFolderPanel::changeFolderRoot pushes the old root and leaves mForwardFolders alone.
            var navigation = new InventoryFolderNavigation();
            navigation.ChangeRoot(A);
            navigation.ChangeRoot(B);
            navigation.GoBack();

            navigation.ChangeRoot(C);

            Assert.Equal([A], navigation.Backward);
            Assert.Equal([B], navigation.Forward);
            Assert.True(navigation.CanGoForward);
        }

        [Fact]
        public void AStackWhoseTopIsTheCurrentRootIsNotUsable()
        {
            // isBackwardAvailable / isForwardAvailable also require the top to differ from the current root.
            var navigation = new InventoryFolderNavigation();
            navigation.ChangeRoot(A);
            navigation.ChangeRoot(B);
            navigation.GoBack();
            navigation.ChangeRoot(B);

            Assert.Equal(B, navigation.Current);
            Assert.Equal([B], navigation.Forward);
            Assert.False(navigation.CanGoForward);
            Assert.True(navigation.CanGoBack);
        }

        [Fact]
        public void ClearingTheHistoryKeepsTheRoot()
        {
            var navigation = new InventoryFolderNavigation();
            navigation.ChangeRoot(A);
            navigation.ChangeRoot(B);

            navigation.ClearHistory();

            Assert.Equal(B, navigation.Current);
            Assert.False(navigation.CanGoBack);
        }

        [Fact]
        public void ForgettingAFolderRemovesItFromBothStacks()
        {
            var navigation = new InventoryFolderNavigation();
            navigation.ChangeRoot(A);
            navigation.ChangeRoot(B);
            navigation.ChangeRoot(C);
            navigation.GoBack();

            navigation.Forget(A);
            navigation.Forget(C);

            Assert.Empty(navigation.Backward);
            Assert.Empty(navigation.Forward);
            Assert.Equal(B, navigation.Current);
        }
    }
}
