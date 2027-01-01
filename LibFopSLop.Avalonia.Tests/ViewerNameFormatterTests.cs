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

    [Theory]
    [InlineData("Jane Resident", "jane", "Jane Resident", "Jane Resident")]
    [InlineData("jane Resident", "jane", "jane", "jane")]
    [InlineData("", "jane", "jane", "jane")]
    [InlineData("Jane Doe", "jane.doe", "Jane Doe", "Jane Doe")]
    [InlineData("jane Resident", "jane", "JANE", "JANE (jane)")]
    [InlineData("jane Resident", "jane", "Jane Doe", "Jane Doe (jane)")]
    [InlineData("Jane Doe", "jane", "Jane Doe", "Jane Doe (jane)")]
    public void TheAccountNameIsNotSaidTwice(string legacy, string username, string display, string expected)
    {
        Assert.Equal(expected, ViewerNameFormatter.Format(legacy, username, display, ViewerNameFormat.DisplayNameWithUsername));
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
