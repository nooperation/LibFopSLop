using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ViewerNameFormatterTests
{
    [Theory]
    [InlineData(ViewerNameFormat.Legacy, "Jane Resident")]
    [InlineData(ViewerNameFormat.DisplayNameWithUsername, "Jane Resident")]
    [InlineData(ViewerNameFormat.DisplayNameOnly, "Jane Resident")]
    public void FallsBackToLegacyUntilDisplayNameResolves(ViewerNameFormat format, string expected)
    {
        Assert.Equal(expected, ViewerNameFormatter.Format("Jane Resident", "jane.resident", null, format));
    }

    [Fact]
    public void ShowsDisplayNameWithUsername()
    {
        Assert.Equal(
            "Star (jane.resident)",
            ViewerNameFormatter.Format("Jane Resident", "jane.resident", "Star", ViewerNameFormat.DisplayNameWithUsername));
    }

    [Fact]
    public void ShowsDisplayNameOnly()
    {
        Assert.Equal(
            "Star",
            ViewerNameFormatter.Format("Jane Resident", "jane.resident", "Star", ViewerNameFormat.DisplayNameOnly));
    }

    [Fact]
    public void StillShowsTheUsernameWhenDisplayAndLegacyNamesAreIdentical()
    {
        Assert.Equal(
            "Jane Resident (jane.resident)",
            ViewerNameFormatter.Format("Jane Resident", "jane.resident", "Jane Resident", ViewerNameFormat.DisplayNameWithUsername));
    }

    [Fact]
    public void BuildsUsernameFromLegacyNameWhenTheServiceHasNoUsername()
    {
        Assert.Equal(
            "Star (jane.resident)",
            ViewerNameFormatter.Format("Jane Resident", null, "Star", ViewerNameFormat.DisplayNameWithUsername));
    }

    [Fact]
    public void ConvertsLegacyUsernameToLegacyFullName()
    {
        Assert.Equal("Jane Resident", ViewerNameFormatter.LegacyFromUsername("jane.resident"));
    }
}
