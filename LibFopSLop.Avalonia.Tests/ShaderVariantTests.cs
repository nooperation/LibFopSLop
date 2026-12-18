using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ShaderVariantTests
{
    private const int Mode0 = 0;
    private const int Mode1 = 1 << 26;
    private const int LightsZero = 1 << 0;
    private const int MirrorZero = 1 << 2;
    private const int TwoLightSlots = 1 << 13;
    private const int FourLightSlots = 2 << 13;
    private const int SingleSpot = 1 << 15;
    private const int GlowPass = 2 << 19;
    private const int NoNormalMap = 1 << 22;
    private const int SkinZero = 1 << 24;

    [Fact]
    public void WorldShaderKeepsTheSuppressionTestTheAlphaOnlyProgramRewrites()
    {
        // Glow and glow suppression share one program only while this exact test exists in every world fragment
        // shader; without it the group keeps them apart (correct, but two switches per glowing blend face).
        var method = typeof(WorldViewport).GetMethod("GetShaderSources", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(method);
        var sources = Assert.IsAssignableFrom<IReadOnlyList<(string Name, string VertexShader, string FragmentShader)>>(
            method.Invoke(null, [global::Avalonia.OpenGL.GlProfileType.OpenGLES]));
        Assert.Contains(GlProgramVariantGroup.SuppressionPassTest, sources[0].FragmentShader, StringComparison.Ordinal);
    }

    [Fact]
    public void BaseArrayVariantsServeOnlyDrawsWithTheSameBaseSampler()
    {
        const int BaseArray = 1 << GlProgramVariantGroup.BaseArrayBit;
        Assert.True(GlProgramVariantGroup.CanServe(Mode0 | BaseArray, Mode0 | BaseArray));
        Assert.False(GlProgramVariantGroup.CanServe(Mode0 | BaseArray, Mode0));
        Assert.False(GlProgramVariantGroup.CanServe(Mode0, Mode0 | BaseArray));

        // Glow passes sample base alpha, so they keep the bit.
        Assert.Equal(
            GlowPass | NoNormalMap | BaseArray,
            GlProgramVariantGroup.CollapseAlphaOnlyPass(GlowPass | LightsZero | BaseArray, 0));
    }

    [Fact]
    public void WorldAndShadowShadersSampleArraysOnlyInTheModernDialects()
    {
        var world = typeof(WorldViewport).GetMethod("GetShaderSources", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        var shadow = typeof(WorldViewport).GetMethod("GetShadowShaderSources", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(world);
        Assert.NotNull(shadow);
        foreach (var method in new[] { world, shadow })
        {
            var sources = Assert.IsAssignableFrom<IReadOnlyList<(string Name, string VertexShader, string FragmentShader)>>(
                method.Invoke(null, [global::Avalonia.OpenGL.GlProfileType.OpenGL]));
            foreach (var source in sources)
            {
                var modern = source.Name is "GLSL ES 3.00" or "GLSL 1.50";
                Assert.Equal(modern, source.FragmentShader.Contains(WorldViewport.BaseArrayDefine, StringComparison.Ordinal));
            }
        }

        // The variant group folds exactly this test; it must exist once in the world fragment.
        var es3 = Assert.IsAssignableFrom<IReadOnlyList<(string Name, string VertexShader, string FragmentShader)>>(
            world.Invoke(null, [global::Avalonia.OpenGL.GlProfileType.OpenGLES]))[0].FragmentShader;
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(es3, System.Text.RegularExpressions.Regex.Escape(GlProgramVariantGroup.BaseArrayTest)));
    }

    [Fact]
    public void AlphaOnlyPassesKeepOnlySamplerBits()
    {
        const int EmissiveZero = 1 << 21;
        const int LightsZero = 1 << 0;
        const int SuppressionPass = 3 << 19;
        var scene = LightsZero | SkinZero;
        Assert.Equal(scene, GlProgramVariantGroup.CollapseAlphaOnlyPass(scene, 0));
        Assert.Equal(
            GlowPass | SkinZero | EmissiveZero | NoNormalMap,
            GlProgramVariantGroup.CollapseAlphaOnlyPass(GlowPass | LightsZero | SkinZero | EmissiveZero, 0));
        Assert.Equal(
            GlProgramVariantGroup.CollapseAlphaOnlyPass(SuppressionPass | NoNormalMap, 0),
            GlProgramVariantGroup.CollapseAlphaOnlyPass(SuppressionPass, 0));
    }

    [Fact]
    public void AVariantServesDrawsThatNeedNoMoreThanItCompiles()
    {
        // Eight light slots serve a draw with two lights; two slots do not serve four.
        Assert.True(GlProgramVariantGroup.CanServe(Mode0 | MirrorZero, Mode0 | MirrorZero | TwoLightSlots));
        Assert.False(GlProgramVariantGroup.CanServe(Mode0 | TwoLightSlots, Mode0 | FourLightSlots));
        Assert.True(GlProgramVariantGroup.CanServe(Mode0 | FourLightSlots, Mode0 | TwoLightSlots));

        // A variant with lights compiled out cannot draw a lit batch; a lit variant can draw an unlit one.
        Assert.False(GlProgramVariantGroup.CanServe(Mode0 | LightsZero, Mode0 | TwoLightSlots));
        Assert.True(GlProgramVariantGroup.CanServe(Mode0 | TwoLightSlots, Mode0 | LightsZero));

        // The mirror path compiled out only serves draws with the mirror off.
        Assert.False(GlProgramVariantGroup.CanServe(Mode0 | MirrorZero, Mode0));
        Assert.True(GlProgramVariantGroup.CanServe(Mode0, Mode0 | MirrorZero));

        // One projector slot cannot serve two; render modes never mix.
        Assert.False(GlProgramVariantGroup.CanServe(Mode0 | SingleSpot, Mode0));
        Assert.False(GlProgramVariantGroup.CanServe(Mode0, Mode1));

        // Mask passes never mix; a variant without the normal-map sampler or skinning only serves draws
        // without them, while the full variant serves both.
        Assert.False(GlProgramVariantGroup.CanServe(Mode0, Mode0 | GlowPass));
        Assert.False(GlProgramVariantGroup.CanServe(Mode0 | NoNormalMap, Mode0));
        Assert.True(GlProgramVariantGroup.CanServe(Mode0, Mode0 | NoNormalMap));
        Assert.False(GlProgramVariantGroup.CanServe(Mode0 | SkinZero, Mode0));
        Assert.True(GlProgramVariantGroup.CanServe(Mode0, Mode0 | SkinZero));
    }
}
