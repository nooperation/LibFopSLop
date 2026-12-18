using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SecondLifeAvatarLodTests
{
    [Fact]
    public void PixelAreaFollowsCalcPixelArea()
    {
        // pipeline.cpp:2209-2231 at 20 m (no near ramp) and 4 m (d * d / 16 = 1 m).
        var far = SecondLifeAvatarLod.PixelArea(20f, 1.3f, 1000f);
        var farRadius = MathF.Atan(1.3f / 20f) * 1000f;
        Assert.Equal(farRadius * farRadius * MathF.PI, far, 2);

        var near = SecondLifeAvatarLod.PixelArea(4f, 1.3f, 1000f);
        var nearRadius = MathF.Atan(1.3f / 1f) * 1000f;
        Assert.Equal(nearRadius * nearRadius * MathF.PI, near, 1);
    }

    [Fact]
    public void AdjustedAreaScalesForSelfOthersAndCrowds()
    {
        // llvoavatar.cpp updateJointLODs with RenderAvatarLODFactor 0.5: lod_factor 0.65, crowd floor 0.425 at 25+.
        Assert.Equal(1000f * 0.16f, SecondLifeAvatarLod.AdjustedPixelArea(1000f, isSelf: true, fullDetail: false, visibleAvatars: 50), 3);
        Assert.Equal(100000000f, SecondLifeAvatarLod.AdjustedPixelArea(1000f, isSelf: true, fullDetail: true, visibleAvatars: 0));
        Assert.Equal(1000f * 0.16f * 0.65f * 0.65f, SecondLifeAvatarLod.AdjustedPixelArea(1000f, false, false, visibleAvatars: 3), 3);
        Assert.Equal(1000f * 0.16f * 0.65f * 0.65f * 0.425f * 0.425f, SecondLifeAvatarLod.AdjustedPixelArea(1000f, false, false, visibleAvatars: 30), 3);
    }

    [Fact]
    public void GraphicsTiersSetTheFeatureTableFactors()
    {
        // featuretable.txt: RenderAvatarLODFactor Low 0, Mid+ 1.0; RenderTreeLODFactor Low 0, Mid-High 0.5, Ultra 1.0.
        Assert.Equal(0f, SecondLifeAvatarLod.QualityLodFactor(0));
        Assert.Equal(1f, SecondLifeAvatarLod.QualityLodFactor(1));
        Assert.Equal(1f, SecondLifeAvatarLod.QualityLodFactor(3));
        Assert.Equal(0f, LibFopSLop.Avalonia.World.WorldFoliageMeshBuilder.QualityTreeLodFactor(0));
        Assert.Equal(0.5f, LibFopSLop.Avalonia.World.WorldFoliageMeshBuilder.QualityTreeLodFactor(2));
        Assert.Equal(1f, LibFopSLop.Avalonia.World.WorldFoliageMeshBuilder.QualityTreeLodFactor(3));

        // Factor 1: no tweak, crowd floor clamp_rescale(1, 0, 1, 0.25, 0.6) = 0.6; factor 0: tweak 0.3, floor 0.25.
        Assert.Equal(1000f * 0.16f, SecondLifeAvatarLod.AdjustedPixelArea(1000f, false, false, 3, 1f), 3);
        Assert.Equal(1000f * 0.16f * 0.36f, SecondLifeAvatarLod.AdjustedPixelArea(1000f, false, false, 40, 1f), 3);
        Assert.Equal(1000f * 0.16f * 0.09f * 0.0625f, SecondLifeAvatarLod.AdjustedPixelArea(1000f, false, false, 40, 0f), 3);
    }

    [Fact]
    public void BucketsSwitchOnlyPastTheHysteresisBand()
    {
        Assert.Equal(0, SecondLifeAvatarLod.Bucket(200000f));
        Assert.Equal(1, SecondLifeAvatarLod.Bucket(30000f));
        Assert.Equal(5, SecondLifeAvatarLod.Bucket(10f));

        // Just above the 25600 threshold from bucket 2 is not enough to refine; well above it is.
        Assert.Equal(2, SecondLifeAvatarLod.Bucket(26000f, currentBucket: 2));
        Assert.Equal(1, SecondLifeAvatarLod.Bucket(25600f * 1.3f, currentBucket: 2));
        // Just below 25600 from bucket 1 stays; well below it coarsens.
        Assert.Equal(1, SecondLifeAvatarLod.Bucket(25000f, currentBucket: 1));
        Assert.Equal(2, SecondLifeAvatarLod.Bucket(25600f / 1.3f, currentBucket: 1));
        Assert.Equal(3, SecondLifeAvatarLod.Bucket(3000f, currentBucket: -1));
    }

    [Fact]
    public void EachPartPicksItsFinestReachedMesh()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;
        // avatar_lad.xml: eyes have 320 and 80 px meshes only, hair goes down to a 20 px level.
        Assert.Equal(0, SecondLifeAvatarLod.SelectMesh(definition, "eyeBallLeftMesh", 0)!.Lod);
        Assert.Equal(1, SecondLifeAvatarLod.SelectMesh(definition, "eyeBallLeftMesh", 2)!.Lod);
        Assert.Null(SecondLifeAvatarLod.SelectMesh(definition, "eyeBallLeftMesh", 3));
        Assert.Equal(3, SecondLifeAvatarLod.SelectMesh(definition, "upperBodyMesh", 3)!.Lod);
        Assert.Equal(4, SecondLifeAvatarLod.SelectMesh(definition, "upperBodyMesh", 5)!.Lod);
        Assert.Equal(4, SecondLifeAvatarLod.SelectMesh(definition, "hairMesh", 4)!.Lod);
        Assert.Equal(5, SecondLifeAvatarLod.SelectMesh(definition, "hairMesh", 5)!.Lod);
    }

    [Fact]
    public void CoarseBucketsDrawFewerTrianglesOverCompactedVertices()
    {
        var full = SecondLifeAvatarGeometryBuilder.BuildDefault([], new SecondLifeAvatarGeometryOptions { BindPose = true });
        var coarse = SecondLifeAvatarGeometryBuilder.BuildDefault([], new SecondLifeAvatarGeometryOptions { BindPose = true, LodBucket = 3 });

        Assert.True(coarse.TriangleCount * 2 < full.TriangleCount, $"{coarse.TriangleCount} vs {full.TriangleCount}");
        Assert.True(coarse.VertexCount < full.VertexCount);
        Assert.Equal(coarse.VertexCount, coarse.SkinJoints!.Length);
        Assert.Equal(coarse.VertexCount, coarse.SkinWeights!.Length);
        Assert.Equal(coarse.VertexCount, coarse.Normals.Length);
        Assert.All(coarse.Indices, index => Assert.True(index < coarse.VertexCount));
        // Every emitted vertex is referenced, and compacted vertices keep their morphed positions.
        Assert.Equal(coarse.VertexCount, coarse.Indices.Distinct().Count());
        var fullPositions = full.Positions.ToHashSet();
        Assert.All(coarse.Positions, position => Assert.Contains(position, fullPositions));
    }

    [Fact]
    public void PartsWithoutAReachedMeshAreNotDrawn()
    {
        // Eyes stop at 80 px and eyelashes at 320 px (avatar_lad.xml); LLAvatarJoint::updateLOD enables none below that.
        var eyesOnly = new SecondLifeAvatarGeometryOptions
        {
            IncludeHead = false,
            IncludeUpperBody = false,
            IncludeLowerBody = false,
            IncludeHair = false,
            IncludeSkirt = false,
            IncludeEyes = true,
            BindPose = true,
        };
        Assert.True(SecondLifeAvatarGeometryBuilder.BuildDefault([], eyesOnly with { LodBucket = 2 }).TriangleCount > 0);
        Assert.Equal(0, SecondLifeAvatarGeometryBuilder.BuildDefault([], eyesOnly with { LodBucket = 3 }).TriangleCount);
        var lashes = eyesOnly with { IncludeEyes = false, IncludeEyelashes = true };
        Assert.True(SecondLifeAvatarGeometryBuilder.BuildDefault([], lashes).TriangleCount > 0);
        Assert.Equal(0, SecondLifeAvatarGeometryBuilder.BuildDefault([], lashes with { LodBucket = 1 }).TriangleCount);
    }
}
