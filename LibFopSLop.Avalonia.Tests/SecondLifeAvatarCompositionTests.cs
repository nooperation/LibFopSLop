using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SecondLifeAvatarCompositionTests
{
    [Fact]
    public void ComposedFaceReplacesBakeAndLeavesOtherFacesUntouched()
    {
        var headId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var upperBakeId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var lowerId = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var composedUpperId = Guid.Parse("44444444-4444-4444-4444-444444444444");
        var baked = new WorldSurfaceMaterial[21];
        baked[SecondLifeAvatarGeometryBuilder.HeadMaterialFace] = new WorldSurfaceMaterial { TextureId = headId };
        baked[SecondLifeAvatarGeometryBuilder.UpperBodyMaterialFace] = new WorldSurfaceMaterial { TextureId = upperBakeId };
        baked[SecondLifeAvatarGeometryBuilder.LowerBodyMaterialFace] = new WorldSurfaceMaterial { TextureId = lowerId };

        var merged = SecondLifeAvatarComposition.Apply(
            baked,
            new Dictionary<int, WorldSurfaceMaterial>
            {
                [SecondLifeAvatarGeometryBuilder.UpperBodyMaterialFace] = new WorldSurfaceMaterial
                {
                    TextureId = composedUpperId,
                },
            });

        Assert.Equal(composedUpperId, merged[SecondLifeAvatarGeometryBuilder.UpperBodyMaterialFace].TextureId);
        Assert.Equal(headId, merged[SecondLifeAvatarGeometryBuilder.HeadMaterialFace].TextureId);
        Assert.Equal(lowerId, merged[SecondLifeAvatarGeometryBuilder.LowerBodyMaterialFace].TextureId);
        Assert.Equal(upperBakeId, baked[SecondLifeAvatarGeometryBuilder.UpperBodyMaterialFace].TextureId);
    }

    [Fact]
    public void CompositionPadsShortBakedListsAndReusesUnchangedMaterials()
    {
        var composedId = Guid.Parse("55555555-5555-5555-5555-555555555555");
        var overrides = new Dictionary<int, WorldSurfaceMaterial>
        {
            [SecondLifeAvatarGeometryBuilder.SkirtMaterialFace] = new WorldSurfaceMaterial
            {
                TextureId = composedId,
                AlphaMode = WorldAlphaMode.Blend,
                DoubleSided = true,
            },
        };

        var merged = SecondLifeAvatarComposition.Apply(Array.Empty<WorldSurfaceMaterial>(), overrides);

        Assert.Equal(SecondLifeAvatarGeometryBuilder.SkirtMaterialFace + 1, merged.Count);
        Assert.Equal(composedId, merged[SecondLifeAvatarGeometryBuilder.SkirtMaterialFace].TextureId);
        Assert.True(merged[SecondLifeAvatarGeometryBuilder.SkirtMaterialFace].DoubleSided);
        Assert.Same(merged, SecondLifeAvatarComposition.Apply(merged, overrides));
        // Signing in again: the layers came before the avatar's own faces, and the next look at the list failed
        Assert.DoesNotContain(null, merged);
        var target = Enumerable.Range(0, 45).Select(static _ => new WorldSurfaceMaterial { TextureId = Guid.NewGuid() }).ToArray();
        Assert.Same(target, WorldAvatarBakeVisibility.HoldPreviousBakes(target, merged, static _ => false, out _));
    }
}
