using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AttachmentPointTests
{
    [Fact]
    public void BentoTailAndTonguePointsHaveTheViewerNumbers()
    {
        Assert.Equal((AttachmentPoint)44, AttachmentPoint.TailTip);
        Assert.Equal((AttachmentPoint)52, AttachmentPoint.Tongue);
        Assert.Equal("Tail Tip (44)", AttachmentPoints.DisplayName(AttachmentPoint.TailTip));
        Assert.Equal("Tongue (52)", AttachmentPoints.DisplayName(AttachmentPoint.Tongue));
    }

    [Fact]
    public void HudPointsAreLabelledSeparatelyFromBodyPoints()
    {
        Assert.Equal("HUD Top Right (32)", AttachmentPoints.DisplayName(AttachmentPoint.HudTopRight));
        Assert.Equal("HUD Center 2 (31)", AttachmentPoints.DisplayName(AttachmentPoint.HudCenter2));
        Assert.Equal(8, AttachmentPoints.Hud.Count);
        Assert.Equal(47, AttachmentPoints.Body.Count);
        Assert.Equal(55, AttachmentPoints.All.Count);
    }

    [Fact]
    public void EveryDefinedNonDefaultPointIsOffered()
    {
        var offered = AttachmentPoints.All.Select(info => info.Point).ToHashSet();
        foreach (var point in Enum.GetValues<AttachmentPoint>())
        {
            if (point == AttachmentPoint.Default)
            {
                Assert.DoesNotContain(point, offered);
            }
            else
            {
                Assert.Contains(point, offered);
            }
        }
    }
}
