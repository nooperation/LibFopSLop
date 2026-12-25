using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AccountAgeTests
{
    [Theory]
    [InlineData("2026-12-24", "0 days")]
    [InlineData("2026-12-23", "1 day")]
    [InlineData("2026-12-25", "0 days")]
    [InlineData("2026-10-26", "59 days")]
    [InlineData("2026-10-25", "1 month")]
    [InlineData("2025-12-25", "11 months")]
    [InlineData("2025-01-24", "23 months")]
    [InlineData("2024-12-24", "2 years")]
    [InlineData("2007-12-25", "18 years")]
    public void SaysTheAgeInOneUnit(string since, string expected)
    {
        Assert.Equal(expected, AccountAge.Text(DateOnly.Parse(since), new DateOnly(2026, 12, 24)));
    }

    [Theory]
    [InlineData("2011-03-04T00:00:00Z", null, "2011-03-04")]
    [InlineData("2011-03-04", false, "2011-03-04")]
    [InlineData("2011-03-04", true, null)]
    [InlineData("1970-01-01T00:00:00Z", null, null)]
    [InlineData("", null, null)]
    [InlineData("a while ago", null, null)]
    public void ReadsTheDateOfTheProfile(string memberSince, bool? hidden, string? expected)
    {
        Assert.Equal(expected, AccountAge.Since(memberSince, hidden)?.ToString("yyyy-MM-dd"));
    }
}
