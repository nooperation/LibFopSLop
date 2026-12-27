using System.Buffers;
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
        public const int DefaultMaximumDimension = 512;

        private static readonly ConcurrentDictionary<(string FileName, bool IsMask), Lazy<SecondLifeTgaImage?>> s_staticImages = new();

        private static long s_staticImagesUsed;

        /// <summary>The skin masks and base textures (about 18 MB) are files that are read again in a moment.</summary>
        internal static bool ReleaseStaticImagesIfIdle(TimeSpan idle)
        {
            if (s_staticImages.IsEmpty || System.Diagnostics.Stopwatch.GetElapsedTime(Interlocked.Read(ref s_staticImagesUsed)) < idle)
            {
                return false;
            }

            s_staticImages.Clear();
            return true;
        }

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
            int maximumDimension = DefaultMaximumDimension,
            IReadOnlySet<string>? regions = null,
            bool parallel = false,
            SecondLifeComposeCache? cache = null)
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
            var jobs = new List<(string Region, SecondLifeLayerSetDefinition LayerSet, int Width, int Height)>(s_avatarRegions.Length);
            foreach (var region in s_avatarRegions)
            {
                if ((string.Equals(region, "skirt", StringComparison.Ordinal) == true && hasSkirt == false)
                    || (regions is not null && regions.Contains(region) == false))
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
                jobs.Add((
                    region,
                    layerSet,
                    Math.Max(1, (int)Math.Round(layerSet.Width * scale)),
                    Math.Max(1, (int)Math.Round(layerSet.Height * scale))));
            }

            var results = new SecondLifeComposedTexture[jobs.Count];
            if (parallel && jobs.Count > 1)
            {
                // Layer sets are independent; an interactive preview composes them side by side so its latency is the
                // slowest region rather than the sum.
                Parallel.For(0, jobs.Count, index => results[index] = ComposeJob(jobs[index]));
            }
            else
            {
                for (var index = 0; index < jobs.Count; index++)
                {
                    results[index] = ComposeJob(jobs[index]);
                }
            }

            return results;

            SecondLifeComposedTexture ComposeJob((string Region, SecondLifeLayerSetDefinition LayerSet, int Width, int Height) job)
            {
                return new SecondLifeComposedTexture(
                    job.Region,
                    job.Width,
                    job.Height,
                    ComposeLayerSet(
                        definition,
                        job.LayerSet,
                        wearables,
                        weights,
                        sex,
                        job.Width,
                        job.Height,
                        cache,
                        cache?.Regions.GetOrAdd(job.Region, static _ => new SecondLifeComposeRegionCache())));
            }
        }

        /// <summary>
        /// The body regions whose layer sets read any of <paramref name="parameterIds"/> (directly, through a global colour,
        /// or through a driven param), or use any of <paramref name="textureSlots"/>. A colour edit then recomposes only
        /// those layer sets, as the official invalidates per layer set (LLTexLayerSet::requestUpdate).
        /// </summary>
        public static HashSet<string> RegionsAffectedBy(
            SecondLifeAvatarDefinition definition,
            IEnumerable<int> parameterIds,
            IEnumerable<int>? textureSlots = null)
        {
            ArgumentNullException.ThrowIfNull(definition);
            ArgumentNullException.ThrowIfNull(parameterIds);
            var index = s_regionIndexes.GetValue(definition, BuildRegionIndex);
            var expanded = new HashSet<int>();
            var pending = new Stack<int>(parameterIds);
            while (pending.Count > 0)
            {
                var id = pending.Pop();
                if (expanded.Add(id) && definition.ParametersById.TryGetValue(id, out var parameter))
                {
                    foreach (var driven in parameter.DrivenParameters)
                    {
                        pending.Push(driven.DrivenId);
                    }
                }
            }

            var result = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (region, parameters, slots) in index)
            {
                if (parameters.Overlaps(expanded) || (textureSlots is not null && slots.Overlaps(textureSlots)))
                {
                    result.Add(region);
                }
            }

            return result;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SecondLifeAvatarDefinition, List<(string Region, HashSet<int> Parameters, HashSet<int> Slots)>> s_regionIndexes = new();

        private static List<(string Region, HashSet<int> Parameters, HashSet<int> Slots)> BuildRegionIndex(SecondLifeAvatarDefinition definition)
        {
            var index = new List<(string, HashSet<int>, HashSet<int>)>(s_avatarRegions.Length);
            foreach (var region in s_avatarRegions)
            {
                if (definition.LayerSets.TryGetValue(region, out var layerSet) == false)
                {
                    continue;
                }

                var parameters = new HashSet<int>();
                var slots = new HashSet<int>();
                foreach (var layer in layerSet.Layers)
                {
                    foreach (var color in layer.ColorParams)
                    {
                        parameters.Add(color.Id);
                    }

                    foreach (var alpha in layer.AlphaParams)
                    {
                        parameters.Add(alpha.Id);
                    }

                    if (string.IsNullOrEmpty(layer.GlobalColor) == false
                        && definition.GlobalColors.TryGetValue(layer.GlobalColor, out var global))
                    {
                        foreach (var color in global.ColorParams)
                        {
                            parameters.Add(color.Id);
                        }
                    }

                    if (layer.LocalTextureIndex >= 0)
                    {
                        slots.Add(layer.LocalTextureIndex);
                    }
                }

                index.Add((region, parameters, slots));
            }

            return index;
        }

        private static byte[] ComposeLayerSet(
            SecondLifeAvatarDefinition definition,
            SecondLifeLayerSetDefinition layerSet,
            IReadOnlyList<SecondLifeWearableInstance> wearables,
            IReadOnlyDictionary<int, float> weights,
            SecondLifeVisualParamSex sex,
            int width,
            int height,
            SecondLifeComposeCache? cache,
            SecondLifeComposeRegionCache? regionCache)
        {
            var context = new LayerContext(
                layerSet,
                wearables,
                weights,
                // Alpha-only layers (for example a skirt's length/slit masks) belong to a clothing
                // wearable; their parameter IDs live on that wearable, not on the avatar appearance.
                MergeAllWearableWeights(weights, wearables),
                ResolveGlobalColors(definition, weights, sex),
                sex,
                width,
                height);
            var pixelCount = checked(width * height);
            var pixels = ArrayPool<float>.Shared.Rent(pixelCount * 4);
            try
            {
                if (cache is null || regionCache is null)
                {
                    InitializePixels(pixels, pixelCount);
                    for (var op = 0; op < context.OpCount; op++)
                    {
                        context.Apply(op, pixels, factors: null);
                    }
                }
                else
                {
                    lock (regionCache)
                    {
                        ComposeCached(context, cache, regionCache, pixels, pixelCount);
                    }
                }

                return ToBytes(pixels, pixelCount);
            }
            finally
            {
                ArrayPool<float>.Shared.Return(pixels);
            }
        }

        private static void ComposeCached(
            LayerContext context,
            SecondLifeComposeCache cache,
            SecondLifeComposeRegionCache region,
            float[] pixels,
            int pixelCount)
        {
            var current = new SecondLifeComposeOpSignature[context.OpCount];
            for (var op = 0; op < current.Length; op++)
            {
                current[op] = context.Signature(op);
            }

            if (region.Width != context.Width || region.Height != context.Height)
            {
                region.Reset(context.Width, context.Height);
            }

            if (region.CanReuse(current))
            {
                Array.Copy(region.Snapshot!, pixels, pixelCount * 4);
                for (var op = region.SnapshotStart; op < region.TailStart; op++)
                {
                    context.Apply(op, pixels, factors: null);
                }

                ApplyTail(region, pixels, pixelCount, current.Length);
                region.Last = current;
                cache.CountHit();
                return;
            }

            // The ops that changed since the last compose bound the range the next step of the same edit re-renders.
            var first = -1;
            var last = -1;
            if (region.Last is { } previous && previous.Length == current.Length)
            {
                for (var op = 0; op < current.Length; op++)
                {
                    if (previous[op].Equals(current[op]) == false)
                    {
                        first = first < 0 ? op : first;
                        last = op;
                    }
                }
            }

            InitializePixels(pixels, pixelCount);
            if (first < 0)
            {
                for (var op = 0; op < current.Length; op++)
                {
                    context.Apply(op, pixels, factors: null);
                }

                region.Last = current;
                cache.CountFull();
                return;
            }

            for (var op = 0; op < first; op++)
            {
                context.Apply(op, pixels, factors: null);
            }

            region.Snapshot = EnsureLength(region.Snapshot, pixelCount * 4);
            Array.Copy(pixels, region.Snapshot, pixelCount * 4);
            for (var op = first; op <= last; op++)
            {
                context.Apply(op, pixels, factors: null);
            }

            // Collapse the ops above the edited range by running them on the identity map (value 0, factor 1).
            region.SnapshotStart = first;
            region.TailStart = last + 1;
            if (region.TailStart < current.Length)
            {
                region.TailValues = EnsureLength(region.TailValues, pixelCount * 4);
                region.TailFactors = EnsureLength(region.TailFactors, pixelCount * 2);
                Array.Clear(region.TailValues);
                Array.Fill(region.TailFactors, 1f);
                for (var op = region.TailStart; op < current.Length; op++)
                {
                    context.Apply(op, region.TailValues, region.TailFactors);
                }
            }

            ApplyTail(region, pixels, pixelCount, current.Length);
            region.SeededInputs = current;
            region.Last = current;
            cache.CountSeed();
        }

        private static float[] EnsureLength(float[]? buffer, int length)
        {
            return buffer is not null && buffer.Length == length ? buffer : new float[length];
        }

        /// <summary>x' = value + factor * x per pixel; rgb share one factor, alpha has its own.</summary>
        private static void ApplyTail(SecondLifeComposeRegionCache region, float[] pixels, int pixelCount, int opCount)
        {
            if (region.TailStart >= opCount)
            {
                return;
            }

            var values = region.TailValues!;
            var factors = region.TailFactors!;
            for (var index = 0; index < pixelCount; index++)
            {
                var offset = index * 4;
                var colorFactor = factors[index * 2];
                pixels[offset] = values[offset] + (colorFactor * pixels[offset]);
                pixels[offset + 1] = values[offset + 1] + (colorFactor * pixels[offset + 1]);
                pixels[offset + 2] = values[offset + 2] + (colorFactor * pixels[offset + 2]);
                pixels[offset + 3] = values[offset + 3] + (factors[(index * 2) + 1] * pixels[offset + 3]);
            }
        }

        private static void InitializePixels(float[] pixels, int pixelCount)
        {
            Array.Clear(pixels, 0, pixelCount * 4);
            for (var index = 3; index < pixelCount * 4; index += 4)
            {
                pixels[index] = 1;
            }
        }

        private static byte[] ToBytes(float[] pixels, int pixelCount)
        {
            var rgba = new byte[pixelCount * 4];
            var index = 0;
            if (Vector.IsHardwareAccelerated)
            {
                // Same as the scalar tail: round half to even, clamp to 0..255, then narrow int -> ushort -> byte.
                var width = Vector<float>.Count;
                var step = width * 4;
                var scale = new Vector<float>(255f);
                var zero = Vector<int>.Zero;
                var max = new Vector<int>(255);
                var source = pixels.AsSpan(0, rgba.Length);
                for (; index <= rgba.Length - step; index += step)
                {
                    var a = Vector.Clamp(Vector.ConvertToInt32(Vector.Round(new Vector<float>(source.Slice(index)) * scale)), zero, max);
                    var b = Vector.Clamp(Vector.ConvertToInt32(Vector.Round(new Vector<float>(source.Slice(index + width)) * scale)), zero, max);
                    var c = Vector.Clamp(Vector.ConvertToInt32(Vector.Round(new Vector<float>(source.Slice(index + (width * 2))) * scale)), zero, max);
                    var d = Vector.Clamp(Vector.ConvertToInt32(Vector.Round(new Vector<float>(source.Slice(index + (width * 3))) * scale)), zero, max);
                    var low = Vector.Narrow(Vector.AsVectorUInt32(a), Vector.AsVectorUInt32(b));
                    var high = Vector.Narrow(Vector.AsVectorUInt32(c), Vector.AsVectorUInt32(d));
                    Vector.Narrow(low, high).CopyTo(rgba.AsSpan(index));
                }
            }

            for (; index < rgba.Length; index++)
            {
                rgba[index] = (byte)Math.Clamp((int)MathF.Round(pixels[index] * 255f), 0, 255);
            }

            return rgba;
        }

        private static void FillAlpha(float[] pixels, float[]? factors, int pixelCount, float alpha)
        {
            for (var index = 0; index < pixelCount; index++)
            {
                pixels[(index * 4) + 3] = alpha;
            }

            if (factors is not null)
            {
                for (var index = 0; index < pixelCount; index++)
                {
                    factors[(index * 2) + 1] = 0;
                }
            }
        }

        /// <summary>
        /// One layer set's compositing ops: each colour-pass layer (not visibility masks or bump) in order, then the
        /// alpha pass (static alpha / clear alpha / visibility masks, lltexlayer.cpp:499-554) as the last op.
        /// <see cref="Apply"/> with factors runs the op on a collapsed map instead of on pixels.
        /// </summary>
        private sealed class LayerContext
        {
            private readonly SecondLifeLayerSetDefinition _layerSet;
            private readonly IReadOnlyList<SecondLifeWearableInstance> _wearables;
            private readonly IReadOnlyDictionary<int, float> _weights;
            private readonly IReadOnlyDictionary<int, float> _allWearableWeights;
            private readonly IReadOnlyDictionary<string, Vector4> _globalColors;
            private readonly SecondLifeVisualParamSex _sex;
            private readonly List<SecondLifeLayerDefinition> _colorLayers;

            public LayerContext(
                SecondLifeLayerSetDefinition layerSet,
                IReadOnlyList<SecondLifeWearableInstance> wearables,
                IReadOnlyDictionary<int, float> weights,
                IReadOnlyDictionary<int, float> allWearableWeights,
                IReadOnlyDictionary<string, Vector4> globalColors,
                SecondLifeVisualParamSex sex,
                int width,
                int height)
            {
                _layerSet = layerSet;
                _wearables = wearables;
                _weights = weights;
                _allWearableWeights = allWearableWeights;
                _globalColors = globalColors;
                _sex = sex;
                Width = width;
                Height = height;
                _colorLayers = new List<SecondLifeLayerDefinition>(layerSet.Layers.Count);
                foreach (var layer in layerSet.Layers)
                {
                    if (layer.IsVisibilityMask == false && layer.IsBump == false)
                    {
                        _colorLayers.Add(layer);
                    }
                }
            }

            public int Width { get; }

            public int Height { get; }

            public int OpCount => _colorLayers.Count + 1;

            public void Apply(int op, float[] pixels, float[]? factors)
            {
                if (op == _colorLayers.Count)
                {
                    ApplyAlphaPass(pixels, factors);
                    return;
                }

                var layer = _colorLayers[op];
                if (IsAlphaOnlyLayer(layer) == true)
                {
                    ApplyAlphaOnlyLayer(layer, _allWearableWeights, _sex, pixels, factors, Width, Height);
                    return;
                }

                if (layer.LocalTextureIndex >= 0)
                {
                    var matched = false;
                    foreach (var wearable in _wearables)
                    {
                        if (wearable.Textures.TryGetValue(layer.LocalTextureIndex, out var texture) == false
                            || SecondLifeAvatarTextureIds.IsRenderable(texture.Id) == false)
                        {
                            continue;
                        }

                        matched = true;
                        RenderColorLayer(layer, texture, staticImage: null, MergeWeights(_weights, wearable.Weights), _globalColors, _sex, pixels, factors, Width, Height);
                    }

                    if (matched == false && string.IsNullOrEmpty(layer.StaticImageFileName) == false)
                    {
                        RenderColorLayer(layer, texture: null, TryLoadStaticImage(layer.StaticImageFileName, layer.StaticImageIsMask), _weights, _globalColors, _sex, pixels, factors, Width, Height);
                    }

                    return;
                }

                RenderColorLayer(
                    layer,
                    texture: null,
                    string.IsNullOrEmpty(layer.StaticImageFileName) == false
                        ? TryLoadStaticImage(layer.StaticImageFileName, layer.StaticImageIsMask)
                        : null,
                    _weights,
                    _globalColors,
                    _sex,
                    pixels,
                    factors,
                    Width,
                    Height);
            }

            /// <summary>Everything <see cref="Apply"/> reads for an op that can change between composes.</summary>
            public SecondLifeComposeOpSignature Signature(int op)
            {
                var signature = new SecondLifeComposeOpSignature();
                if (op == _colorLayers.Count)
                {
                    foreach (var layer in _layerSet.Layers)
                    {
                        if (layer.IsVisibilityMask == false || layer.IsBump == true || layer.LocalTextureIndex < 0)
                        {
                            continue;
                        }

                        foreach (var wearable in _wearables)
                        {
                            if (wearable.Textures.TryGetValue(layer.LocalTextureIndex, out var texture))
                            {
                                signature.AddReference(texture);
                            }
                        }
                    }

                    return signature;
                }

                var colorLayer = _colorLayers[op];
                if (IsAlphaOnlyLayer(colorLayer) == true)
                {
                    AddAlphaWeights(signature, colorLayer, _allWearableWeights);
                    return signature;
                }

                if (colorLayer.LocalTextureIndex >= 0)
                {
                    foreach (var wearable in _wearables)
                    {
                        if (wearable.Textures.TryGetValue(colorLayer.LocalTextureIndex, out var texture) == false
                            || SecondLifeAvatarTextureIds.IsRenderable(texture.Id) == false)
                        {
                            continue;
                        }

                        var layerWeights = MergeWeights(_weights, wearable.Weights);
                        signature.AddReference(texture);
                        signature.Add(ResolveLayerColor(colorLayer, _globalColors, layerWeights, _sex));
                        AddAlphaWeights(signature, colorLayer, layerWeights);
                    }

                    // Separates the per-wearable entries from the static-image fallback inputs below.
                    signature.AddReference(null);
                }

                signature.Add(ResolveLayerColor(colorLayer, _globalColors, _weights, _sex));
                AddAlphaWeights(signature, colorLayer, _weights);
                return signature;
            }

            private void AddAlphaWeights(SecondLifeComposeOpSignature signature, SecondLifeLayerDefinition layer, IReadOnlyDictionary<int, float> weights)
            {
                foreach (var parameter in layer.AlphaParams)
                {
                    signature.Add(GetEffectiveWeight(parameter.Id, parameter.DefaultWeight, parameter.MinWeight, parameter.MaxWeight, parameter.Sex, _sex, weights));
                }
            }

            /// <summary>Visibility masks and an explicit alpha image replace/multiply the composite alpha (lltexlayer.cpp:499-554).</summary>
            private void ApplyAlphaPass(float[] pixels, float[]? factors)
            {
                var width = Width;
                var height = Height;
                if (string.IsNullOrEmpty(_layerSet.StaticAlphaFileName) == false
                    && TryLoadStaticImage(_layerSet.StaticAlphaFileName, isMask: true) is { } staticAlpha)
                {
                    for (var y = 0; y < height; y++)
                    {
                        var v = height == 1 ? 0f : y / (float)(height - 1);
                        for (var x = 0; x < width; x++)
                        {
                            var u = width == 1 ? 0f : x / (float)(width - 1);
                            var index = (y * width) + x;
                            pixels[(index * 4) + 3] = SampleMask(staticAlpha, u, v);
                            if (factors is not null)
                            {
                                factors[(index * 2) + 1] = 0;
                            }
                        }
                    }
                }
                else if (_layerSet.ClearAlpha == true
                    || _layerSet.Layers.Any(layer => layer.IsVisibilityMask == true))
                {
                    FillAlpha(pixels, factors, width * height, 1);
                }

                foreach (var layer in _layerSet.Layers)
                {
                    if (layer.IsVisibilityMask == false || layer.IsBump == true)
                    {
                        continue;
                    }

                    if (layer.LocalTextureIndex >= 0)
                    {
                        var invisible = false;
                        foreach (var wearable in _wearables)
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

                            MultiplyCompositeAlpha(pixels, factors, width, height, texture, null);
                        }

                        if (invisible == true)
                        {
                            // lltexlayer.cpp: an IMG_INVISIBLE alpha mask hides the whole layer set.
                            FillAlpha(pixels, factors, width * height, 0);
                        }
                    }
                    else if (string.IsNullOrEmpty(layer.StaticImageFileName) == false
                        && TryLoadStaticImage(layer.StaticImageFileName, isMask: true) is { } mask)
                    {
                        MultiplyCompositeAlpha(pixels, factors, width, height, null, mask);
                    }
                }
            }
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
            float[]? factors,
            int width,
            int height)
        {
            if (string.IsNullOrEmpty(layer.StaticImageFileName) == false
                && TryLoadStaticImage(layer.StaticImageFileName, isMask: true) is { } staticMask)
            {
                MultiplyCompositeAlpha(pixels, factors, width, height, texture: null, mask: staticMask);
            }

            if (BuildAlphaMask(layer, weights, sex, width, height, out _) is { } alphaMask)
            {
                try
                {
                    var count = width * height;
                    for (var index = 0; index < count; index++)
                    {
                        pixels[(index * 4) + 3] *= alphaMask[index];
                    }

                    if (factors is not null)
                    {
                        for (var index = 0; index < count; index++)
                        {
                            factors[(index * 2) + 1] *= alphaMask[index];
                        }
                    }
                }
                finally
                {
                    ArrayPool<float>.Shared.Return(alphaMask);
                }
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

        private static void RenderColorLayer(
            SecondLifeLayerDefinition layer,
            WorldTextureAsset? texture,
            SecondLifeTgaImage? staticImage,
            IReadOnlyDictionary<int, float> weights,
            IReadOnlyDictionary<string, Vector4> globalColors,
            SecondLifeVisualParamSex sex,
            float[] pixels,
            float[]? factors,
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

            var alphaMask = BuildAlphaMask(layer, weights, sex, width, height, out var hidden);
            if (hidden)
            {
                return;
            }

            try
            {
                RenderColorLayerPixels(layer, texture, staticImage, color, alphaMask, pixels, factors, width, height);
            }
            finally
            {
                if (alphaMask is not null)
                {
                    ArrayPool<float>.Shared.Return(alphaMask);
                }
            }
        }

        /// <summary>
        /// Blends one layer into <paramref name="pixels"/>. With <paramref name="factors"/> the target is a collapsed map:
        /// the values take the blend as pixels would, and the per-pixel factors multiply by what the blend keeps of x.
        /// </summary>
        private static void RenderColorLayerPixels(
            SecondLifeLayerDefinition layer,
            WorldTextureAsset? texture,
            SecondLifeTgaImage? staticImage,
            Vector4 color,
            float[]? alphaMask,
            float[] pixels,
            float[]? factors,
            int width,
            int height)
        {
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

                    var pixel = (y * width) + x;
                    var offset = pixel * 4;
                    if (layer.WriteAllChannels == true)
                    {
                        pixels[offset] = sourceRed;
                        pixels[offset + 1] = sourceGreen;
                        pixels[offset + 2] = sourceBlue;
                        pixels[offset + 3] = sourceAlpha;
                        if (factors is not null)
                        {
                            factors[pixel * 2] = 0;
                            factors[(pixel * 2) + 1] = 0;
                        }
                    }
                    else
                    {
                        var inverse = 1 - sourceAlpha;
                        pixels[offset] = sourceRed * sourceAlpha + pixels[offset] * inverse;
                        pixels[offset + 1] = sourceGreen * sourceAlpha + pixels[offset + 1] * inverse;
                        pixels[offset + 2] = sourceBlue * sourceAlpha + pixels[offset + 2] * inverse;
                        pixels[offset + 3] = sourceAlpha + pixels[offset + 3] * inverse;
                        if (factors is not null)
                        {
                            factors[pixel * 2] *= inverse;
                            factors[(pixel * 2) + 1] *= inverse;
                        }
                    }
                }
            }
        }

        private static void MultiplyCompositeAlpha(
            float[] pixels,
            float[]? factors,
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
                    if (factors is not null)
                    {
                        factors[((y * width + x) * 2) + 1] *= alpha;
                    }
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

        /// <summary>
        /// The layer's morph mask (LLTexLayer::renderMorphMasks, lltexlayer.cpp:1317-1350). Unless the first alpha param
        /// multiplies, the mask starts cleared to 0 and each param adds its alpha; a skip_if_zero param at weight 0 adds
        /// nothing (LLTexLayerParamAlpha::getSkip). So when every param skips, nothing of the layer shows:
        /// <paramref name="hidden"/> is set and the caller skips the layer. Null means no restriction.
        /// </summary>
        private static float[]? BuildAlphaMask(
            SecondLifeLayerDefinition layer,
            IReadOnlyDictionary<int, float> weights,
            SecondLifeVisualParamSex sex,
            int width,
            int height,
            out bool hidden)
        {
            hidden = false;
            if (layer.AlphaParams.Count == 0)
            {
                return null;
            }

            var startsCleared = layer.AlphaParams[0].MultiplyBlend == false;
            var anyRendered = false;
            foreach (var parameter in layer.AlphaParams)
            {
                var weight = GetEffectiveWeight(parameter.Id, parameter.DefaultWeight, parameter.MinWeight, parameter.MaxWeight, parameter.Sex, sex, weights);
                if (parameter.SkipIfZero == false || weight > 0.0001f)
                {
                    anyRendered = true;
                    break;
                }
            }

            if (anyRendered == false)
            {
                hidden = startsCleared;
                return null;
            }

            // Pooled (the caller returns it): a region-sized mask per layer per compose would churn the large object heap.
            var mask = ArrayPool<float>.Shared.Rent(width * height);
            Array.Fill(mask, startsCleared ? 0f : 1f, 0, width * height);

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

            if (applied == false)
            {
                ArrayPool<float>.Shared.Return(mask);
                return null;
            }

            return mask;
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

            Interlocked.Exchange(ref s_staticImagesUsed, System.Diagnostics.Stopwatch.GetTimestamp());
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
