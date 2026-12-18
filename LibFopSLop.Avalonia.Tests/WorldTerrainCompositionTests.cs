using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldTerrainCompositionTests
{
    // agent-temp/terrainnoise/noise_ref.cpp: the official newview noise.cpp/noise.h code built with MSVC (its CRT rand()
    // after srand(42)), printing noise2 and turbulence2(v, 2) at each point.
    [Theory]
    [InlineData(0f, 0f, 0f, 0f)]
    [InlineData(0.5f, 0.25f, -0.356576264f, -0.409460783f)]
    [InlineData(1.37f, 2.91000009f, -0.320651412f, -0.238629475f)]
    [InlineData(12.3000002f, 45.5999985f, -0.186340228f, -0.0302914977f)]
    [InlineData(255.899994f, 0.100000001f, -0.0121832602f, -0.0358171165f)]
    [InlineData(256.399994f, 300.700012f, 0.327884614f, 0.578110099f)]
    [InlineData(52049.1992f, 52260.5f, 0.238074496f, 0.198105454f)]
    [InlineData(-3.75f, 7.5f, 0.214928538f, 0.148305923f)]
    [InlineData(1000.125f, 999.875f, 0.17221278f, 0.0499091819f)]
    [InlineData(77.6999969f, 128.300003f, 0.292902887f, 0.299694657f)]
    public void NoiseMatchesTheOfficialMsvcBuild(float x, float y, float noise, float turbulence)
    {
        Assert.Equal(noise, SecondLifeTerrainNoise.Noise2(x, y), 6);
        Assert.Equal(turbulence, SecondLifeTerrainNoise.Turbulence2(x, y, 2f), 6);
    }

    [Fact]
    public void BandCornersFollowTheOfficialBilinearOrder()
    {
        // llvlcomposition.cpp bilinear(): wire index 2 ("10") is the x = 1, y = 0 corner, index 1 ("01") x = 0, y = 1.
        // With a flat 0 m terrain and huge ranges, the composition is dominated by -start * 4 / range.
        var ranges = new Vector4(1000f);
        var eastHigh = WorldTerrainComposition.ForRegion(new Vector4(0f, 0f, -500f, 0f), ranges);
        var northHigh = WorldTerrainComposition.ForRegion(new Vector4(0f, -500f, 0f, 0f), ranges);
        var sampler = new FlatSampler();
        var eastAtEast = eastHigh.CompositionAt(255, 0, 0f, ref sampler);
        var eastAtNorth = eastHigh.CompositionAt(0, 255, 0f, ref sampler);
        var northAtNorth = northHigh.CompositionAt(0, 255, 0f, ref sampler);
        Assert.True(eastAtEast > eastAtNorth + 1f, $"{eastAtEast} vs {eastAtNorth}");
        Assert.True(northAtNorth > eastAtNorth + 1f, $"{northAtNorth} vs {eastAtNorth}");
    }

    [Fact]
    public void FarEdgeTakesTheNeighbourValueWithinOneLayerOfOurs()
    {
        var region = new WorldTerrainCompositionRegion(256000, 256000, 0, 0, new Vector4(0f), new Vector4(40f));
        var east = new WorldTerrainCompositionRegion(256256, 256000, 256, 0, new Vector4(-30f), new Vector4(40f));
        var withNeighbour = new WorldTerrainComposition(region, east, null, null, Vector2.Zero);
        var alone = new WorldTerrainComposition(region, null, null, null, Vector2.Zero);
        var sampler = new FlatSampler();
        var ours = alone.CompositionAt(255, 40, 0f, ref sampler);

        // Without a neighbour, getValueScaled clamps the edge to the last column.
        Assert.Equal(ours, alone.CompositionAt(256, 40, 0f, ref sampler));
        var edge = withNeighbour.CompositionAt(256, 40, 0f, ref sampler);
        Assert.True(MathF.Abs(edge - ours) < 1f, $"{edge} vs {ours}");
        Assert.InRange(edge, -3f, 6f);
    }

    [Fact]
    public void RampNoiseUsesGlobalCoordinates()
    {
        var a = new WorldTerrainComposition(new WorldTerrainCompositionRegion(256000, 256000, 0, 0, default, default), null, null, null, Vector2.Zero);
        var b = new WorldTerrainComposition(new WorldTerrainCompositionRegion(255744, 256000, -256, 0, default, default), null, null, null, Vector2.Zero);

        // The same global point seen from two regions' frames gives the same ramp row.
        Assert.Equal(a.RampNoiseAt(10, 20), b.RampNoiseAt(10, 20));
        Assert.InRange(a.RampNoiseAt(10, 20), 0f, 1f);
    }

    [Fact]
    public void ResolverDerivesFramesOriginsAndTheDetailPhase()
    {
        const ulong agent = (256000UL << 32) | 256256UL;
        const ulong eastHandle = (256256UL << 32) | 256256UL;
        var heights = new float[16 * 16];
        var scene = new WorldSceneSnapshot(
            1,
            1,
            Array.Empty<WorldSceneObject>(),
            [
                new WorldTerrainPatch(15, 3, 16, heights) { RegionHandle = agent },
                new WorldTerrainPatch(16, 3, 16, heights) { RegionHandle = eastHandle },
            ],
            new Dictionary<Guid, WorldTextureAsset>(),
            new WorldTerrainMaterial(Array.Empty<Guid>(), [1f, 2f, 3f, 4f], [10f, 20f, 30f, 40f]));
        var resolver = new WorldTerrainCompositionResolver(scene);
        var composition = resolver.For(scene.Terrain[0]);

        Assert.Equal(256000d, composition.Region.GlobalX);
        Assert.Equal(256256d, composition.Region.GlobalY);
        Assert.Equal(0, composition.Region.FrameX);
        Assert.Equal(new Vector4(1f, 2f, 3f, 4f), composition.Region.Starts);
        Assert.NotNull(composition.East);
        Assert.Equal(256, composition.East!.Value.FrameX);
        Assert.Null(composition.North);

        // lldrawpoolterrain.cpp: fmod(256000, 12) / 12 and fmod(256256, 12) / 12.
        Assert.Equal((float)(256000 % 12 / 12.0), composition.DetailOffset.X, 6);
        Assert.Equal((float)(256256 % 12 / 12.0), composition.DetailOffset.Y, 6);
        Assert.Equal(composition.DetailOffset, resolver.For(scene.Terrain[1]).DetailOffset);
    }

    [Fact]
    public void NullDetailIdsKeepTheDefaultTextures()
    {
        // llvlcomposition.cpp:578-583 ignores a null id, leaving the constructor's dirt/grass/mountain/rock default.
        var custom = Guid.NewGuid();
        var resolved = WorldTerrainMaterial.ResolveDetailTextureIds([Guid.Empty, custom, Guid.Empty]);

        Assert.Equal(new Guid("0bc58228-74a0-7e83-89bc-5c23464bcec5"), resolved[0]);
        Assert.Equal(custom, resolved[1]);
        Assert.Equal(new Guid("303cd381-8560-7579-23f1-f0a880799740"), resolved[2]);
        Assert.Equal(new Guid("53a2f406-4895-1d13-d541-d2e3b86bc19c"), resolved[3]);
        Assert.True(WorldTerrainMaterial.IsDefaultDetailTexture(resolved[0]));
        Assert.False(WorldTerrainMaterial.IsDefaultDetailTexture(custom));
    }

    private readonly struct FlatSampler : ITerrainHeightSampler
    {
        public float Sample(int sceneX, int sceneY) => 0f;
    }
}
