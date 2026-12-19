using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ColorPickerViewModelTests
{
    [Theory]
    [InlineData(1f, 0f, 0f, 0f, 1f, 0.5f)]
    [InlineData(0f, 1f, 0f, 1f / 3f, 1f, 0.5f)]
    [InlineData(0f, 0f, 1f, 2f / 3f, 1f, 0.5f)]
    [InlineData(0.5f, 0.5f, 0.5f, 0f, 0f, 0.5f)]
    [InlineData(1f, 1f, 0.5f, 1f / 6f, 1f, 0.75f)]
    public void HslMatchesTheOfficialConversionsBothWays(float red, float green, float blue, float hue, float saturation, float luminance)
    {
        ColorPickerViewModel.RgbToHsl(red, green, blue, out var h, out var s, out var l);
        Assert.Equal(hue, h, 4);
        Assert.Equal(saturation, s, 4);
        Assert.Equal(luminance, l, 4);
        ColorPickerViewModel.HslToRgb(h, s, l, out var r, out var g, out var b);
        Assert.Equal(red, r, 4);
        Assert.Equal(green, g, 4);
        Assert.Equal(blue, b, 4);
    }

    [Fact]
    public void FieldsHexAndPaletteDriveOneCurrentColourAndApplyNowReportsEachChange()
    {
        var picker = new ColorPickerViewModel(0.2f, 0.4f, 0.6f);
        var applied = new List<(float R, float G, float B)>();
        picker.ColorChanged += (r, g, b) => applied.Add((r, g, b));
        Assert.Equal("336699", picker.Hex);
        Assert.False(picker.IsChanged);

        picker.RedValue = 255;
        Assert.Equal("FF6699", picker.Hex);
        Assert.Equal((1f, 0.4f, 0.6f), applied[^1]);

        picker.Hex = "#00FF00";
        Assert.Equal(120, picker.HueValue, 1);
        Assert.Equal(100, picker.SaturationValue, 1);
        Assert.Equal(50, picker.LuminanceValue, 1);

        // Luminance to 0 is black, but the hue survives for the square's marker.
        picker.LuminanceValue = 0;
        Assert.Equal("000000", picker.Hex);
        Assert.Equal(1f / 3f, picker.Hue, 4);

        picker.SelectPalette(18);
        Assert.Equal("FF0000", picker.Hex);
        Assert.True(picker.IsChanged);

        picker.ApplyImmediately = false;
        var count = applied.Count;
        picker.BlueValue = 10;
        Assert.Equal(count, applied.Count);
        Assert.Equal(new global::Avalonia.Media.Color(255, 51, 102, 153), picker.OriginalColor);
    }

    [Fact]
    public void OnlyTheBottomRowsStoreTheCurrentColour()
    {
        IReadOnlyList<uint>? saved = null;
        var picker = new ColorPickerViewModel(0f, 0f, 0f, customPalette: [0x123456]);
        picker.CustomPaletteChanged += palette => saved = palette;
        Assert.Equal(64, picker.Palette.Count);
        Assert.Equal(0x123456u, picker.Palette[32].Rgb);
        Assert.Equal(0x808080u, picker.Palette[33].Rgb);
        Assert.Equal(0xFF0000u, picker.Palette[18].Rgb);

        picker.Hex = "ABCDEF";
        Assert.False(picker.StorePalette(5));
        Assert.True(picker.StorePalette(40));
        Assert.Equal(0xABCDEFu, picker.Palette[40].Rgb);
        Assert.Equal(32, saved!.Count);
        Assert.Equal(0xABCDEFu, saved[8]);
    }

    [Fact]
    public void PipetteArmsOnceAndAPickedFaceColourBecomesCurrent()
    {
        var picker = new ColorPickerViewModel(0f, 0f, 0f);
        var requests = 0;
        var cancels = 0;
        picker.PipetteRequested += () => requests++;
        picker.PipetteCancelled += () => cancels++;

        picker.IsPipetteActive = true;
        Assert.Equal(1, requests);
        picker.ApplyPipette(new System.Numerics.Vector4(1f, 0.5f, 0f, 1f));
        Assert.False(picker.IsPipetteActive);
        Assert.Equal("FF8000", picker.Hex);
        Assert.Equal(0, cancels);

        // A miss keeps the colour; switching the toggle off before a pick cancels the world pick.
        picker.IsPipetteActive = true;
        picker.ApplyPipette(null);
        Assert.Equal("FF8000", picker.Hex);
        picker.IsPipetteActive = true;
        picker.IsPipetteActive = false;
        Assert.Equal(1, cancels);
    }

    [Fact]
    public void CopyFormatsFollowTheOfficialStrings()
    {
        var picker = new ColorPickerViewModel(146 / 255f, 237 / 255f, 149 / 255f);
        Assert.Equal("<0.573, 0.929, 0.584>", picker.FormatColor(1));
        Assert.Equal("#92ED95", picker.FormatColor(2));
        Assert.Equal("(146, 237, 149)", picker.FormatColor(3));
        // The official comment says 71%; its own calcHSL gives S = 0.716, which rounds (+0.5) to 72.
        Assert.Equal("(122\u00B0, 72%, 75%)", picker.FormatColor(4));
        Assert.Equal("(38%, 0%, 37%, 7%)", picker.FormatColor(5));
        Assert.Equal(string.Empty, picker.FormatColor(0));
        Assert.Equal("<0, 1, 0>", new ColorPickerViewModel(0.0005f, 1f, 0f).FormatColor(1));
    }
}
