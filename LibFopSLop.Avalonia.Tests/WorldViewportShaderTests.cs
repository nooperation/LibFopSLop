using System.Numerics;
using System.Reflection;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldViewportShaderTests
{
    [Fact]
    public void OpenGlesShadersIncludeEsThreeAndEsTwoFallbacks()
    {
        var shaders = GetShaderSources(GlProfileType.OpenGLES);

        Assert.Equal(2, shaders.Count);
        Assert.StartsWith("#version 300 es", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("#version 100", shaders[1].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("attribute vec3 aPosition", shaders[1].VertexShader, StringComparison.Ordinal);
        Assert.Contains("gl_FragColor", shaders[1].FragmentShader, StringComparison.Ordinal);
        Assert.DoesNotContain(" in vec3 ", shaders[1].VertexShader, StringComparison.Ordinal);
    }

    [Fact]
    public void DesktopShadersTryGlesFirstThenDesktopCompatibilityFallbacks()
    {
        var shaders = GetShaderSources(GlProfileType.OpenGL);

        Assert.Equal(4, shaders.Count);
        Assert.StartsWith("#version 300 es", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("#version 100", shaders[1].FragmentShader, StringComparison.Ordinal);
        Assert.StartsWith("#version 150", shaders[2].VertexShader, StringComparison.Ordinal);
        Assert.StartsWith("#version 120", shaders[3].VertexShader, StringComparison.Ordinal);
        Assert.Contains("texture2D", shaders[3].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uPbrFactors", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uEmissiveTexture", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uNormalTextureTransform", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uOcclusionTexture", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uOcclusionTextureRotation", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("ambientOcclusion", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("cotangentFrame", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uCameraPosition", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("fresnelSchlick", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("distributionGGX", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("geometrySmith", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uNormalScale", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uLightCount", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uLightPosition7", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uLightParams3", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("localLight(", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("environmentColor(", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("environmentSpecular", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uProbeCount", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uProbePosition3", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uProbeBox0", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uProbeAxisZ1", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("probeInfluence(", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uEnvironmentMap0", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uEnvironmentMapCount", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uMirrorTexture", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uMirrorViewProjection", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uMirrorEnabled", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uShadowMapAtlas", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uShadowMatrix0", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("shadowFactor(", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uShadowCascadeCount", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("shadowCascade1(", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("sampleEnvironment(", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uSpotCount", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uSpotDirection1", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uSpotMatrix0", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uSpotTexture1", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uSpotShadowMap0", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uSpotShadowMatrix1", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uSpotShadowMatrix0", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("spotShadowFactor0(", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uPointShadowEnabled", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uPointShadowMatrix5", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("pointShadowFactor(", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("spotLightCore(", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("textureCube", shaders[3].FragmentShader, StringComparison.Ordinal);
        Assert.DoesNotContain("CUBE(", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("vTextureCoordinate1", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("vTextureCoordinate3", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("coordinateSet == 3", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uOcclusionTextureCoordinateSet", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("GL_OES_standard_derivatives", shaders[1].FragmentShader, StringComparison.Ordinal);
    }

    [Fact]
    public void FragmentShaderStaysWithinTheSixteenSamplerBudget()
    {
        var shader = GetShaderSources(GlProfileType.OpenGL)[0].FragmentShader;
        var samplerCount = System.Text.RegularExpressions.Regex.Matches(
            shader,
            @"uniform\s+sampler(?:2D|Cube)\s+").Count;

        Assert.Equal(16, samplerCount);
    }

    [Fact]
    public void PostProcessShaderProvidesFxaaCompatibilityVariants()
    {
        var shaders = GetPostShaderSources(GlProfileType.OpenGL);

        Assert.Equal(4, shaders.Count);
        Assert.Contains("luma", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uTexelSize", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uBloomTexture", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uBloomStrength", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("texture2D", shaders[3].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("gl_FragColor", shaders[3].FragmentShader, StringComparison.Ordinal);
    }

    [Fact]
    public void BloomShadersProvideBrightPassAndSeparableBlurVariants()
    {
        var brightPass = GetBloomShaderSources(GlProfileType.OpenGL);
        Assert.Equal(4, brightPass.Count);
        Assert.Contains("uSceneTexture", brightPass[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uThreshold", brightPass[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uKnee", brightPass[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("texture2D", brightPass[3].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("gl_FragColor", brightPass[3].FragmentShader, StringComparison.Ordinal);

        var blur = GetBlurShaderSources(GlProfileType.OpenGL);
        Assert.Equal(4, blur.Count);
        Assert.Contains("uSourceTexture", blur[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uTexelSize", blur[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uDirection", blur[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("texture2D", blur[3].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("gl_FragColor", blur[3].FragmentShader, StringComparison.Ordinal);
    }

    [Fact]
    public void SkyGradientShadersProvideCompatibilityVariants()
    {
        var shaders = GetSkyShaderSources(GlProfileType.OpenGL);

        Assert.Equal(4, shaders.Count);
        Assert.Contains("uZenithColor", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uSunDirection", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uSkyForward", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("vNdc", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("gl_FragColor", shaders[3].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("attribute vec2 aPosition", shaders[3].VertexShader, StringComparison.Ordinal);
        Assert.DoesNotContain(" in vec2 ", shaders[3].VertexShader, StringComparison.Ordinal);
    }

    [Fact]
    public void OcclusionProxyShadersProvideDepthOnlyVariants()
    {
        var shaders = GetOcclusionShaderSources(GlProfileType.OpenGL);

        Assert.Equal(4, shaders.Count);
        Assert.StartsWith("#version 300 es", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("uViewProjection", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("uModel", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("aPosition", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("outputColor", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("attribute vec3 aPosition", shaders[3].VertexShader, StringComparison.Ordinal);
        Assert.Contains("gl_FragColor", shaders[3].FragmentShader, StringComparison.Ordinal);
        Assert.Equal(2, GetOcclusionShaderSources(GlProfileType.OpenGLES).Count);
    }

    [Fact]
    public void SelectionSilhouetteShadersProvideShellExpansionVariants()
    {
        var shaders = GetSelectionShaderSources(GlProfileType.OpenGL);

        Assert.Equal(4, shaders.Count);
        Assert.Contains("uThickness", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("uShellScale", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("uModel", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("aNormal", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("uColor", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("outputColor", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("attribute vec3 aPosition", shaders[3].VertexShader, StringComparison.Ordinal);
        Assert.Contains("attribute vec3 aNormal", shaders[3].VertexShader, StringComparison.Ordinal);
        Assert.Contains("gl_FragColor", shaders[3].FragmentShader, StringComparison.Ordinal);
        Assert.DoesNotContain(" in vec3 ", shaders[3].VertexShader, StringComparison.Ordinal);
        Assert.Equal(2, GetSelectionShaderSources(GlProfileType.OpenGLES).Count);
    }

    [Fact]
    public void OpenGlColumnMajorDataTransposesRowVectorTransform()
    {
        var matrix = new Matrix4x4(
            1, 2, 3, 4,
            5, 6, 7, 8,
            9, 10, 11, 12,
            13, 14, 15, 16);
        var method = typeof(WorldViewport).GetMethod("FillMatrixToOpenGlColumnMajor", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        var data = new float[16];
        method.Invoke(null, [matrix, data]);

        Assert.Equal(
            new[] { 1f, 2f, 3f, 4f, 5f, 6f, 7f, 8f, 9f, 10f, 11f, 12f, 13f, 14f, 15f, 16f },
            data);
    }

    private static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetShaderSources(GlProfileType profileType)
    {
        var method = typeof(WorldViewport).GetMethod("GetShaderSources", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return Assert.IsAssignableFrom<IReadOnlyList<(string Name, string VertexShader, string FragmentShader)>>(
            method.Invoke(null, [profileType]));
    }

    private static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetPostShaderSources(GlProfileType profileType)
    {
        var method = typeof(WorldViewport).GetMethod("GetPostShaderSources", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return Assert.IsAssignableFrom<IReadOnlyList<(string Name, string VertexShader, string FragmentShader)>>(
            method.Invoke(null, [profileType]));
    }

    private static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetOcclusionShaderSources(GlProfileType profileType)
    {
        var method = typeof(WorldViewport).GetMethod("GetOcclusionShaderSources", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return Assert.IsAssignableFrom<IReadOnlyList<(string Name, string VertexShader, string FragmentShader)>>(
            method.Invoke(null, [profileType]));
    }

    private static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetSkyShaderSources(GlProfileType profileType)
    {
        var method = typeof(WorldViewport).GetMethod("GetSkyShaderSources", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return Assert.IsAssignableFrom<IReadOnlyList<(string Name, string VertexShader, string FragmentShader)>>(
            method.Invoke(null, [profileType]));
    }

    private static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetSelectionShaderSources(GlProfileType profileType)
    {
        var method = typeof(WorldViewport).GetMethod("GetSelectionShaderSources", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return Assert.IsAssignableFrom<IReadOnlyList<(string Name, string VertexShader, string FragmentShader)>>(
            method.Invoke(null, [profileType]));
    }

    private static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetBloomShaderSources(GlProfileType profileType)
    {
        var method = typeof(WorldViewport).GetMethod("GetBloomShaderSources", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return Assert.IsAssignableFrom<IReadOnlyList<(string Name, string VertexShader, string FragmentShader)>>(
            method.Invoke(null, [profileType]));
    }

    private static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetBlurShaderSources(GlProfileType profileType)
    {
        var method = typeof(WorldViewport).GetMethod("GetBlurShaderSources", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return Assert.IsAssignableFrom<IReadOnlyList<(string Name, string VertexShader, string FragmentShader)>>(
            method.Invoke(null, [profileType]));
    }
}
