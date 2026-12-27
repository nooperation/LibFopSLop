using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.Tests;

public sealed class MaterialItemTests
{
    [Fact]
    public void WhatIsShownIsWhatIsStored()
    {
        using var editor = new MaterialItemViewModel(null!, Guid.NewGuid(), "Tin", InventorySource.Personal);
        var picture = Guid.NewGuid();
        var bumps = Guid.NewGuid();
        var stored = new PbrMaterialOverride(
            new PbrTextureBinding(PbrTextureState.Texture, picture), new PbrTextureBinding(PbrTextureState.Texture, bumps), PbrTextureBinding.Inherit, PbrTextureBinding.Inherit,
            new Vector4(0.21404f, 0, 1, 0.4f), 0.25f, 0.75f, new Vector3(1, 0.21404f, 0), PbrAlphaMode.Mask, 0.3f, DoubleSided: true);
        editor.Show(stored);
        Assert.False(editor.HasUnsavedChanges);
        Assert.Equal("#8000FF", editor.BaseColorText.Replace("7F", "80"));
        Assert.True(editor.IsCutOut);
        Assert.Equal(picture, editor.BaseColorTexture.TextureId);
        Assert.Equal(bumps, editor.NormalTexture.TextureId);
        Assert.False(editor.GlowTexture.HasTexture);

        var again = PbrMaterialOverrideCodec.Decode(PbrMaterialOverrideCodec.EncodeAsset(editor.Describe()));
        Assert.Equal(picture, again.BaseColorTexture.TextureId);
        Assert.Equal(PbrTextureState.Inherit, again.EmissiveTexture.State);
        Assert.InRange(Vector4.Distance(stored.BaseColor, again.BaseColor), 0, 0.0005f);
        Assert.InRange(Vector3.Distance(stored.EmissiveColor, again.EmissiveColor), 0, 0.0005f);
        Assert.Equal((0.25f, 0.75f, 0.3f, true, PbrAlphaMode.Mask), (again.MetallicFactor, again.RoughnessFactor, again.AlphaCutoff, again.DoubleSided, again.AlphaMode));
    }

    [Fact]
    public void ChangesAreNoticedAndNothingIsSavedBeforeItLoaded()
    {
        using var editor = new MaterialItemViewModel(null!, Guid.NewGuid(), "Tin", InventorySource.Personal);
        editor.AlphaMode = -1;
        Assert.False(editor.HasUnsavedChanges);
        editor.Metallic = 3;
        Assert.Equal(1, editor.Metallic);
        Assert.False(editor.HasUnsavedChanges);
        editor.BaseColorTexture.TextureId = Guid.NewGuid();
        Assert.True(editor.HasUnsavedChanges);
        Assert.False(editor.CanSave);
        Assert.False(editor.CanSaveAs);
    }

    [Theory]
    [InlineData(0xE000u, true)]
    [InlineData(0xA000u, true)]
    [InlineData(0xC000u, false)]
    [InlineData(0x6000u, false)]
    [InlineData(null, false)]
    public void OnlyTexturesThatMayBeCopiedAndPassedOnGoIn(uint? permissions, bool expected)
    {
        var item = new InventoryItem(Guid.NewGuid(), Guid.NewGuid(), "Wood", string.Empty, 0, 0, 0) { OwnerMask = permissions };
        Assert.Equal(expected, MaterialItemViewModel.AcceptsTexture(item));
    }
}
