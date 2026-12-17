using System.Numerics;
using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Particle texture fallback and the particle emissive (glow) redraw.
    /// </summary>
    public sealed partial class WorldViewport
    {
        // The official pixiesmall sprite, uploaded once per GL context with clamped edges.
        private uint _defaultParticleTexture;
        // Glow streams: only the glowing particles, redrawn inside DrawGlowMask.
        private uint _particleGlowVertexArray;
        private uint _particleGlowVertexBuffer;
        private uint _particleGlowInstanceVertexArray;
        private uint _particleGlowInstanceBuffer;
        private int _particleGlowVertexCapacityBytes;
        private int _particleGlowInstanceCapacityBytes;
        private IReadOnlyList<WorldParticleBatch> _particleGlowBatches = Array.Empty<WorldParticleBatch>();
        private long _particleGlowFrame = -1;
        private int _particleGlowParticleCount;

        /// <summary>
        /// Binds a particle batch's texture on unit 0. A null image id uses the official default sprite
        /// (llviewerobject.cpp:6437-6447), and so does a real image that is not resident yet, instead
        /// of the grey checker the scene uses for missing textures.
        /// </summary>
        private void BindParticleTexture(OpenGlApi api, Guid textureId)
        {
            if (DebugUvChecker == false
                && (textureId == Guid.Empty || _gpuTextures.ContainsKey(textureId) == false)
                && EnsureDefaultParticleTexture(api) is var handle and not 0)
            {
                if (_boundMaterialTextureHandles[0] == handle)
                {
                    _drawTextureBindSkips++;
                    return;
                }

                _boundMaterialTextureHandles[0] = handle;
                if (_activeMaterialTextureUnit != 0)
                {
                    api.ActiveTexture(OpenGlApi.Texture0);
                    _activeMaterialTextureUnit = 0;
                }

                _drawTextureBindCalls++;
                api.BindTexture(OpenGlApi.Texture2D, handle);
                return;
            }

            BindTexture(api, 0, textureId);
        }

        private uint EnsureDefaultParticleTexture(OpenGlApi api)
        {
            if (_defaultParticleTexture != 0)
            {
                return _defaultParticleTexture;
            }

            var asset = WorldDefaultParticleTexture.Asset;
            var pixels = GCHandle.Alloc(asset.Rgba, GCHandleType.Pinned);
            try
            {
                api.GenTextures(1, out _defaultParticleTexture);
                api.ActiveTexture(OpenGlApi.Texture0);
                api.BindTexture(OpenGlApi.Texture2D, _defaultParticleTexture);
                var mipmaps = api.GenerateMipmap is not null;
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, mipmaps ? OpenGlApi.LinearMipmapLinear : OpenGlApi.Linear);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
                // LLViewerPartSourceScript sets TAM_CLAMP on the default particle image.
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
                api.TexImage2D(
                    OpenGlApi.Texture2D,
                    0,
                    OpenGlApi.Rgba,
                    asset.Width,
                    asset.Height,
                    0,
                    OpenGlApi.Rgba,
                    OpenGlApi.UnsignedByte,
                    pixels.AddrOfPinnedObject());
                api.GenerateMipmap?.Invoke(OpenGlApi.Texture2D);
            }
            finally
            {
                pixels.Free();
            }

            // The binding cache no longer reflects unit 0.
            _activeMaterialTextureUnit = 0;
            _boundMaterialTextureHandles[0] = _defaultParticleTexture;
            return _defaultParticleTexture;
        }

        /// <summary>Remembers this frame's batches so the glow mask pass can redraw their glowing particles.</summary>
        private void RecordParticleGlowBatches(IReadOnlyList<WorldParticleBatch> batches)
        {
            _particleGlowBatches = batches;
            _particleGlowFrame = Interlocked.Read(ref _renderedFrames);
        }

        /// <summary>
        /// The official particle glow: every particle group is redrawn with the emissive shader under
        /// a glow-accumulating blend, adding <c>texture alpha * glow</c> to the glow buffer while the
        /// colour stays untouched (llvopartgroup.cpp:613-644, lldrawpoolalpha.cpp:792-833). Here only
        /// the glowing particles are redrawn, with glow in the vertex alpha, through the scene
        /// program's glow-mask branch (<c>baseColor.a * uGlow</c> with <c>uGlow = 1</c>). Called inside
        /// <see cref="DrawGlowMask"/> with the colour mask already limited to alpha.
        /// </summary>
        private void DrawParticleGlow(OpenGlApi api)
        {
            _particleGlowParticleCount = 0;
            if (_particleGlowFrame != Interlocked.Read(ref _renderedFrames) || _particlesEnabled == false)
            {
                return;
            }

            var batches = _particleGlowBatches;
            const int floatsPerVertex = 12;
            const int vertexStride = floatsPerVertex * sizeof(float);
            const int instanceStride = 13 * sizeof(float);
            var totalVertexBytes = 0;
            var totalInstanceBytes = 0;
            foreach (var batch in batches)
            {
                totalVertexBytes += batch.GlowVertexCount * vertexStride;
                totalInstanceBytes += batch.GlowInstanceCount * instanceStride;
            }

            if (totalVertexBytes == 0 && totalInstanceBytes == 0)
            {
                return;
            }

            if (totalInstanceBytes > 0 && (_particleInstancingSupported == false || _particleQuadBuffer == 0))
            {
                totalInstanceBytes = 0;
            }

            EnsureParticleGlowResources(api, totalInstanceBytes > 0);
            if (totalVertexBytes > 0)
            {
                api.BindBuffer(OpenGlApi.ArrayBuffer, _particleGlowVertexBuffer);
                if (_particleGlowVertexCapacityBytes < totalVertexBytes)
                {
                    _particleGlowVertexCapacityBytes = Math.Max(totalVertexBytes, _particleGlowVertexCapacityBytes * 2);
                    api.BufferData(OpenGlApi.ArrayBuffer, new IntPtr(_particleGlowVertexCapacityBytes), IntPtr.Zero, OpenGlApi.DynamicDraw);
                }

                var byteOffset = 0;
                foreach (var batch in batches)
                {
                    if (batch.GlowVertexCount == 0 || batch.GlowVertices is null)
                    {
                        continue;
                    }

                    var byteCount = batch.GlowVertexCount * vertexStride;
                    var handle = GCHandle.Alloc(batch.GlowVertices, GCHandleType.Pinned);
                    try
                    {
                        api.BufferSubData(OpenGlApi.ArrayBuffer, new IntPtr(byteOffset), new IntPtr(byteCount), handle.AddrOfPinnedObject());
                    }
                    finally
                    {
                        handle.Free();
                    }

                    byteOffset += byteCount;
                }
            }

            if (totalInstanceBytes > 0)
            {
                api.BindBuffer(OpenGlApi.ArrayBuffer, _particleGlowInstanceBuffer);
                if (_particleGlowInstanceCapacityBytes < totalInstanceBytes)
                {
                    _particleGlowInstanceCapacityBytes = Math.Max(totalInstanceBytes, _particleGlowInstanceCapacityBytes * 2);
                    api.BufferData(OpenGlApi.ArrayBuffer, new IntPtr(_particleGlowInstanceCapacityBytes), IntPtr.Zero, OpenGlApi.DynamicDraw);
                }

                var byteOffset = 0;
                foreach (var batch in batches)
                {
                    if (batch.GlowInstanceCount == 0 || batch.GlowInstances is null)
                    {
                        continue;
                    }

                    var byteCount = batch.GlowInstanceCount * instanceStride;
                    var handle = GCHandle.Alloc(batch.GlowInstances, GCHandleType.Pinned);
                    try
                    {
                        api.BufferSubData(OpenGlApi.ArrayBuffer, new IntPtr(byteOffset), new IntPtr(byteCount), handle.AddrOfPinnedObject());
                    }
                    finally
                    {
                        handle.Free();
                    }

                    byteOffset += byteCount;
                }
            }

            // Scene-program state for render-space particle geometry, as DrawParticles sets it.
            if (_skinLocations.EnabledValue != 0f)
            {
                api.Uniform1f(_skinLocations.Enabled, 0);
                _skinLocations.EnabledValue = 0f;
            }

            api.UniformMatrix4fv(_modelLocation, 1, false, MatrixToOpenGlColumnMajor(Matrix4x4.Identity));
            _lastModelUniform = Matrix4x4.Identity;
            _modelUniformDirty = false;
            SetParticleMaterialUniformsCached(api);
            SetMaterialUniform1f(api, MaterialUniformSlot.Glow, _glowLocation, 1f);
            SetMaterialUniform4f(api, MaterialUniformSlot.MaterialFlags, _materialFlagsLocation, 1, 0, 0, 0);
            SetMaterialUniform1f(api, MaterialUniformSlot.AlphaCutoff, _alphaCutoffLocation, 0f);
            api.Uniform1f(_waterExclusionMaskPassLocation, 2f);
            _lastWaterExclusionMaskUniform = 2f;
            InvalidateMaterialTextureBindings();
            SetCullFace(api, false);
            SetBlendEnabled(api, true);
            SetSceneBlendFunc(api, OpenGlApi.One, OpenGlApi.One);
            SetDepthMask(api, false);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);

            var firstVertex = 0;
            var instanceByteOffset = 0;
            var instancing = false;
            if (_particleInstancingLocation >= 0)
            {
                api.Uniform1f(_particleInstancingLocation, 0f);
            }

            foreach (var batch in batches)
            {
                if (batch.GlowVertexCount > 0 && batch.GlowVertices is not null && totalVertexBytes > 0)
                {
                    if (instancing && _particleInstancingLocation >= 0)
                    {
                        api.Uniform1f(_particleInstancingLocation, 0f);
                    }

                    instancing = false;
                    api.BindVertexArray(_particleGlowVertexArray);
                    BindParticleTexture(api, batch.TextureId);
                    api.DrawArrays(OpenGlApi.Triangles, firstVertex, batch.GlowVertexCount);
                    firstVertex += batch.GlowVertexCount;
                    _particleGlowParticleCount += batch.GlowVertexCount / 6;
                }
                else if (batch.GlowInstanceCount > 0 && batch.GlowInstances is not null && totalInstanceBytes > 0)
                {
                    if (instancing == false && _particleInstancingLocation >= 0)
                    {
                        api.Uniform1f(_particleInstancingLocation, 1f);
                    }

                    instancing = true;
                    api.BindVertexArray(_particleGlowInstanceVertexArray);
                    api.BindBuffer(OpenGlApi.ArrayBuffer, _particleGlowInstanceBuffer);
                    PointParticleInstanceAttributes(api, instanceByteOffset, instanceStride);
                    BindParticleTexture(api, batch.TextureId);
                    api.DrawArraysInstanced!(OpenGlApi.Triangles, 0, 6, batch.GlowInstanceCount);
                    instanceByteOffset += batch.GlowInstanceCount * instanceStride;
                    _particleGlowParticleCount += batch.GlowInstanceCount;
                }
            }

            if (_particleInstancingLocation >= 0)
            {
                api.Uniform1f(_particleInstancingLocation, 0f);
            }

            _particleInstancingValue = 0f;
            SetMaterialUniform1f(api, MaterialUniformSlot.Glow, _glowLocation, 0f);
            SetCullFace(api, true);
            InvalidateMaterialTextureBindings();
            InvalidateBlendStateCache();
            api.BindVertexArray(_vertexArray);
        }

        /// <summary>Per-instance attribute pointers for the instanced particle layout at a byte offset.</summary>
        private static void PointParticleInstanceAttributes(OpenGlApi api, int byteOffset, int instanceStride)
        {
            // aNormal = Right, aColor = Color, aTextureCoordinate1/2 = Position, aTextureCoordinate3 /
            // aSkinWeight.x = Up (the layout InitializeParticleInstancingResources documents).
            api.VertexAttribPointer(1, 3, OpenGlApi.Float, false, instanceStride, new IntPtr(byteOffset + (3 * sizeof(float))));
            api.VertexAttribPointer(3, 4, OpenGlApi.Float, false, instanceStride, new IntPtr(byteOffset + (9 * sizeof(float))));
            api.VertexAttribPointer(4, 2, OpenGlApi.Float, false, instanceStride, new IntPtr(byteOffset));
            api.VertexAttribPointer(5, 1, OpenGlApi.Float, false, instanceStride, new IntPtr(byteOffset + (2 * sizeof(float))));
            api.VertexAttribPointer(6, 2, OpenGlApi.Float, false, instanceStride, new IntPtr(byteOffset + (6 * sizeof(float))));
            api.VertexAttribPointer(7, 1, OpenGlApi.Float, false, instanceStride, new IntPtr(byteOffset + (8 * sizeof(float))));
        }

        private void EnsureParticleGlowResources(OpenGlApi api, bool instanced)
        {
            if (_particleGlowVertexArray == 0)
            {
                const int stride = 12 * sizeof(float);
                api.GenVertexArrays(1, out _particleGlowVertexArray);
                api.BindVertexArray(_particleGlowVertexArray);
                api.GenBuffers(1, out _particleGlowVertexBuffer);
                api.BindBuffer(OpenGlApi.ArrayBuffer, _particleGlowVertexBuffer);
                api.EnableVertexAttribArray(0);
                api.VertexAttribPointer(0, 3, OpenGlApi.Float, false, stride, IntPtr.Zero);
                api.EnableVertexAttribArray(1);
                api.VertexAttribPointer(1, 3, OpenGlApi.Float, false, stride, new IntPtr(3 * sizeof(float)));
                api.EnableVertexAttribArray(2);
                api.VertexAttribPointer(2, 2, OpenGlApi.Float, false, stride, new IntPtr(6 * sizeof(float)));
                api.EnableVertexAttribArray(3);
                api.VertexAttribPointer(3, 4, OpenGlApi.Float, false, stride, new IntPtr(8 * sizeof(float)));
            }

            if (instanced && _particleGlowInstanceVertexArray == 0)
            {
                const int quadStride = 5 * sizeof(float);
                const int instanceStride = 13 * sizeof(float);
                api.GenVertexArrays(1, out _particleGlowInstanceVertexArray);
                api.BindVertexArray(_particleGlowInstanceVertexArray);
                api.BindBuffer(OpenGlApi.ArrayBuffer, _particleQuadBuffer);
                api.EnableVertexAttribArray(0);
                api.VertexAttribPointer(0, 3, OpenGlApi.Float, false, quadStride, IntPtr.Zero);
                api.EnableVertexAttribArray(2);
                api.VertexAttribPointer(2, 2, OpenGlApi.Float, false, quadStride, new IntPtr(3 * sizeof(float)));
                api.GenBuffers(1, out _particleGlowInstanceBuffer);
                api.BindBuffer(OpenGlApi.ArrayBuffer, _particleGlowInstanceBuffer);
                foreach (var attribute in (ReadOnlySpan<uint>)[1, 3, 4, 5, 6, 7])
                {
                    api.EnableVertexAttribArray(attribute);
                }

                PointParticleInstanceAttributes(api, 0, instanceStride);
                var divisor = api.VertexAttribDivisor!;
                divisor(1, 1);
                divisor(3, 1);
                divisor(4, 1);
                divisor(5, 1);
                divisor(6, 1);
                divisor(7, 1);
            }
        }

        /// <summary>Deletes the default sprite and glow streams on context teardown.</summary>
        private void DeleteParticleTextureResources(OpenGlApi api)
        {
            if (_defaultParticleTexture != 0)
            {
                api.DeleteTextures(1, ref _defaultParticleTexture);
            }

            if (_particleGlowVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _particleGlowVertexBuffer);
            }

            if (_particleGlowInstanceBuffer != 0)
            {
                api.DeleteBuffers(1, ref _particleGlowInstanceBuffer);
            }

            if (_particleGlowVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _particleGlowVertexArray);
            }

            if (_particleGlowInstanceVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _particleGlowInstanceVertexArray);
            }

            ResetParticleTextureHandles();
        }

        /// <summary>Forgets the handles after the context is lost, without GL calls.</summary>
        private void ResetParticleTextureHandles()
        {
            _defaultParticleTexture = 0;
            _particleGlowVertexArray = 0;
            _particleGlowVertexBuffer = 0;
            _particleGlowInstanceVertexArray = 0;
            _particleGlowInstanceBuffer = 0;
            _particleGlowVertexCapacityBytes = 0;
            _particleGlowInstanceCapacityBytes = 0;
            _particleGlowBatches = Array.Empty<WorldParticleBatch>();
            _particleGlowFrame = -1;
        }
    }
}
