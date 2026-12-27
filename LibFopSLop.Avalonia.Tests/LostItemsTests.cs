using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class LostItemsTests
    {
        [Theory]
        [InlineData(1, "An item of yours was in no inventory folder: \"Chair 1\". It is now in Lost And Found.")]
        [InlineData(2, "2 items of yours were in no inventory folder: \"Chair 1\", \"Chair 2\". They are now in Lost And Found.")]
        [InlineData(5, "5 items of yours were in no inventory folder: \"Chair 1\", \"Chair 2\", \"Chair 3\" and 2 more. They are now in Lost And Found.")]
        public void TheMessageNamesAFew(int count, string expected)
        {
            var items = Enumerable.Range(1, count).Select(static number => new InventoryItem(Guid.NewGuid(), Guid.Empty, $"Chair {number}", string.Empty, 6, 6, 0)).ToArray();
            Assert.Equal(expected, MainViewModel.DescribeLostItems(items));
        }
    }
}
