using System.Numerics;
using System.Reflection;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>
/// Sky bodies, the official star field, reflection-probe sampling and probe/mirror capture rules
/// (parity items R7, R22-R28, X1, X5, X6).
/// </summary>
public sealed class SkyAndProbeParityTests
{
    [Fact]
    public void StarFieldHasTheOfficialThousandQuadsOnTheUpperDome()
    {
        var vertices = WorldViewport.BuildStarVertices();

        Assert.Equal(WorldViewport.StarCount * 6 * WorldViewport.StarVertexFloats, vertices.Length);
        for (var star = 0; star < WorldViewport.StarCount; star++)
        {
            var baseIndex = star * 6 * WorldViewport.StarVertexFloats;
            var anchor = new Vector3(vertices[baseIndex], vertices[baseIndex + 1], vertices[baseIndex + 2]);
            // initStars: z in [0, 0.5) before normalising (render Y is SL Z), on the 15000 m dome.
            Assert.InRange(anchor.Y, 0f, WorldViewport.StarDomeRadius);
            Assert.Equal(WorldViewport.StarDomeRadius, anchor.Length(), 0);
            var red = vertices[baseIndex + 5];
            var green = vertices[baseIndex + 6];
            var blue = vertices[baseIndex + 7];
            Assert.InRange(red, 0.75f, 1f);
            Assert.Equal(1f, green);
            Assert.InRange(blue, 0.75f, 1f);
            // The quad's far corner is at most 36 units * sqrt(2) from the anchor.
            var farIndex = baseIndex + 2 * WorldViewport.StarVertexFloats;
            var far = new Vector3(vertices[farIndex], vertices[farIndex + 1], vertices[farIndex + 2]);
            Assert.InRange(Vector3.Distance(anchor, far), 0f, 36f * MathF.Sqrt(2f) + 0.01f);
        }

        Assert.Equal(vertices, WorldViewport.BuildStarVertices());
    }

    [Fact]
    public void SkyShaderDrawsUntintedSunAndMoonBeforeTheCloudsAndStars()
    {
        var shader = GetSkyShaderSources(GlProfileType.OpenGL)[0].FragmentShader;

        // sunDiscF.glsl: texture as is, alpha blended; no invented glow lobes.
        Assert.Contains("color = mix(color, sunSample.rgb, clamp(sunSample.a, 0.0, 1.0));", shader, StringComparison.Ordinal);
        Assert.DoesNotContain("sunSample.a * uSunColor", shader, StringComparison.Ordinal);
        Assert.DoesNotContain("pow(sunDot, 12.0)", shader, StringComparison.Ordinal);
        Assert.DoesNotContain("pow(moonDot, 24.0)", shader, StringComparison.Ordinal);
        // moonF.glsl: 2/255 discard, moon_brightness, horizon fade.
        Assert.Contains("moonSample.a > 2.0 / 255.0", shader, StringComparison.Ordinal);
        Assert.Contains("moonSample.rgb * uMoonBrightness", shader, StringComparison.Ordinal);
        Assert.Contains("uMoonDirection.y * uMoonDirection.y * 4.0", shader, StringComparison.Ordinal);
        // starsF.glsl factor and twinkle; the procedural star hash is gone.
        Assert.Contains("star.a = star.a * factor * 32.0;", shader, StringComparison.Ordinal);
        Assert.Contains("abs(fract(vStarScreen.x + vStarScreen.y))", shader, StringComparison.Ordinal);
        Assert.DoesNotContain("starField", shader, StringComparison.Ordinal);
        // Clouds are blended after the heavenly bodies.
        var main = shader[shader.IndexOf("void main()", StringComparison.Ordinal)..];
        Assert.True(
            main.IndexOf("uMoonBrightness", StringComparison.Ordinal)
                < main.IndexOf("skyCloudLayer(direction, cloudColor)", StringComparison.Ordinal));
        // Probe captures mark sky texels through the output alpha.
        Assert.Contains("vec3(1.0)), uSkyAlpha);", shader, StringComparison.Ordinal);
    }

    [Fact]
    public void WorldShaderPortsProbeParallaxWeightsAndHeroGlossiness()
    {
        var shader = GetShaderSources(GlProfileType.OpenGL)[0].FragmentShader;

        // R25/R26: boxIntersect / sphereIntersect lookups and the official weights.
        Assert.Contains("vec3 furthest = max((vec3(boxScale) - local) / ray, (vec3(-boxScale) - local) / ray);", shader, StringComparison.Ordinal);
        Assert.Contains("float atten = 1.0 - max(d2 - r1, 0.0) / max(radius - r1, 0.001);", shader, StringComparison.Ordinal);
        Assert.Contains("distanceWeight = w * atten * max(radius, 1.0) * 4.0;", shader, StringComparison.Ordinal);
        Assert.Contains("min(firstDistanceWeight + secondDistanceWeight, 1.0)", shader, StringComparison.Ordinal);
        // R7: the mirror ramps in over glossiness 0.75..1.
        Assert.Contains("return clamp(glossiness - 0.75, 0.0, 1.0) * 4.0;", shader, StringComparison.Ordinal);
        Assert.Contains("mirrorWeight * heroGlossWeight(legacySpecular.a)", shader, StringComparison.Ordinal);
        // R27: glossenv clamped to [0, 10].
        Assert.Contains("heroGlossWeight(legacySpecular.a)), vec3(0.0), vec3(10.0));", shader, StringComparison.Ordinal);
        // X5: the mirror capture clip plane.
        Assert.Contains("dot(vPosition, uMirrorClipPlane.xyz) + uMirrorClipPlane.w < 0.0", shader, StringComparison.Ordinal);
    }

    [Fact]
    public void IrradiancePassCapturesWithoutAmbientAndHalfProbeRadiance()
    {
        // R28: the official irradiance pass (isRadiancePass() false) zeroes AMBIENT and each probe's
        // ambiance scale and halves probe radiance (radscale 0.5).
        var shader = GetShaderSources(GlProfileType.OpenGL)[0].FragmentShader;

        Assert.Contains("uniform float uIrradiancePass;", shader, StringComparison.Ordinal);
        Assert.Contains("return sampleEnvironmentUnscaled(direction, roughness, boxScale) * (uIrradiancePass > 0.5 ? 0.5 : 1.0);", shader, StringComparison.Ordinal);
        var zeroAmbient = shader.IndexOf("irradiance = vec3(0.0);", StringComparison.Ordinal);
        Assert.True(zeroAmbient > 0);
        Assert.True(zeroAmbient < shader.IndexOf("irradiance = adjustIrradiance(irradiance, sceneAmbientOcclusion());", StringComparison.Ordinal));
    }

    [Fact]
    public void IrradianceConvolutionDesaturatesSkyTexels()
    {
        var shader = WorldViewport.GetProbeIrradianceShaderSources(GlProfileType.OpenGLES)[0].FragmentShader;

        Assert.Contains("mix(radiance.rgb, vec3(lightness), clamp(1.0 - radiance.a, 0.0, 1.0))", shader, StringComparison.Ordinal);
        Assert.Contains("outputColor = textureLod(uSourceCube, direction, 0.0);", shader, StringComparison.Ordinal);
    }

    [Theory]
    // Default probe: terrain and water only.
    [InlineData((byte)WorldViewport.ProbeCaptureContent.Default, 0, true, false, false, true, false)]
    [InlineData((byte)WorldViewport.ProbeCaptureContent.Default, 0, false, true, true, true, false)]
    [InlineData((byte)WorldViewport.ProbeCaptureContent.Default, 0, false, false, false, true, true)]
    [InlineData((byte)WorldViewport.ProbeCaptureContent.Default, 3, false, false, false, true, true)]
    // Static object probes leave out avatars; dynamic ones keep them.
    [InlineData((byte)WorldViewport.ProbeCaptureContent.Static, 1, false, false, false, true, true)]
    [InlineData((byte)WorldViewport.ProbeCaptureContent.Static, 2, false, false, false, true, true)]
    [InlineData((byte)WorldViewport.ProbeCaptureContent.Static, 0, false, false, false, true, false)]
    [InlineData((byte)WorldViewport.ProbeCaptureContent.Static, 3, false, false, false, true, false)]
    [InlineData((byte)WorldViewport.ProbeCaptureContent.Dynamic, 1, false, false, false, true, false)]
    // Alpha on the far side of the water plane is skipped (above water: below; below water: above).
    [InlineData((byte)WorldViewport.ProbeCaptureContent.Static, 0, false, false, true, true, true)]
    [InlineData((byte)WorldViewport.ProbeCaptureContent.Static, 0, false, false, true, false, false)]
    [InlineData((byte)WorldViewport.ProbeCaptureContent.None, 1, false, false, true, true, false)]
    public void ProbeCapturesDrawTheOfficialContent(
        byte content,
        int kind,
        bool terrain,
        bool water,
        bool blend,
        bool centerBelowWater,
        bool skipped)
    {
        const float waterHeight = 20f;
        var centerY = centerBelowWater ? 15f : 25f;
        Assert.Equal(
            skipped,
            WorldViewport.ShouldSkipProbeCaptureBatch((WorldViewport.ProbeCaptureContent)content, kind, terrain, water, blend, centerY, eyeY: 30f, waterHeight));
    }

    [Fact]
    public void UnderwaterProbesSkipAlphaAboveTheWater()
    {
        Assert.True(WorldViewport.ShouldSkipProbeCaptureBatch(
            WorldViewport.ProbeCaptureContent.Static, 0, false, false, true, centerY: 25f, eyeY: 10f, waterHeight: 20f));
        Assert.False(WorldViewport.ShouldSkipProbeCaptureBatch(
            WorldViewport.ProbeCaptureContent.Static, 0, false, false, true, centerY: 25f, eyeY: 10f, waterHeight: null));
    }

    [Fact]
    public void ProbeCaptureNearClipFollowsGetNearClip()
    {
        Assert.Equal(0.1f, WorldViewport.ProbeCaptureNearClip(0f));
        Assert.Equal(0.1f, WorldViewport.ProbeCaptureNearClip(float.NaN));
        Assert.Equal(2.5f, WorldViewport.ProbeCaptureNearClip(2.5f));
        Assert.Equal(1f, WorldViewport.DefaultProbeNearClip);
        Assert.Equal(64f, WorldViewport.ProbeCaptureDrawDistance);
        var probe = new WorldReflectionProbe(Vector3.Zero, 0f, 0f, 0x2, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Vector3.One);
        Assert.Equal(WorldViewport.ProbeCaptureContent.Dynamic, WorldViewport.RegionProbeContent(probe));
        Assert.Equal(WorldViewport.ProbeCaptureContent.Static, WorldViewport.RegionProbeContent(probe with { Flags = 0x1 }));
    }

    [Fact]
    public void SkyFramesDefaultTheStarTextureToTheOfficialBloomImage()
    {
        var authored = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
        Assert.Equal(WorldEnvironmentLighting.DefaultBloomTextureId, Resolve(null)!.BloomTextureId);
        Assert.Equal(authored, Resolve(authored)!.BloomTextureId);

        static WorldEnvironmentLighting? Resolve(Guid? bloom)
        {
            var hazeEntries = new Dictionary<string, LlsdXml.Value>
            {
                ["blue_horizon"] = Floats([0.2f, 0.2f, 0.2f]),
                ["blue_density"] = Floats([0.3f, 0.3f, 0.3f]),
            };
            var entries = new Dictionary<string, LlsdXml.Value>
            {
                ["sun_rotation"] = Floats([0f, 0f, 0f, 1f]),
                ["sunlight_color"] = Floats([1f, 1f, 1f, 0f]),
                ["legacy_haze"] = new LlsdXml.Map(hazeEntries),
            };
            if (bloom is { } id)
            {
                entries["bloom_id"] = new LlsdXml.Scalar<Guid>(id);
            }

            var settings = new EnvironmentSettings
            {
                DayLength = 14400,
                DayOffset = 0,
                Tracks = [new EnvironmentTrack([new EnvironmentKeyframe(0, "a", "sky", null)])],
                Frames = new Dictionary<string, LlsdXml.Value> { ["a"] = new LlsdXml.Map(entries) },
            };
            return WorldEnvironment.Resolve(settings, DateTimeOffset.FromUnixTimeSeconds(0), forcedPosition: 0);
        }

        static LlsdXml.Value Floats(float[] values)
        {
            return new LlsdXml.Array(values.Select(value => (LlsdXml.Value)new LlsdXml.Scalar<double>(value)).ToArray());
        }
    }

    [Fact]
    public void HighAmbianceIrradiancePassesDarkenLocalLights()
    {
        // llreflectionmapmanager.cpp:790-795 with RenderReflectionProbeMaxLocalLightAmbiance 4 (settings.xml).
        Assert.Equal(1f, WorldViewport.ProbeLocalLightScale(irradiancePass: true, 4f));
        Assert.Equal(0.5f, WorldViewport.ProbeLocalLightScale(irradiancePass: true, 8f));
        Assert.Equal(0.04f, WorldViewport.ProbeLocalLightScale(irradiancePass: true, 100f), 5);
        Assert.Equal(1f, WorldViewport.ProbeLocalLightScale(irradiancePass: false, 100f));
    }

    private static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetSkyShaderSources(GlProfileType profileType)
    {
        return Invoke("GetSkyShaderSources", profileType);
    }

    private static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetShaderSources(GlProfileType profileType)
    {
        return Invoke("GetShaderSources", profileType);
    }

    private static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> Invoke(string name, GlProfileType profileType)
    {
        var method = typeof(WorldViewport).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return Assert.IsAssignableFrom<IReadOnlyList<(string Name, string VertexShader, string FragmentShader)>>(
            method.Invoke(null, [profileType]));
    }
}
