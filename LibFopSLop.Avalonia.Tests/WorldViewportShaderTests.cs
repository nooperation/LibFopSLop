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
        Assert.Contains("vTextureCoordinate1", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("vTextureCoordinate3", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("coordinateSet == 3", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uOcclusionTextureCoordinateSet", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("GL_OES_standard_derivatives", shaders[1].FragmentShader, StringComparison.Ordinal);
    }

    [Fact]
    public void OpenGlColumnMajorDataTransposesRowVectorTransform()
    {
        var matrix = new Matrix4x4(
            1, 2, 3, 4,
            5, 6, 7, 8,
            9, 10, 11, 12,
            13, 14, 15, 16);
        var method = typeof(WorldViewport).GetMethod("MatrixToOpenGlColumnMajor", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        var data = Assert.IsType<float[]>(method.Invoke(null, [matrix]));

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
}
