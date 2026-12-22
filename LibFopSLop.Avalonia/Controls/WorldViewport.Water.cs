using System.Diagnostics;
using System.Numerics;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    public sealed partial class WorldViewport
    {
        // Screen-space water refraction (class3/environment/waterF.glsl, TRANSPARENT_WATER):
        // the official water pass samples the opaque scene colour at a wave-distorted screen
        // coordinate, samples the scene depth for the shoreline fade, and fades the surface into
        // the unmodified scene colour at the shore. Our water batches draw in the same scene
        // framebuffer they would sample, so the opaque colour and depth are copied to dedicated
        // targets before the transparent pass. The fragment shader is already at the 16-sampler
        // budget, so water batches bind the colour copy to the occlusion sampler unit (unit 4)
        // and the depth copy to the normal sampler unit (unit 1); water materials never use
        // either map. Depth scaling is not portable, so the depth copy is full resolution.
        private void CopySceneForWaterRefraction(OpenGlApi api, int sourceFramebuffer, int width, int height)
        {
            _waterRefractionActive = false;
            _waterDepthActive = false;
            if (_waterRefractionSupported == false
                || _waterRefractionEnabled == false
                || _waterEnabled == false
                || width <= 0
                || height <= 0
                || EnsureWaterRefractionTarget(api, width, height) == false)
            {
                return;
            }

            try
            {
                var started = Stopwatch.GetTimestamp();
                api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)sourceFramebuffer));
                api.BindFramebuffer(OpenGlApi.DrawFramebuffer, _waterRefractionFramebuffer);
                api.BlitFramebuffer!(
                    0,
                    0,
                    width,
                    height,
                    0,
                    0,
                    _waterRefractionWidth,
                    _waterRefractionHeight,
                    OpenGlApi.ColorBufferBit,
                    (uint)OpenGlApi.Linear);
                _waterRefractionActive = true;
                Interlocked.Increment(ref _waterRefractionCopies);
                _lastWaterRefractionMilliseconds = (float)Stopwatch.GetElapsedTime(started).TotalMilliseconds;

                if (_waterShorelineEnabled
                    && _waterDepthSupported
                    && _waterRefractionDepthFramebuffer != 0
                    && sourceFramebuffer != 0
                    && sourceFramebuffer == checked((int)_sceneFramebuffer)
                    && _sceneDepthTexture != 0)
                {
                    CopySceneDepthForWater(api, sourceFramebuffer, width, height);
                }
            }
            catch (Exception exception)
            {
                _waterRefractionSupported = false;
                Trace.TraceWarning($"Water refraction disabled: {exception.Message}");
            }
            finally
            {
                // Restore both read and draw bindings to the frame's target.
                api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)sourceFramebuffer));
            }
        }

        /// <summary>
        /// Draws the invisiprim/water-exclusion faces into the scene target's alpha channel as a mask
        /// (alpha 1 everywhere else, 0 over exclusion faces) just before the refraction copy. Colour
        /// writes are masked off, blending is off so fragment alpha replaces the destination, and
        /// depth testing still applies so faces hidden behind other geometry do not mask water.
        /// </summary>
        private void DrawWaterExclusionMask(
            OpenGlApi api,
            WorldFrustum? frustum,
            Vector3 eye,
            float drawDistance,
            float focalPixels,
            float minimumPixelRadius)
        {
            _waterExclusionMaskDraws = 0;
            _waterExclusionMaskTriangles = 0;
            api.ColorMask(false, false, false, true);
            api.DepthMask(false);
            api.Disable(OpenGlApi.Blend);
            api.ClearColor(0f, 0f, 0f, 1f);
            api.Clear(OpenGlApi.ColorBufferBit);
            try
            {
                if (_staticMeshUsesCells == true)
                {
                    foreach (var cell in _gpuStaticCells)
                    {
                        if (frustum is not null && frustum.IntersectsSphere(cell.Layout.Center, cell.Layout.BoundsRadius) == false)
                        {
                            continue;
                        }

                        DrawMaskBatches(cell.Batches, cell.VertexArray, null);
                    }
                }
                else
                {
                    DrawMaskBatches(_activeMesh?.Batches, _vertexArray, null);
                }

                // Avatar meshes hold attachments and rigged meshes, whose alpha-ramp faces the official
                // never registers in PASS_INVISIBLE (llvovolume.cpp: !isAttachment && !isRiggedMesh):
                // they neither draw nor cut the water.
                DrawMaskBatches(_activeFlexibleMesh?.Batches, _flexibleVertexArray, null);
            }
            finally
            {
                RestoreSceneColorMask(api);
                api.DepthMask(true);
            }

            if (_waterExclusionMaskDraws > 0)
            {
                Interlocked.Increment(ref _waterExclusionMaskPasses);
            }

            void DrawMaskBatches(IReadOnlyList<WorldDrawBatch>? batches, uint vertexArray, SkinPaletteBinding? skin)
            {
                if (batches is null)
                {
                    return;
                }

                var bound = false;
                foreach (var batch in batches)
                {
                    if (batch.Material.WaterExclusion == false)
                    {
                        continue;
                    }

                    var sortCenter = BatchDrawCenter(batch, skin);
                    if (frustum is not null && frustum.IntersectsSphere(sortCenter, batch.BoundingRadius) == false)
                    {
                        continue;
                    }

                    var distance = Vector3.Distance(sortCenter, eye);
                    if (distance - batch.BoundingRadius > drawDistance)
                    {
                        continue;
                    }

                    if (batch.BoundingRadius * focalPixels / MathF.Max(distance, 0.001f) < minimumPixelRadius)
                    {
                        continue;
                    }

                    if (bound == false)
                    {
                        api.BindVertexArray(vertexArray);
                        bound = true;
                    }

                    // The face masks from either side regardless of the authored culling.
                    var maskBatch = batch with { Material = batch.Material with { DoubleSided = true } };
                    DrawBatch(api, maskBatch, skin, waterExclusionMask: true);
                    _waterExclusionMaskDraws++;
                    _waterExclusionMaskTriangles += Math.Max(0, batch.IndexCount) / 3;
                }
            }
        }

        /// <summary>
        /// Restores the scene target's alpha to 1 after the refraction copy consumed the exclusion
        /// mask, so transparency blending and the window composite never observe masked pixels.
        /// </summary>
        private void RestoreSceneAlpha(OpenGlApi api)
        {
            api.ColorMask(false, false, false, true);
            api.ClearColor(0f, 0f, 0f, 1f);
            api.Clear(OpenGlApi.ColorBufferBit);
            RestoreSceneColorMask(api);
        }

        /// <summary>
        /// Renders the above-water scene from a camera mirrored across the water plane into the
        /// reflection target that water faces sample projectively. Geometry below the plane is
        /// discarded in the capture pass (uWaterClip) and water itself is skipped, so the texture
        /// holds only the mirrored scene. Re-rendered at most every eighth frame, but at least twice
        /// a second even when frames are slow (a compositor 30 FPS lock would otherwise skip the
        /// frame-budget backoff forever); when the camera is underwater or the target is unavailable
        /// the water falls back to the environment/sky reflection sample.
        /// </summary>
        private void UpdateWaterReflection(
            OpenGlApi api,
            int framebuffer,
            int pixelWidth,
            int pixelHeight,
            Vector3 eyePosition,
            Vector3 focusPosition,
            float drawDistance)
        {
            if (_waterReflectionEnabled == false
                || _waterEnabled == false
                || QualityLevel < 2
                || _waterReflectionReady == false
                || _waterVisibleLastFrame == false
                || WaterHeight is not { } waterHeight
                || eyePosition.Y <= waterHeight + 0.05f)
            {
                _waterReflectionCaptured = false;
                return;
            }

            var captureTimestamp = Stopwatch.GetTimestamp();
            var sinceCapture = _lastWaterReflectionCaptureTimestamp == 0
                ? double.PositiveInfinity
                : Stopwatch.GetElapsedTime(_lastWaterReflectionCaptureTimestamp, captureTimestamp).TotalSeconds;
            if (_waterReflectionCaptured == true && _lastFrameMilliseconds > 20f && sinceCapture < 0.5)
            {
                // Never stack the extra mirror pass on a frame that is already over the vsync
                // deadline — but guarantee the reflection refreshes at least twice a second, so a
                // compositor 30 FPS lock (every frame above 20 ms) cannot freeze it indefinitely.
                return;
            }

            if (_waterReflectionCaptured == true
                && sinceCapture < 0.5
                && (_waterReflectionFrameCounter++ % 8) != 0)
            {
                return;
            }

            _waterReflectionFrameCounter = 1;
            var started = Stopwatch.GetTimestamp();
            var reflectedEye = new Vector3(eyePosition.X, 2f * waterHeight - eyePosition.Y, eyePosition.Z);
            var reflectedFocus = new Vector3(focusPosition.X, 2f * waterHeight - focusPosition.Y, focusPosition.Z);
            if (Vector3.DistanceSquared(reflectedEye, reflectedFocus) < 0.000001f)
            {
                _waterReflectionCaptured = false;
                return;
            }

            var viewDirection = Vector3.Normalize(reflectedFocus - reflectedEye);
            // The mirrored camera is below the plane looking up, so its up vector is -Y. If the
            // view is near-vertical, pick another perpendicular axis.
            var up = -Vector3.UnitY;
            if (MathF.Abs(Vector3.Dot(up, viewDirection)) > 0.98f)
            {
                up = Vector3.UnitX;
            }

            var aspect = pixelWidth / (float)Math.Max(1, pixelHeight);
            var view = Matrix4x4.CreateLookAt(reflectedEye, reflectedFocus, up);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(
                _currentFieldOfView,
                aspect,
                0.1f,
                drawDistance + 64f);
            var viewProjection = view * projection;

            api.BindFramebuffer(OpenGlApi.Framebuffer, _waterReflectionFramebuffer);
            api.Viewport(0, 0, WaterReflectionMapSize, WaterReflectionMapSize);
            api.ClearColor(
                _environmentWaterColor.X * 0.5f + 0.2f,
                _environmentWaterColor.Y * 0.5f + 0.3f,
                _environmentWaterColor.Z * 0.5f + 0.45f,
                1f);
            api.DepthMask(true);
            api.Clear(OpenGlApi.ColorBufferBit | OpenGlApi.DepthBufferBit);
            DrawSky(api, reflectedEye, reflectedFocus, Vector3.UnitY, aspect, _currentFieldOfView);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
            api.UniformMatrix4fv(_viewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.Uniform2f(_waterClipLocation, waterHeight, 1f);
            api.Uniform3f(_cameraPositionLocation, reflectedEye.X, reflectedEye.Y, reflectedEye.Z);
            SetAtmosphereUniforms(api, drawDistance);
            api.Uniform1i(_mirrorEnabledLocation, 0);
            api.Uniform1i(_waterReflectionEnabledLocation, 0);
            api.ActiveTexture(OpenGlApi.Texture0 + 12);
            api.BindTexture(OpenGlApi.Texture2D, 0);
            if (_activeMesh is { } mesh)
            {
                SetLightUniforms(api, _framePointLights);
                SetSpotLightUniforms(api, _frameSpotLights);
                SetProbeUniforms(api, mesh.ReflectionProbes);
            }

            SetEnvironmentMaps(api);
            SetShadowUniforms(api);
            SetSpotShadowUniforms(api);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthMask(true);
            SetCullFace(api, false);
            api.Disable(OpenGlApi.Blend);
            var frustum = WorldFrustum.FromViewProjection(viewProjection);
            _capturingWaterReflection = true;
            try
            {
                _waterReflectionBatches = DrawSceneBatches(
                    api,
                    reflectedEye,
                    viewDirection,
                    viewProjection,
                    frustum,
                    passPixelHeight: WaterReflectionMapSize,
                    passFieldOfView: _currentFieldOfView);
            }
            finally
            {
                _capturingWaterReflection = false;
            }

            api.Uniform2f(_waterClipLocation, 0f, 0f);
            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
            api.Viewport(0, 0, pixelWidth, pixelHeight);
            SetCullFace(api, true);
            api.SetCullFace(OpenGlApi.Back);
            api.Disable(OpenGlApi.Blend);
            api.DepthMask(true);
            _waterReflectionViewProjection = viewProjection;
            _waterReflectionCaptured = true;
            _lastWaterReflectionCaptureTimestamp = captureTimestamp;
            Interlocked.Increment(ref _waterReflectionCaptures);
            _lastWaterReflectionMilliseconds = (float)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }

        private void CreateWaterReflectionResources(OpenGlApi api)
        {
            if (api.SupportsProbeCapture == false)
            {
                return;
            }

            api.GenTextures(1, out _waterReflectionColorTexture);
            api.BindTexture(OpenGlApi.Texture2D, _waterReflectionColorTexture);
            api.TexImage2D(
                OpenGlApi.Texture2D,
                0,
                OpenGlApi.Rgba,
                WaterReflectionMapSize,
                WaterReflectionMapSize,
                0,
                OpenGlApi.Rgba,
                OpenGlApi.UnsignedByte,
                IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            api.GenTextures(1, out _waterReflectionDepthTexture);
            api.BindTexture(OpenGlApi.Texture2D, _waterReflectionDepthTexture);
            api.TexImage2D(
                OpenGlApi.Texture2D,
                0,
                (int)OpenGlApi.DepthComponent24,
                WaterReflectionMapSize,
                WaterReflectionMapSize,
                0,
                OpenGlApi.DepthComponent,
                OpenGlApi.UnsignedInt,
                IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);

            api.GenFramebuffers!(1, out _waterReflectionFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _waterReflectionFramebuffer);
            api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _waterReflectionColorTexture, 0);
            api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.DepthAttachment, OpenGlApi.Texture2D, _waterReflectionDepthTexture, 0);
            var status = api.CheckFramebufferStatus!(OpenGlApi.Framebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
            if (status != OpenGlApi.FramebufferComplete)
            {
                Trace.TraceWarning($"Water reflection map unavailable: framebuffer status 0x{status:x}.");
                DeleteWaterReflectionResources(api);
                return;
            }

            _waterReflectionReady = true;
        }

        private void DeleteWaterReflectionResources(OpenGlApi api)
        {
            if (_waterReflectionFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _waterReflectionFramebuffer);
            }
            if (_waterReflectionColorTexture != 0)
            {
                api.DeleteTextures(1, ref _waterReflectionColorTexture);
            }
            if (_waterReflectionDepthTexture != 0)
            {
                api.DeleteTextures(1, ref _waterReflectionDepthTexture);
            }

            _waterReflectionFramebuffer = 0;
            _waterReflectionColorTexture = 0;
            _waterReflectionDepthTexture = 0;
            _waterReflectionReady = false;
            _waterReflectionCaptured = false;
            _waterReflectionViewProjection = Matrix4x4.Identity;
        }

        /// <summary>
        /// Diagnostics: enables or disables the whole-scene planar water reflection pass and its
        /// sampling while screen-space refraction keeps working, for A/B captures.
        /// </summary>
        public void SetWaterReflectionEnabled(bool enabled)
        {
            EnsureUiThread();
            _waterReflectionEnabled = enabled;
            if (enabled == false)
            {
                _waterReflectionCaptured = false;
            }

            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics: shows the raw planar water-reflection texture on the water surface (instead
        /// of the Fresnel-weighted mix), so its content and alignment are directly visible.
        /// </summary>
        public void SetWaterReflectionDebugEnabled(bool enabled)
        {
            EnsureUiThread();
            _waterReflectionDebugEnabled = enabled;
            RequestNextFrameRendering();
        }

        private void CopySceneDepthForWater(OpenGlApi api, int sourceFramebuffer, int width, int height)
        {
            var started = Stopwatch.GetTimestamp();
            var getError = _waterDepthCopyValidated == false ? api.GetError : null;
            var validate = getError is not null;
            if (validate)
            {
                // Clear any earlier error so the one-time depth-blit check is meaningful.
                while (getError!() != 0)
                {
                }
            }

            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)sourceFramebuffer));
            api.BindFramebuffer(OpenGlApi.DrawFramebuffer, _waterRefractionDepthFramebuffer);
            api.BlitFramebuffer!(
                0,
                0,
                width,
                height,
                0,
                0,
                width,
                height,
                OpenGlApi.DepthBufferBit,
                (uint)OpenGlApi.Nearest);

            if (validate)
            {
                var error = getError!();
                _waterDepthCopyValidated = true;
                if (error != 0)
                {
                    _waterDepthSupported = false;
                    _waterDepthActive = false;
                    Trace.TraceWarning($"Water shoreline fade disabled: depth blit failed (0x{error:x}).");
                    return;
                }
            }

            _waterDepthActive = true;
            Interlocked.Increment(ref _waterDepthCopies);
            _lastWaterDepthCopyMilliseconds = (float)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }

        private bool EnsureWaterRefractionTarget(OpenGlApi api, int width, int height)
        {
            if (api.BlitFramebuffer is null
                || api.GenFramebuffers is null
                || api.FramebufferTexture2D is null
                || api.CheckFramebufferStatus is null)
            {
                _waterRefractionSupported = false;
                return false;
            }

            // Compare the scene size the targets were made for: the colour copy is half that size, and comparing its
            // own size against the scene's rebuilt both textures and framebuffers on every frame with water in view
            // (AR11: 1.2 % of the render thread here, plus the allocations and framebuffer re-validation it caused).
            if (_waterRefractionFramebuffer != 0 && _waterRefractionSourceWidth == width && _waterRefractionSourceHeight == height)
            {
                return true;
            }

            // The refracted image is viewed through a rippling surface, so sampling at half the
            // scene resolution is visually indistinguishable and halves the copy bandwidth.
            var copyWidth = Math.Max(1, width / 2);
            var copyHeight = Math.Max(1, height / 2);
            DeleteWaterRefractionResources(api);
            api.GenTextures(1, out _waterRefractionTexture);
            api.BindTexture(OpenGlApi.Texture2D, _waterRefractionTexture);
            api.TexImage2D(
                OpenGlApi.Texture2D,
                0,
                OpenGlApi.Rgba,
                copyWidth,
                copyHeight,
                0,
                OpenGlApi.Rgba,
                OpenGlApi.UnsignedByte,
                IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            api.GenFramebuffers(1, out _waterRefractionFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _waterRefractionFramebuffer);
            api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _waterRefractionTexture, 0);
            var status = api.CheckFramebufferStatus(OpenGlApi.Framebuffer);
            if (status != OpenGlApi.FramebufferComplete)
            {
                Trace.TraceWarning($"Water refraction target unavailable: framebuffer status 0x{status:x}.");
                DeleteWaterRefractionResources(api);
                _waterRefractionSupported = false;
                return false;
            }

            _waterRefractionWidth = copyWidth;
            _waterRefractionHeight = copyHeight;
            _waterRefractionSourceWidth = width;
            _waterRefractionSourceHeight = height;

            // Full-resolution 16-bit depth target matching the scene target's depth attachment.
            // Depth blits cannot be scaled portably, so this copy is 1:1 with the scene buffer.
            _waterDepthCopyValidated = false;
            api.GenTextures(1, out _waterRefractionDepthTexture);
            api.BindTexture(OpenGlApi.Texture2D, _waterRefractionDepthTexture);
            api.TexImage2D(
                OpenGlApi.Texture2D,
                0,
                (int)OpenGlApi.DepthComponent24,
                width,
                height,
                0,
                OpenGlApi.DepthComponent,
                OpenGlApi.UnsignedInt,
                IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            api.GenFramebuffers(1, out _waterRefractionDepthFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _waterRefractionDepthFramebuffer);
            api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.DepthAttachment, OpenGlApi.Texture2D, _waterRefractionDepthTexture, 0);
            var depthStatus = api.CheckFramebufferStatus(OpenGlApi.Framebuffer);
            if (depthStatus != OpenGlApi.FramebufferComplete)
            {
                Trace.TraceWarning($"Water depth target unavailable: framebuffer status 0x{depthStatus:x}.");
                if (_waterRefractionDepthFramebuffer != 0 && api.DeleteFramebuffers is not null)
                {
                    api.DeleteFramebuffers(1, ref _waterRefractionDepthFramebuffer);
                }

                if (_waterRefractionDepthTexture != 0)
                {
                    api.DeleteTextures(1, ref _waterRefractionDepthTexture);
                }

                _waterRefractionDepthFramebuffer = 0;
                _waterRefractionDepthTexture = 0;
                _waterDepthSupported = false;
            }

            return true;
        }

        private void DeleteWaterRefractionResources(OpenGlApi api)
        {
            if (_waterRefractionFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _waterRefractionFramebuffer);
            }

            if (_waterRefractionDepthFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _waterRefractionDepthFramebuffer);
            }

            if (_waterRefractionTexture != 0)
            {
                api.DeleteTextures(1, ref _waterRefractionTexture);
            }

            if (_waterRefractionDepthTexture != 0)
            {
                api.DeleteTextures(1, ref _waterRefractionDepthTexture);
            }

            _waterRefractionFramebuffer = 0;
            _waterRefractionTexture = 0;
            _waterRefractionDepthFramebuffer = 0;
            _waterRefractionDepthTexture = 0;
            _waterRefractionWidth = 0;
            _waterRefractionHeight = 0;
            _waterRefractionSourceWidth = 0;
            _waterRefractionSourceHeight = 0;
            _waterRefractionActive = false;
            _waterDepthActive = false;
        }

        /// <summary>
        /// Diagnostics: enables or disables the screen-space water refraction copy and sampling.
        /// Disabling it keeps the old sky-reflection-only water, which is the A/B reference for
        /// captures; the copy is skipped entirely while disabled.
        /// </summary>
        public void SetWaterRefractionEnabled(bool enabled)
        {
            EnsureUiThread();
            _waterRefractionEnabled = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics: paints the sampled water-exclusion mask over the water surface (magenta where
        /// the surface is suppressed, cyan where it draws), so a capture shows exactly how the mask
        /// from the invisiprim faces lands after the refraction distortion.
        /// </summary>
        public void SetWaterExclusionDebugEnabled(bool enabled)
        {
            EnsureUiThread();
            _waterExclusionDebugEnabled = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics: paints the depth-based shoreline inputs over the water surface (red = the
        /// refracted-scene depth copy sampled at the undistorted screen UV, green = the shoreline fade,
        /// blue = the distortion strength). Two captures that disagree here isolate the scene-depth copy
        /// from the rest of the water shading.
        /// </summary>
        public void SetWaterDepthDebugEnabled(bool enabled)
        {
            EnsureUiThread();
            _waterDepthDebugEnabled = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics: enables or disables the invisiprim/water-exclusion mask while keeping
        /// refraction. A/B captures use this to isolate what the exclusion faces remove.
        /// </summary>
        public void SetWaterExclusionEnabled(bool enabled)
        {
            EnsureUiThread();
            _waterExclusionEnabled = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics: toggles the 4-tap cross filter on the half-resolution refraction copy.
        /// Disabling it keeps the raw single sample, which is the grazing-angle aliasing reference.
        /// </summary>
        public void SetWaterRefractionBlurEnabled(bool enabled)
        {
            EnsureUiThread();
            _waterRefractionBlurEnabled = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics: enables or disables the depth-based shoreline fade while keeping refraction.
        /// A/B captures use this to isolate the fade from the colour refraction.
        /// </summary>
        public void SetWaterShorelineEnabled(bool enabled)
        {
            EnsureUiThread();
            _waterShorelineEnabled = enabled;
            RequestNextFrameRendering();
        }
    }
}
