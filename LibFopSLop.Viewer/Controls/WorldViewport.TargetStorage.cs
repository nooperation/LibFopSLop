namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// The maps of shadows and mirrors take their memory when they are first drawn, not when the view opens: 25 MB on
    /// Low to High and 94 on Ultra that a scene without them never touches. Until then each texture is one pixel, which keeps
    /// it and its framebuffer complete. Without effects the memory goes back.
    /// </summary>
    public partial class WorldViewport
    {
        private const int NoStorage = 1;

        private int _shadowStorage = NoStorage;
        private int _spotShadowStorage = NoStorage;
        private int _mirrorStorage = NoStorage;

        /// <summary>Edge of each map as it is held now, for diagnostics; 1 is none.</summary>
        private object TargetStorageDiagnostics => new
        {
            shadowAtlas = _shadowStorage,
            spotShadowAtlas = _spotShadowStorage,
            mirror = _mirrorStorage,
        };

        private static void SizeTarget(OpenGlApi api, uint texture, int internalFormat, uint format, uint type, int size)
        {
            if (texture == 0)
            {
                return;
            }

            api.BindTexture(OpenGlApi.Texture2D, texture);
            api.TexImage2D(OpenGlApi.Texture2D, 0, internalFormat, size, size, 0, format, type, IntPtr.Zero);
        }

        private void SizeShadowStorage(OpenGlApi api, int size)
        {
            if (_shadowStorage == size)
            {
                return;
            }

            _shadowStorage = size;
            SizeTarget(api, _shadowDepthTexture, (int)OpenGlApi.DepthComponent16, OpenGlApi.DepthComponent, OpenGlApi.UnsignedShort, size);
            SizeTarget(api, _shadowStaticDepthTexture, (int)OpenGlApi.DepthComponent16, OpenGlApi.DepthComponent, OpenGlApi.UnsignedShort, size);
            SizeTarget(api, _shadowColorTexture, OpenGlApi.Rgba, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, size);
            ForgetShadowCaptures();
        }

        private void SizeSpotShadowStorage(OpenGlApi api, int size)
        {
            if (_spotShadowStorage == size)
            {
                return;
            }

            _spotShadowStorage = size;
            SizeTarget(api, _spotShadowColorTexture, OpenGlApi.Rgba, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, size);
            SizeTarget(api, _spotShadowDepthTexture, (int)OpenGlApi.DepthComponent16, OpenGlApi.DepthComponent, OpenGlApi.UnsignedShort, size);
            Array.Clear(_spotShadowCaptured);
            _pointShadowCaptured = false;
        }

        private void SizeMirrorStorage(OpenGlApi api, int size)
        {
            if (_mirrorStorage == size)
            {
                return;
            }

            _mirrorStorage = size;
            SizeTarget(api, _mirrorColorTexture, OpenGlApi.Rgba, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, size);
            SizeTarget(api, _mirrorDepthTexture, (int)OpenGlApi.DepthComponent24, OpenGlApi.DepthComponent, OpenGlApi.UnsignedInt, size);
            _mirrorCaptured = false;
        }

        /// <summary>After what this frame draws is known: the maps of what is switched off are emptied.</summary>
        private void ReleaseUnusedTargetStorage(OpenGlApi api)
        {
            if (QualityLevel == 0 || _directionalShadowsEnabled == false)
            {
                SizeShadowStorage(api, NoStorage);
            }

            if (QualityLevel == 0)
            {
                SizeSpotShadowStorage(api, NoStorage);
            }

            if (QualityLevel < 2)
            {
                SizeMirrorStorage(api, NoStorage);
            }
        }

        private void ForgetShadowCaptures()
        {
            Array.Clear(_shadowCascadeStaticValid);
            Array.Clear(_shadowCascadeCaptured);
            Array.Fill(_shadowCascadeDirty, true);
            _shadowActiveCascadeCount = 0;
            _shadowNextCascade = 0;
            _shadowNeedsCapture = true;
            _shadowCapturedCenter = new System.Numerics.Vector3(float.NaN);
            _shadowCapturedRevision = -1;
            _shadowCapturedLightDirection = new System.Numerics.Vector3(float.NaN);
        }
    }
}
