namespace LibFopSLop.Rlv.Tests;

public class RlvTextFilterTests
{
    [Fact]
    public void LocationReplacesRegionAndParcelNamesAsWholeWords()
    {
        var text = RlvTextFilter.FilterLocation(
            "Welcome to ahern! The Welcome Area is next to Dore. Ahernia is elsewhere.",
            ["Ahern", "Dore"],
            "Welcome Area");

        Assert.Equal("Welcome to (Hidden region)! The (Hidden parcel) is next to (Hidden region). Ahernia is elsewhere.", text);
    }

    [Fact]
    public void LocationMatchesNamesThatEndInPunctuation()
    {
        Assert.Equal("At (Hidden parcel) now", RlvTextFilter.FilterLocation("At Bob's Place! now", [], "Bob's Place!"));
    }

    [Fact]
    public void NamesReplaceTheLegacyNameBeforeADisplayNameItContains()
    {
        var names = new[] { new RlvNameReplacement("Ann", "Ann Resident", "Someone") };

        // The legacy name goes first so "Resident" is not left behind
        Assert.Equal("Someone says hi to Someone", RlvTextFilter.FilterNames("Ann Resident says hi to ann", names));
    }

    [Fact]
    public void NamesReplaceTheDisplayNameFirstWhenItIsNotPartOfTheLegacyName()
    {
        var names = new[] { new RlvNameReplacement("Captain Ann", "annie.smith", "A resident") };

        Assert.Equal("A resident (A resident) waves", RlvTextFilter.FilterNames("Captain Ann (annie.smith) waves", names));
    }

    [Fact]
    public void ShortNamesAndTheLegacyOptionAreRespected()
    {
        var names = new[] { new RlvNameReplacement("Al", "Bob Builder", "Someone") };

        Assert.Equal("Al met Someone", RlvTextFilter.FilterNames("Al met Bob Builder", names));
        Assert.Equal("Al met Bob Builder", RlvTextFilter.FilterNames("Al met Bob Builder", names, filterLegacy: false));
    }

    [Fact]
    public void ReplacementTextIsLiteral()
    {
        Assert.Equal("$1 here", RlvTextFilter.FilterNames("Bob Builder here", [new RlvNameReplacement("Bob", "Bob Builder", "$1")]));
    }
}
