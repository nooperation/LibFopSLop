using System.Globalization;
using Avalonia;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class CameraReportTests
{
    [Fact]
    public void AViewWithoutSizeIsNotReported()
    {
        Assert.Null(CameraReport.Create(1f, new Size(0, 500)));
        Assert.Null(CameraReport.Create(1f, new Size(500, 0.4)));
    }

    [Fact]
    public void ReportsWholePixelsAndTheAngleOnScreen()
    {
        Assert.Equal(new CameraReport(1f, 600, 801), CameraReport.Create(1f, new Size(800.6, 600.2)));
        var wide = CameraReport.Create(3f, new Size(2000, 1000));
        Assert.Equal(WorldCamera.FieldOfViewForAspect(3f, 2f), wide!.FieldOfView);
        Assert.Equal(ushort.MaxValue, CameraReport.Create(1f, new Size(100_000, 1000))!.Width);
    }

    [Theory]
    [InlineData("", "de-AT", "de")]
    [InlineData("", "", "en")]
    [InlineData("", "zh-TW", "zh")]
    [InlineData("zh-Hans", "de-DE", "zh")]
    [InlineData("fr", "de-DE", "fr")]
    public void ScriptsAreToldTheChosenLanguageOrThatOfTheComputer(string chosen, string culture, string expected)
    {
        Assert.Equal(expected, MainViewModel.ResolveScriptLanguage(chosen, CultureInfo.GetCultureInfo(culture)));
    }
}
