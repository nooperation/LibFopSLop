using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Tests;

public sealed class BulkUploadPlannerTests
{
    private static readonly ViewerBenefits Benefits = new()
    {
        TextureUploadCost = 10,
        SoundUploadCost = 11,
        AnimationUploadCost = 12,
        LargeTextureUploadCosts = [50],
    };

    [Theory]
    // Under the limit: biasedScaleToPowerOfTwo(2048) rounds down unless 1.75x over the lower power.
    [InlineData(1000, 600, true, 1024, 512)]
    [InlineData(1900, 1900, true, 2048, 2048)]
    [InlineData(100, 30, true, 64, 32)]
    [InlineData(100, 27, true, 64, 16)]
    // Over the limit: scale to fit, then contract to a power of two (aspect kept before rounding).
    [InlineData(3000, 1500, true, 2048, 1024)]
    [InlineData(4000, 1000, false, 1024, 256)]
    [InlineData(1900, 1900, false, 1024, 1024)]
    public void TextureSizeFollowsDoBulkUpload(int width, int height, bool allow2k, int expectedWidth, int expectedHeight)
    {
        Assert.Equal((expectedWidth, expectedHeight), BulkUploadPlanner.TargetTextureSize(width, height, allow2k));
    }

    [Fact]
    public void PlanCountsCostsAndLargeTextures()
    {
        var sizes = new Dictionary<string, (int, int)?>
        {
            ["big.png"] = (1900, 1900),
            ["small.tga"] = (512, 512),
            ["broken.jpg"] = null,
        };
        string[] files = ["big.png", "small.tga", "broken.jpg", "beep.ogg", "wave.anim", "walk.bvh", "notes.txt", "click.wav"];
        var plan = BulkUploadPlanner.Plan(files, Benefits, allow2k: true, path => sizes[path], path => path != "click.wav");

        Assert.Equal(["big", "small", "beep", "wave"], plan.Entries.Select(entry => entry.AssetName));
        Assert.Equal(50 + 10 + 11 + 12, plan.TotalCost);
        Assert.Equal(1, plan.LargeTextureCount);
        Assert.Equal(1, plan.BvhCount);
        Assert.Equal(4, plan.SkippedCount);
        Assert.Equal(BulkUploadPlanner.IncompatibleNotice, plan.Notice);

        // Scaling to 1024 px drops the 2K price.
        var small = BulkUploadPlanner.Plan(files, Benefits, allow2k: false, path => sizes[path], path => path != "click.wav");
        Assert.Equal(10 + 10 + 11 + 12, small.TotalCost);
        Assert.Equal(0, small.LargeTextureCount);
    }

    [Fact]
    public void MaterialsCountEachAndPayForASharedTextureOnce()
    {
        BulkMaterialTexture wood = new("wood", 10, false), metal = new("metal", 50, true);
        var files = new Dictionary<string, BulkMaterials?>
        {
            ["a.glb"] = new(2, [wood, metal]),
            ["b.GLTF"] = new(1, [wood]),
            ["shape only.glb"] = null,
        };
        var plan = BulkUploadPlanner.Plan([.. files.Keys], Benefits, allow2k: true, _ => null, readMaterials: path => files[path]);

        Assert.Equal([(BulkUploadKind.Materials, 2, 60), (BulkUploadKind.Materials, 1, 0)], plan.Entries.Select(entry => (entry.Kind, entry.ItemCount, entry.Cost)));
        Assert.Equal((60, 1, 1), (plan.TotalCost, plan.LargeTextureCount, plan.SkippedCount));
        Assert.Equal(BulkUploadPlanner.IncompatibleNotice, plan.Notice);
    }

    [Fact]
    public void NoticesMatchUploadBulk()
    {
        Assert.Null(BulkUploadPlanner.Plan(["a.anim"], Benefits, true, _ => null).Notice);
        Assert.Equal(BulkUploadPlanner.BvhNotice, BulkUploadPlanner.Plan(["a.anim", "b.bvh"], Benefits, true, _ => null).Notice);
        Assert.Equal(BulkUploadPlanner.BvhNotice, BulkUploadPlanner.Plan(["b.bvh"], Benefits, true, _ => null).Notice);
        Assert.Equal(BulkUploadPlanner.NoCompatibleNotice, BulkUploadPlanner.Plan(["b.bvh", "c.txt"], Benefits, true, _ => null).Notice);
        Assert.Equal(BulkUploadKind.Texture, BulkUploadPlanner.Classify("X.JPEG"));
        Assert.Equal(BulkUploadKind.Sound, BulkUploadPlanner.Classify("x.wav"));
    }

    [Fact]
    public void AssetNamesAreSanitizedLikeDoBulkUpload()
    {
        Assert.Equal("caf? a?b", BulkUploadPlanner.SanitizeAssetName("  café a|b\t"));
    }

    [Fact]
    public void PreparedTexturesDecodeAtThePlannedSize()
    {
        var rgba = new byte[30 * 20 * 4];
        for (var index = 0; index < rgba.Length; index += 4)
        {
            rgba[index] = (byte)index;
            rgba[index + 1] = 80;
            rgba[index + 2] = 160;
            rgba[index + 3] = 255;
        }

        var png = PngEncoder.EncodeRgbaTopDown(30, 20, rgba);
        var codestream = BulkUploadPlanner.PrepareTexture(png, 32, 16);
        var decoded = LocalImageDecoder.DecodeOriginal(codestream);
        Assert.NotNull(decoded);
        Assert.Equal((32, 16), (decoded.Value.Width, decoded.Value.Height));
    }
}
