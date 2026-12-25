using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class DataLimitTests
{
    private static readonly DateOnly Day = new(2026, 12, 25);

    [Theory]
    [InlineData(0, 10, 0)]
    [InlineData(7_999_999_999, 10, 0)]
    [InlineData(8_000_000_000, 10, 80)]
    [InlineData(10_000_000_000, 10, 100)]
    [InlineData(10_000_000_000, 0, 0)]
    public void TheStepsAreFourFifthsAndAll(long used, int limit, int step) => Assert.Equal(step, DataLimit.Step(used, limit));

    [Fact]
    public void EachStepIsToldOnceInAMonth()
    {
        var warned = string.Empty;
        Assert.Null(DataLimit.Warn(DataLimit.Gigabyte, 5, Day, ref warned));
        Assert.Contains("of the 5 GB", DataLimit.Warn(4 * DataLimit.Gigabyte, 5, Day, ref warned));
        Assert.Null(DataLimit.Warn(4 * DataLimit.Gigabyte, 5, Day, ref warned));
        Assert.Contains("You have used the 5 GB", DataLimit.Warn(6 * DataLimit.Gigabyte, 5, Day, ref warned));
        Assert.Null(DataLimit.Warn(6 * DataLimit.Gigabyte, 5, Day, ref warned));
        Assert.NotNull(DataLimit.Warn(4 * DataLimit.Gigabyte, 5, Day.AddMonths(1), ref warned));
    }

    [Fact]
    public void AHigherLimitCountsAnew()
    {
        var warned = string.Empty;
        Assert.NotNull(DataLimit.Warn(5 * DataLimit.Gigabyte, 5, Day, ref warned));
        Assert.Null(DataLimit.Warn(5 * DataLimit.Gigabyte, 10, Day, ref warned));
        Assert.NotNull(DataLimit.Warn(9 * DataLimit.Gigabyte, 10, Day, ref warned));
    }
}
