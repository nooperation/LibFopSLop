using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    public sealed partial class WorldViewport
    {
        /// <summary>
        /// Base-colour texture arrays (renderer-todo "fewer texture-change events"). <c>LIBFOPSLOP_TEXTURE_ARRAYS=0</c>
        /// keeps every texture a plain 2D texture for an A/B.
        /// </summary>
        private static readonly bool s_textureArrays = Environment.GetEnvironmentVariable("LIBFOPSLOP_TEXTURE_ARRAYS") != "0";

        /// <summary>The world and shadow programs sample array pages here; the uber world program keeps unit 0 for 2D.</summary>
        private const int BaseArrayTextureUnit = 5;

        /// <summary>Prepended to the GLSL ES 3.00 / 1.50 world and shadow fragment bodies (sampler2DArray needs them).</summary>
        internal const string BaseArrayDefine = "#define WORLD_BASE_ARRAY 1\n";

        private static bool SourceSupportsBaseArray(string fragmentSource) =>
            fragmentSource.Contains("#define WORLD_BASE_ARRAY", StringComparison.Ordinal);

        private readonly WorldTextureArrayAllocator _textureArrays = new();

        // LIBFOPSLOP_PLAIN_DRAW_CENSUS=1: material draws whose base texture was a plain 2D texture, by texture id, so
        // plainCensus can weight its reasons by draws (2D and array bases use different programs).
        private static readonly bool s_plainDrawCensus = Environment.GetEnvironmentVariable("LIBFOPSLOP_PLAIN_DRAW_CENSUS") == "1";
        private readonly Dictionary<Guid, int> _plainDrawCensus = [];

        // Textures some pass samples as plain 2D (terrain layers, particles, projectors, emissive maps), collected with
        // the active sets, plus textures demoted after a 2D-only pass met them in an array page.
        private readonly HashSet<Guid> _plainTextureIds = [];
        private readonly HashSet<Guid> _demotedArrayTextureIds = [];
        private readonly List<Guid> _pendingArrayDemotions = [];
        private bool _worldProgramSupportsArrays;
        private bool _shadowProgramSupportsArrays;
        private uint _boundBaseArrayHandle;
        private int _baseArrayLocation = -1;
        private int _shadowBaseArrayLocation = -1;

        // Layer of the texture the last unit-0 bind selected (-1: a plain 2D texture), read by the material flags.
        private int _boundBaseArrayLayer = -1;
        private long _textureArrayUploads;
        private long _textureArrayPageCreateTicks;
        private long _textureArrayLayerWriteTicks;
        private long _textureArrayDemotions;
        private long _textureArrayBindCalls;
        private long _textureArrayBindSkips;

        /// <summary>Sort key of a draw's base texture: its array page name, 0 for a plain 2D texture.</summary>
        private uint BaseArrayPageKey(Guid textureId)
        {
            return textureId != Guid.Empty
                && _gpuTextures.TryGetValue(textureId, out var texture) == true
                && texture.ArrayPage is { } page
                ? page.Handle
                : 0;
        }

        /// <summary>GL_MAX_ARRAY_TEXTURE_LAYERS (2048 on ANGLE/D3D11; ES 3.0 guarantees 256).</summary>
        private void ConfigureTextureArrayLimits(OpenGlApi api)
        {
            var layers = 0;
            if (api.GetIntegerv is { } getIntegerv)
            {
                getIntegerv(OpenGlApi.MaxArrayTextureLayers, out layers);
                api.GetError?.Invoke();
            }

            _textureArrays.MaximumLayers = Math.Clamp(layers, WorldTextureArrayAllocator.GuaranteedLayers, WorldTextureArrayAllocator.LayerCeiling);
        }

        private bool TextureArraysAvailable(OpenGlApi api)
        {
            return s_textureArrays
                && _worldProgramSupportsArrays
                && _shadowProgramSupportsArrays
                && api.TexStorage3D is not null
                && api.CompressedTexSubImage3D is not null;
        }

        /// <summary>The array shape for a compressed upload, or false when it stays a plain 2D texture.</summary>
        private bool TryGetTextureArrayClass(
            OpenGlApi api,
            Guid textureId,
            WorldCompressedTexture compressed,
            int firstLevel,
            out WorldTextureArrayClass shape,
            out long layerBytes)
        {
            shape = default;
            layerBytes = 0;
            if (TextureArraysAvailable(api) == false
                || _dataTextureIds.Contains(textureId)
                || _plainTextureIds.Contains(textureId)
                || _demotedArrayTextureIds.Contains(textureId)
                || _activeEnvironmentTextureIds.Contains(textureId))
            {
                return false;
            }

            var width = Math.Max(1, compressed.Width >> firstLevel);
            var height = Math.Max(1, compressed.Height >> firstLevel);
            var levels = compressed.Levels.Count - firstLevel;
            if (WorldTextureArrayAllocator.IsEligibleShape(width, height, levels) == false)
            {
                return false;
            }

            shape = new WorldTextureArrayClass(WorldTextureCompressionSupport.GlInternalFormat(compressed.Format), width, height, levels);
            layerBytes = compressed.GetByteCount(firstLevel);
            return true;
        }

        /// <summary>GPU bytes a new array upload needs: none when it goes into an existing page, else the next page.</summary>
        private long TextureArrayRequiredBytes(WorldTextureArrayClass shape, long layerBytes)
        {
            return ChooseTextureArrayPage(shape) is not null
                ? 0
                : layerBytes * _textureArrays.NextPageCapacity(shape, layerBytes);
        }

        /// <summary>
        /// The page an upload of this shape writes into (null: a new page). Pages with never-written layers first:
        /// rewriting a written layer costs 3.6–3.9 ms for a 1024 BC1 chain against 0.7–0.8 ms for a first write on
        /// the fixture (`textureWriteBench`) and 6–13 ms against ~1.4 ms live, because ANGLE/D3D11 copies each level
        /// back from GPU storage before a sub-image update. Opening a new page instead of reusing freed layers was
        /// tried and dropped: freed layers rarely coexist with fresh ones (29–122 reused writes of ~6,800 per 240 s
        /// in London City under either order), so it bought nothing measurable.
        /// </summary>
        private WorldTextureArrayPage? ChooseTextureArrayPage(WorldTextureArrayClass shape)
        {
            return _textureArrays.FindFresh(shape) ?? _textureArrays.FindFree(shape);
        }
        private long _textureArrayFreshWrites;
        private long _textureArrayFreshWriteTicks;
        private long _textureArrayReusedWrites;
        private long _textureArrayReusedWriteTicks;

        /// <summary>
        /// Writes one compressed chain into a free layer (creating a page when none has room). Returns false, with
        /// nothing allocated, when the page cannot be created.
        /// </summary>
        private bool UploadCompressedTextureLayer(
            OpenGlApi api,
            WorldCompressedTexture compressed,
            int firstLevel,
            WorldTextureArrayClass shape,
            long layerBytes,
            out WorldTextureArrayPage page,
            out int layer)
        {
            var found = ChooseTextureArrayPage(shape);
            if (found is null)
            {
                var createStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                found = _textureArrays.AddPage(shape, layerBytes);
                api.GenTextures(1, out var handle);
                found.Handle = handle;
                BindBaseArrayForUpload(api, handle);
                api.TexParameteri(
                    OpenGlApi.Texture2DArray,
                    OpenGlApi.TextureMinFilter,
                    shape.Levels > 1 ? OpenGlApi.LinearMipmapLinear : OpenGlApi.Linear);
                api.TexParameteri(OpenGlApi.Texture2DArray, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
                api.TexParameteri(OpenGlApi.Texture2DArray, OpenGlApi.TextureMaxLevel, shape.Levels - 1);
                if (shape.Levels > 1)
                {
                    ApplyAnisotropicFiltering(api, OpenGlApi.Texture2DArray);
                }

                api.TexStorage3D!(OpenGlApi.Texture2DArray, shape.Levels, shape.InternalFormat, shape.Width, shape.Height, found.Capacity);
                if (handle == 0 || (api.GetError?.Invoke() ?? 0) != 0)
                {
                    DeleteTextureArrayPage(api, found);
                    page = null!;
                    layer = -1;
                    return false;
                }

                _gpuTextureBytes += found.Bytes;
                _textureArrayPageCreateTicks += System.Diagnostics.Stopwatch.GetTimestamp() - createStarted;
            }
            else
            {
                BindBaseArrayForUpload(api, found.Handle);
            }

            found.TryTake(out layer, out var freshLayer);
            var writeStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            for (var level = firstLevel; level < compressed.Levels.Count; level++)
            {
                var data = compressed.Levels[level];
                var pixels = GCHandle.Alloc(data, GCHandleType.Pinned);
                try
                {
                    api.CompressedTexSubImage3D!(
                        OpenGlApi.Texture2DArray,
                        level - firstLevel,
                        0,
                        0,
                        layer,
                        Math.Max(1, compressed.Width >> level),
                        Math.Max(1, compressed.Height >> level),
                        1,
                        shape.InternalFormat,
                        data.Length,
                        pixels.AddrOfPinnedObject());
                }
                finally
                {
                    pixels.Free();
                }
            }

            var writeTicks = System.Diagnostics.Stopwatch.GetTimestamp() - writeStarted;
            _textureArrayLayerWriteTicks += writeTicks;
            _textureArrayUploads++;
            if (freshLayer == true)
            {
                _textureArrayFreshWrites++;
                _textureArrayFreshWriteTicks += writeTicks;
            }
            else
            {
                _textureArrayReusedWrites++;
                _textureArrayReusedWriteTicks += writeTicks;
            }
            page = found;
            return true;
        }

        private void BindBaseArrayForUpload(OpenGlApi api, uint handle)
        {
            if (_activeMaterialTextureUnit != BaseArrayTextureUnit)
            {
                api.ActiveTexture(OpenGlApi.Texture0 + BaseArrayTextureUnit);
                _activeMaterialTextureUnit = BaseArrayTextureUnit;
            }

            api.BindTexture(OpenGlApi.Texture2DArray, handle);
            _boundBaseArrayHandle = handle;
        }

        // Page compaction (see WorldTextureArrayAllocator.SelectDrainCandidate). LIBFOPSLOP_TEXTURE_ARRAY_COMPACTION=0 disables.
        private static readonly bool s_textureArrayCompaction = Environment.GetEnvironmentVariable("LIBFOPSLOP_TEXTURE_ARRAY_COMPACTION") != "0";
        private const long TextureArrayDrainMinimumPageBytes = 8L * 1024 * 1024;
        private const double TextureArrayDrainTimeoutSeconds = 60;
        private WorldTextureArrayPage? _drainingArrayPage;
        private long _textureArrayCompactionCheck;
        private readonly List<Guid> _drainScratch = [];

        /// <summary>
        /// Once a second: finishes or abandons the current drain, or starts one when page bytes are past half the
        /// budget and no streaming backlog is queued. A drain re-uploads the page's active textures into other pages
        /// (their released payloads reload from the disk cache; until then they keep drawing from the old layer) and
        /// drops its inactive ones; the page is deleted when its last layer is released.
        /// </summary>
        private void UpdateTextureArrayCompaction(OpenGlApi api, long now)
        {
            if (s_textureArrayCompaction == false
                || System.Diagnostics.Stopwatch.GetElapsedTime(_textureArrayCompactionCheck, now).TotalSeconds < 1.0)
            {
                return;
            }

            _textureArrayCompactionCheck = now;
            if (_drainingArrayPage is { } draining)
            {
                if (_textureArrays.Contains(draining) == false)
                {
                    _textureArrays.DrainsCompleted++;
                    _textureArrays.DrainReclaimedBytes += draining.Bytes;
                    _drainingArrayPage = null;
                }
                else if (System.Diagnostics.Stopwatch.GetElapsedTime(draining.DrainStarted, now).TotalSeconds >= TextureArrayDrainTimeoutSeconds)
                {
                    AbandonTextureArrayDrain(draining);
                }
                else
                {
                    QueueTextureArrayDrain(api, draining);
                }

                return;
            }

            // Past half the budget, compact when no streaming backlog is queued; near the limit, compact anyway (it
            // holds the discard-bias step, which would otherwise downscale textures without freeing page bytes).
            if (_gpuTextureBytes < _gpuTextureByteLimit / 2
                || (_textureUploads.Count >= 24 && _gpuTextureBytes < _gpuTextureByteLimit / 10 * 9))
            {
                return;
            }

            if (_textureArrays.SelectDrainCandidate(TextureArrayDrainMinimumPageBytes) is { } candidate)
            {
                candidate.Draining = true;
                candidate.DrainStarted = now;
                _drainingArrayPage = candidate;
                _textureArrays.DrainsStarted++;
                QueueTextureArrayDrain(api, candidate);
            }
        }

        private void AbandonTextureArrayDrain(WorldTextureArrayPage page)
        {
            page.Draining = false;
            _textureArrays.DrainsAbandoned++;
            if (ReferenceEquals(_drainingArrayPage, page) == true)
            {
                _drainingArrayPage = null;
            }
        }

        /// <summary>Drops the draining page's inactive textures and queues its active ones for relocation.</summary>
        private void QueueTextureArrayDrain(OpenGlApi api, WorldTextureArrayPage page)
        {
            var active = ActiveTextureIds();
            var relocate = _drainScratch;
            relocate.Clear();
            List<Guid>? inactive = null;
            foreach (var (id, texture) in _gpuTextures)
            {
                if (ReferenceEquals(texture.ArrayPage, page) == false)
                {
                    continue;
                }

                if (active.Contains(id) == true)
                {
                    relocate.Add(id);
                }
                else
                {
                    (inactive ??= []).Add(id);
                }
            }

            if (inactive is not null)
            {
                foreach (var id in inactive)
                {
                    if (_gpuTextures.Remove(id, out var texture) == true)
                    {
                        ReleaseGpuTexture(api, texture);
                    }
                }
            }

            if (relocate.Count > 0 && _textureArrays.Contains(page) == true)
            {
                EnqueueMissingTextures(relocate, null);
            }
        }

        /// <summary>Deletes a GPU texture or frees its array layer, keeping the byte budget in step.</summary>
        private void ReleaseGpuTexture(OpenGlApi api, WorldGpuTexture texture)
        {
            if (texture.ArrayPage is { } page)
            {
                if (WorldTextureArrayAllocator.Release(page, texture.ArrayLayer) == true)
                {
                    DeleteTextureArrayPage(api, page);
                    _gpuTextureBytes -= page.Bytes;
                }

                return;
            }

            var handle = texture.Handle;
            api.DeleteTextures(1, ref handle);
            _gpuTextureBytes -= texture.ByteCount;
        }

        private void DeleteTextureArrayPage(OpenGlApi api, WorldTextureArrayPage page)
        {
            var handle = page.Handle;
            if (handle != 0)
            {
                api.DeleteTextures(1, ref handle);
            }

            if (_boundBaseArrayHandle == page.Handle)
            {
                _boundBaseArrayHandle = 0;
            }

            _textureArrays.RemovePage(page);
        }

        /// <summary>Binds an array page for a world/shadow base-colour draw; the layer goes to the material flags.</summary>
        private void BindBaseArray(OpenGlApi api, WorldGpuTexture texture)
        {
            var page = texture.ArrayPage!;
            _boundBaseArrayLayer = texture.ArrayLayer;
            if (_boundBaseArrayHandle == page.Handle)
            {
                _textureArrayBindSkips++;
                return;
            }

            if (_activeMaterialTextureUnit != BaseArrayTextureUnit)
            {
                api.ActiveTexture(OpenGlApi.Texture0 + BaseArrayTextureUnit);
                _activeMaterialTextureUnit = BaseArrayTextureUnit;
            }

            api.BindTexture(OpenGlApi.Texture2DArray, page.Handle);
            _boundBaseArrayHandle = page.Handle;
            _textureArrayBindCalls++;
            _drawTextureBindCalls++;
            _drawTextureBindCallsByUnit[BaseArrayTextureUnit]++;
        }

        /// <summary>
        /// A resident texture a pass binds directly as <c>TEXTURE_2D</c> (sky images, the water normal map). A texture
        /// still in an array page reads as not resident and is demoted, so the pass draws its untextured fallback
        /// for the frames until the 2D copy uploads.
        /// </summary>
        private bool TryGetPlainGpuTexture(Guid textureId, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out WorldGpuTexture? texture)
        {
            if (_gpuTextures.TryGetValue(textureId, out texture) == false)
            {
                return false;
            }

            if (texture.ArrayPage is null)
            {
                return true;
            }

            RequestArrayDemotion(textureId);
            texture = null;
            return false;
        }

        /// <summary>
        /// A pass that samples plain 2D textures met a texture in an array page (a texture used both as base colour and,
        /// say, as a particle or projector image). It keeps rendering untextured this frame; the texture is moved out of
        /// the page and reloaded as a 2D texture, and stays out of the arrays for the session.
        /// </summary>
        private void RequestArrayDemotion(Guid textureId)
        {
            if (_demotedArrayTextureIds.Add(textureId) == true)
            {
                _pendingArrayDemotions.Add(textureId);
            }
        }

        private void ApplyArrayDemotions(OpenGlApi api)
        {
            if (_pendingArrayDemotions.Count == 0)
            {
                return;
            }

            foreach (var textureId in _pendingArrayDemotions)
            {
                // Same path as a GPU eviction: the refill pass finds the active texture not resident and, its
                // compressed payload having been released after upload, asks the scene to reload it (disk cache).
                if (_gpuTextures.Remove(textureId, out var texture) == true)
                {
                    ReleaseGpuTexture(api, texture);
                    _textureArrayDemotions++;
                }
            }

            _pendingArrayDemotions.Clear();
        }

        /// <summary>
        /// Diagnostics: why each resident texture outside the array pages is a plain 2D texture, with its bytes. One
        /// pass over the resident set per status request; reasons are checked in this order (first match wins).
        /// </summary>
        private object DescribePlainTextureCensus()
        {
            var reasons = new Dictionary<string, (int Count, long Bytes, int Active)>();
            var dimensions = new Dictionary<string, (int Count, long Bytes)>();
            var active = _api is null ? null : ActiveTextureIds();
            long arrayed = 0, plain = 0;
            foreach (var (id, texture) in _gpuTextures)
            {
                if (texture.ArrayPage is not null)
                {
                    arrayed++;
                    continue;
                }

                plain += texture.ByteCount;
                var reason = PlainTextureReason(id, texture);
                var entry = reasons.GetValueOrDefault(reason);
                reasons[reason] = (entry.Count + 1, entry.Bytes + texture.ByteCount, entry.Active + (active?.Contains(id) == true ? 1 : 0));
                var key = $"{reason}:{(texture.Compressed ? "bc" : "rgba")}:{texture.UploadedDimension}";
                var dimension = dimensions.GetValueOrDefault(key);
                dimensions[key] = (dimension.Count + 1, dimension.Bytes + texture.ByteCount);
            }

            return new
            {
                arrayedTextures = arrayed,
                plainBytes = plain,
                reasons = reasons
                    .OrderByDescending(pair => pair.Value.Bytes)
                    .Select(pair => new { reason = pair.Key, count = pair.Value.Count, active = pair.Value.Active, bytes = pair.Value.Bytes })
                    .ToArray(),
                topShapes = dimensions
                    .OrderByDescending(pair => pair.Value.Bytes)
                    .Take(12)
                    .Select(pair => new { shape = pair.Key, count = pair.Value.Count, bytes = pair.Value.Bytes })
                    .ToArray(),
                drawnReasons = DescribePlainDrawCensus(),
            };
        }

        private string PlainTextureReason(Guid id, WorldGpuTexture texture)
        {
            var width = texture.AssetWidth;
            var height = texture.AssetHeight;
            return _dataTextureIds.Contains(id) ? "data"
                : _activeEnvironmentTextureIds.Contains(id) ? "environment"
                : _plainTextureIds.Contains(id) ? "plainCaller"
                : _demotedArrayTextureIds.Contains(id) ? "demoted"
                : texture.Compressed == false ? "uncompressed"
                : width <= 0 || height <= 0 ? "unknownSize"
                : BitOperations.IsPow2(width) == false || BitOperations.IsPow2(height) == false ? "nonPowerOfTwo"
                : texture.UploadedDimension > 1024 ? "over1024"
                : "other";
        }

        /// <summary>Plain 2D base draws since the last request, by reason and shape (LIBFOPSLOP_PLAIN_DRAW_CENSUS=1).</summary>
        private object? DescribePlainDrawCensus()
        {
            if (s_plainDrawCensus == false)
            {
                return null;
            }

            var reasons = new Dictionary<string, (int Textures, long Draws, Guid Top, int TopDraws)>(StringComparer.Ordinal);
            foreach (var (id, draws) in _plainDrawCensus)
            {
                var key = _gpuTextures.TryGetValue(id, out var texture)
                    ? $"{PlainTextureReason(id, texture)}:{(texture.Compressed ? "bc" : "rgba")}:{texture.AssetWidth}x{texture.AssetHeight}"
                    : "notResident";
                var entry = reasons.GetValueOrDefault(key);
                reasons[key] = draws > entry.TopDraws
                    ? (entry.Textures + 1, entry.Draws + draws, id, draws)
                    : (entry.Textures + 1, entry.Draws + draws, entry.Top, entry.TopDraws);
            }

            _plainDrawCensus.Clear();
            return reasons
                .OrderByDescending(pair => pair.Value.Draws)
                .Take(24)
                .Select(pair => new { key = pair.Key, textures = pair.Value.Textures, draws = pair.Value.Draws, topTexture = pair.Value.Top, topDraws = pair.Value.TopDraws })
                .ToArray();
        }

        private object DescribeTextureArrays() => new
        {
            enabled = s_textureArrays,
            maximumLayers = _textureArrays.MaximumLayers,
            available = _api is { } api && TextureArraysAvailable(api),
            worldProgram = _worldProgramSupportsArrays,
            shadowProgram = _shadowProgramSupportsArrays,
            uploads = _textureArrayUploads,
            pageCreateMs = Math.Round(_textureArrayPageCreateTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency, 1),
            layerWriteMsAverage = _textureArrayUploads == 0
                ? 0
                : Math.Round(_textureArrayLayerWriteTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / _textureArrayUploads, 3),
            freshWrites = _textureArrayFreshWrites,
            freshWriteMsAverage = _textureArrayFreshWrites == 0
                ? 0
                : Math.Round(_textureArrayFreshWriteTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / _textureArrayFreshWrites, 3),
            reusedWrites = _textureArrayReusedWrites,
            reusedWriteMsAverage = _textureArrayReusedWrites == 0
                ? 0
                : Math.Round(_textureArrayReusedWriteTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / _textureArrayReusedWrites, 3),
            demotions = _textureArrayDemotions,
            demotedIds = _demotedArrayTextureIds.Count,
            plainIds = _plainTextureIds.Count,
            bindCalls = _textureArrayBindCalls,
            bindSkips = _textureArrayBindSkips,
            writeBench = _textureWriteBenchResult,
            plainCensus = DescribePlainTextureCensus(),
            allocator = _textureArrays.Snapshot(),
        };
            private bool _textureWriteBenchRequested;
        private object? _textureWriteBenchResult;

        /// <summary>Diagnostics: on the next frame, time synthetic compressed texture writes (array layers vs 2D).</summary>
        public void RequestTextureWriteBench()
        {
            EnsureUiThread();
            _textureWriteBenchRequested = true;
        }

        /// <summary>
        /// Writes synthetic BC1 mip chains (1024, 256 and 64 a side) into fresh scratch array pages and plain 2D
        /// textures, times the GL calls per case (first write, rewrite of the same layers, level 0 alone) and the
        /// glFinish after each, then deletes everything. Separates a fixed per-call cost from a per-byte cost on this
        /// driver; diagnostics only (it stalls the frame).
        /// </summary>
        private void RunTextureWriteBenchIfRequested(OpenGlApi api)
        {
            if (_textureWriteBenchRequested == false)
            {
                return;
            }

            _textureWriteBenchRequested = false;
            if (api.TexStorage3D is null || api.CompressedTexSubImage3D is null || api.TexStorage2D is null
                || api.CompressedTexSubImage2D is null || api.Finish is null)
            {
                _textureWriteBenchResult = new { error = "required GL entry points unavailable" };
                return;
            }

            const int Format = 0x83F0; // COMPRESSED_RGB_S3TC_DXT1
            const int Layers = 8;
            var results = new List<object>();
            api.Finish();
            foreach (var size in new[] { 1024, 256, 64 })
            {
                var levels = BitOperations.Log2((uint)size) + 1;
                var data = new byte[levels][];
                var random = new Random(size);
                long chainBytes = 0;
                for (var level = 0; level < levels; level++)
                {
                    var side = Math.Max(1, size >> level);
                    var blocks = Math.Max(1, (side + 3) / 4);
                    data[level] = new byte[blocks * blocks * 8];
                    random.NextBytes(data[level]);
                    chainBytes += data[level].Length;
                }

                var handles = new GCHandle[levels];
                for (var level = 0; level < levels; level++)
                {
                    handles[level] = GCHandle.Alloc(data[level], GCHandleType.Pinned);
                }

                try
                {
                    api.GenTextures(1, out var page);
                    BindBaseArrayForUpload(api, page);
                    api.TexStorage3D(OpenGlApi.Texture2DArray, levels, Format, size, size, Layers);
                    api.Finish();

                    double WriteArray(int fromLevel, int toLevel)
                    {
                        var started = Stopwatch.GetTimestamp();
                        for (var layer = 0; layer < Layers; layer++)
                        {
                            for (var level = fromLevel; level < toLevel; level++)
                            {
                                var side = Math.Max(1, size >> level);
                                api.CompressedTexSubImage3D!(OpenGlApi.Texture2DArray, level, 0, 0, layer, side, side, 1, Format,
                                    data[level].Length, handles[level].AddrOfPinnedObject());
                            }
                        }

                        return Stopwatch.GetElapsedTime(started).TotalMilliseconds / Layers;
                    }

                    double FinishMs()
                    {
                        var started = Stopwatch.GetTimestamp();
                        api.Finish!();
                        return Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    }

                    var arrayFirst = WriteArray(0, levels);
                    var arrayFirstFinish = FinishMs();
                    var arrayRewrite = WriteArray(0, levels);
                    var arrayRewriteFinish = FinishMs();
                    var arrayLevel0 = WriteArray(0, 1);
                    var arrayLevel0Finish = FinishMs();
                    var arrayTail = WriteArray(1, levels);
                    var arrayTailFinish = FinishMs();
                    api.BindTexture(OpenGlApi.Texture2DArray, 0);
                    api.DeleteTextures(1, ref page);

                    var plain = new uint[Layers];
                    var plainStarted = Stopwatch.GetTimestamp();
                    for (var index = 0; index < Layers; index++)
                    {
                        api.GenTextures(1, out plain[index]);
                        api.BindTexture(OpenGlApi.Texture2D, plain[index]);
                        api.TexStorage2D(OpenGlApi.Texture2D, levels, Format, size, size);
                        for (var level = 0; level < levels; level++)
                        {
                            var side = Math.Max(1, size >> level);
                            api.CompressedTexSubImage2D(OpenGlApi.Texture2D, level, 0, 0, side, side, Format,
                                data[level].Length, handles[level].AddrOfPinnedObject());
                        }
                    }

                    var plainFirst = Stopwatch.GetElapsedTime(plainStarted).TotalMilliseconds / Layers;
                    var plainFirstFinish = FinishMs();
                    plainStarted = Stopwatch.GetTimestamp();
                    for (var index = 0; index < Layers; index++)
                    {
                        api.BindTexture(OpenGlApi.Texture2D, plain[index]);
                        for (var level = 0; level < levels; level++)
                        {
                            var side = Math.Max(1, size >> level);
                            api.CompressedTexSubImage2D(OpenGlApi.Texture2D, level, 0, 0, side, side, Format,
                                data[level].Length, handles[level].AddrOfPinnedObject());
                        }
                    }

                    var plainRewrite = Stopwatch.GetElapsedTime(plainStarted).TotalMilliseconds / Layers;
                    var plainRewriteFinish = FinishMs();
                    api.BindTexture(OpenGlApi.Texture2D, 0);
                    for (var index = 0; index < Layers; index++)
                    {
                        api.DeleteTextures(1, ref plain[index]);
                    }

                    results.Add(new
                    {
                        size,
                        levels,
                        chainBytes,
                        arrayFirstMs = Math.Round(arrayFirst, 3),
                        arrayFirstFinishMs = Math.Round(arrayFirstFinish, 3),
                        arrayRewriteMs = Math.Round(arrayRewrite, 3),
                        arrayRewriteFinishMs = Math.Round(arrayRewriteFinish, 3),
                        arrayLevel0Ms = Math.Round(arrayLevel0, 3),
                        arrayLevel0FinishMs = Math.Round(arrayLevel0Finish, 3),
                        arrayTailMs = Math.Round(arrayTail, 3),
                        arrayTailFinishMs = Math.Round(arrayTailFinish, 3),
                        plainFirstMs = Math.Round(plainFirst, 3),
                        plainFirstFinishMs = Math.Round(plainFirstFinish, 3),
                        plainRewriteMs = Math.Round(plainRewrite, 3),
                        plainRewriteFinishMs = Math.Round(plainRewriteFinish, 3),
                    });
                }
                finally
                {
                    foreach (var handle in handles)
                    {
                        handle.Free();
                    }
                }
            }

            InvalidateMaterialTextureBindings();
            api.GetError?.Invoke();
            _textureWriteBenchResult = new { layersPerCase = Layers, perTextureMs = "per texture (all levels) unless noted", cases = results };
            LibFopSLop.Avalonia.Services.DiagnosticsHub.Record("renderer", "Texture write benchmark finished.", _textureWriteBenchResult);
        }
}
}
