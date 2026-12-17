using System.Numerics;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Screen-space ambient occlusion applied to the ambient irradiance only, as the official
    /// softenLightF.glsl adjustIrradiance does (the sun, local lights, fullbright and emissive are not
    /// occluded). The forward renderer has no depth before its main pass, so the SSAO pass keeps running
    /// on each finished frame (<see cref="DrawAmbientOcclusion"/>) and the next frame's main pass samples
    /// that half-resolution map by reprojecting each fragment with the view-projection the map was built
    /// from (like the screen-space reflections). Cost: one fragment sampler and one tap per opaque
    /// fragment; the post pass no longer multiplies the whole lit colour.
    /// </summary>
    public sealed partial class WorldViewport
    {
        private const int SceneSsaoTextureUnit = 14;

        private int _sceneSsaoMapLocation = -1;
        private int _sceneSsaoEnabledLocation = -1;
        private int _sceneSsaoViewProjectionLocation = -1;
        private bool _sceneSsaoMapValid;
        private Matrix4x4 _sceneSsaoViewProjection = Matrix4x4.Identity;
        private bool _sceneSsaoActive;

        /// <summary>True when the world program applies SSAO itself (the post pass then leaves the colour alone).</summary>
        private bool SceneSsaoInMainPass => _sceneSsaoMapLocation >= 0 && _sceneSsaoEnabledLocation >= 0;

        private void InitializeSceneAmbientOcclusion(OpenGlApi api)
        {
            api.UseProgram(_program);
            _sceneSsaoMapLocation = api.GetUniformLocation(_program, "uSsaoMap");
            _sceneSsaoEnabledLocation = api.GetUniformLocation(_program, "uSsaoMapEnabled");
            _sceneSsaoViewProjectionLocation = api.GetUniformLocation(_program, "uSsaoViewProjection");
            if (_sceneSsaoMapLocation >= 0)
            {
                api.Uniform1i(_sceneSsaoMapLocation, SceneSsaoTextureUnit);
            }
            if (_sceneSsaoEnabledLocation >= 0)
            {
                api.Uniform1i(_sceneSsaoEnabledLocation, 0);
            }
            _sceneSsaoMapValid = false;
        }

        /// <summary>Called by the SSAO pass: the map now holds this frame's occlusion.</summary>
        private void RecordSceneAmbientOcclusion(bool valid)
        {
            _sceneSsaoMapValid = valid && _renderedViewProjection.HasValue;
            if (_sceneSsaoMapValid)
            {
                _sceneSsaoViewProjection = _renderedViewProjection!.Value;
            }
        }

        /// <summary>
        /// Main-pass only: probe/mirror/water captures and impostor bakes run before this and overlays,
        /// particles and the glow mask after <see cref="DisableSceneAmbientOcclusion"/>, so none of them
        /// sample a map that belongs to the main camera.
        /// </summary>
        private void SetSceneAmbientOcclusionUniforms(OpenGlApi api)
        {
            _sceneSsaoActive = SceneSsaoInMainPass
                && _sceneSsaoMapValid
                && _ssaoEnabled
                && _ssaoTexture != 0
                && QualityLevel >= 1;
            if (_sceneSsaoEnabledLocation < 0)
            {
                return;
            }
            if (_sceneSsaoActive == false)
            {
                api.Uniform1i(_sceneSsaoEnabledLocation, 0);
                return;
            }

            api.ActiveTexture(OpenGlApi.Texture0 + SceneSsaoTextureUnit);
            api.BindTexture(OpenGlApi.Texture2D, _ssaoTexture);
            api.UniformMatrix4fv(_sceneSsaoViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(_sceneSsaoViewProjection));
            api.Uniform1i(_sceneSsaoEnabledLocation, 1);
            api.ActiveTexture(OpenGlApi.Texture0);
            _activeMaterialTextureUnit = -1;
        }

        private void DisableSceneAmbientOcclusion(OpenGlApi api)
        {
            if (_sceneSsaoEnabledLocation < 0)
            {
                return;
            }

            api.UseProgram(_program);
            api.Uniform1i(_sceneSsaoEnabledLocation, 0);
        }
    }
}
