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
        Assert.Contains("pbrPunctual(", shaders[0].FragmentShader, StringComparison.Ordinal);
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
    public void DefaultProbeFallbackReusesTheEnvironmentSampler()
    {
        var shader = GetShaderSources(GlProfileType.OpenGL)[0].FragmentShader;
        Assert.Contains("uniform int uDefaultEnvironmentEnabled;", shader, StringComparison.Ordinal);
        Assert.Contains("uniform float uDefaultEnvironmentMaxLod;", shader, StringComparison.Ordinal);
        // The fallback must reuse uEnvironmentMap0 so the shader stays at 16 samplers.
        Assert.Contains("textureLod(uEnvironmentMap0, direction, defaultLod)", shader, StringComparison.Ordinal);
        Assert.DoesNotContain("uDefaultEnvironmentMap", shader, StringComparison.Ordinal);
    }

    [Fact]
    public void DepthOfFieldPortsTheOfficialCocBlurAndCombine()
    {
        var cof = WorldViewport.GetDofCofShaderSources(GlProfileType.OpenGLES);
        Assert.Equal(2, cof.Count);
        Assert.Contains("uniform sampler2D uDepthTexture;", cof[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uniform mat4 uInverseProjection;", cof[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("float calcCoc(float depth)", cof[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("sc /= uMagnification;", cof[0].FragmentShader, StringComparison.Ordinal);

        var blur = WorldViewport.GetDofBlurShaderSources(GlProfileType.OpenGLES);
        Assert.Contains("dofSampleNear(inout vec4 diff", blur[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("float sc = (diff.a * 2.0 - 1.0) * uMaxCof;", blur[0].FragmentShader, StringComparison.Ordinal);

        var combine = WorldViewport.GetDofCombineShaderSources(GlProfileType.OpenGLES);
        Assert.Contains("uniform sampler2D uBlurTexture;", combine[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uniform sampler2D uCocTexture;", combine[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uniform int uDebugCoc;", combine[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("mix(diff, blurred, a)", combine[0].FragmentShader, StringComparison.Ordinal);

        // The standalone FXAA pass runs after DoF (official order: DoF before AA).
        var fxaa = WorldViewport.GetFxaaShaderSources(GlProfileType.OpenGLES);
        Assert.Equal(2, fxaa.Count);
        Assert.Contains("uniform sampler2D uSceneTexture;", fxaa[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("float lumaRange = lumaMax - lumaMin;", fxaa[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("outputColor = vec4(finalColor, 1.0);", fxaa[0].FragmentShader, StringComparison.Ordinal);
    }

    [Fact]
    public void ShadowPcfTapsScaleWithQuality()
    {
        var shader = GetShaderSources(GlProfileType.OpenGL)[0].FragmentShader;
        Assert.Contains("uniform int uShadowTapCount;", shader, StringComparison.Ordinal);
        // 5-tap cross skips the four corners; single tap skips everything but the centre.
        Assert.Contains("uShadowTapCount == 2 && x != 0 && y != 0", shader, StringComparison.Ordinal);
        Assert.Contains("uShadowTapCount == 1 && (x != 0 || y != 0)", shader, StringComparison.Ordinal);
        Assert.Contains("visible / (uShadowTapCount == 3 ? 9.0", shader, StringComparison.Ordinal);
    }

    [Fact]
    public void ProbeIrradianceConvolvesTheTopMips()
    {
        var shaders = WorldViewport.GetProbeIrradianceShaderSources(GlProfileType.OpenGLES);
        Assert.Equal(2, shaders.Count);
        var shader = shaders[0].FragmentShader;
        Assert.Contains("uniform samplerCube uSourceCube;", shader, StringComparison.Ordinal);
        Assert.Contains("uniform int uFace;", shader, StringComparison.Ordinal);
        Assert.Contains("vec3 cubeDirection(int face, vec2 uv)", shader, StringComparison.Ordinal);
        Assert.Contains("float cosTheta = sqrt(u1);", shader, StringComparison.Ordinal);
        Assert.Contains("outputColor = vec4(irradiance(direction), 1.0);", shader, StringComparison.Ordinal);
        // The convolution is a separate program, so it may use its own cube sampler without
        // affecting the world shader's 16-sampler budget.
        Assert.Contains("textureLod(uSourceCube, direction, uSampleLod)", shader, StringComparison.Ordinal);
    }

    [Fact]
    public void WaterShaderSupportsTheExclusionMask()
    {
        var shader = GetShaderSources(GlProfileType.OpenGL)[0].FragmentShader;

        // The main pass writes invisiprim faces into the refraction copy's alpha, and the water
        // fragment samples that mask at the distorted coordinate to suppress the surface.
        Assert.Contains("uniform float uWaterExclusionEnabled;", shader, StringComparison.Ordinal);
        Assert.Contains("uniform float uWaterExclusionMaskPass;", shader, StringComparison.Ordinal);
        Assert.Contains("uniform float uWaterExclusionDebug;", shader, StringComparison.Ordinal);
        Assert.Contains("uWaterExclusionDebug > 0.5", shader, StringComparison.Ordinal);
        Assert.Contains("waterMask = texture(uOcclusionTexture, distortionUv).a;", shader, StringComparison.Ordinal);
        Assert.Contains("outputAlpha = waterMask;", shader, StringComparison.Ordinal);
        Assert.Contains("uWaterExclusionMaskPass > 0.5", shader, StringComparison.Ordinal);
        Assert.Contains("outputAlpha = 0.0;", shader, StringComparison.Ordinal);
    }

    [Fact]
    public void WaterShaderFiltersTheRefractionCopy()
    {
        var shader = GetShaderSources(GlProfileType.OpenGL)[0].FragmentShader;

        // The half-resolution refraction copy is sampled with a 4-tap cross sized to the copy's
        // texels; disabling it is the raw-sample A/B for grazing-angle aliasing.
        Assert.Contains("uniform float uWaterRefractionBlur;", shader, StringComparison.Ordinal);
        Assert.Contains("vec2 refractionTexel = uWaterScreenTexelSize * 2.0;", shader, StringComparison.Ordinal);
        // The refraction copy comes from the scene target, which holds linear colour in HDR mode;
        // decodeSceneColor is a no-op there and converts sRGB otherwise.
        Assert.Contains("vec3 refracted = decodeSceneColor(refractedSample.rgb);", shader, StringComparison.Ordinal);
    }

    [Fact]
    public void WaterShaderSupportsThePlanarReflection()
    {
        var shader = GetShaderSources(GlProfileType.OpenGL)[0].FragmentShader;

        // The mirrored-camera reflection rides the water faces' unused specular sampler unit and
        // is sampled projectively with its own view-projection; the capture pass clips below-water
        // fragments through uWaterClip.
        Assert.Contains("uniform int uWaterReflectionEnabled;", shader, StringComparison.Ordinal);
        Assert.Contains("uniform mat4 uWaterReflectionViewProjection;", shader, StringComparison.Ordinal);
        Assert.Contains("uniform vec2 uWaterClip;", shader, StringComparison.Ordinal);
        Assert.Contains("waterReflection = decodeSceneColor(texture(uSpecularTexture, reflectionUv).rgb);", shader, StringComparison.Ordinal);
        Assert.Contains("uWaterClip.y > 0.5 && vPosition.y < uWaterClip.x", shader, StringComparison.Ordinal);
    }

    [Fact]
    public void WorldShaderUsesTheOfficialAtmosphericFog()
    {
        var shader = GetShaderSources(GlProfileType.OpenGL)[0].FragmentShader;

        // Port of atmosphericsFuncs.glsl calcAtmosphericVars + atmosphericsF.glsl atmosFragLighting:
        // the haze line integral attenuates the lit colour and adds the sun-ward glow. The old
        // square-exponential fog stays behind the gate for the fixture and underwater rendering.
        Assert.Contains("uniform float uAtmosFogEnabled;", shader, StringComparison.Ordinal);
        Assert.Contains("uniform float uAtmosDistanceMultiplier;", shader, StringComparison.Ordinal);
        Assert.Contains("vec3 atmosphereFog(vec3 color, vec3 position)", shader, StringComparison.Ordinal);
        Assert.Contains("vec3 transmittance = exp(-combinedHaze * (relPosLen * uAtmosDensityMultiplier * uAtmosDistanceMultiplier));", shader, StringComparison.Ordinal);
        // atmosFragLighting scales the additive haze by sky_hdr_scale (uLightModel.z).
        Assert.Contains("color += srgbToLinear(additive * 2.0) * uLightModel.z;", shader, StringComparison.Ordinal);
        Assert.Contains("if (uAtmosFogEnabled > 0.5)", shader, StringComparison.Ordinal);
        Assert.Contains("rgb = atmosphereFog(rgb, vPosition);", shader, StringComparison.Ordinal);
    }

    [Fact]
    public void WorldShaderAppliesTheOfficialWaterFogToSubmergedFragments()
    {
        var shader = GetShaderSources(GlProfileType.OpenGL)[0].FragmentShader;

        // waterFogF.glsl getWaterFogViewNoClip: the submerged part of the eye ray tints the fragment
        // and attenuates it by 0.98^(length·density); above-water fragments and the water surface
        // (render mode 2) keep the sky fog.
        Assert.Contains("uniform vec4 uWaterPlane;", shader, StringComparison.Ordinal);
        Assert.Contains("uniform float uWaterFogDensity;", shader, StringComparison.Ordinal);
        Assert.Contains("uniform float uWaterFogKS;", shader, StringComparison.Ordinal);
        Assert.Contains("vec3 applyWaterFog(vec3 color, vec3 position)", shader, StringComparison.Ordinal);
        Assert.Contains("float transmit = pow(F, pathLength * kd);", shader, StringComparison.Ordinal);
        Assert.Contains("return color * transmit + srgbToLinear(uWaterFogColor) * fog;", shader, StringComparison.Ordinal);
        Assert.Contains("uWaterFogEnabled > 0.5 && (uRenderMode != 2 || fogWaterSurface) && !objectAboveWater", shader, StringComparison.Ordinal);
    }

    [Fact]
    public void WorldShaderUsesTheOfficialWaterFresnelFactors()
    {
        var shader = GetShaderSources(GlProfileType.OpenGL)[0].FragmentShader;

        // waterF.glsl calculateFresnelFactors: three ripple layers, each contributing
        // clamp01(dot(eye→fragment, wave) * fresnel_scale + fresnel_offset), squared and summed as
        // the mix weight; the reflected radiance is scaled by the un-squared wavef term.
        Assert.Contains("uniform float uWaterFresnelModel;", shader, StringComparison.Ordinal);
        Assert.Contains("uniform float uWaterFresnelScale;", shader, StringComparison.Ordinal);
        Assert.Contains("uniform float uWaterFresnelOffset;", shader, StringComparison.Ordinal);
        Assert.Contains("vec3 eyeToFragment = normalize(vPosition - uCameraPosition);", shader, StringComparison.Ordinal);
        Assert.Contains("fresnelFactors *= fresnelFactors;", shader, StringComparison.Ordinal);
        Assert.Contains("waterReflectionRadiance *= clamp(", shader, StringComparison.Ordinal);
        Assert.Contains("normalize((waterWave1 + waterWave2 * 0.4 + waterWave3 * 0.6) * 0.5)", shader, StringComparison.Ordinal);
    }

    [Fact]
    public void SsaoShaderPortsTheOfficialAmbientOcclusionKernel()
    {
        var shaders = GetSsaoShaderSources(GlProfileType.OpenGL);

        Assert.Equal(4, shaders.Count);
        Assert.Contains("uniform mat4 uInverseProjection;", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uniform float uSsaoFactorInv;", shaders[0].FragmentShader, StringComparison.Ordinal);
        // aoUtil.glsl:60-74 kernel and 81-116 accumulation, with depth-reconstructed normals.
        Assert.Contains("return vec2(0.7071, -0.7071) * 1.000 * 1.000 / uScreenSize;", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("reflect(getKern(i), noise)", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("vec3 norm = cross(dx, dy);", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("texture2D", shaders[3].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("gl_FragColor", shaders[3].FragmentShader, StringComparison.Ordinal);
    }

    [Fact]
    public void PostShaderAppliesTheAmbientOcclusionFactor()
    {
        var shader = GetPostShaderSources(GlProfileType.OpenGL)[0].FragmentShader;

        // The AO factor is a separate half-resolution texture sampled after FXAA; bloom stays additive.
        Assert.Contains("uniform sampler2D uSsaoTexture;", shader, StringComparison.Ordinal);
        Assert.Contains("uniform float uSsaoStrength;", shader, StringComparison.Ordinal);
        Assert.Contains("uniform float uSsaoDebug;", shader, StringComparison.Ordinal);
        Assert.Contains("float ao = mix(1.0, texture(uSsaoTexture, vUv).r, uSsaoStrength);", shader, StringComparison.Ordinal);
        Assert.Contains("outputColor = vec4(vec3(texture(uSsaoTexture, vUv).r), 1.0);", shader, StringComparison.Ordinal);
        // AO and glow apply in every anti-aliasing mode (previously dropped with AA off or SMAA);
        // glow combines after the display transform, like the official generateGlow/combineGlow.
        Assert.Contains("finalColor *= ao;", shader, StringComparison.Ordinal);
        Assert.Contains("finalColor = clamp(displayEncode(finalColor) + bloom, 0.0, 1.0);", shader, StringComparison.Ordinal);
        Assert.Contains("color *= uExposure * autoExposure;", shader, StringComparison.Ordinal);
        Assert.Contains("outputColor = vec4(finalColor, 1.0);", shader, StringComparison.Ordinal);
        // srgbF.glsl linear_to_srgb: exact piecewise transfer, not pow(1/2.2).
        Assert.Contains("1.055 * pow(color, vec3(0.41666)) - 0.055", shader, StringComparison.Ordinal);
        Assert.Contains("step(vec3(0.0031308), color)", shader, StringComparison.Ordinal);
    }

    [Fact]
    public void WorldShaderRendersTheUnderwaterSurfaceLikeUnderWaterF()
    {
        var shader = GetShaderSources(GlProfileType.OpenGL)[0].FragmentShader;

        // underWaterF.glsl: the surface seen from below is the wave-distorted screen image with
        // water fog applied over the distance to the surface, and no reflection mix.
        Assert.Contains("float waterSurfacePlaneW = dot(uCameraPosition, uWaterPlane.xyz) + uWaterPlane.w;", shader, StringComparison.Ordinal);
        Assert.Contains("bool underwaterCamera = waterSurfacePlaneW < 0.0;", shader, StringComparison.Ordinal);
        Assert.Contains("bool fogWaterSurface = uRenderMode == 2 && waterPlaneW < 0.0;", shader, StringComparison.Ordinal);
        Assert.Contains("(uRenderMode != 2 || fogWaterSurface)", shader, StringComparison.Ordinal);
        Assert.Contains("underwaterCamera", shader, StringComparison.Ordinal);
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
        // The extract is the official glow extract: display colour times the glow alpha the glow
        // mask pass wrote, with no brightness threshold (updated from the old threshold/knee pass).
        var brightPass = GetBloomShaderSources(GlProfileType.OpenGL);
        Assert.Equal(4, brightPass.Count);
        Assert.Contains("uSceneTexture", brightPass[0].FragmentShader, StringComparison.Ordinal);
        Assert.DoesNotContain("uThreshold", brightPass[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("outputColor = vec4(display * clamp(scene.a, 0.0, 1.0), 1.0);", brightPass[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("texture2D", brightPass[3].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("gl_FragColor", brightPass[3].FragmentShader, StringComparison.Ordinal);

        var blur = GetBlurShaderSources(GlProfileType.OpenGL);
        Assert.Equal(4, blur.Count);
        Assert.Contains("uSourceTexture", blur[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uDirection", blur[0].FragmentShader, StringComparison.Ordinal);
        // glowF.glsl: 8 taps weighted 0.25/0.5/0.8/1 at +-0.5..3.5 deltas, times RenderGlowStrength.
        Assert.Contains("uniform float uStrength;", blur[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("texture(uSourceTexture, vUv + uDirection * -3.5).rgb * 0.25;", blur[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("outputColor = vec4(max(color * uStrength, vec3(0.0)), 1.0);", blur[0].FragmentShader, StringComparison.Ordinal);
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

    [Fact]
    public void AutoExposureShadersPortTheOfficialLuminanceAndAdaptation()
    {
        var luminance = GetLuminanceShaderSources(GlProfileType.OpenGL)[0].FragmentShader;
        Assert.Contains("vec2 tc = vec2(0.2) + (vec2(float(x), float(y)) + 0.5) * 0.075;", luminance, StringComparison.Ordinal);
        Assert.Contains("tc.y -= 0.1;", luminance, StringComparison.Ordinal);
        Assert.Contains("return dot(vec3(0.2126, 0.7152, 0.0722), max(color, vec3(0.0)));", luminance, StringComparison.Ordinal);
        Assert.Contains("color *= uDiffuseLuminanceScale;", luminance, StringComparison.Ordinal);
        Assert.Contains("depth < 0.9999", luminance, StringComparison.Ordinal);

        var exposure = GetExposureShaderSources(GlProfileType.OpenGL)[0].FragmentShader;
        Assert.Contains("l = clamp(l, 0.0, maxL) / maxL;", exposure, StringComparison.Ordinal);
        Assert.Contains("float value = mix(uExposureParams.z, uExposureParams.y, l);", exposure, StringComparison.Ordinal);
        Assert.Contains("float speed = -log(clamp(uExposureParams.w, 0.001, 0.999))", exposure, StringComparison.Ordinal);
        Assert.Contains("value = mix(previous, value, 1.0 - exp(-speed * uDeltaSeconds));", exposure, StringComparison.Ordinal);

        var post = GetPostShaderSources(GlProfileType.OpenGL)[0].FragmentShader;
        Assert.Contains("uniform sampler2D uExposureTexture;", post, StringComparison.Ordinal);
        Assert.Contains("uniform int uAutoExposure;", post, StringComparison.Ordinal);
        Assert.Contains("color *= uExposure * autoExposure;", post, StringComparison.Ordinal);
    }

    [Fact]
    public void ContrastAdaptiveSharpeningPortsTheOfficialFilter()
    {
        var shaders = GetCasShaderSources(GlProfileType.OpenGL);
        Assert.Equal(4, shaders.Count);
        var shader = shaders[0].FragmentShader;
        Assert.Contains("uniform sampler2D uCasTexture;", shader, StringComparison.Ordinal);
        Assert.Contains("uniform vec2 uCasTexelSize;", shader, StringComparison.Ordinal);
        Assert.Contains("uniform float uCasSharpness;", shader, StringComparison.Ordinal);
        // CasSetup: sharp = -1 / mix(8, 5, sat(sharpness)); CAS_SLOW keeps per-channel weights.
        Assert.Contains("float peak = -1.0 / mix(8.0, 5.0, clamp(uCasSharpness, 0.0, 1.0));", shader, StringComparison.Ordinal);
        Assert.Contains("mnR += min3(min3(mnR, a.r, c.r), g.r, i.r);", shader, StringComparison.Ordinal);
        Assert.Contains("clamp((b.r * wR + d.r * wR + f.r * wR + h.r * wR + e.r) / (1.0 + 4.0 * wR), 0.0, 1.0)", shader, StringComparison.Ordinal);
        // CASF.glsl applies linear_to_srgb itself because the tonemap pass skipped the encode.
        Assert.Contains("outputColor = vec4(srgbEncode(vec3(pixR, pixG, pixB)), 1.0);", shader, StringComparison.Ordinal);
        Assert.Contains("texture2D", shaders[3].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("gl_FragColor", shaders[3].FragmentShader, StringComparison.Ordinal);

        var post = GetPostShaderSources(GlProfileType.OpenGL)[0].FragmentShader;
        Assert.Contains("uniform int uLinearOutput;", post, StringComparison.Ordinal);
        Assert.Contains("finalColor = displayLinear(finalColor);", post, StringComparison.Ordinal);
    }

    [Fact]
    public void SmaaPortsTheOfficialThreePassPipelineAndLookupTables()
    {
        var esShaders = WorldViewport.GetSmaaShaderSources(GlProfileType.OpenGLES);
        Assert.Equal(3, esShaders.Count);
        Assert.All(esShaders, shader =>
        {
            Assert.Contains("#version 300 es", shader.VertexShader, StringComparison.Ordinal);
            Assert.Contains("#define SMAA_GLSL_3 1", shader.VertexShader, StringComparison.Ordinal);
            Assert.Contains("#define SMAA_PRESET_HIGH 1", shader.FragmentShader, StringComparison.Ordinal);
            Assert.Contains("uniform vec4 SMAA_RT_METRICS;", shader.FragmentShader, StringComparison.Ordinal);
        });
        Assert.Contains("SMAAEdgeDetectionVS", esShaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("SMAAColorEdgeDetectionPS", esShaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uniform sampler2D diffuseRect;", esShaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("SMAABlendingWeightCalculationVS", esShaders[1].VertexShader, StringComparison.Ordinal);
        Assert.Contains("SMAABlendingWeightCalculationPS", esShaders[1].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uniform sampler2D edgesTex;", esShaders[1].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uniform sampler2D areaTex;", esShaders[1].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uniform sampler2D searchTex;", esShaders[1].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("SMAANeighborhoodBlendingVS", esShaders[2].VertexShader, StringComparison.Ordinal);
        Assert.Contains("SMAANeighborhoodBlendingPS", esShaders[2].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uniform sampler2D blendTex;", esShaders[2].FragmentShader, StringComparison.Ordinal);
        // The shared SMAA.glsl must be assembled after each stage entry shader.
        Assert.Contains("SMAA_AREATEX_PIXEL_SIZE", esShaders[1].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("textureLodOffset", esShaders[1].FragmentShader, StringComparison.Ordinal);

        // Desktop profiles add the GLSL 1.50 fallbacks after the three ES 3.00 programs.
        Assert.Equal(6, WorldViewport.GetSmaaShaderSources(GlProfileType.OpenGL).Count);

        var assembly = typeof(WorldViewport).Assembly;
        using var area = assembly.GetManifestResourceStream("LibFopSLop.Avalonia.Shaders.smaa-area.bin");
        using var search = assembly.GetManifestResourceStream("LibFopSLop.Avalonia.Shaders.smaa-search.bin");
        Assert.NotNull(area);
        Assert.NotNull(search);
        Assert.Equal(WorldViewport.SmaaAreaTextureWidth * WorldViewport.SmaaAreaTextureHeight * 2, area.Length);
        Assert.Equal(WorldViewport.SmaaSearchTextureWidth * WorldViewport.SmaaSearchTextureHeight, search.Length);

        // The post shader keeps FXAA behind a uniform so SMAA/none can skip it.
        var post = GetPostShaderSources(GlProfileType.OpenGL)[0].FragmentShader;
        Assert.Contains("uniform int uFxaaEnabled;", post, StringComparison.Ordinal);
        Assert.Contains("if (uFxaaEnabled != 0)", post, StringComparison.Ordinal);
    }

    [Fact]
    public void WorldShaderPortsTheOfficialDeferredLightComposition()
    {
        var shader = GetShaderSources(GlProfileType.OpenGL)[0].FragmentShader;

        // softenLightF: classic skies scale sunlit by 1.35 and compose in sRGB space; probe-ambiance
        // skies use the luminance of linear amblit and add min(da, scol) * sunlit.
        Assert.Contains("uniform vec3 uAmblit;", shader, StringComparison.Ordinal);
        Assert.Contains("uniform vec4 uLightModel;", shader, StringComparison.Ordinal);
        Assert.Contains("vec3 sunlit = uSunColor * (classicSky ? 1.5 * 1.35 : 1.5);", shader, StringComparison.Ordinal);
        Assert.Contains("amblit *= 1.5;", shader, StringComparison.Ordinal);
        Assert.Contains("amblit = vec3(dot(srgbToLinear(amblit), vec3(0.2126, 0.7152, 0.0722)));", shader, StringComparison.Ordinal);
        Assert.Contains("shadedColor = srgbToLinear(irradiance * 0.9 + linearToSrgb(vec3(min(da, scol))) * sunlit * 0.7);", shader, StringComparison.Ordinal);
        Assert.Contains("shadedColor = irradiance + min(da, scol) * sunlit;", shader, StringComparison.Ordinal);
        Assert.Contains("shadedColor *= 1.1;", shader, StringComparison.Ordinal);
        // Exact sRGB transfer instead of pow 2.2.
        Assert.Contains("vec3 high = pow((color + 0.055) / 1.055, vec3(2.4));", shader, StringComparison.Ordinal);
        Assert.DoesNotContain("vec3(2.2)", shader, StringComparison.Ordinal);
        // The base-colour glow term is gone; glow only feeds the glow mask.
        Assert.DoesNotContain("baseColor.rgb * uGlow", shader, StringComparison.Ordinal);
        Assert.Contains("OUTPUT = vec4(0.0, 0.0, 0.0, max(glowSource * uGlow, 0.0));".Replace("OUTPUT", "outputColor", StringComparison.Ordinal), shader, StringComparison.Ordinal);
    }

    [Fact]
    public void WorldShaderPortsThePbrAndLegacySpecularModels()
    {
        var shader = GetShaderSources(GlProfileType.OpenGL)[0].FragmentShader;

        // calcDiffuseSpecular + pbrIbl: F0 0.04 for dielectrics, base colour for metals; ao on both IBL terms.
        Assert.Contains("surfaceDiffuse = baseColor.rgb * (1.0 - 0.04) * (1.0 - metallic);", shader, StringComparison.Ordinal);
        Assert.Contains("surfaceSpecular = mix(vec3(0.04), baseColor.rgb, metallic);", shader, StringComparison.Ordinal);
        Assert.Contains("vec3 iblSpecular = radiance * (surfaceSpecular * brdf.x + brdf.y) * ambientOcclusion;", shader, StringComparison.Ordinal);
        Assert.Contains("* sunlit * 3.0 * scol;", shader, StringComparison.Ordinal);
        // lightFunc LUT exponent is glossiness^2 * 368 (not cubed).
        Assert.Contains("float exponent = glossiness * glossiness * 368.0;", shader, StringComparison.Ordinal);
        Assert.DoesNotContain("glossiness * glossiness * glossiness", shader, StringComparison.Ordinal);
        // applyGlossEnv / applyLegacyEnv.
        Assert.Contains("glossEnvironment *= legacySpecular.rgb * glossFresnel * (vec3(1.0) - shadedColor);", shader, StringComparison.Ordinal);
        Assert.Contains("shadedColor = mix(shadedColor, legacyEnvironment * (environmentIntensity * environmentFresnel) * 0.5, environmentIntensity);", shader, StringComparison.Ordinal);
        // multiPointLightF: legacy colour * nl * attenuation * albedo, PBR punctual * 3.25, no cutoff.
        Assert.Contains("vec3 color = lightColor * (nl * attenuation) * diffuseColor;", shader, StringComparison.Ordinal);
        Assert.Contains("return attenuation * lightColor * 3.25", shader, StringComparison.Ordinal);
        Assert.DoesNotContain("distanceToLight > lightParams.y", shader, StringComparison.Ordinal);
    }

    [Fact]
    public void SkyShaderPortsSkyFWithoutItsOwnToneMap()
    {
        var shader = GetSkyShaderSources(GlProfileType.OpenGL)[0].FragmentShader;

        // 1 - T^0.25 below-cloud blend, the +50 dome offset and sky_hdr_scale on the HDR output;
        // the in-shader exposure/Neutral tone map is gone.
        Assert.Contains("vec3 belowWeight = vec3(1.0) - sqrt(sqrt(max(transmittance, vec3(0.0))));", shader, StringComparison.Ordinal);
        Assert.Contains("vec3 relPosKm = rayDirection * t + vec3(0.0, 0.05, 0.0);", shader, StringComparison.Ordinal);
        Assert.Contains("srgbToLinear(color) * uSkyHdrScale", shader, StringComparison.Ordinal);
        Assert.DoesNotContain("uAtmosphereExposure, vec3(0.0)", shader, StringComparison.Ordinal);
        Assert.DoesNotContain("peak < 0.76", shader, StringComparison.Ordinal);
    }

    [Fact]
    public void PostShaderAppliesTheLegacyGammaForClassicSkies()
    {
        var post = GetPostShaderSources(GlProfileType.OpenGL)[0].FragmentShader;
        Assert.Contains("uniform float uLegacyGamma;", post, StringComparison.Ordinal);
        Assert.Contains("color = vec3(1.0) - pow(vec3(1.0) - clamp(color, 0.0, 1.0), vec3(uLegacyGamma));", post, StringComparison.Ordinal);
        Assert.Contains("color = mix(color, mapped, uTonemapMix);", post, StringComparison.Ordinal);
    }

    [Fact]
    public void SmaaDebugShadersPresentTheIntermediateBuffers()
    {
        var shaders = WorldViewport.GetSmaaDebugShaderSources(GlProfileType.OpenGLES);
        Assert.Equal(2, shaders.Count);
        Assert.Contains("uniform sampler2D uDebugTexture;", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uniform int uDebugMode;", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("vec3(value.r)", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("vec4(value.r, value.g, 0.0, 1.0)", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("gl_FragColor", shaders[1].FragmentShader, StringComparison.Ordinal);
    }

    private static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetLuminanceShaderSources(GlProfileType profileType)
    {
        var method = typeof(WorldViewport).GetMethod("GetLuminanceShaderSources", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return Assert.IsAssignableFrom<IReadOnlyList<(string Name, string VertexShader, string FragmentShader)>>(
            method.Invoke(null, [profileType]));
    }

    private static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetExposureShaderSources(GlProfileType profileType)
    {
        var method = typeof(WorldViewport).GetMethod("GetExposureShaderSources", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return Assert.IsAssignableFrom<IReadOnlyList<(string Name, string VertexShader, string FragmentShader)>>(
            method.Invoke(null, [profileType]));
    }

    private static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetShaderSources(GlProfileType profileType)
    {
        var method = typeof(WorldViewport).GetMethod("GetShaderSources", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return Assert.IsAssignableFrom<IReadOnlyList<(string Name, string VertexShader, string FragmentShader)>>(
            method.Invoke(null, [profileType]));
    }

    private static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetCasShaderSources(GlProfileType profileType)
    {
        var method = typeof(WorldViewport).GetMethod("GetCasShaderSources", BindingFlags.NonPublic | BindingFlags.Static);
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

    private static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetSsaoShaderSources(GlProfileType profileType)
    {
        var method = typeof(WorldViewport).GetMethod("GetSsaoShaderSources", BindingFlags.NonPublic | BindingFlags.Static);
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
