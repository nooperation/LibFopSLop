using LibFopSLop.Avalonia.Models;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class FaceMapsTests
{
    private static readonly LegacyMaterial s_plain = LegacyMaterial.Default;

    [Fact]
    public void AFaceWithoutMapsAndTheUsualModeNeedsNoMaterial()
    {
        Assert.Null(FaceMaps.ToStore(s_plain with { DiffuseAlphaMode = FaceMaps.ModeBlend }, hasAlpha: true));
        Assert.Null(FaceMaps.ToStore(s_plain with { DiffuseAlphaMode = FaceMaps.ModeNone }, hasAlpha: false));
        // A picture without alpha has only one mode
        Assert.Null(FaceMaps.ToStore(s_plain with { DiffuseAlphaMode = FaceMaps.ModeMask }, hasAlpha: false));
        Assert.Equal(FaceMaps.ModeMask, FaceMaps.ToStore(s_plain with { DiffuseAlphaMode = FaceMaps.ModeMask }, hasAlpha: true)!.DiffuseAlphaMode);
        Assert.Equal(FaceMaps.ModeNone, FaceMaps.ToStore(s_plain with { DiffuseAlphaMode = FaceMaps.ModeNone }, hasAlpha: true)!.DiffuseAlphaMode);
    }

    [Fact]
    public void AMapIsKeptWithTheModeThePictureAllows()
    {
        var wanted = s_plain with { NormalMap = Guid.NewGuid(), DiffuseAlphaMode = FaceMaps.ModeBlend };
        Assert.Equal(FaceMaps.ModeNone, FaceMaps.ToStore(wanted, hasAlpha: false)!.DiffuseAlphaMode);
        Assert.Equal(wanted, FaceMaps.ToStore(wanted, hasAlpha: true));
    }

    [Fact]
    public void MapsReplaceTheOlderBumpAndShine()
    {
        var face = new ObjectSurfaceFace(Guid.NewGuid(), 1, 2, 3, 4, 1, 1, 0, 0, 0, 0xFF, 0, 0, Guid.Empty);
        Assert.Equal(0xFF, FaceMaps.Surface(face, null).BumpShinyFullbright);
        Assert.Equal(0xE0, FaceMaps.Surface(face, s_plain with { NormalMap = Guid.NewGuid() }).BumpShinyFullbright);
        Assert.Equal(0x3F, FaceMaps.Surface(face, s_plain with { SpecularMap = Guid.NewGuid() }).BumpShinyFullbright);
    }

    [Fact]
    public void RoundingByTheRegionIsNotADifference()
    {
        var wanted = s_plain with { NormalMap = Guid.NewGuid(), NormalRotation = 0.785398f };
        Assert.True(FaceMaps.IsSame(wanted with { NormalRotation = 0.7854f }, wanted));
        Assert.False(FaceMaps.IsSame(wanted with { NormalRotation = 0.79f }, wanted));
        Assert.False(FaceMaps.IsSame(null, wanted));
        Assert.True(FaceMaps.IsSame(null, null));
    }

    [Fact]
    public void AnUnreadablePictureCountsAsHavingAlpha()
    {
        Assert.True(FaceMaps.HasAlphaChannel(null));
        Assert.True(FaceMaps.HasAlphaChannel([1, 2, 3]));
    }
}
