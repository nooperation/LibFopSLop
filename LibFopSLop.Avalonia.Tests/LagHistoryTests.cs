using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class LagHistoryTests
{
    private static readonly DateTimeOffset s_start = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void RatesComeFromTwoCounts()
    {
        var history = new LagHistory();
        history.Add(s_start, 1000, 80, 500, 5, 45, "Dore");
        history.Add(s_start.AddSeconds(5), 1300, null, 595, 10, 44.5f, "Dore");
        // The World view hidden, and the counters of another region
        history.Add(s_start.AddSeconds(10), null, 90, 20, 0, null, "Ahern");
        history.Add(s_start.AddSeconds(15), 1300, 90, 60, 0, 45, "Ahern");
        // After a pause
        history.Add(s_start.AddMinutes(5), 9000, 90, 900, 0, 45, "Ahern");
        var samples = history.Samples.ToArray();
        Assert.True(float.IsNaN(samples[0].Frames));
        Assert.Equal(60f, samples[1].Frames);
        Assert.Equal(5f, samples[1].Loss);
        Assert.True(float.IsNaN(samples[1].Ping));
        Assert.True(float.IsNaN(samples[2].Frames));
        Assert.True(float.IsNaN(samples[2].Loss));
        Assert.True(float.IsNaN(samples[3].Frames));
        Assert.Equal(0f, samples[3].Loss);
        Assert.True(float.IsNaN(samples[4].Frames));
    }

    [Fact]
    public void OnlyTheLastTwoHoursStay()
    {
        var history = new LagHistory();
        for (var index = 0; index < LagHistory.Capacity + 10; index++)
        {
            history.Add(new LagSample(s_start + (index * LagHistory.Interval), index, 1, 0, 45, "Dore"));
        }

        Assert.Equal(LagHistory.Capacity, history.Samples.Count);
        Assert.Equal(10f, history.Samples.First().Frames);
    }

    [Fact]
    public void TheWordsNameOnlyWhatWasLag()
    {
        LagSample Sample(int second, float frames, float ping) => new(s_start.AddSeconds(second), frames, ping, 0, float.NaN, "Dore");
        Assert.StartsWith("Nothing measured", LagHistory.Describe([], true));
        Assert.StartsWith("Nothing went past", LagHistory.Describe([Sample(0, 60, 100)], true));
        var text = LagHistory.Describe([Sample(0, 60, 400), Sample(5, 60, 900), Sample(10, 60, 100)], true);
        Assert.Contains("Answer time of the region: 900 ms at " + LagHistory.Clock(s_start.AddSeconds(5), true), text);
        Assert.DoesNotContain("Your frames", text);
        Assert.DoesNotContain("The region's frames", text);
    }

    [Fact]
    public void TheTableLeavesOutWhatIsNotKnown()
    {
        var lines = LagHistory.ToCsv([new LagSample(s_start, float.NaN, 81.5f, 0, 45, "A \"b\"")]).Split('\n', StringSplitOptions.TrimEntries);
        Assert.Equal("time,frames_per_second,answer_time_ms,lost_packets_percent,region_frames_per_second,region", lines[0]);
        Assert.EndsWith(",,81.5,0,45,\"A \"\"b\"\"\"", lines[1]);
    }

    [Theory]
    [InlineData(0, 30, 30)]
    [InlineData(61, 30, 80)]
    [InlineData(144, 30, 150)]
    [InlineData(1001, 200, 1500)]
    public void TheScaleEndsAtARoundNumber(double largest, double least, double top) => Assert.Equal(top, LagHistoryChart.Top(largest, least), 6);
}
