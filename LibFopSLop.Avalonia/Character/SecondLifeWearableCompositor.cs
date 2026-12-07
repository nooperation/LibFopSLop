using System.Collections.Concurrent;
using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>One worn wearable instance: its texture slots and the visual params it contributes.</summary>
    public sealed record SecondLifeWearableInstance(
        int Type,
        IReadOnlyDictionary<int, WorldTextureAsset> Textures,
        IReadOnlyDictionary<int, float> Weights);

    /// <summary>One client-composited body-region texture. RGBA rows are top-down.</summary>
    public sealed record SecondLifeComposedTexture(string BodyRegion, int Width, int Height, byte[] Rgba);

    /// <summary>
    /// CPU port of the colour/alpha layer compositor used by LLAvatarAppearance. Each worn wearable is
    /// rendered once per matching texture layer, in outfit order, exactly as LLTexLayerTemplate does.
    /// </summary>
    public static class SecondLifeWearableCompositor
    {
        private const int DefaultMaximumDimension = 512;

        private static readonly ConcurrentDictionary<(string FileName, bool IsMask), Lazy<SecondLifeTgaImage?>> s_staticImages = new();

        private static readonly string[] s_avatarRegions =
        [
            "head",
            "upper_body",
            "lower_body",
            "eyes",
            "hair",
            "skirt",
        ];

        public static IReadOnlyList<SecondLifeComposedTexture> Compose(
            SecondLifeAvatarDefinition definition,
            IReadOnlyList<SecondLifeWearableInstance> wearables,
            IReadOnlyDictionary<int, float> weights,
            SecondLifeVisualParamSex sex,
            int maximumDimension = DefaultMaximumDimension)
        {
            ArgumentNullException.ThrowIfNull(definition);
            ArgumentNullException.ThrowIfNull(wearables);
            ArgumentNullException.ThrowIfNull(weights);
            if (maximumDimension < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(maximumDimension));
            }

            // The skirt mesh only exists while a skirt is worn; its layer set paints a fabric tint even
            // without a skirt texture, so publishing it unconditionally makes a phantom white skirt.
            var hasSkirt = wearables.Any(wearable => wearable.Type == SecondLifeWearable.SkirtType);
            var result = new List<SecondLifeComposedTexture>(s_avatarRegions.Length);
            foreach (var region in s_avatarRegions)
            {
                if (string.Equals(region, "skirt", StringComparison.Ordinal) == true && hasSkirt == false)
                {
                    continue;
                }

                if (definition.LayerSets.TryGetValue(region, out var layerSet) == false)
                {
                    continue;
                }

                var scale = Math.Min(
                    1f,
                    maximumDimension / (float)Math.Max(layerSet.Width, layerSet.Height));
                var width = Math.Max(1, (int)Math.Round(layerSet.Width * scale));
                var height = Math.Max(1, (int)Math.Round(layerSet.Height * scale));
                result.Add(new SecondLifeComposedTexture(
                    region,
                    width,
                    height,
                    ComposeLayerSet(definition, layerSet, wearables, weights, sex, width, height)));
            }

            return result;
        }

        private static byte[] ComposeLayerSet(
            SecondLifeAvatarDefinition definition,
            SecondLifeLayerSetDefinition layerSet,
            IReadOnlyList<SecondLifeWearableInstance> wearables,
            IReadOnlyDictionary<int, float> weights,
            SecondLifeVisualParamSex sex,
            int width,
            int height)
        {
            var pixels = new float[checked(width * height * 4)];
            for (var index = 0; index < pixels.Length; index += 4)
            {
                pixels[index + 3] = 1;
            }

            var globalColors = ResolveGlobalColors(definition, weights, sex);
            // Alpha-only layers (for example a skirt's length/slit masks) belong to a clothing
            // wearable; their parameter IDs live on that wearable, not on the avatar appearance.
            var allWearableWeights = MergeAllWearableWeights(weights, wearables);
            foreach (var layer in layerSet.Layers)
            {
                if (layer.IsVisibilityMask == true || layer.IsBump == true)
                {
                    continue;
                }

                if (IsAlphaOnlyLayer(layer) == true)
                {
                    ApplyAlphaOnlyLayer(layer, allWearableWeights, sex, pixels, width, height);
                    continue;
                }

                if (layer.LocalTextureIndex >= 0)
                {
                    var matched = false;
                    foreach (var wearable in wearables)
                    {
                        if (wearable.Textures.TryGetValue(layer.LocalTextureIndex, out var texture) == false
                            || SecondLifeAvatarTextureIds.IsRenderable(texture.Id) == false)
                        {
                            continue;
                        }

                        matched = true;
                        var layerWeights = MergeWeights(weights, wearable.Weights);
                        RenderColorLayer(
                            layer,
                            texture,
                            staticImage: null,
                            layerWeights,
                            globalColors,
                            sex,
                            pixels,
                            width,
                            height);
                    }

                    if (matched == false && string.IsNullOrEmpty(layer.StaticImageFileName) == false)
                    {
                        RenderColorLayer(
                            layer,
                            texture: null,
                            TryLoadStaticImage(layer.StaticImageFileName, layer.StaticImageIsMask),
                            weights,
                            globalColors,
                            sex,
                            pixels,
                            width,
                            height);
                    }

                    continue;
                }

                RenderColorLayer(
                    layer,
                    texture: null,
                    string.IsNullOrEmpty(layer.StaticImageFileName) == false
                        ? TryLoadStaticImage(layer.StaticImageFileName, layer.StaticImageIsMask)
                        : null,
                    weights,
                    globalColors,
                    sex,
                    pixels,
                    width,
                    height);
            }

            // Visibility masks and an explicit alpha image replace/multiply the composite alpha after the
            // colour layers have been composited (lltexlayer.cpp:499-554).
            if (string.IsNullOrEmpty(layerSet.StaticAlphaFileName) == false
                && TryLoadStaticImage(layerSet.StaticAlphaFileName, isMask: true) is { } staticAlpha)
            {
                for (var y = 0; y < height; y++)
                {
                    var v = height == 1 ? 0f : y / (float)(height - 1);
                    for (var x = 0; x < width; x++)
                    {
                        var u = width == 1 ? 0f : x / (float)(width - 1);
                        pixels[(y * width + x) * 4 + 3] = SampleMask(staticAlpha, u, v);
                    }
                }
            }
            else if (layerSet.ClearAlpha == true
                || layerSet.Layers.Any(layer => layer.IsVisibilityMask == true))
            {
                for (var index = 3; index < pixels.Length; index += 4)
                {
                    pixels[index] = 1;
                }
            }

            foreach (var layer in layerSet.Layers)
            {
                if (layer.IsVisibilityMask == false || layer.IsBump == true)
                {
                    continue;
                }

                if (layer.LocalTextureIndex >= 0)
                {
                    var invisible = false;
                    foreach (var wearable in wearables)
                    {
                        if (wearable.Textures.TryGetValue(layer.LocalTextureIndex, out var texture) == false)
                        {
                            continue;
                        }

                        if (texture.Id == SecondLifeAvatarTextureIds.Invisible)
                        {
                            invisible = true;
                            break;
                        }

                        if (SecondLifeAvatarTextureIds.IsRenderable(texture.Id) == false)
                        {
                            continue;
                        }

                        MultiplyCompositeAlpha(pixels, width, height, texture, null);
                    }

                    if (invisible == true)
                    {
                        // lltexlayer.cpp: an IMG_INVISIBLE alpha mask hides the whole layer set.
                        for (var index = 3; index < pixels.Length; index += 4)
                        {
                            pixels[index] = 0;
                        }
                    }
                }
                else if (string.IsNullOrEmpty(layer.StaticImageFileName) == false
                    && TryLoadStaticImage(layer.StaticImageFileName, isMask: true) is { } mask)
                {
                    MultiplyCompositeAlpha(pixels, width, height, null, mask);
                }
            }

            var rgba = new byte[pixels.Length];
            for (var index = 0; index < pixels.Length; index++)
            {
                rgba[index] = (byte)Math.Clamp((int)MathF.Round(pixels[index] * 255f), 0, 255);
            }

            return rgba;
        }

        /// <summary>
        /// A layer with no texture, colour or static colour image only contributes an alpha mask.
        /// Treating it as a colour layer painted white through the mask (a white skirt/undershirt).
        /// </summary>
        private static bool IsAlphaOnlyLayer(SecondLifeLayerDefinition layer)
        {
            if (layer.LocalTextureIndex >= 0)
            {
                return false;
            }

            if (string.IsNullOrEmpty(layer.StaticImageFileName) == false && layer.StaticImageIsMask == false)
            {
                return false;
            }

            return layer.FixedColor.W <= 0.0001f
                && string.IsNullOrEmpty(layer.GlobalColor)
                && layer.ColorParams.Count == 0;
        }

        private static void ApplyAlphaOnlyLayer(
            SecondLifeLayerDefinition layer,
            IReadOnlyDictionary<int, float> weights,
            SecondLifeVisualParamSex sex,
            float[] pixels,
            int width,
            int height)
        {
            if (string.IsNullOrEmpty(layer.StaticImageFileName) == false
                && TryLoadStaticImage(layer.StaticImageFileName, isMask: true) is { } staticMask)
            {
                MultiplyCompositeAlpha(pixels, width, height, texture: null, mask: staticMask);
            }

            if (BuildAlphaMask(layer, weights, sex, width, height) is { } alphaMask)
            {
                MultiplyCompositeAlpha(pixels, alphaMask);
            }
        }

        private static IReadOnlyDictionary<int, float> MergeAllWearableWeights(
            IReadOnlyDictionary<int, float> avatarWeights,
            IReadOnlyList<SecondLifeWearableInstance> wearables)
        {
            var merged = new Dictionary<int, float>(avatarWeights);
            foreach (var wearable in wearables)
            {
                foreach (var pair in wearable.Weights)
                {
                    merged[pair.Key] = pair.Value;
                }
            }

            return merged;
        }

        private static void MultiplyCompositeAlpha(float[] pixels, float[] mask)
        {
            for (var index = 0; index < mask.Length; index++)
            {
                pixels[index * 4 + 3] *= mask[index];
            }
        }

        private static void RenderColorLayer(
            SecondLifeLayerDefinition layer,
            WorldTextureAsset? texture,
            SecondLifeTgaImage? staticImage,
            IReadOnlyDictionary<int, float> weights,
            IReadOnlyDictionary<string, Vector4> globalColors,
            SecondLifeVisualParamSex sex,
            float[] pixels,
            int width,
            int height)
        {
            if (texture is null && staticImage is null && layer.LocalTextureIndex >= 0)
            {
                return;
            }

            var color = ResolveLayerColor(layer, globalColors, weights, sex);
            if (color.W < 0.0001f)
            {
                return;
            }

            var alphaMask = BuildAlphaMask(layer, weights, sex, width, height);
            for (var y = 0; y < height; y++)
            {
                var v = height == 1 ? 0f : y / (float)(height - 1);
                for (var x = 0; x < width; x++)
                {
                    var u = width == 1 ? 0f : x / (float)(width - 1);
                    var maskAlpha = alphaMask is null ? 1f : alphaMask[y * width + x];
                    if (maskAlpha <= 0.0001f)
                    {
                        continue;
                    }

                    float sourceRed;
                    float sourceGreen;
                    float sourceBlue;
                    float sourceAlpha;
                    if (layer.UseLocalTextureAlphaOnly == true && texture is not null)
                    {
                        sourceRed = color.X;
                        sourceGreen = color.Y;
                        sourceBlue = color.Z;
                        sourceAlpha = color.W * maskAlpha;
                    }
                    else if (texture is not null)
                    {
                        var sample = SampleTexture(texture, u, v);
                        sourceRed = sample.X * color.X;
                        sourceGreen = sample.Y * color.Y;
                        sourceBlue = sample.Z * color.Z;
                        sourceAlpha = sample.W * color.W * maskAlpha;
                    }
                    else if (staticImage is not null)
                    {
                        var sample = SampleTexture(staticImage, u, v);
                        sourceRed = sample.X * color.X;
                        sourceGreen = sample.Y * color.Y;
                        sourceBlue = sample.Z * color.Z;
                        sourceAlpha = sample.W * color.W * maskAlpha;
                    }
                    else
                    {
                        sourceRed = color.X;
                        sourceGreen = color.Y;
                        sourceBlue = color.Z;
                        sourceAlpha = color.W * maskAlpha;
                    }

                    var offset = (y * width + x) * 4;
                    if (layer.WriteAllChannels == true)
                    {
                        pixels[offset] = sourceRed;
                        pixels[offset + 1] = sourceGreen;
                        pixels[offset + 2] = sourceBlue;
                        pixels[offset + 3] = sourceAlpha;
                    }
                    else
                    {
                        var inverse = 1 - sourceAlpha;
                        pixels[offset] = sourceRed * sourceAlpha + pixels[offset] * inverse;
                        pixels[offset + 1] = sourceGreen * sourceAlpha + pixels[offset + 1] * inverse;
                        pixels[offset + 2] = sourceBlue * sourceAlpha + pixels[offset + 2] * inverse;
                        pixels[offset + 3] = sourceAlpha + pixels[offset + 3] * inverse;
                    }
                }
            }
        }

        private static void MultiplyCompositeAlpha(
            float[] pixels,
            int width,
            int height,
            WorldTextureAsset? texture,
            SecondLifeTgaImage? mask)
        {
            for (var y = 0; y < height; y++)
            {
                var v = height == 1 ? 0f : y / (float)(height - 1);
                for (var x = 0; x < width; x++)
                {
                    var u = width == 1 ? 0f : x / (float)(width - 1);
                    var alpha = texture is not null
                        ? SampleTexture(texture, u, v).W
                        : SampleMask(mask!, u, v);
                    pixels[(y * width + x) * 4 + 3] *= alpha;
                }
            }
        }

        private static IReadOnlyDictionary<int, float> MergeWeights(
            IReadOnlyDictionary<int, float> avatarWeights,
            IReadOnlyDictionary<int, float> wearableWeights)
        {
            if (wearableWeights.Count == 0)
            {
                return avatarWeights;
            }

            var merged = new Dictionary<int, float>(avatarWeights);
            foreach (var pair in wearableWeights)
            {
                merged[pair.Key] = pair.Value;
            }

            return merged;
        }

        private static Dictionary<string, Vector4> ResolveGlobalColors(
            SecondLifeAvatarDefinition definition,
            IReadOnlyDictionary<int, float> weights,
            SecondLifeVisualParamSex sex)
        {
            var result = new Dictionary<string, Vector4>(StringComparer.Ordinal);
            foreach (var pair in definition.GlobalColors)
            {
                var color = new Vector4(0, 0, 0, 0);
                foreach (var parameter in pair.Value.ColorParams)
                {
                    ApplyColorParameter(parameter, ref color, weights, sex);
                }

                result[pair.Key] = Vector4.Clamp(color, Vector4.Zero, Vector4.One);
            }

            return result;
        }

        private static Vector4 ResolveLayerColor(
            SecondLifeLayerDefinition layer,
            IReadOnlyDictionary<string, Vector4> globalColors,
            IReadOnlyDictionary<int, float> weights,
            SecondLifeVisualParamSex sex)
        {
            var netColor = new Vector4(0, 0, 0, 0);
            var initialized = false;
            if (string.IsNullOrEmpty(layer.GlobalColor) == false
                && globalColors.TryGetValue(layer.GlobalColor, out var globalColor) == true)
            {
                netColor = globalColor;
                initialized = true;
            }
            else if (layer.FixedColor.W > 0.0001f)
            {
                netColor = layer.FixedColor;
                initialized = true;
            }

            if (layer.ColorParams.Count == 0)
            {
                if (initialized == true)
                {
                    return Vector4.Clamp(netColor, Vector4.Zero, Vector4.One);
                }

                return layer.FixedColor.W > 0.0001f ? layer.FixedColor : Vector4.One;
            }

            foreach (var parameter in layer.ColorParams)
            {
                ApplyColorParameter(parameter, ref netColor, weights, sex);
            }

            return Vector4.Clamp(netColor, Vector4.Zero, Vector4.One);
        }

        private static void ApplyColorParameter(
            SecondLifeLayerParamColorDefinition parameter,
            ref Vector4 netColor,
            IReadOnlyDictionary<int, float> weights,
            SecondLifeVisualParamSex sex)
        {
            // Color params use the raw weight as their interpolation/blend factor (lltexlayerparams.cpp:455-473).
            var weight = GetEffectiveWeight(parameter.Id, parameter.DefaultWeight, parameter.MinWeight, parameter.MaxWeight, parameter.Sex, sex, weights);
            var normalized = Math.Clamp(weight, 0f, 1f);
            var indexLast = parameter.Colors.Count - 1;
            var scaled = normalized * indexLast;
            var startIndex = Math.Min(indexLast, Math.Max(0, (int)scaled));
            var endIndex = Math.Min(indexLast, startIndex + 1);
            var amount = scaled - startIndex;
            var color = Vector4.Lerp(parameter.Colors[startIndex], parameter.Colors[endIndex], amount);
            netColor = parameter.Operation switch
            {
                SecondLifeLayerColorOperation.Multiply => netColor * color,
                SecondLifeLayerColorOperation.Blend => Vector4.Lerp(netColor, color, normalized),
                _ => netColor + color,
            };
        }

        private static float[]? BuildAlphaMask(
            SecondLifeLayerDefinition layer,
            IReadOnlyDictionary<int, float> weights,
            SecondLifeVisualParamSex sex,
            int width,
            int height)
        {
            if (layer.AlphaParams.Count == 0)
            {
                return null;
            }

            var mask = new float[width * height];
            Array.Fill(mask, 1f);
            var applied = false;
            foreach (var parameter in layer.AlphaParams)
            {
                var weight = GetEffectiveWeight(parameter.Id, parameter.DefaultWeight, parameter.MinWeight, parameter.MaxWeight, parameter.Sex, sex, weights);
                if (parameter.SkipIfZero == true && weight <= 0.0001f)
                {
                    continue;
                }

                var image = string.IsNullOrEmpty(parameter.StaticImageFileName) == false
                    ? TryLoadStaticImage(parameter.StaticImageFileName, isMask: true)
                    : null;
                applied = true;
                for (var y = 0; y < height; y++)
                {
                    var v = height == 1 ? 0f : y / (float)(height - 1);
                    for (var x = 0; x < width; x++)
                    {
                        var u = width == 1 ? 0f : x / (float)(width - 1);
                        var value = image is not null
                            ? ProcessAlpha(SampleMask(image, u, v), parameter.Domain, weight)
                            : Math.Clamp(weight, 0, 1);
                        var offset = y * width + x;
                        mask[offset] = parameter.MultiplyBlend == true
                            ? mask[offset] * value
                            : Math.Min(1f, mask[offset] + value);
                    }
                }
            }

            return applied ? mask : null;
        }

        private static float ProcessAlpha(float source, float domain, float weight)
        {
            if (domain > 0)
            {
                var scale = 1f / domain;
                var offset = (1f - domain) * Math.Clamp(1f - weight, 0f, 1f);
                return Math.Clamp(source * scale - scale * offset, 0f, 1f);
            }

            var threshold = Math.Clamp(1f - weight, 0f, 1f);
            return source >= threshold ? 1f : 0f;
        }

        private static float GetEffectiveWeight(
            int id,
            float defaultWeight,
            float minWeight,
            float maxWeight,
            SecondLifeVisualParamSex parameterSex,
            SecondLifeVisualParamSex avatarSex,
            IReadOnlyDictionary<int, float> weights)
        {
            if ((parameterSex & avatarSex) == 0)
            {
                return Math.Clamp(defaultWeight, minWeight, maxWeight);
            }

            var weight = weights.TryGetValue(id, out var current) ? current : defaultWeight;
            return Math.Clamp(weight, minWeight, maxWeight);
        }

        private static Vector4 SampleTexture(WorldTextureAsset texture, float u, float v)
        {
            return SampleRgba(texture.Width, texture.Height, texture.Rgba, u, v);
        }

        private static Vector4 SampleTexture(SecondLifeTgaImage texture, float u, float v)
        {
            return SampleRgba(texture.Width, texture.Height, texture.Rgba, u, v);
        }

        private static Vector4 SampleRgba(int width, int height, byte[] rgba, float u, float v)
        {
            var x = Math.Clamp(u * (width - 1), 0f, width - 1);
            var y = Math.Clamp(v * (height - 1), 0f, height - 1);
            var x0 = (int)x;
            var y0 = (int)y;
            var x1 = Math.Min(width - 1, x0 + 1);
            var y1 = Math.Min(height - 1, y0 + 1);
            var fx = x - x0;
            var fy = y - y0;
            var top = Vector4.Lerp(ReadPixel(rgba, width, x0, y0), ReadPixel(rgba, width, x1, y0), fx);
            var bottom = Vector4.Lerp(ReadPixel(rgba, width, x0, y1), ReadPixel(rgba, width, x1, y1), fx);
            return Vector4.Lerp(top, bottom, fy) / 255f;
        }

        private static Vector4 ReadPixel(byte[] rgba, int width, int x, int y)
        {
            var offset = (y * width + x) * 4;
            return new Vector4(
                rgba[offset],
                rgba[offset + 1],
                rgba[offset + 2],
                rgba[offset + 3]);
        }

        private static float SampleMask(SecondLifeTgaImage mask, float u, float v)
        {
            var x = Math.Clamp((int)(u * (mask.Width - 1)), 0, mask.Width - 1);
            var y = Math.Clamp((int)(v * (mask.Height - 1)), 0, mask.Height - 1);
            return mask.Rgba[(y * mask.Width + x) * 4 + 3] / 255f;
        }

        private static SecondLifeTgaImage? TryLoadStaticImage(string fileName, bool isMask)
        {
            if (ViewerCharacterAssets.Exists(fileName) == false)
            {
                return null;
            }

            return s_staticImages.GetOrAdd(
                (fileName, isMask),
                static key => new Lazy<SecondLifeTgaImage?>(
                    () =>
                    {
                        try
                        {
                            var image = SecondLifeTgaImage.Parse(ViewerCharacterAssets.ReadAllBytes(key.FileName));
                            return key.IsMask == true ? image.ToMask() : image;
                        }
                        catch (InvalidDataException)
                        {
                            return null;
                        }
                    },
                    LazyThreadSafetyMode.ExecutionAndPublication)).Value;
        }
    }
}
