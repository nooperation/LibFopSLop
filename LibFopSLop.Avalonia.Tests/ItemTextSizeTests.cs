using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ItemTextSizeTests
{
    [Fact]
    public void TheSizeShowsNearTheLimit()
    {
        Assert.Equal(string.Empty, ItemTextSize.Describe(string.Empty, isScript: false));
        Assert.Equal(string.Empty, ItemTextSize.Describe(new string('a', 49151), isScript: false));
        Assert.Equal($"{49152:N0} of {65536:N0} bytes", ItemTextSize.Describe(new string('a', 49152), isScript: false));
        Assert.Equal($"{4:N0} bytes too long", ItemTextSize.Describe(new string('a', 65540), isScript: false));
        Assert.Equal(string.Empty, ItemTextSize.Describe(new string('a', 65540), isScript: true));
    }

    [Fact]
    public void BytesCountNotLetters()
    {
        Assert.Equal($"{60000:N0} of {65536:N0} bytes", ItemTextSize.Describe(new string('€', 20000), isScript: false));
        Assert.Null(ItemTextSize.DescribeTooLong(new string('a', 65536), isScript: false));
        Assert.Contains($"{2:N0} too long", ItemTextSize.DescribeTooLong(new string('€', 21846), isScript: false));
        Assert.Null(ItemTextSize.DescribeTooLong(new string('a', 262144), isScript: true));
        Assert.NotNull(ItemTextSize.DescribeTooLong(new string('a', 262145), isScript: true));
    }
}
