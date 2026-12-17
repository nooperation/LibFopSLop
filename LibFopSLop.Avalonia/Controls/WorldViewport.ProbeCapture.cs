using System.Numerics;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// What a reflection-probe cube face contains, following <c>LLViewerWindow::cubeSnapshot</c> and
    /// <c>LLReflectionMapManager::updateProbeFace</c>: every face is a full render that starts with the
    /// sky (sun, moon and clouds; no stars), uses a 90 degree frustum, the probe's own near clip and
    /// the <c>RenderReflectionProbeDrawDistance</c> (64 m) far clip, and keeps the sun shadow. Object
    /// probes leave out avatars (with their attachments), animesh and particles unless the probe is
    /// flagged dynamic; the camera-following default probe renders only sky, water and terrain; alpha
    /// faces on the far side of the water plane are skipped (<c>LLPipeline::isWaterClip</c> is true
    /// for cube snapshots, so the pre-water alpha pool is not drawn).
    /// </summary>
    public sealed partial class WorldViewport
    {
        internal enum ProbeCaptureContent : byte
        {
            None,
            Static,
            Dynamic,
            Default,
        }

        /// <summary>RenderReflectionProbeDrawDistance (llviewerdisplay.cpp display_update_camera).</summary>
        internal const float ProbeCaptureDrawDistance = 64f;

        /// <summary>LLReflectionMap::getNearClip for a probe without an object or group (terrain/default).</summary>
        internal const float DefaultProbeNearClip = 1f;

        private ProbeCaptureContent _probeCaptureContent;
        private int _mirrorClipPlaneLocation = -1;

        /// <summary>LLReflectionMap::getNearClip for an object probe: its clip distance, at least 0.1 m.</summary>
        internal static float ProbeCaptureNearClip(float clipDistance)
        {
            return float.IsFinite(clipDistance) ? MathF.Max(clipDistance, 0.1f) : 0.1f;
        }

        /// <summary>The capture content of a region probe: dynamic probes (flag 0x2) include avatars.</summary>
        internal static ProbeCaptureContent RegionProbeContent(WorldReflectionProbe probe)
        {
            return (probe.Flags & 0x2) != 0 ? ProbeCaptureContent.Dynamic : ProbeCaptureContent.Static;
        }

        /// <summary>
        /// True when a batch is left out of a probe capture. <paramref name="kind"/> is the scene pass
        /// list (0 static, 1 self avatar, 2 remote avatars, 3 flexible/dynamic).
        /// </summary>
        internal static bool ShouldSkipProbeCaptureBatch(
            ProbeCaptureContent content,
            int kind,
            bool isTerrain,
            bool isWater,
            bool isBlend,
            float centerY,
            float eyeY,
            float? waterHeight)
        {
            switch (content)
            {
                case ProbeCaptureContent.None:
                    return false;
                case ProbeCaptureContent.Default:
                    // andRenderTypeMask(SKY, WL_SKY, WATER, VOIDWATER, CLOUDS, TERRAIN).
                    return isTerrain == false && isWater == false;
                case ProbeCaptureContent.Static when kind == 1 || kind == 2:
                    // RENDER_TYPE_AVATAR / CONTROL_AV toggled off for non-dynamic probes.
                    return true;
            }

            if (isBlend && isWater == false && waterHeight is { } height)
            {
                // POOL_ALPHA_PRE_WATER is not rendered while isWaterClip(): alpha on the far side of
                // the water plane from the probe is skipped.
                return eyeY >= height ? centerY < height : centerY > height;
            }

            return false;
        }

        /// <summary>
        /// Points texture unit 8 at the default probe cube while a region probe is captured, so the
        /// captured surfaces reflect and take ambient from the sky like the main view (the official
        /// radiance pass samples the other probes, the default probe included). The default probe's
        /// own capture never samples itself.
        /// </summary>
        private void BindDefaultProbeForRegionCapture(OpenGlApi api)
        {
            var available = _defaultProbeEnabled
                && _debugDisableEnvironmentMaps == false
                && _defaultProbeReady == true
                && _defaultProbeTexture != 0;
            if (available)
            {
                api.ActiveTexture(OpenGlApi.Texture0 + 8);
                api.BindTexture(OpenGlApi.CubeMap, _defaultProbeTexture);
                api.Uniform1i(_environmentMapLocations[0], 8);
                api.ActiveTexture(OpenGlApi.Texture0);
            }

            api.Uniform1i(_defaultEnvironmentEnabledLocation, available ? 1 : 0);
            api.Uniform1f(
                _defaultEnvironmentMaxLodLocation,
                available && _defaultProbeMipReady ? MathF.Log2(DefaultProbeSize) : 0f);
        }
    }
}
