using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldSelectionTimingTests
{
    [Fact]
    public void RingRejectsEmptyCapacity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WorldSelectionTimingRing(0));
    }

    [Fact]
    public void RingKeepsNewestSamplesInOrderAndRemembersTheFirst()
    {
        var ring = new WorldSelectionTimingRing(3);
        for (var index = 0; index < 5; index++)
        {
            ring.Add(new WorldSelectionTimingSample { Kind = $"k{index}", IntervalMs = index });
        }

        var snapshot = ring.Snapshot();
        Assert.Equal(3, ring.Count);
        Assert.Equal(5, ring.TotalRecorded);
        Assert.Equal(new[] { "k2", "k3", "k4" }, snapshot.Select(sample => sample.Kind).ToArray());
        Assert.Equal(new[] { 3L, 4L, 5L }, snapshot.Select(sample => sample.Sequence).ToArray());
        Assert.All(snapshot, sample => Assert.False(sample.FirstOfSession));
        Assert.NotNull(ring.First);
        Assert.Equal("k0", ring.First!.Kind);
        Assert.True(ring.First.FirstOfSession);
        Assert.Equal(1, ring.First.Sequence);
    }

    [Fact]
    public void WorstPicksLongestFirstFrameInterval()
    {
        var ring = new WorldSelectionTimingRing(4);
        Assert.Null(ring.Worst());
        ring.Add(new WorldSelectionTimingSample { Kind = "a", IntervalMs = 16.7 });
        ring.Add(new WorldSelectionTimingSample { Kind = "b", IntervalMs = 181 });
        ring.Add(new WorldSelectionTimingSample { Kind = "c", IntervalMs = 17 });
        Assert.Equal("b", ring.Worst()!.Kind);
    }

    [Fact]
    public void ClearForgetsSamplesAndFirst()
    {
        var ring = new WorldSelectionTimingRing(2);
        ring.Add(new WorldSelectionTimingSample { Kind = "a" });
        ring.Clear();
        Assert.Equal(0, ring.Count);
        Assert.Equal(0, ring.TotalRecorded);
        Assert.Null(ring.First);
        Assert.Empty(ring.Snapshot());

        ring.Add(new WorldSelectionTimingSample { Kind = "b" });
        Assert.True(ring.First!.FirstOfSession);
        Assert.Equal("b", ring.First.Kind);
    }

    [Fact]
    public void DominantStageSplitsTheGapAtTheFirstLayout()
    {
        var sample = new WorldSelectionTimingSample
        {
            InputMs = 10,
            PickMs = 4,
            CommitMs = 1,
            EventsMs = 2,
            FocusMs = 0.5,
            LayoutAfterInputMs = 120,
            GapToRenderMs = 150,
            RenderMs = 29,
            OverlayMs = 6,
            HighlightBuildMs = 5,
        };

        var stages = sample.Stages().ToDictionary(stage => stage.Stage, stage => stage.Milliseconds);
        Assert.Equal(2.5, stages["input-other"], 6);
        Assert.Equal(120, stages["ui-until-layout"], 6);
        Assert.Equal(30, stages["ui-after-layout"], 6);
        Assert.False(stages.ContainsKey("ui-gap"));
        Assert.Equal(5, stages["render-highlight-build"], 6);
        Assert.Equal(1, stages["render-overlay-other"], 6);
        Assert.Equal(23, stages["render-other"], 6);
        Assert.False(stages.ContainsKey("next-frame-outside-render"));
        Assert.Equal(("ui-until-layout", 120.0), sample.DominantStage());
    }

    [Fact]
    public void GapWithoutLayoutAndNextFrameStallAreReported()
    {
        var sample = new WorldSelectionTimingSample
        {
            InputMs = 2,
            GapToRenderMs = 3,
            RenderMs = 10,
            NextRenderMs = 12,
            NextIntervalMs = 160,
        };

        var stages = sample.Stages().ToDictionary(stage => stage.Stage, stage => stage.Milliseconds);
        Assert.Equal(3, stages["ui-gap"], 6);
        Assert.Equal(148, stages["next-frame-outside-render"], 6);
        Assert.Equal("next-frame-outside-render", sample.DominantStage().Stage);
    }

    [Fact]
    public void UnrenderedSampleOnlyReportsInputStages()
    {
        var sample = new WorldSelectionTimingSample { InputMs = 40, CommitMs = 35 };
        var stages = sample.Stages().Select(stage => stage.Stage).ToArray();
        Assert.DoesNotContain("render-other", stages);
        Assert.DoesNotContain("ui-gap", stages);
        Assert.Equal(("input-commit", 35.0), sample.DominantStage());
    }
}
