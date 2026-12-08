using System.Collections;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Packs the four PBR terrain swatches into one 2x2 atlas per GLTF channel. The viewer binds sixteen separate
    /// detail samplers (LLDrawPoolTerrain::renderFullShaderPBR); the shared world shader already uses the sampler
    /// limit of the D3D11-backed ANGLE profile, so the swatches are combined here and unwrapped in the shader.
    /// Each cell carries its own mip chain so filtering never mixes neighbouring swatches.
    /// </summary>
    internal static class WorldTerrainPbrAtlas
    {
        /// <summary>RenderTerrainPBRScale: metres covered by one repeat of an untransformed swatch.</summary>
        public const float DetailScaleMeters = 8f;

        private const int MaximumCellSize = 512;
        private const int MinimumCellSize = 4;
        private const int MaximumCachedAtlases = 8;

        private static readonly Lock CacheGate = new();
        private static readonly Dictionary<string, WorldTextureAsset> Cache = new(StringComparer.Ordinal);

        private enum Channel
        {
            BaseColor,
            Normal,
            MetallicRoughness,
            Emissive,
        }

        /// <summary>
        /// Builds the terrain PBR batch state, or returns null when none of the swatches resolved to a material.
        /// </summary>
        public static WorldTerrainPbrLayers? Build(
            IReadOnlyList<WorldSurfaceMaterial?> materials,
            IReadOnlyDictionary<Guid, WorldTextureAsset> textures,
            out IReadOnlyList<WorldTextureAsset> atlases)
        {
            atlases = Array.Empty<WorldTextureAsset>();
            if (materials.Count == 0 || materials.All(material => material is null))
            {
                return null;
            }

            var swatches = Enumerable.Range(0, 4)
                .Select(index => index < materials.Count ? materials[index] : null)
                .ToArray();
            var cellSize = MinimumCellSize;
            foreach (var material in swatches)
            {
                foreach (var channel in Enum.GetValues<Channel>())
                {
                    if (TryGetTexture(material, channel, textures, out var texture))
                    {
                        cellSize = Math.Max(cellSize, Math.Max(texture.Width, texture.Height));
                    }
                }
            }

            cellSize = Math.Min(MaximumCellSize, (int)BitOperations.RoundUpToPowerOf2((uint)cellSize));
            var baseColor = GetAtlas(Channel.BaseColor, swatches, textures, cellSize);
            var normal = GetAtlas(Channel.Normal, swatches, textures, cellSize);
            var metallicRoughness = GetAtlas(Channel.MetallicRoughness, swatches, textures, cellSize);
            var emissive = GetAtlas(Channel.Emissive, swatches, textures, cellSize);
            atlases = [baseColor, normal, metallicRoughness, emissive];
            return new WorldTerrainPbrLayers(
                baseColor.Id,
                normal.Id,
                metallicRoughness.Id,
                emissive.Id,
                cellSize,
                swatches.Select(CreateLayer).ToArray());
        }

        private static WorldTerrainPbrLayer CreateLayer(WorldSurfaceMaterial? material)
        {
            if (material is null)
            {
                // LLGLTFMaterial defaults: white, fully metallic and rough, no emission, opaque.
                return new WorldTerrainPbrLayer(
                    Vector4.One,
                    1f,
                    1f,
                    Vector3.Zero,
                    0f,
                    new WorldTextureTransform(new Vector2(1f / DetailScaleMeters), Vector2.Zero, 0f));
            }

            var color = material.ColorFactorsAreLinear
                ? material.Color
                : new Vector4(SrgbToLinear(material.Color.X), SrgbToLinear(material.Color.Y), SrgbToLinear(material.Color.Z), material.Color.W);
            var emissive = material.ColorFactorsAreLinear
                ? material.EmissiveColor
                : new Vector3(SrgbToLinear(material.EmissiveColor.X), SrgbToLinear(material.EmissiveColor.Y), SrgbToLinear(material.EmissiveColor.Z));

            // Alpha cutoff only applies to MASK; dividing by the factor alpha lets the shader compare texture alpha.
            var minimumAlpha = material.AlphaMode == WorldAlphaMode.Mask
                ? material.AlphaCutoff / MathF.Max(color.W, 0.0001f)
                : 0f;
            return new WorldTerrainPbrLayer(
                color,
                Math.Clamp(material.Metallic, 0f, 1f),
                Math.Clamp(material.Roughness, 0f, 1f),
                emissive,
                minimumAlpha,
                new WorldTextureTransform(material.TextureScale / DetailScaleMeters, material.TextureOffset, material.TextureRotation));
        }

        private static WorldTextureAsset GetAtlas(
            Channel channel,
            IReadOnlyList<WorldSurfaceMaterial?> swatches,
            IReadOnlyDictionary<Guid, WorldTextureAsset> textures,
            int cellSize)
        {
            var sources = new WorldTextureAsset?[swatches.Count];
            var key = new StringBuilder();
            key.Append(channel).Append('|').Append(cellSize);
            for (var index = 0; index < swatches.Count; index++)
            {
                sources[index] = TryGetTexture(swatches[index], channel, textures, out var texture) ? texture : null;
                key.Append('|');
                if (sources[index] is { } source)
                {
                    key.Append(source.Id).Append(':').Append(source.Width).Append('x').Append(source.Height);
                }
            }

            var cacheKey = key.ToString();
            lock (CacheGate)
            {
                if (Cache.TryGetValue(cacheKey, out var cached))
                {
                    return cached;
                }
            }

            var atlas = CreateAtlas(channel, sources, cellSize, CreateId(cacheKey));
            lock (CacheGate)
            {
                if (Cache.Count >= MaximumCachedAtlases)
                {
                    Cache.Clear();
                }

                Cache[cacheKey] = atlas;
            }

            return atlas;
        }

        private static bool TryGetTexture(
            WorldSurfaceMaterial? material,
            Channel channel,
            IReadOnlyDictionary<Guid, WorldTextureAsset> textures,
            out WorldTextureAsset texture)
        {
            var id = material is null
                ? Guid.Empty
                : channel switch
                {
                    Channel.BaseColor => material.TextureId,
                    Channel.Normal => material.NormalTextureId,
                    Channel.MetallicRoughness => material.PbrMetallicRoughnessTextureId,
                    _ => material.PbrEmissiveTextureId,
                };
            if (id != Guid.Empty
                && textures.TryGetValue(id, out var found)
                && found.Width > 0
                && found.Height > 0
                && found.Rgba.Length >= found.Width * found.Height * 4)
            {
                texture = found;
                return true;
            }

            texture = null!;
            return false;
        }

        private static WorldTextureAsset CreateAtlas(Channel channel, IReadOnlyList<WorldTextureAsset?> sources, int cellSize, Guid id)
        {
            // Missing swatch textures bind the viewer's fallbacks: white, or a flat normal for the normal channel.
            var fallback = channel == Channel.Normal
                ? new byte[] { 128, 128, 255, 255 }
                : new byte[] { 255, 255, 255, 255 };
            var cells = new List<byte[]>[4];
            for (var index = 0; index < cells.Length; index++)
            {
                var cell = sources[index] is { } source
                    ? Resample(source, cellSize)
                    : Fill(cellSize, fallback);
                cells[index] = BuildMipChain(cell, cellSize);
            }

            var levels = new List<byte[]>();
            for (var level = 0; cellSize >> level >= 1; level++)
            {
                levels.Add(Assemble(cells, level, cellSize >> level));
            }

            levels.Add(AverageLastLevel(levels[^1]));
            var hasAlpha = false;
            if (channel == Channel.BaseColor)
            {
                var pixels = levels[0];
                for (var offset = 3; offset < pixels.Length; offset += 4)
                {
                    if (pixels[offset] < 255)
                    {
                        hasAlpha = true;
                        break;
                    }
                }
            }

            return new WorldTextureAsset(id, cellSize * 2, cellSize * 2, levels[0], hasAlpha)
            {
                MipLevels = levels.Skip(1).ToArray(),
            };
        }

        private static byte[] Fill(int size, byte[] pixel)
        {
            var pixels = new byte[size * size * 4];
            for (var offset = 0; offset < pixels.Length; offset += 4)
            {
                pixel.CopyTo(pixels, offset);
            }

            return pixels;
        }

        /// <summary>Bilinear resample with wrapping, since terrain swatches repeat across the region.</summary>
        private static byte[] Resample(WorldTextureAsset source, int size)
        {
            if (source.Width == size && source.Height == size)
            {
                return source.Rgba.AsSpan(0, size * size * 4).ToArray();
            }

            var pixels = new byte[size * size * 4];
            var scaleX = source.Width / (float)size;
            var scaleY = source.Height / (float)size;
            for (var y = 0; y < size; y++)
            {
                var sourceY = (y + 0.5f) * scaleY - 0.5f;
                var y0 = (int)MathF.Floor(sourceY);
                var fractionY = sourceY - y0;
                var row0 = Wrap(y0, source.Height) * source.Width;
                var row1 = Wrap(y0 + 1, source.Height) * source.Width;
                for (var x = 0; x < size; x++)
                {
                    var sourceX = (x + 0.5f) * scaleX - 0.5f;
                    var x0 = (int)MathF.Floor(sourceX);
                    var fractionX = sourceX - x0;
                    var column0 = Wrap(x0, source.Width);
                    var column1 = Wrap(x0 + 1, source.Width);
                    var target = (y * size + x) * 4;
                    for (var component = 0; component < 4; component++)
                    {
                        var top = Lerp(source.Rgba[(row0 + column0) * 4 + component], source.Rgba[(row0 + column1) * 4 + component], fractionX);
                        var bottom = Lerp(source.Rgba[(row1 + column0) * 4 + component], source.Rgba[(row1 + column1) * 4 + component], fractionX);
                        pixels[target + component] = (byte)Math.Clamp(MathF.Round(Lerp(top, bottom, fractionY)), 0f, 255f);
                    }
                }
            }

            return pixels;
        }

        private static List<byte[]> BuildMipChain(byte[] cell, int cellSize)
        {
            var chain = new List<byte[]> { cell };
            for (var size = cellSize / 2; size >= 1; size /= 2)
            {
                var previous = chain[^1];
                var previousSize = size * 2;
                var next = new byte[size * size * 4];
                for (var y = 0; y < size; y++)
                {
                    for (var x = 0; x < size; x++)
                    {
                        var topLeft = ((y * 2) * previousSize + x * 2) * 4;
                        var bottomLeft = topLeft + previousSize * 4;
                        var target = (y * size + x) * 4;
                        for (var component = 0; component < 4; component++)
                        {
                            var sum = previous[topLeft + component]
                                + previous[topLeft + 4 + component]
                                + previous[bottomLeft + component]
                                + previous[bottomLeft + 4 + component];
                            next[target + component] = (byte)((sum + 2) / 4);
                        }
                    }
                }

                chain.Add(next);
            }

            return chain;
        }

        private static byte[] Assemble(IReadOnlyList<List<byte[]>> cells, int level, int size)
        {
            var atlasSize = size * 2;
            var pixels = new byte[atlasSize * atlasSize * 4];
            for (var index = 0; index < cells.Count; index++)
            {
                var cell = cells[index][level];
                var originX = index % 2 * size;
                var originY = index / 2 * size;
                for (var y = 0; y < size; y++)
                {
                    Buffer.BlockCopy(cell, y * size * 4, pixels, ((originY + y) * atlasSize + originX) * 4, size * 4);
                }
            }

            return pixels;
        }

        private static byte[] AverageLastLevel(byte[] twoByTwo)
        {
            var pixel = new byte[4];
            for (var component = 0; component < 4; component++)
            {
                var sum = twoByTwo[component] + twoByTwo[4 + component] + twoByTwo[8 + component] + twoByTwo[12 + component];
                pixel[component] = (byte)((sum + 2) / 4);
            }

            return pixel;
        }

        private static Guid CreateId(string key)
        {
            var hash = MD5.HashData(Encoding.UTF8.GetBytes("terrain-pbr-atlas|" + key));
            return new Guid(hash);
        }

        private static int Wrap(int value, int size)
        {
            var wrapped = value % size;
            return wrapped < 0 ? wrapped + size : wrapped;
        }

        private static float Lerp(float from, float to, float amount)
        {
            return from + (to - from) * amount;
        }

        private static float SrgbToLinear(float value)
        {
            return value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
        }
    }

    /// <summary>Exposes generated textures ahead of the scene's texture set without copying the scene dictionary.</summary>
    internal sealed class WorldTextureOverlay(
        IReadOnlyDictionary<Guid, WorldTextureAsset> baseTextures,
        IReadOnlyList<WorldTextureAsset> extraTextures) : IReadOnlyDictionary<Guid, WorldTextureAsset>
    {
        public WorldTextureAsset this[Guid key] => TryGetValue(key, out var value) ? value : throw new KeyNotFoundException();

        public IEnumerable<Guid> Keys => this.Select(pair => pair.Key);

        public IEnumerable<WorldTextureAsset> Values => this.Select(pair => pair.Value);

        public int Count => baseTextures.Count + extraTextures.Count(texture => baseTextures.ContainsKey(texture.Id) == false);

        public bool ContainsKey(Guid key)
        {
            return TryGetValue(key, out _);
        }

        public bool TryGetValue(Guid key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out WorldTextureAsset value)
        {
            foreach (var texture in extraTextures)
            {
                if (texture.Id == key)
                {
                    value = texture;
                    return true;
                }
            }

            return baseTextures.TryGetValue(key, out value);
        }

        public IEnumerator<KeyValuePair<Guid, WorldTextureAsset>> GetEnumerator()
        {
            foreach (var texture in extraTextures)
            {
                yield return new KeyValuePair<Guid, WorldTextureAsset>(texture.Id, texture);
            }

            foreach (var pair in baseTextures)
            {
                if (extraTextures.Any(texture => texture.Id == pair.Key) == false)
                {
                    yield return pair;
                }
            }
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }
    }
}
