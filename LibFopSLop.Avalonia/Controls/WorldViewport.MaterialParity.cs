using System.Runtime.InteropServices;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Material texture state that follows the official viewer: the grey stand-in for a texture that
    /// has not arrived (LLViewerFetchedTexture::sDefaultImagep) and the texture-animation matrix of
    /// PBR faces (texture_matrix0, applied before the glTF transforms).
    /// </summary>
    public sealed partial class WorldViewport
    {
        /// <summary>
        /// The official default image while a texture is fetching: 0x77 grey, opaque
        /// (llviewertexture.cpp:373), bound by LLTexUnit::bind when the texture has no GL name yet.
        /// </summary>
        internal const byte PendingTextureGrey = 0x77;

        private uint _pendingTexture;
        private uint _terrainAlphaRampTexture;
        private int _textureAnimationLocation = -1;
        private int _textureAnimationRotationLocation = -1;

        private void CreatePendingTexture(OpenGlApi api)
        {
            byte[] pixels = [PendingTextureGrey, PendingTextureGrey, PendingTextureGrey, 255];
            var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                api.GenTextures(1, out _pendingTexture);
                api.BindTexture(OpenGlApi.Texture2D, _pendingTexture);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
                api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, 1, 1, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, handle.AddrOfPinnedObject());
            }
            finally
            {
                handle.Free();
            }
        }

        private void DeletePendingTexture(OpenGlApi api)
        {
            ForgetColorPage(api);
            if (_pendingTexture != 0)
            {
                api.DeleteTextures(1, ref _pendingTexture);
            }

            _pendingTexture = 0;
            if (_terrainAlphaRampTexture != 0)
            {
                api.DeleteTextures(1, ref _terrainAlphaRampTexture);
            }

            _terrainAlphaRampTexture = 0;
        }

        /// <summary>
        /// The official legacy terrain blends neighbouring detail textures through IMG_ALPHA_GRAD_2D
        /// (terrainF.glsl alpha_ramp): column = composition fraction, row = a low-frequency noise value
        /// (LLSurfacePatch::eval tex1.y). Every row is a different non-linear falloff from 254 to 4, so
        /// the transitions are narrower than a linear mix and vary across the region. The codestream is
        /// the viewer's own skins/default/textures/alpha_gradient_2d.j2c (embedded as
        /// Shaders/alpha_gradient_2d.bin); it is decoded once and uploaded as an unmipmapped, clamped
        /// RGBA texture whose channels all hold the ramp value.
        /// </summary>
        private void CreateTerrainAlphaRampTexture(OpenGlApi api)
        {
            byte[] pixels;
            int width;
            int height;
            try
            {
                (pixels, width, height) = DecodeTerrainAlphaRamp(ReadEmbeddedBinary("alpha_gradient_2d.bin"));
            }
            catch (Exception exception) when (exception is InvalidOperationException or FormatException or InvalidDataException or ArgumentException)
            {
                DiagnosticsHub.Record("renderer", "Terrain alpha ramp unavailable; linear terrain blend.", new { error = exception.Message });
                return;
            }

            var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                api.GenTextures(1, out _terrainAlphaRampTexture);
                api.BindTexture(OpenGlApi.Texture2D, _terrainAlphaRampTexture);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
                api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, width, height, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, handle.AddrOfPinnedObject());
            }
            finally
            {
                handle.Free();
            }
        }

        /// <summary>Decodes the one-channel alpha ramp into RGBA rows (each channel = the ramp value).</summary>
        internal static (byte[] Pixels, int Width, int Height) DecodeTerrainAlphaRamp(byte[] codestream)
        {
            var components = LibFopSLop.Jpeg2000.Jpeg2000Decoder.DecodeComponents(codestream, 0, 0, out var widths, out var heights, out _, out _);
            if (components.Length == 0)
            {
                throw new FormatException("The terrain alpha ramp has no components.");
            }

            var ramp = components[^1];
            var width = widths[^1];
            var height = heights[^1];
            var pixels = new byte[width * height * 4];
            for (var index = 0; index < width * height; index++)
            {
                var value = (byte)Math.Clamp(ramp[index], 0, 255);
                pixels[(index * 4) + 0] = value;
                pixels[(index * 4) + 1] = value;
                pixels[(index * 4) + 2] = value;
                pixels[(index * 4) + 3] = value;
            }

            return (pixels, width, height);
        }

        /// <summary>Binds the terrain alpha ramp on the occlusion unit (terrain has no occlusion map).</summary>
        private bool BindTerrainAlphaRamp(OpenGlApi api)
        {
            if (_terrainAlphaRampTexture == 0)
            {
                return false;
            }

            if (_boundMaterialTextureHandles[4] != _terrainAlphaRampTexture)
            {
                if (_activeMaterialTextureUnit != 4)
                {
                    api.ActiveTexture(OpenGlApi.Texture0 + 4);
                    _activeMaterialTextureUnit = 4;
                }

                api.BindTexture(OpenGlApi.Texture2D, _terrainAlphaRampTexture);
                _boundMaterialTextureHandles[4] = _terrainAlphaRampTexture;
                _drawTextureBindCalls++;
            }

            return true;
        }

        private void ReadMaterialParityUniformLocations(OpenGlApi api)
        {
            _textureAnimationLocation = api.GetUniformLocation(_program, "uTextureAnimation");
            _textureAnimationRotationLocation = api.GetUniformLocation(_program, "uTextureAnimationRotation");
        }

        /// <summary>
        /// Sets the PBR texture-animation uniforms: the animated legacy transform of the face's
        /// TextureEntry values (LLVOVolume::animateTextures) in the shader's rotate-then-scale form,
        /// or disabled. Legacy faces carry their animation in the base transform instead.
        /// </summary>
        private void SetTextureAnimationUniforms(OpenGlApi api, WorldSurfaceMaterial material)
        {
            if (material.TryGetPbrTextureAnimationTransform(_sceneryTimeSeconds, out var animation))
            {
                SetMaterialUniform4f(api, MaterialUniformSlot.TextureAnimation, _textureAnimationLocation, animation.Scale.X, animation.Scale.Y, animation.Offset.X, animation.Offset.Y);
                SetMaterialUniform3f(api, MaterialUniformSlot.TextureAnimationRotation, _textureAnimationRotationLocation, MathF.Cos(animation.Rotation), MathF.Sin(animation.Rotation), 1);
            }
            else
            {
                SetMaterialUniform3f(api, MaterialUniformSlot.TextureAnimationRotation, _textureAnimationRotationLocation, 1, 0, 0);
            }
        }

        /// <summary>
        /// The legacy emboss bump code the shader derives from the diffuse texture: only
        /// brightness (1) and darkness (2). Codes 3-17 are standard bump normal maps
        /// (<see cref="WorldStandardBumpMaps"/>) bound as the face's normal texture.
        /// </summary>
        internal static int SelectLegacyEmbossBump(WorldSurfaceMaterial material)
        {
            return material.Bump is 1 or 2
                && material.NormalTextureId == Guid.Empty
                && material.PbrMaterialId == Guid.Empty
                && material.PbrMetallicRoughnessTextureId == Guid.Empty
                    ? material.Bump
                    : 0;
        }
    }
}
