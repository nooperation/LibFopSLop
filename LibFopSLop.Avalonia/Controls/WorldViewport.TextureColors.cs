using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Lite mode: a surface whose texture is on the way has the texture's average colour instead of grey, from a texture array of
    /// single pixels (<see cref="TextureColorPalette"/>). docs/viewer.md, "Lite mode", "Average colours".
    /// </summary>
    public sealed partial class WorldViewport
    {
        private const int Rgba8 = 0x8058;
        private WorldGpuTexture?[] _colorTextures = [];
        private WorldTextureArrayPage? _colorPage;
        private TextureColorPalette? _colorPalette;
        private bool _colorsActive;
        private bool _colorsFailed;
        private long _colorDraws;

        /// <summary>Diagnostics A/B (<c>liteMode colors=</c>, <c>LIBFOPSLOP_TEXTURE_COLORS=0</c>): false shows grey, as outside lite mode.</summary>
        public bool TextureColorsEnabled { get; set; } = Environment.GetEnvironmentVariable("LIBFOPSLOP_TEXTURE_COLORS") != "0";

        private object DescribeTextureColors() => new
        {
            enabled = TextureColorsEnabled,
            active = _colorsActive,
            known = TextureColors.Shared.Count,
            layers = _colorPalette?.Count ?? 0,
            draws = _colorDraws,
        };

        /// <summary>Once a frame, before anything asks <see cref="TryGetBaseTexture"/>.</summary>
        private void PrepareTextureColors(OpenGlApi api)
        {
            _colorsActive = _liteMode && TextureColorsEnabled && _colorsFailed == false && TextureArraysAvailable(api);
            if (_colorsActive && _colorPage is null)
            {
                _colorsActive = CreateColorPage(api);
                _colorsFailed = _colorsActive == false;
            }
        }

        private bool CreateColorPage(OpenGlApi api)
        {
            if (api.TexSubImage3D is null)
            {
                return false;
            }

            var palette = new TextureColorPalette(_textureArrays.MaximumLayers);
            var shape = new WorldTextureArrayClass(Rgba8, 1, 1, 1);
            var pixels = GCHandle.Alloc(palette.Pixels(), GCHandleType.Pinned);
            uint handle;
            try
            {
                api.GenTextures(1, out handle);
                BindBaseArrayForUpload(api, handle);
                api.TexParameteri(OpenGlApi.Texture2DArray, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
                api.TexParameteri(OpenGlApi.Texture2DArray, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
                api.TexStorage3D!(OpenGlApi.Texture2DArray, 1, shape.InternalFormat, 1, 1, palette.Count);
                api.TexSubImage3D(OpenGlApi.Texture2DArray, 0, 0, 0, 0, 1, 1, palette.Count, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, pixels.AddrOfPinnedObject());
            }
            finally
            {
                pixels.Free();
            }

            if (handle == 0 || (api.GetError?.Invoke() ?? 0) != 0)
            {
                api.DeleteTextures(1, ref handle);
                return false;
            }

            _colorPalette = palette;
            _colorPage = new WorldTextureArrayPage(shape, palette.Count, 4) { Handle = handle };
            _colorTextures = new WorldGpuTexture?[palette.Count];
            return true;
        }

        /// <summary>The graphics context is gone or going.</summary>
        private void ForgetColorPage(OpenGlApi? api)
        {
            if (api is not null && _colorPage is { Handle: not 0 } page)
            {
                var handle = page.Handle;
                api.DeleteTextures(1, ref handle);
            }

            _colorPage = null;
            _colorPalette = null;
            _colorTextures = [];
            _colorsActive = false;
            _colorsFailed = false;
        }

        /// <summary>A surface's base texture on the GPU, or its colour while it is on the way.</summary>
        private bool TryGetBaseTexture(Guid textureId, [NotNullWhen(true)] out WorldGpuTexture? texture)
        {
            return _gpuTextures.TryGetValue(textureId, out texture) || TryGetColorTexture(textureId, out texture);
        }

        private bool TryGetColorTexture(Guid textureId, [NotNullWhen(true)] out WorldGpuTexture? texture)
        {
            if (_colorsActive == false || TextureColors.Shared.TryGet(textureId, out var color) == false)
            {
                texture = null;
                return false;
            }

            var layer = _colorPalette!.LayerOf(color);
            texture = _colorTextures[layer] ??= new WorldGpuTexture(0, 0, 0) { ArrayPage = _colorPage, ArrayLayer = layer };
            return true;
        }
    }
}
