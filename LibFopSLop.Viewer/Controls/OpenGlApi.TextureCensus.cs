namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Diagnostics: what every live texture was allocated with. GLES 3.0 cannot be asked for the size of a texture, so it is
    /// written down when storage is given to it, which is rare beside binding and drawing.
    /// </summary>
    internal sealed partial class OpenGlApi
    {
        private const uint TextureBinding2D = 0x8069;
        private const uint TextureBinding2DArray = 0x8C1D;
        private const uint TextureBindingCubeMap = 0x8514;
        private readonly Dictionary<uint, TextureStorage> _textureStorage = [];

        /// <param name="Levels">Bytes by level (and face, for a cube).</param>
        internal sealed record TextureStorage(int Width, int Height, int Layers, int Format, Dictionary<(uint Target, int Level), long> Levels)
        {
            public long Bytes => Levels.Values.Sum();
        }

        /// <summary>By texture name. Render thread only.</summary>
        public IReadOnlyDictionary<uint, TextureStorage> TextureStorages => _textureStorage;

        internal static long TextureLevelBytes(int width, int height, int format, uint type)
        {
            var bits = format switch
            {
                0x83F0 or 0x83F1 or 0x9274 or 0x9276 => 4,
                0x83F2 or 0x83F3 or 0x9278 or 0x8E8C => 8,
                Rgba32F => 128,
                Rgba16F => 64,
                (int)DepthComponent16 => 16,
                _ => type == HalfFloat ? 64 : 32,
            };

            // Compressed formats come in blocks of 4 x 4
            return bits < 16
                ? (width + 3L) / 4 * ((height + 3L) / 4) * bits * 2
                : (long)width * height * bits / 8;
        }

        private GlTexImage2D CountTexImage2D(GlTexImage2D raw)
        {
            return (target, level, internalFormat, width, height, border, format, type, data) =>
            {
                raw(target, level, internalFormat, width, height, border, format, type, data);
                CountLevel(target, level, internalFormat, width, height, TextureLevelBytes(width, height, internalFormat, type));
            };
        }

        private GlCompressedTexImage2D? CountCompressedTexImage2D(GlCompressedTexImage2D? raw)
        {
            return raw is null ? null : (target, level, internalFormat, width, height, border, imageSize, data) =>
            {
                raw(target, level, internalFormat, width, height, border, imageSize, data);
                CountLevel(target, level, internalFormat, width, height, imageSize);
            };
        }

        private GlTexStorage2D? CountTexStorage2D(GlTexStorage2D? raw)
        {
            return raw is null ? null : (target, levels, internalFormat, width, height) =>
            {
                raw(target, levels, internalFormat, width, height);
                CountStorage(target, levels, internalFormat, width, height, 1);
            };
        }

        private GlTexStorage3D? CountTexStorage3D(GlTexStorage3D? raw)
        {
            return raw is null ? null : (target, levels, internalFormat, width, height, depth) =>
            {
                raw(target, levels, internalFormat, width, height, depth);
                CountStorage(target, levels, internalFormat, width, height, depth);
            };
        }

        private GlDeleteTextures CountDeleteTextures(GlDeleteTextures raw)
        {
            return (int count, ref uint textures) =>
            {
                // Every caller deletes one at a time
                _textureStorage.Remove(textures);
                raw(count, ref textures);
            };
        }

        private uint BoundTexture(uint target)
        {
            if (GetIntegerv is null)
            {
                return 0;
            }

            GetIntegerv(target switch { Texture2D => TextureBinding2D, Texture2DArray => TextureBinding2DArray, _ => TextureBindingCubeMap }, out var bound);
            return (uint)bound;
        }

        private void CountLevel(uint target, int level, int format, int width, int height, long bytes)
        {
            var texture = BoundTexture(target);
            if (texture == 0)
            {
                return;
            }

            if (_textureStorage.TryGetValue(texture, out var known) == false || (level == 0 && (known.Width != width || known.Height != height || known.Format != format)))
            {
                known = new TextureStorage(width, height, 1, format, []);
                _textureStorage[texture] = known;
            }

            known.Levels[(target, level)] = bytes;
        }

        private void CountStorage(uint target, int levels, int format, int width, int height, int layers)
        {
            var texture = BoundTexture(target);
            if (texture == 0)
            {
                return;
            }

            var storage = new TextureStorage(width, height, layers, format, []);
            for (var level = 0; level < levels; level++)
            {
                storage.Levels[(target, level)] = layers * TextureLevelBytes(Math.Max(1, width >> level), Math.Max(1, height >> level), format, 0);
            }

            _textureStorage[texture] = storage;
        }
    }
}
