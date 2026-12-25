using LibFopSLop.Avalonia.Services;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public class LinkedItemWarningTests
{
    [Fact]
    public void WithoutLinksThereIsNothingToSay() => Assert.Equal("", LinkedItemWarning.Describe([], single: true));

    [Fact]
    public void LinksAreCountedAndTheirFoldersNamedOnce()
    {
        Assert.Equal(
            "1 link points to it (Beach) and will stop working. Outfits are made of such links.",
            LinkedItemWarning.Describe(["Beach"], single: true));
        Assert.Equal(
            "3 links point to them (Beach, Party) and will stop working. Outfits are made of such links.",
            LinkedItemWarning.Describe(["Party", "Beach", "Party"], single: false));
    }

    [Fact]
    public void ManyFoldersAreShortenedAndUnknownOnesLeftOut()
    {
        Assert.StartsWith("5 links point to it (A, B, C and 2 more) and", LinkedItemWarning.Describe(["E", "D", "C", "B", "A"], single: true));
        Assert.StartsWith("1 link points to it and will", LinkedItemWarning.Describe([""], single: true));
    }
}
