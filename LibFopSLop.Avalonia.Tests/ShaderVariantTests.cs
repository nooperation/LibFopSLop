using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ShaderVariantTests
{
    private const int Mode0 = 0;
    private const int Mode1 = 1 << GlProgramVariantGroup.RenderModeShift;
    private const int Lite = 1 << GlProgramVariantGroup.LiteShadingShift;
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

    [Fact]
    public void LiteShadingVariantsNeverMixWithOfficialOnes()
    {
        Assert.False(GlProgramVariantGroup.CanServe(Mode0, Mode0 | Lite));
        Assert.False(GlProgramVariantGroup.CanServe(Mode0 | Lite, Mode0));
        Assert.False(GlProgramVariantGroup.CanServe(Mode0 | Lite, Mode0 | (2 << GlProgramVariantGroup.LiteShadingShift)));
        Assert.True(GlProgramVariantGroup.CanServe(Mode0 | Lite, Mode0 | Lite | LightsZero));
    }

    [Fact]
    public void LiteShadingIgnoresTheInputsItsPathNeverReads()
    {
        const int DebugZero = 1 << 5;
        const int ProbesZero = 1 << 3;

        // Off: the key is untouched.
        Assert.Equal(DebugZero | NoNormalMap, GlProgramVariantGroup.ApplyLiteShading(DebugZero | NoNormalMap, 0, 0));

        // Two prim draws that differ in the mirror, probes and normal map get one lite key; lights still split.
        var plain = GlProgramVariantGroup.ApplyLiteShading(DebugZero | MirrorZero | ProbesZero | NoNormalMap | LightsZero, 0, 1);
        var mapped = GlProgramVariantGroup.ApplyLiteShading(DebugZero | LightsZero, 0, 1);
        Assert.Equal(plain, mapped);
        Assert.NotEqual(plain, GlProgramVariantGroup.ApplyLiteShading(DebugZero | TwoLightSlots, 0, 1));
        Assert.Equal(1, (plain >> GlProgramVariantGroup.LiteShadingShift) & 3);

        // A debug view takes the official path, so its key keeps every input; water (mode 2) always does.
        Assert.Equal(NoNormalMap | Lite, GlProgramVariantGroup.ApplyLiteShading(NoNormalMap, 0, 1));
        Assert.Equal(DebugZero | Lite, GlProgramVariantGroup.ApplyLiteShading(DebugZero, 2, 1));
    }

    private static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> WorldShaderSources(global::Avalonia.OpenGL.GlProfileType profile)
    {
        var method = typeof(WorldViewport).GetMethod("GetShaderSources", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(method);
        return Assert.IsAssignableFrom<IReadOnlyList<(string Name, string VertexShader, string FragmentShader)>>(method.Invoke(null, [profile]));
    }

    [Theory]
    [InlineData(global::Avalonia.OpenGL.GlProfileType.OpenGLES)]
    [InlineData(global::Avalonia.OpenGL.GlProfileType.OpenGL)]
    public void WorldShadersDeclareNoFlatVarying(global::Avalonia.OpenGL.GlProfileType profile)
    {
        // OpenGL takes a flat varying from a triangle's last vertex, Direct3D from its first, so ANGLE's Direct3D 11
        // back end routes every draw of a program that has one through a geometry shader. Measured 2026-12-22 on the
        // world program: the geometry stages of every draw cost three times as much (lite Bonifacio scene pass GPU
        // 4.0 ms with the one flat varying, 2.85 ms without). Give all three vertices the same value instead.
        foreach (var (name, vertex, fragment) in WorldShaderSources(profile))
        {
            Assert.DoesNotMatch(@"\bflat\s+(in|out|varying)\b", vertex);
            Assert.DoesNotMatch(@"\bflat\s+(in|out|varying)\b", fragment);
            Assert.False(string.IsNullOrEmpty(name));
        }
    }

    [Fact]
    public void PlainCoordinateVariantsLeaveTheExtraSetsAndTheParticleBranchOutOfTheVertexStage()
    {
        const int PlainCoordinates = 1 << GlProgramVariantGroup.PlainCoordinatesBit;
        const int BaseArray = 1 << GlProgramVariantGroup.BaseArrayBit;
        var vertex = WorldShaderSources(global::Avalonia.OpenGL.GlProfileType.OpenGLES)[0].VertexShader;

        // The rewrite is textual: the world shader must still hold exactly these statements and declarations.
        Assert.Contains(GlProgramVariantGroup.ExtraCoordinate1Assignment, vertex, StringComparison.Ordinal);
        Assert.Contains(GlProgramVariantGroup.ExtraCoordinate2Assignment, vertex, StringComparison.Ordinal);
        Assert.Contains(GlProgramVariantGroup.ExtraCoordinate3Assignment, vertex, StringComparison.Ordinal);
        Assert.Contains("uniform float uParticleInstancing;", vertex, StringComparison.Ordinal);
        Assert.Contains("uniform float uMergeLayerMode;", vertex, StringComparison.Ordinal);
        Assert.Contains("uniform float uSkinEnabled;", vertex, StringComparison.Ordinal);

        // Array page, other coordinate sets possibly in use, skinned: the shader as written.
        Assert.Equal(vertex, GlProgramVariantGroup.SpecializeVertex(vertex, Mode0 | BaseArray));

        var plain = GlProgramVariantGroup.SpecializeVertex(vertex, Mode0 | BaseArray | PlainCoordinates | SkinZero);
        Assert.DoesNotContain(GlProgramVariantGroup.ExtraCoordinate1Assignment, plain, StringComparison.Ordinal);
        Assert.DoesNotContain(GlProgramVariantGroup.ExtraCoordinate2Assignment, plain, StringComparison.Ordinal);
        Assert.DoesNotContain(GlProgramVariantGroup.ExtraCoordinate3Assignment, plain, StringComparison.Ordinal);
        Assert.Contains("vTextureCoordinate1 = vec2(0.0);", plain, StringComparison.Ordinal);
        Assert.Contains("const float uParticleInstancing = 0.0;", plain, StringComparison.Ordinal);
        Assert.Contains("const float uSkinEnabled = 0.0;", plain, StringComparison.Ordinal);
        // A layer-merged draw samples an array page, so the lookup stays switchable there and only there.
        Assert.Contains("uniform float uMergeLayerMode;", plain, StringComparison.Ordinal);
        Assert.Contains("const float uMergeLayerMode = 0.0;", GlProgramVariantGroup.SpecializeVertex(vertex, Mode0 | PlainCoordinates), StringComparison.Ordinal);

        // The particle branch reads the extra sets as instance data: it must be gone with them.
        Assert.Contains("uniform float uParticleInstancing;", GlProgramVariantGroup.SpecializeVertex(vertex, Mode0 | SkinZero), StringComparison.Ordinal);
    }

    [Fact]
    public void PlainCoordinateVariantsOnlyServeDrawsThatReadSetZero()
    {
        const int PlainCoordinates = 1 << GlProgramVariantGroup.PlainCoordinatesBit;
        Assert.False(GlProgramVariantGroup.CanServe(Mode0 | PlainCoordinates, Mode0));
        Assert.True(GlProgramVariantGroup.CanServe(Mode0, Mode0 | PlainCoordinates));
        Assert.True(GlProgramVariantGroup.CanServe(Mode0 | PlainCoordinates, Mode0 | PlainCoordinates | LightsZero));

        // The glow passes keep the bit: it removes vertex work there too.
        Assert.Equal(GlowPass | PlainCoordinates, GlProgramVariantGroup.CollapseAlphaOnlyPass(GlowPass | PlainCoordinates | LightsZero, 1) & ~NoNormalMap);
    }
}
