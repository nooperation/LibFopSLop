using System.Numerics;
using LibFopSLop.Avalonia.Services;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SupportInfoTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 25, 13, 0, 0, TimeSpan.FromHours(1));

    [Fact]
    public void TheTextNamesPlaceComputerAndSettings()
    {
        var text = new SupportInfo
        {
            Region = "Ahern", Position = new Vector3(128.4f, 60, 30), SimulatorVersion = "Second Life Server 1",
            GraphicsCard = "Card", GraphicsMemoryMegabytes = 4096, MemoryMegabytes = 16000,
            WindowWidth = 1280, WindowHeight = 720, UiScale = 1.25, DrawDistance = 96, Quality = 2,
        }.ToText(s_now);
        Assert.StartsWith("FopSLop Viewer ", text);
        Assert.Contains("Region: Ahern at 128, 60, 30", text);
        Assert.Contains("Simulator: Second Life Server 1", text);
        Assert.Contains("Graphics memory: 4096 MB", text);
        Assert.Contains("Window: 1280x720, interface size 125 %", text);
        Assert.Contains("Quality: High", text);
        Assert.EndsWith("2026-12-25 12:00 UTC", text);
    }

    [Fact]
    public void WhatIsNotKnownIsLeftOut()
    {
        var text = new SupportInfo { Quality = 9 }.ToText(s_now);
        Assert.DoesNotContain("Region:", text);
        Assert.DoesNotContain("Simulator:", text);
        Assert.DoesNotContain("Packets lost", text);
        Assert.Contains("Graphics card: not known until the 3D view was shown", text);
        Assert.Contains("Draw distance: by quality", text);
        Assert.Contains("Quality: Ultra", text);
    }
}
