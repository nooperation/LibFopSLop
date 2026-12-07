using System.Buffers.Binary;
using System.Text;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SecondLifeWearableCompositorTests
{
    private static readonly Lazy<SecondLifeSkeleton> s_skeleton = new(SecondLifeSkeleton.LoadDefault);

    [Fact]
    public void TgaAlphaDecodesUncompressedMonochromeAndFlipsBottomOrigin()
    {
        var tga = new byte[18 + 4];
        tga[2] = 3;
        BinaryPrimitives.WriteUInt16LittleEndian(tga.AsSpan(12), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(tga.AsSpan(14), 2);
        tga[16] = 8;
        tga[18] = 10;
        tga[19] = 20;
        tga[20] = 30;
        tga[21] = 40;

        var alpha = SecondLifeTgaAlpha.Parse(tga);

        Assert.Equal((2, 2), (alpha.Width, alpha.Height));
        Assert.Equal(new byte[] { 30, 40, 10, 20 }, alpha.Alpha);
    }

    [Fact]
    public void CompositorAppliesGlobalColorToAStaticTexture()
    {
        var definition = LoadDefinition(
            """
            <linden_avatar>
              <global_color name="skin_color">
                <param id="1" name="skin_red" value_min="0" value_max="1" value_default="1">
                  <param_color><value color="255,0,0,255" /></param_color>
                </param>
              </global_color>
              <layer_set body_region="head" width="4" height="4" clear_alpha="false">
                <layer name="base" global_color="skin_color" write_all_channels="true">
                  <texture local_texture="head_bodypaint" />
                </layer>
              </layer_set>
            </linden_avatar>
            """);
        var texture = new WorldTextureAsset(
            Guid.NewGuid(),
            2,
            2,
            [255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255],
            false);

        var composed = Assert.Single(SecondLifeWearableCompositor.Compose(
            definition,
            [
                new SecondLifeWearableInstance(
                    1,
                    new Dictionary<int, WorldTextureAsset> { [SecondLifeAvatarTextureIndices.HeadBodyPaint] = texture },
                    new Dictionary<int, float>()),
            ],
            new Dictionary<int, float> { [1] = 1 },
            SecondLifeVisualParamSex.Female,
            maximumDimension: 4));

        Assert.Equal("head", composed.BodyRegion);
        Assert.Equal(4, composed.Width);
        for (var index = 0; index < composed.Rgba.Length; index += 4)
        {
            Assert.Equal(255, composed.Rgba[index]);
            Assert.Equal(0, composed.Rgba[index + 1]);
            Assert.Equal(0, composed.Rgba[index + 2]);
            Assert.Equal(255, composed.Rgba[index + 3]);
        }
    }

    [Fact]
    public void AlphaOnlyLayerMultipliesCoverageInsteadOfPaintingWhite()
    {
        var definition = LoadDefinition(
            """
            <linden_avatar>
              <layer_set body_region="skirt" width="4" height="4" clear_alpha="false">
                <layer name="skirt_fabric" write_all_channels="true">
                  <texture local_texture="skirt" />
                </layer>
                <layer name="skirt_fabric_alpha">
                  <param id="858" name="Skirt Length" wearable="skirt" value_min="0" value_max="1" value_default="1">
                    <param_alpha tga_file="skirt_length_alpha.tga" domain="0" multiply_blend="true" />
                  </param>
                </layer>
              </layer_set>
            </linden_avatar>
            """);
        var texture = new WorldTextureAsset(
            Guid.NewGuid(),
            2,
            2,
            [
                255, 0, 0, 255, 255, 0, 0, 255,
                255, 0, 0, 255, 255, 0, 0, 255,
            ],
            false);

        var composed = Assert.Single(SecondLifeWearableCompositor.Compose(
            definition,
            [
                new SecondLifeWearableInstance(
                    SecondLifeWearable.SkirtType,
                    new Dictionary<int, WorldTextureAsset> { [SecondLifeAvatarTextureIndices.Skirt] = texture },
                    new Dictionary<int, float>()),
            ],
            new Dictionary<int, float>(),
            SecondLifeVisualParamSex.Female,
            maximumDimension: 4));

        Assert.Equal("skirt", composed.BodyRegion);
        for (var index = 0; index < composed.Rgba.Length; index += 4)
        {
            Assert.Equal(255, composed.Rgba[index]);
            Assert.Equal(0, composed.Rgba[index + 1]);
            Assert.Equal(0, composed.Rgba[index + 2]);
            Assert.NotEqual(0, composed.Rgba[index + 3]);
        }
    }

    [Fact]
    public void CompositorSkipsWearableLayerWhenNoTextureIsWorn()
    {
        var definition = LoadDefinition(
            """
            <linden_avatar>
              <layer_set body_region="head" width="2" height="2" clear_alpha="false">
                <layer name="base" write_all_channels="true">
                  <texture local_texture="head_bodypaint" />
                </layer>
              </layer_set>
            </linden_avatar>
            """);

        var composed = Assert.Single(SecondLifeWearableCompositor.Compose(
            definition,
            Array.Empty<SecondLifeWearableInstance>(),
            new Dictionary<int, float>(),
            SecondLifeVisualParamSex.Female,
            maximumDimension: 2));

        Assert.All(Enumerable.Range(0, 4), pixel => Assert.Equal(0, composed.Rgba[pixel * 4]));
        Assert.All(Enumerable.Range(0, 4), pixel => Assert.Equal(255, composed.Rgba[pixel * 4 + 3]));
    }

    [Fact]
    public void TgaImageDecodesBottomOrigin24BitBgr()
    {
        var tga = new byte[18 + 6];
        tga[2] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(tga.AsSpan(12), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(tga.AsSpan(14), 1);
        tga[16] = 24;
        tga[17] = 0;
        tga[18] = 10;
        tga[19] = 20;
        tga[20] = 30;
        tga[21] = 40;
        tga[22] = 50;
        tga[23] = 60;

        var image = SecondLifeTgaImage.Parse(tga);

        Assert.Equal((2, 1), (image.Width, image.Height));
        Assert.Equal(new byte[] { 30, 20, 10, 255, 60, 50, 40, 255 }, image.Rgba);
    }

    [Fact]
    public void TgaImageDecodesTopOrigin32BitRle()
    {
        var tga = new byte[18 + 1 + 8 + 1 + 4];
        tga[2] = 10;
        BinaryPrimitives.WriteUInt16LittleEndian(tga.AsSpan(12), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(tga.AsSpan(14), 2);
        tga[16] = 32;
        tga[17] = 0x20;
        var offset = 18;
        tga[offset++] = 0x01;
        tga[offset++] = 1;
        tga[offset++] = 2;
        tga[offset++] = 3;
        tga[offset++] = 4;
        tga[offset++] = 5;
        tga[offset++] = 6;
        tga[offset++] = 7;
        tga[offset++] = 8;
        tga[offset++] = 0x81;
        tga[offset++] = 9;
        tga[offset++] = 10;
        tga[offset++] = 11;
        tga[offset++] = 12;

        var image = SecondLifeTgaImage.Parse(tga);

        Assert.Equal(new byte[] { 3, 2, 1, 4, 7, 6, 5, 8, 11, 10, 9, 12, 11, 10, 9, 12 }, image.Rgba);
    }

    [Fact]
    public void TgaGrayscaleMaskBecomesWhiteRgbWithLuminanceAlpha()
    {
        var tga = new byte[18 + 1];
        tga[2] = 3;
        BinaryPrimitives.WriteUInt16LittleEndian(tga.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(tga.AsSpan(14), 1);
        tga[16] = 8;
        tga[17] = 0x20;
        tga[18] = 128;

        var mask = SecondLifeTgaImage.Parse(tga).ToMask();

        Assert.Equal(new byte[] { 255, 255, 255, 128 }, mask.Rgba);
    }

    [Fact]
    public void VisibilityMaskPointingAtTheInvisibleSentinelHidesTheRegion()
    {
        var definition = LoadDefinition(
            """
            <linden_avatar>
              <layer_set body_region="head" width="2" height="2">
                <layer name="base">
                  <texture tga_file="head_skingrain.tga" />
                </layer>
                <layer name="head alpha" visibility_mask="true">
                  <texture local_texture="head_alpha" />
                </layer>
              </layer_set>
            </linden_avatar>
            """);
        var invisible = new WorldTextureAsset(
            SecondLifeAvatarTextureIds.Invisible,
            1,
            1,
            [0, 0, 0, 255],
            true);

        var composed = Assert.Single(SecondLifeWearableCompositor.Compose(
            definition,
            [
                new SecondLifeWearableInstance(
                    13,
                    new Dictionary<int, WorldTextureAsset>
                    {
                        [SecondLifeAvatarTextureIndices.HeadAlpha] = invisible,
                    },
                    new Dictionary<int, float>()),
            ],
            new Dictionary<int, float>(),
            SecondLifeVisualParamSex.Female,
            maximumDimension: 2));

        Assert.All(Enumerable.Range(0, 4), pixel => Assert.Equal(0, composed.Rgba[pixel * 4 + 3]));
    }

    [Fact]
    public void SkirtRegionOnlyAppearsWhenASkirtIsWorn()
    {
        var definition = LoadDefinition(
            """
            <linden_avatar>
              <layer_set body_region="skirt" width="2" height="2">
                <layer name="fabric" write_all_channels="true">
                  <texture local_texture="skirt" />
                </layer>
              </layer_set>
            </linden_avatar>
            """);
        var skirtTexture = new WorldTextureAsset(
            Guid.NewGuid(),
            1,
            1,
            [255, 0, 0, 255],
            false);

        var withoutSkirt = SecondLifeWearableCompositor.Compose(
            definition,
            Array.Empty<SecondLifeWearableInstance>(),
            new Dictionary<int, float>(),
            SecondLifeVisualParamSex.Female,
            maximumDimension: 2);
        Assert.DoesNotContain(withoutSkirt, texture => texture.BodyRegion == "skirt");

        var withSkirt = SecondLifeWearableCompositor.Compose(
            definition,
            [
                new SecondLifeWearableInstance(
                    SecondLifeWearable.SkirtType,
                    new Dictionary<int, WorldTextureAsset>
                    {
                        [SecondLifeAvatarTextureIndices.Skirt] = skirtTexture,
                    },
                    new Dictionary<int, float>()),
            ],
            new Dictionary<int, float>(),
            SecondLifeVisualParamSex.Female,
            maximumDimension: 2);
        var skirt = Assert.Single(withSkirt);
        Assert.Equal("skirt", skirt.BodyRegion);
        Assert.Equal((255, 0, 0), (skirt.Rgba[0], skirt.Rgba[1], skirt.Rgba[2]));
    }

    [Fact]
    public void HeadStaticLayersCompositeToAnOpaqueSkinTexture()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;
        var weights = SecondLifeAvatarGeometryBuilder.DecodeDefaultWeights(ReadOnlySpan<byte>.Empty);
        var composed = SecondLifeWearableCompositor.Compose(
            definition,
            Array.Empty<SecondLifeWearableInstance>(),
            weights,
            SecondLifeVisualParamSex.Female,
            maximumDimension: 64);
        var head = composed.Single(texture => texture.BodyRegion == "head");
        var offset = (32 * head.Width + 32) * 4;
        var alpha = head.Rgba[offset + 3];
        var rgb = (head.Rgba[offset], head.Rgba[offset + 1], head.Rgba[offset + 2]);
        Assert.True(alpha > 200, $"The head base layers were not opaque: alpha={alpha} rgb={rgb}");
        Assert.True(
            rgb.Item1 > rgb.Item3,
            $"The default skin tone was not warm: rgb={rgb}");
    }

    private static SecondLifeAvatarDefinition LoadDefinition(string xml)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        return SecondLifeAvatarDefinition.Load(s_skeleton.Value, stream);
    }
}
