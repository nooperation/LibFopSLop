using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldHoverTipTests
    {
        [Fact]
        public void SalePriceIsAPrefixLikeTheOfficialTooltip()
        {
            Assert.Equal("L$500: Chair", MainViewModel.ComposeObjectHoverTip("Chair", forSale: true, salePrice: 500));
            Assert.Equal("Chair", MainViewModel.ComposeObjectHoverTip("Chair", forSale: false, salePrice: 0));
            Assert.Equal("Chair", MainViewModel.ComposeObjectHoverTip("Chair", forSale: true, salePrice: 0));
        }

        [Fact]
        public void EmptyNamesUseTheOfficialNoNameLabel()
        {
            Assert.Equal("(no name)", MainViewModel.ComposeObjectHoverTip(null, forSale: false, salePrice: 0));
            Assert.Equal("(no name)", MainViewModel.ComposeObjectHoverTip("  ", forSale: false, salePrice: 0));
        }

        [Fact]
        public void LandTipsShowTheParcelAndOwner()
        {
            Assert.Equal(
                "Land: My Parcel\nOwner: Alice",
                MainViewModel.ComposeLandHoverTip("My Parcel", "Alice", groupOwned: false, publicOwner: false));
            Assert.Equal(
                "Land: Group Land\nOwner: Builders (Group)",
                MainViewModel.ComposeLandHoverTip("Group Land", "Builders", groupOwned: true, publicOwner: false));
            Assert.Equal(
                "Land: \nOwner: Public",
                MainViewModel.ComposeLandHoverTip(null, null, groupOwned: false, publicOwner: true));
        }
    }
}
