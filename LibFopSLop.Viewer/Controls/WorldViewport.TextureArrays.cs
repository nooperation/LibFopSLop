using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    public partial class WorldViewport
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

        private readonly WorldTextureArrayAllocator _textureArrays = new() { SmallPages = OperatingSystem.IsAndroid() };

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
        // Time of the first mip level's call within a layer write, by whether the layer had been written before.
        // The first call is where the driver has to catch up when a write waits for the GPU.
        private long _textureArrayFreshFirstLevelTicks;
        private long _textureArrayReusedFirstLevelTicks;
        // Layer writes of 16 ms or more (a frame lost to one texture): how many, their time, the time of the
        // single slowest mip-level call inside each, and how often that call was the first level. [0] fresh, [1] reused.
        private readonly long[] _textureArraySlowWrites = new long[2];
        private readonly long[] _textureArraySlowWriteTicks = new long[2];
        private readonly long[] _textureArraySlowCallTicks = new long[2];
        private readonly long[] _textureArraySlowFirstLevel = new long[2];
        private long _textureArrayLongestWriteTicks;
        private long _textureArrayDemotions;
        private long _textureArrayBindCalls;
        private long _textureArrayBindSkips;

        /// <summary>Sort key of a draw's base texture: its array page name, 0 for a plain 2D texture.</summary>
        private uint BaseArrayPageKey(Guid textureId)
        {
            return textureId != Guid.Empty
                && TryGetBaseTexture(textureId, out var texture)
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
            if (_liteMode == true)
            {
                levels = LimitMipTail(width, height, levels, LiteMipTailSide);
            }

            if (WorldTextureArrayAllocator.IsEligibleShape(width, height, levels) == false)
            {
                return false;
            }

            shape = new WorldTextureArrayClass(WorldTextureCompressionSupport.GlInternalFormat(compressed.Format), width, height, levels);
            layerBytes = 0;
            for (var level = firstLevel; level < firstLevel + levels; level++)
            {
                layerBytes += compressed.Levels[level].LongLength;
            }

            return true;
        }

        /// <summary>
        /// Lite mode: array pages end their mip chains at the level whose longer side is this many texels (0: the
        /// whole chain). A layer write costs a fixed amount per mip level on ANGLE/D3D11, far more than the bytes of
        /// the small levels (`textureWriteBench`: 0.26 ms for a 64 px chain of 7 levels against 0.69 ms for a 1024 px
        /// chain of 11), so a 128 px texture written as 5 levels instead of 8 costs about 5/8 of the time. A surface
        /// drawn smaller than this side samples the last level kept. <c>LIBFOPSLOP_LITE_MIP_TAIL</c> or the
        /// <c>liteMode mipTail=</c> action changes it; pages of the other chain length stay until their textures go.
        /// </summary>
        public int LiteMipTailSide { get; set; } =
            int.TryParse(Environment.GetEnvironmentVariable("LIBFOPSLOP_LITE_MIP_TAIL"), out var tail) && tail >= 0 ? tail : 8;

        /// <summary>
        /// Mip levels kept of a chain of <paramref name="levels"/> when it ends at the level whose longer side is
        /// <paramref name="tailSide"/> texels (0 or less: all of them; never less than one).
        /// </summary>
        internal static int LimitMipTail(int width, int height, int levels, int tailSide)
        {
            if (tailSide <= 1 || levels <= 1)
            {
                return levels;
            }

            var kept = 1;
            var side = Math.Max(width, height);
            while (kept < levels && (side >> kept) >= tailSide)
            {
                kept++;
            }

            return kept;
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
        /// <remarks>
        /// Ahead of both: a page with a freed layer that was written three times or more. Such a write is ~10x cheaper
        /// than a first one (WorldTextureArrayPage.SeasonedWrites), so the layers that got there stay in use.
        /// </remarks>
        private WorldTextureArrayPage? ChooseTextureArrayPage(WorldTextureArrayClass shape)
        {
            return _textureArrays.FindSeasoned(shape) ?? _textureArrays.FindFresh(shape) ?? _textureArrays.FindFree(shape);
        }

        // Layer writes by how often the layer was written before (0, 1, 2, 3 or more).
        private readonly long[] _textureArrayWritesByAge = new long[WorldTextureArrayPage.SeasonedWrites + 1];
        private readonly long[] _textureArrayWriteTicksByAge = new long[WorldTextureArrayPage.SeasonedWrites + 1];
        private readonly long[] _textureArraySlowWritesByAge = new long[WorldTextureArrayPage.SeasonedWrites + 1];
        private readonly long[] _textureArraySlowWriteTicksByAge = new long[WorldTextureArrayPage.SeasonedWrites + 1];
        // Garbage collection pause time that fell inside slow layer writes. [0] fresh, [1] reused.
        private readonly long[] _textureArraySlowGcTicks = new long[2];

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
                ResolveDirectTexture(found);
                _textureArrayPageCreateTicks += System.Diagnostics.Stopwatch.GetTimestamp() - createStarted;
            }
            else
            {
                BindBaseArrayForUpload(api, found.Handle);
            }

            found.TryTakeForWrite(out layer, out var earlierWrites);
            var freshLayer = earlierWrites == 0;
            var gcPauseBefore = GC.GetTotalPauseDuration();
            var writeStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            long firstLevelTicks = 0;
            long slowestCallTicks = 0;
            var slowestCallIsFirst = false;
            var writesDirectly = DirectTextureWrites && _textureWriter is not null && found.DirectTexture != IntPtr.Zero;
            for (var level = firstLevel; level < firstLevel + shape.Levels; level++)
            {
                var callStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                var data = compressed.Levels[level];
                if (writesDirectly && OperatingSystem.IsWindows())
                {
                    _textureWriter!.Write(found.DirectTexture, shape, layer, level - firstLevel, data);
                }
                else
                {
                    WriteCompressedLayerLevel(api, compressed, level, level - firstLevel, layer, shape.InternalFormat);
                }

                var callTicks = System.Diagnostics.Stopwatch.GetTimestamp() - callStarted;
                found.StoreFirstBlock(layer, level - firstLevel, data);
                if (callTicks > slowestCallTicks)
                {
                    slowestCallTicks = callTicks;
                    slowestCallIsFirst = level == firstLevel;
                }

                if (level == firstLevel)
                {
                    firstLevelTicks = System.Diagnostics.Stopwatch.GetTimestamp() - writeStarted;
                }
            }

            var writeTicks = System.Diagnostics.Stopwatch.GetTimestamp() - writeStarted;
            _textureArrayLayerWriteTicks += writeTicks;
            _textureArrayUploads++;
            _textureArrayDirectWrites += writesDirectly ? 1 : 0;
            _textureArrayLongestWriteTicks = Math.Max(_textureArrayLongestWriteTicks, writeTicks);
            _textureArrayWritesByAge[earlierWrites]++;
            _textureArrayWriteTicksByAge[earlierWrites] += writeTicks;
            _textureArrayShapeUploads[shape] = _textureArrayShapeUploads.GetValueOrDefault(shape) + 1;
            if (_textureArrayShapeWritesByAge.TryGetValue(shape, out var shapeAges) == false)
            {
                _textureArrayShapeWritesByAge[shape] = shapeAges = new int[WorldTextureArrayPage.SeasonedWrites + 1];
            }

            shapeAges[earlierWrites]++;
            if (writeTicks >= System.Diagnostics.Stopwatch.Frequency * 16 / 1000)
            {
                var slowKind = freshLayer == true ? 0 : 1;
                _textureArraySlowWritesByAge[earlierWrites]++;
                _textureArraySlowWriteTicksByAge[earlierWrites] += writeTicks;
                _textureArraySlowGcTicks[slowKind] += (long)((GC.GetTotalPauseDuration() - gcPauseBefore).TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
                _textureArraySlowWrites[slowKind]++;
                _textureArraySlowWriteTicks[slowKind] += writeTicks;
                _textureArraySlowCallTicks[slowKind] += slowestCallTicks;
                _textureArraySlowFirstLevel[slowKind] += slowestCallIsFirst ? 1 : 0;
            }

            if (freshLayer == true)
            {
                _textureArrayFreshWrites++;
                _textureArrayFreshWriteTicks += writeTicks;
                _textureArrayFreshFirstLevelTicks += firstLevelTicks;
            }
            else
            {
                _textureArrayReusedWrites++;
                _textureArrayReusedWriteTicks += writeTicks;
                _textureArrayReusedFirstLevelTicks += firstLevelTicks;
            }
            page = found;
            return true;
        }

        private static void WriteCompressedLayerLevel(OpenGlApi api, WorldCompressedTexture compressed, int level, int pageLevel, int layer, int internalFormat)
        {
            var data = compressed.Levels[level];
            var pixels = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                api.CompressedTexSubImage3D!(
                    OpenGlApi.Texture2DArray,
                    pageLevel,
                    0,
                    0,
                    layer,
                    Math.Max(1, compressed.Width >> level),
                    Math.Max(1, compressed.Height >> level),
                    1,
                    internalFormat,
                    data.Length,
                    pixels.AddrOfPinnedObject());
            }
            finally
            {
                pixels.Free();
            }
        }

        // ---- Writing past ANGLE (DirectTextureWriter) ----
        private DirectTextureWriter? _textureWriter;
        private long _textureArrayDirectWrites;

        /// <summary>
        /// Layers are written through Direct3D itself where that works. <c>LIBFOPSLOP_DIRECT_TEXTURES=0</c> or the
        /// <c>liteMode directTextures=false</c> action takes OpenGL's way; can be switched at any time.
        /// </summary>
        public bool DirectTextureWrites { get; set; } = Environment.GetEnvironmentVariable("LIBFOPSLOP_DIRECT_TEXTURES") != "0";

        private void CreateTextureWriter(OpenGlApi api)
        {
            _textureWriter = _angleDirect3D11 && OperatingSystem.IsWindows() && SurfaceContext is { } context && s_textureArrays
                ? DirectTextureWriter.TryCreate(api, context, (vertex, fragment) => CreateLinkedProgram(api, vertex, fragment), BaseArrayTextureUnit)
                : null;
        }

        /// <summary>For a page just made and still bound: finds the Direct3D texture to write.</summary>
        private void ResolveDirectTexture(WorldTextureArrayPage page)
        {
            if (_textureWriter is { } writer && OperatingSystem.IsWindows())
            {
                page.DirectTexture = writer.Resolve(page.Handle, page.Shape, page.Capacity);
            }
        }

        private void ForgetDirectTexture(WorldTextureArrayPage page)
        {
            if (_textureWriter is { } writer && OperatingSystem.IsWindows())
            {
                writer.Forget(ref page.DirectTexture);
            }
        }

        private void DeleteTextureWriter(OpenGlApi api)
        {
            if (OperatingSystem.IsWindows())
            {
                _textureWriter?.Delete(api);
            }

            _textureWriter = null;
        }

        // ---- Layer seasoning ----
        //
        // On ANGLE's Direct3D 11 back end the cost of writing a mip chain into an array layer depends on how often
        // the layer was written before (WorldTextureArrayPage.SeasonedWrites): the first write creates a CPU-side
        // staging copy per level and drops it, the second and third read the level back from GPU storage and wait
        // for the GPU, and from the fourth on the staging copies stay and a write is a memory copy plus a queued
        // GPU copy. `textureWriteBench` on the fixture, per 256 px chain: 0.35 / 2.3 / 2.0 / 0.03 ms; live in a busy
        // city a first write averaged 1.5 ms and a second 6.1 ms, and those were the largest part of the UI thread's
        // time while the camera moved onto new ground (2.3-3.6 s of a 17 s traverse, with 15-44 single calls of
        // 16 ms or more). What counts as a write is any sub-image of the level, however small (a write of no area
        // does not count: ANGLE returns from it at once).
        //
        // So free layers can be seasoned ahead of use (off by default, see LayerSeasoning): while no texture waits to be uploaded and frames are on time,
        // a few one-block writes per frame take free layers through their slow writes, and the allocator hands
        // seasoned layers out first. The price is memory: the staging copies of a seasoned layer stay in system
        // memory for as long as its page lives, so seasoning stops at LayerSeasoningByteLimit.

        /// <summary>
        /// Null: off. <c>LIBFOPSLOP_LAYER_SEASONING</c> 0 / 1 or the
        /// <c>liteMode layerSeasoning=</c> action forces it off or on in every mode. It was on in lite mode until
        /// 2026-12-27: it kept the UI thread busy for 1.6 ms a frame for minutes after every arrival (21 s for 2,069
        /// layers, of which 41 were used), more than the later uploads got cheaper, and hitches did not change.
        /// </summary>
        public bool? LayerSeasoning { get; set; } = Environment.GetEnvironmentVariable("LIBFOPSLOP_LAYER_SEASONING") switch
        {
            "0" => false,
            "1" => true,
            _ => null,
        };

        /// <summary>Milliseconds of seasoning writes per frame at most.</summary>
        internal const double LayerSeasoningFrameMilliseconds = 3;

        /// <summary>Seasoning leaves the render callback this many milliseconds long at most, and uses this share of what is left.</summary>
        internal const double LayerSeasoningCallbackMilliseconds = 15;
        internal const double LayerSeasoningSlackShare = 0.6;

        /// <summary>
        /// Seasoning time for a frame whose render callback took <paramref name="renderMilliseconds"/> without
        /// seasoning: a share of the room up to <see cref="LayerSeasoningCallbackMilliseconds"/>, none when the
        /// callback is that long already.
        /// </summary>
        internal static double SelectSeasoningBudgetMilliseconds(double renderMilliseconds)
        {
            return Math.Clamp(
                (LayerSeasoningCallbackMilliseconds - renderMilliseconds) * LayerSeasoningSlackShare,
                0,
                LayerSeasoningFrameMilliseconds);
        }

        /// <summary>A seasoning call this slow means the GPU is behind; the frame's seasoning ends there.</summary>
        internal const double LayerSeasoningSlowCallMilliseconds = 1.5;

        /// <summary>Seconds without seasoning after a slow call.</summary>
        internal const double LayerSeasoningBackoffSeconds = 0.1;

        /// <summary>
        /// Seasoned layers kept ready per shape: as many as the uploads the shape has had, within these bounds. A
        /// 100 m camera move through a busy city uploads 700-1,200 textures, about half of them of one shape; a
        /// reserve of 768 a shape took four minutes of seasoning after login, so the bound is half that.
        /// </summary>
        internal const int LayerSeasoningMinimumReady = 32;
        internal const int LayerSeasoningMaximumReady = 384;

        private static readonly byte[] s_seasoningBlock = new byte[16];
        private readonly Dictionary<WorldTextureArrayClass, int> _textureArrayShapeUploads = [];
        private readonly Dictionary<WorldTextureArrayClass, int[]> _textureArrayShapeWritesByAge = [];

        /// <summary>Layer writes per page shape by the layer's earlier writes: which shapes run out of seasoned layers.</summary>
        private object DescribeShapeWritesByAge()
        {
            return _textureArrayShapeWritesByAge
                .OrderByDescending(pair => pair.Value.Sum())
                .Select(pair => (object)new
                {
                    shape = $"0x{pair.Key.InternalFormat:X}:{pair.Key.Width}x{pair.Key.Height}:{pair.Key.Levels}",
                    writes = pair.Value.Sum(),
                    byEarlierWrites = string.Join("/", pair.Value),
                    readyTarget = SelectSeasoningReadyTarget(pair.Value.Sum()),
                })
                .ToArray();
        }
        private WorldTextureArrayPage? _seasoningPage;
        private int _seasoningLayer = -1;
        private int _seasoningLevel;
        private long _seasoningCalls;
        private long _seasoningTicks;
        private long _seasoningSlowCalls;
        private long _seasoningFirstCallTicks;
        private long _seasoningPasses;
        private long _seasoningLayersSeasoned;
        private long _seasoningFrames;
        private long _seasoningNextSelect;
        private long _seasoningResumeAt;
        private double _seasoningLastFrameMilliseconds;
        private bool _angleDirect3D11;

        /// <summary>
        /// Bytes of seasoned layers (their staging copies in system memory) past which no more are seasoned: a
        /// quarter of the texture budget. Layers larger than <see cref="LayerSeasoningMaximumLayerBytes"/> are left
        /// alone: the time a seasoned layer saves does not grow with its size, the memory it costs does (a 512 px
        /// BC1 chain is 174 kB and still included; a 512 px BC3 or any 1024 px chain is not).
        /// </summary>
        internal long LayerSeasoningByteLimit => _gpuTextureByteLimit / 4;

        internal const long LayerSeasoningMaximumLayerBytes = 200 * 1024;

        private bool LayerSeasoningActive => LayerSeasoning == true && _angleDirect3D11 == true && _textureWriter is null;

        /// <summary>Layers of a shape to keep seasoned and free for the uploads it has had so far.</summary>
        internal static int SelectSeasoningReadyTarget(int shapeUploads)
        {
            return Math.Clamp(shapeUploads, LayerSeasoningMinimumReady, LayerSeasoningMaximumReady);
        }

        /// <summary>
        /// One frame's worth of seasoning writes. Called from the upload stage when nothing is queued for upload.
        /// </summary>
        private void SeasonTextureArrayLayers(OpenGlApi api, long now)
        {
            if (LayerSeasoningActive == false
                || api.CompressedTexSubImage3D is null
                || IsSettling == true
                || HasRoomForOptionalUploads(_lastFrameMilliseconds, _dynamicLastRenderMilliseconds) == false)
            {
                return;
            }

            if (_seasoningPage is { } held && (_textureArrays.Contains(held) == false || held.Draining == true))
            {
                // The page went away, or is being emptied, under a pass in progress.
                if (_seasoningInUse == false && _textureArrays.Contains(held) == true)
                {
                    held.EndSeasoning(_seasoningLayer, completed: false);
                }

                _seasoningPage = null;
            }

            if (now < _seasoningResumeAt || (_seasoningPage is null && now < _seasoningNextSelect))
            {
                return;
            }

            // The last callback's length without the seasoning it did.
            var budgetMilliseconds = SelectSeasoningBudgetMilliseconds(_dynamicLastRenderMilliseconds - _seasoningLastFrameMilliseconds);
            _seasoningLastFrameMilliseconds = 0;
            if (budgetMilliseconds < 0.25)
            {
                return;
            }

            var started = Stopwatch.GetTimestamp();
            var budgetTicks = (long)(budgetMilliseconds * Stopwatch.Frequency / 1000);
            var slowTicks = (long)(LayerSeasoningSlowCallMilliseconds * Stopwatch.Frequency / 1000);
            var block = GCHandle.Alloc(s_seasoningBlock, GCHandleType.Pinned);
            var calls = 0;
            try
            {
                while (Stopwatch.GetTimestamp() - started < budgetTicks)
                {
                    if (_seasoningPage is null
                        && SelectSeasoningLayer(out var bytesLeft) == false
                        && (bytesLeft == false || SelectInUseSeasoningLayer() == false))
                    {
                        if (calls == 0)
                        {
                            // Nothing to do: look again in a second.
                            _seasoningNextSelect = now + Stopwatch.Frequency;
                        }

                        break;
                    }

                    var page = _seasoningPage!;
                    var shape = page.Shape;
                    if (_seasoningInUse == true && page.IsOccupant(_seasoningLayer, _seasoningOccupant) == false)
                    {
                        // The texture left the layer between two frames of its pass: these blocks are no longer its.
                        _seasoningPage = null;
                        continue;
                    }

                    // A free layer gets a block of zeros; a layer in use gets its own first block of the level
                    // again, which leaves it as it is.
                    var source = _seasoningInUse == true
                        ? GCHandle.Alloc(page.FirstBlocks, GCHandleType.Pinned)
                        : block;
                    long callTicks;
                    try
                    {
                        BindBaseArrayForUpload(api, page.Handle);
                        var callStarted = Stopwatch.GetTimestamp();
                        api.CompressedTexSubImage3D(
                            OpenGlApi.Texture2DArray,
                            _seasoningLevel,
                            0,
                            0,
                            _seasoningLayer,
                            Math.Min(4, Math.Max(1, shape.Width >> _seasoningLevel)),
                            Math.Min(4, Math.Max(1, shape.Height >> _seasoningLevel)),
                            1,
                            shape.InternalFormat,
                            SeasoningBlockBytes(shape.InternalFormat),
                            source.AddrOfPinnedObject()
                                + (_seasoningInUse == true ? page.FirstBlockOffset(_seasoningLayer, _seasoningLevel) : 0));
                        callTicks = Stopwatch.GetTimestamp() - callStarted;
                    }
                    finally
                    {
                        if (_seasoningInUse == true)
                        {
                            source.Free();
                        }
                    }

                    calls++;
                    _seasoningCalls++;
                    _seasoningTicks += callTicks;
                    if (++_seasoningLevel >= shape.Levels)
                    {
                        var seasonedBefore = page.SeasonedLayers;
                        if (_seasoningInUse == true)
                        {
                            page.CountInUseWrite(_seasoningLayer);
                            _seasoningInUsePasses++;
                        }
                        else
                        {
                            page.EndSeasoning(_seasoningLayer, completed: true);
                        }

                        _seasoningPasses++;
                        _seasoningLayersSeasoned += page.SeasonedLayers - seasonedBefore;
                        _seasoningPage = null;
                    }

                    if (calls == 1)
                    {
                        _seasoningFirstCallTicks += callTicks;
                    }

                    if (callTicks >= slowTicks)
                    {
                        _seasoningSlowCalls++;
                        if (calls > 1)
                        {
                            // The first wait of a frame is for what the GPU still had to do; a later one this
                            // long means it is not keeping up with the copies either. Leave it a while.
                            _seasoningResumeAt = now + (long)(LayerSeasoningBackoffSeconds * Stopwatch.Frequency);
                            break;
                        }
                    }
                }
            }
            finally
            {
                block.Free();
            }

            if (calls > 0)
            {
                _seasoningFrames++;
                _seasoningLastFrameMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            }
        }

        /// <summary>Bytes of one 4x4 block of an array page's format.</summary>
        internal static int SeasoningBlockBytes(int internalFormat)
        {
            // DXT1 (RGB and RGBA) and RGB8 ETC2 are 8 bytes a block; the formats with a separate alpha block are 16.
            return internalFormat is 0x83F0 or 0x83F1 or WorldTextureCompressionSupport.GlCompressedRgb8Etc2 ? 8 : 16;
        }

        /// <summary>
        /// Picks the next layer to season: of the shapes short of ready seasoned layers, the one shortest of its
        /// target; within it the fullest page with unseasoned free layers. False when every shape has its reserve
        /// or the byte limit is reached.
        /// </summary>
        private bool SelectSeasoningLayer(out bool bytesLeft)
        {
            long seasonedBytes = 0;
            _seasoningShapeScratch.Clear();
            foreach (var page in _textureArrays.Pages())
            {
                seasonedBytes += page.SeasonedLayers * page.LayerBytes;
                _seasoningShapeScratch.TryGetValue(page.Shape, out var state);
                state.Ready += page.ReadySeasoned;
                if (page.HasUnseasonedFree == true
                    && page.Draining == false
                    && page.Handle != 0
                    && page.LayerBytes <= LayerSeasoningMaximumLayerBytes
                    && (state.Page is null || page.Used > state.Page.Used))
                {
                    state.Page = page;
                }

                _seasoningShapeScratch[page.Shape] = state;
            }

            bytesLeft = seasonedBytes < LayerSeasoningByteLimit;
            if (bytesLeft == false)
            {
                return false;
            }

            WorldTextureArrayPage? best = null;
            var bestShortfall = 0;
            foreach (var (shape, state) in _seasoningShapeScratch)
            {
                if (state.Page is null)
                {
                    continue;
                }

                _textureArrayShapeUploads.TryGetValue(shape, out var uploads);
                var shortfall = SelectSeasoningReadyTarget(uploads) - state.Ready;
                if (shortfall > bestShortfall)
                {
                    bestShortfall = shortfall;
                    best = state.Page;
                }
            }

            if (best is null || best.TryBeginSeasoning(out var layer, out _) == false)
            {
                return false;
            }

            _seasoningPage = best;
            _seasoningLayer = layer;
            _seasoningLevel = 0;
            _seasoningInUse = false;
            return true;
        }

        private readonly Dictionary<WorldTextureArrayClass, (int Ready, WorldTextureArrayPage? Page)> _seasoningShapeScratch = [];

        private long _seasoningInUsePasses;
        private bool _seasoningInUse;
        private int _seasoningOccupant;

        /// <summary>
        /// Picks a layer in use for a seasoning pass, once the free layers have theirs: the first block of each
        /// of its mip levels is written again with the bytes kept when the texture was uploaded, so the layer's
        /// contents do not change. A texture that leaves the scene then frees a seasoned layer, and the next one
        /// written there costs a fraction (the second write of a layer was the dearest: 5 ms against 1.4 ms for a
        /// first and 0.3 ms for a seasoned one, and a session of camera moves under a full texture budget made
        /// 1,016 of them). The pass may take several frames; it stops if the texture leaves the layer meanwhile.
        /// </summary>
        private bool SelectInUseSeasoningLayer()
        {
            WorldTextureArrayPage? best = null;
            foreach (var page in _textureArrays.Pages())
            {
                if (page.UnseasonedInUse > 0
                    && page.FirstBlocks is not null
                    && page.Draining == false
                    && page.Handle != 0
                    && page.LayerBytes <= LayerSeasoningMaximumLayerBytes
                    && (best is null || page.UnseasonedInUse > best.UnseasonedInUse))
                {
                    best = page;
                }
            }

            if (best is null || best.TryFindInUseUnseasoned(out var layer) == false)
            {
                return false;
            }

            _seasoningPage = best;
            _seasoningLayer = layer;
            _seasoningLevel = 0;
            _seasoningInUse = true;
            _seasoningOccupant = best.Occupant(layer);
            return true;
        }

        private object DescribeLayerSeasoning() => new
        {
            active = LayerSeasoningActive,
            setting = LayerSeasoning?.ToString() ?? "off",
            angleDirect3D11 = _angleDirect3D11,
            byteLimit = LayerSeasoningByteLimit,
            frames = _seasoningFrames,
            calls = _seasoningCalls,
            ms = Math.Round(_seasoningTicks * 1000.0 / Stopwatch.Frequency, 1),
            msPerCallAverage = _seasoningCalls == 0 ? 0 : Math.Round(_seasoningTicks * 1000.0 / Stopwatch.Frequency / _seasoningCalls, 3),
            // The first call of each frame, which waits for whatever the GPU was still doing.
            firstCallMsAverage = _seasoningFrames == 0 ? 0 : Math.Round(_seasoningFirstCallTicks * 1000.0 / Stopwatch.Frequency / _seasoningFrames, 3),
            laterCallMsAverage = _seasoningCalls <= _seasoningFrames
                ? 0
                : Math.Round((_seasoningTicks - _seasoningFirstCallTicks) * 1000.0 / Stopwatch.Frequency / (_seasoningCalls - _seasoningFrames), 3),
            slowCalls = _seasoningSlowCalls,
            passes = _seasoningPasses,
            // Passes over layers in use (their own first blocks written again).
            inUsePasses = _seasoningInUsePasses,
            layersSeasoned = _seasoningLayersSeasoned,
            inProgress = _seasoningPage is not null,
        };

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
            ForgetDirectTexture(page);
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

        private object DescribeSlowWrites(int kind) => new
        {
            count = _textureArraySlowWrites[kind],
            ms = Math.Round(_textureArraySlowWriteTicks[kind] * 1000.0 / System.Diagnostics.Stopwatch.Frequency, 1),
            slowestCallMs = Math.Round(_textureArraySlowCallTicks[kind] * 1000.0 / System.Diagnostics.Stopwatch.Frequency, 1),
            slowestCallWasFirstLevel = _textureArraySlowFirstLevel[kind],
            // Garbage collection pauses that ended inside these writes (the call returns into a paused runtime).
            gcPauseMs = Math.Round(_textureArraySlowGcTicks[kind] * 1000.0 / System.Diagnostics.Stopwatch.Frequency, 1),
        };

        private object[] DescribeWritesByAge()
        {
            var rows = new object[_textureArrayWritesByAge.Length];
            for (var age = 0; age < rows.Length; age++)
            {
                var ms = _textureArrayWriteTicksByAge[age] * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                rows[age] = new
                {
                    earlierWrites = age,
                    count = _textureArrayWritesByAge[age],
                    ms = Math.Round(ms, 1),
                    msAverage = _textureArrayWritesByAge[age] == 0 ? 0 : Math.Round(ms / _textureArrayWritesByAge[age], 3),
                    // Of those, writes of 16 ms or more.
                    slow = _textureArraySlowWritesByAge[age],
                    slowMs = Math.Round(_textureArraySlowWriteTicksByAge[age] * 1000.0 / System.Diagnostics.Stopwatch.Frequency, 1),
                };
            }

            return rows;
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
            // Totals to read twice: layer writes into slots never written and into slots another texture left,
            // and the share of each spent in the first mip level's call.
            freshWriteMs = Math.Round(_textureArrayFreshWriteTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency, 1),
            freshFirstLevelMs = Math.Round(_textureArrayFreshFirstLevelTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency, 1),
            reusedWriteMs = Math.Round(_textureArrayReusedWriteTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency, 1),
            reusedFirstLevelMs = Math.Round(_textureArrayReusedFirstLevelTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency, 1),
            slowWrites = new
            {
                thresholdMs = 16,
                longestMs = Math.Round(_textureArrayLongestWriteTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency, 1),
                fresh = DescribeSlowWrites(0),
                reused = DescribeSlowWrites(1),
            },
            freshWrites = _textureArrayFreshWrites,
            freshWriteMsAverage = _textureArrayFreshWrites == 0
                ? 0
                : Math.Round(_textureArrayFreshWriteTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / _textureArrayFreshWrites, 3),
            reusedWrites = _textureArrayReusedWrites,
            reusedWriteMsAverage = _textureArrayReusedWrites == 0
                ? 0
                : Math.Round(_textureArrayReusedWriteTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / _textureArrayReusedWrites, 3),
            // Layer writes by how often the layer was written before; 3 stands for three or more (seasoned).
            writesByEarlierWrites = DescribeWritesByAge(),
            // The same per page shape ("first/second/third/seasoned"), with the seasoned reserve the shape is due.
            shapeWrites = DescribeShapeWritesByAge(),
            liteMipTailSide = LiteMipTailSide,
            // Layers written past ANGLE, and the pages whose Direct3D texture is known.
            direct = new
            {
                state = OperatingSystem.IsWindows() ? DirectTextureWriter.State : "not used: not Windows",
                on = DirectTextureWrites,
                writes = _textureArrayDirectWrites,
                pages = _textureArrays.Pages().Count(static page => page.DirectTexture != IntPtr.Zero),
                lastFailure = OperatingSystem.IsWindows() ? DirectTextureWriter.LastFailure : null,
            },
            seasoning = DescribeLayerSeasoning(),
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
                    // Further whole-chain rewrites of the same layers (the fourth to seventh write of each level):
                    // whether the cost of a rewrite depends on how often the layer was written before.
                    var arrayLaterRewrites = new double[4];
                    for (var pass = 0; pass < arrayLaterRewrites.Length; pass++)
                    {
                        arrayLaterRewrites[pass] = Math.Round(WriteArray(0, levels), 3);
                        api.Finish();
                    }

                    api.BindTexture(OpenGlApi.Texture2DArray, 0);
                    api.DeleteTextures(1, ref page);

                    // The same past ANGLE: finding the texture, then eight layers seven times.
                    double directResolve = 0;
                    var directWrites = new double[7];
                    var directFinishes = new double[7];
                    if (_textureWriter is { } writer && OperatingSystem.IsWindows())
                    {
                        var shape = new WorldTextureArrayClass(Format, size, size, levels);
                        api.GenTextures(1, out var directPage);
                        BindBaseArrayForUpload(api, directPage);
                        api.TexParameteri(OpenGlApi.Texture2DArray, OpenGlApi.TextureMinFilter, OpenGlApi.LinearMipmapLinear);
                        api.TexParameteri(OpenGlApi.Texture2DArray, OpenGlApi.TextureMaxLevel, levels - 1);
                        api.TexStorage3D(OpenGlApi.Texture2DArray, levels, Format, size, size, Layers);
                        var directStarted = Stopwatch.GetTimestamp();
                        var direct = writer.Resolve(directPage, shape, Layers);
                        directResolve = Stopwatch.GetElapsedTime(directStarted).TotalMilliseconds;
                        api.Finish();
                        for (var pass = 0; direct != IntPtr.Zero && pass < directWrites.Length; pass++)
                        {
                            directStarted = Stopwatch.GetTimestamp();
                            for (var layer = 0; layer < Layers; layer++)
                            {
                                for (var level = 0; level < levels; level++)
                                {
                                    writer.Write(direct, shape, layer, level, data[level]);
                                }
                            }

                            directWrites[pass] = Math.Round(Stopwatch.GetElapsedTime(directStarted).TotalMilliseconds / Layers, 3);
                            directFinishes[pass] = Math.Round(FinishMs(), 3);
                        }

                        writer.Forget(ref direct);
                        api.BindTexture(OpenGlApi.Texture2DArray, 0);
                        api.DeleteTextures(1, ref directPage);
                    }

                    // Seasoning with next to no data: a second page gets one real write per layer, then two passes of
                    // one-block sub-image calls per level, then a real write again. If the small calls count as writes
                    // for the driver layer, that last write is as cheap as a "later rewrite" above. (Calls of no area
                    // do not: ANGLE returns from them at once, 0.002 ms a layer, and the write after costs a second
                    // write's 3.4 ms.)
                    api.GenTextures(1, out var seasonPage);
                    BindBaseArrayForUpload(api, seasonPage);
                    api.TexStorage3D(OpenGlApi.Texture2DArray, levels, Format, size, size, Layers);
                    api.Finish();
                    WriteArray(0, levels);
                    api.Finish();
                    for (var index = 0; index < 16 && (api.GetError?.Invoke() ?? 0) != 0; index++) { }
                    var emptyPasses = new double[2];
                    var emptyErrors = 0;
                    for (var pass = 0; pass < emptyPasses.Length; pass++)
                    {
                        var started = Stopwatch.GetTimestamp();
                        for (var layer = 0; layer < Layers; layer++)
                        {
                            for (var level = 0; level < levels; level++)
                            {
                                var blockSide = Math.Min(4, Math.Max(1, size >> level));
                                api.CompressedTexSubImage3D!(OpenGlApi.Texture2DArray, level, 0, 0, layer, blockSide, blockSide, 1, Format,
                                    8, handles[level].AddrOfPinnedObject());
                            }
                        }

                        emptyPasses[pass] = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds / Layers, 3);
                        api.Finish();
                        for (var index = 0; index < 16 && (api.GetError?.Invoke() ?? 0) != 0; index++)
                        {
                            emptyErrors++;
                        }
                    }

                    var afterEmpty = Math.Round(WriteArray(0, levels), 3);
                    api.Finish();
                    api.BindTexture(OpenGlApi.Texture2DArray, 0);
                    api.DeleteTextures(1, ref seasonPage);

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
                        directResolveMs = Math.Round(directResolve, 3),
                        directWritesMs = directWrites,
                        directFinishesMs = directFinishes,
                        arrayFirstMs = Math.Round(arrayFirst, 3),
                        arrayFirstFinishMs = Math.Round(arrayFirstFinish, 3),
                        arrayRewriteMs = Math.Round(arrayRewrite, 3),
                        arrayRewriteFinishMs = Math.Round(arrayRewriteFinish, 3),
                        arrayLevel0Ms = Math.Round(arrayLevel0, 3),
                        arrayLevel0FinishMs = Math.Round(arrayLevel0Finish, 3),
                        arrayTailMs = Math.Round(arrayTail, 3),
                        arrayTailFinishMs = Math.Round(arrayTailFinish, 3),
                        arrayLaterRewritesMs = arrayLaterRewrites,
                        blockWritePassesMs = emptyPasses,
                        blockWriteErrors = emptyErrors,
                        arrayWriteAfterBlockPassesMs = afterEmpty,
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
