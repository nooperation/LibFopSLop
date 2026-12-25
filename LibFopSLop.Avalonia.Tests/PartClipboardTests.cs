using LibFopSLop.Avalonia.Models;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class PartClipboardTests
{
    private static readonly Guid s_old = Guid.NewGuid();
    private static readonly Guid s_new = Guid.NewGuid();

    private static ObjectSurfaceFace Face(Guid texture, byte red = 10, byte packed = 0, byte media = 0)
        => new(texture, red, 20, 30, 40, 1, 1, 0, 0, 0, packed, media, 5, Guid.Empty);

    [Fact]
    public void OneFaceGoesOntoAnyFaceOrAllOfThem()
    {
        var copied = new CopiedFaces([new CopiedFace(Face(s_new))]);

        var one = copied.For(6, 2, out var error);
        Assert.Null(error);
        Assert.Equal([2], one.Select((face, index) => (face, index)).Where(row => row.face is not null).Select(row => row.index));

        var all = copied.For(6, null, out error);
        Assert.Null(error);
        Assert.All(all, Assert.NotNull);
    }

    [Fact]
    public void SeveralFacesNeedAsManyFaces()
    {
        var copied = new CopiedFaces([new CopiedFace(Face(s_new, 1)), new CopiedFace(Face(s_new, 2))]);

        Assert.Equal([1, 2], copied.For(2, null, out var error).Select(face => (int)face!.Surface.Red));
        Assert.Null(error);
        Assert.All(copied.For(6, null, out error), Assert.Null);
        Assert.Contains("2 faces", error, StringComparison.Ordinal);
        Assert.All(copied.For(2, 0, out error), Assert.Null);
        Assert.NotNull(error);
    }

    [Fact]
    public void AFaceThePartDoesNotHaveIsRefused()
    {
        var copied = new CopiedFaces([new CopiedFace(Face(s_new))]);
        Assert.All(copied.For(3, 3, out var error), Assert.Null);
        Assert.Equal("This part has faces 0 to 2.", error);
    }

    [Fact]
    public void ColorLeavesTheTextureAndItsShineAlone()
    {
        // Bump 3 and shine 2 stay, full bright comes along
        var target = Face(s_old, 1, 0x83);
        var result = CopiedFaces.WithColor(target, Face(s_new, 99, 0x20) with { Glow = 77 });

        Assert.Equal((s_old, (byte)99, (byte)77, (byte)0xA3), (result.TextureId, result.Red, result.Glow, result.BumpShinyFullbright));
    }

    [Fact]
    public void TextureLeavesColorAndMediaAlone()
    {
        var target = Face(s_old, 1, 0, 0x01);
        var source = new CopiedFace(Face(s_new, 99, 0x41, 0x02) with { ScaleS = 3, OffsetT = 7, Rotation = 9 });

        var result = CopiedFaces.WithTexture(target, source);
        Assert.Equal((s_new, (byte)1, (byte)0x41, (byte)0x03, 3f, (short)7, (short)9), (result.TextureId, result.Red, result.BumpShinyFullbright, result.MediaFlags, result.ScaleS, result.OffsetT, result.Rotation));
        Assert.Equal(s_old, CopiedFaces.WithTexture(target, source with { MayUseTexture = false }).TextureId);
    }

    [Fact]
    public void MapsThatMayNotBeCopiedGiveWayToTheFacesOwn()
    {
        var current = LegacyMaterial.Default with { NormalMap = s_old };
        var copied = new CopiedFace(Face(s_new)) { Material = LegacyMaterial.Default with { NormalMap = s_new, SpecularMap = s_new }, MayUseNormalMap = false };

        var result = CopiedFaces.MaterialFor(current, copied);
        Assert.Equal((s_old, s_new), (result!.NormalMap, result.SpecularMap));
        Assert.Equal(Guid.Empty, CopiedFaces.MaterialFor(null, copied)!.NormalMap);
        Assert.Null(CopiedFaces.MaterialFor(current, new CopiedFace(Face(s_new))));
    }

    [Fact]
    public void LeftOutCountsEachThingOnce()
    {
        var locked = new CopiedFace(Face(s_new)) { MayUseTexture = false };
        Assert.Equal(1, new CopiedFaces([locked, locked]).LeftOut);
        Assert.Equal(2, new CopiedFaces([locked, locked with { PbrMaterial = s_old, MayUsePbr = false }]).LeftOut);
        Assert.Equal(0, new CopiedFaces([new CopiedFace(Face(s_new))]).LeftOut);
    }
}
