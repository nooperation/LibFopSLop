using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using Avalonia.OpenGL;
using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Shared static-geometry arena: every static cell's packed vertices and indices live in one
    /// vertex buffer, one index buffer and one VAO instead of a VAO/VBO/IBO per cell. Cell indices
    /// are offset by the cell's vertex base at upload and the GPU-side batches carry absolute index
    /// starts, so every existing draw path (scene, shadows, water mask, highlights, land owners)
    /// draws from the arena unchanged. On ANGLE/D3D11 a VAO switch measured ~20 µs of driver work
    /// per draw, and a shared VAO is also what lets opaque static batches from different cells be
    /// sorted by material. Growth copies the old contents on the GPU (glCopyBufferSubData), so
    /// existing allocations keep their offsets; contexts without that entry point fall back to the
    /// per-cell buffers.
    /// </summary>
    public partial class WorldViewport
    {
        /// <summary>Initial arena size: 1M vertices (44 MB) and 4M indices (16 MB).</summary>
        // E4 A/B: LIBFOPSLOP_STATIC_ARENA_VERTICES overrides the initial vertex capacity (write cost vs buffer size).
        private static readonly long StaticArenaInitialVertices =
            long.TryParse(Environment.GetEnvironmentVariable("LIBFOPSLOP_STATIC_ARENA_VERTICES"), out var initialVertices) && initialVertices > 0
                ? initialVertices
                : 1L << 20;
        private const long StaticArenaInitialIndices = 4L << 20;

        /// <summary>Upper bound (16M vertices, ~700 MB); cells beyond it use their own buffers.</summary>
        private const long StaticArenaMaximumVertices = 16L << 20;
        private const long StaticArenaMaximumIndices = 64L << 20;

        private uint _staticArenaVertexArray;
        private uint _staticArenaVertexBuffer;
        private uint _staticArenaIndexBuffer;
        private WorldRangeAllocator? _staticArenaVertices;
        private WorldRangeAllocator? _staticArenaIndices;
        private int _staticArenaGrowths;
        private int _staticArenaFallbackCells;

        /// <summary>Per-pass scratch: visible opaque arena batches awaiting the material-sorted submit.</summary>
        private readonly List<DeferredStaticDraw> _deferredStaticOpaque = new(512);
        private int _deferredStaticOpaqueDraws;

        /// <summary>Within this distance, opaque static draws submit before the far band (coarse front-to-back).</summary>
        private const float DeferredStaticNearBand = 48f;

        /// <summary>
        /// One visible opaque static batch with its state-sort key. Draws sort by distance band, optional-map
        /// class, base-colour array page, then base texture, normal map and material identity: a texture change
        /// is the dominant per-draw driver cost (ANGLE re-syncs the program's samplers on any binding change),
        /// draws in one array page change only <c>uMaterialFlags</c>, and equal materials back to back skip every
        /// material uniform through the existing caches.
        /// </summary>
        private readonly record struct DeferredStaticDraw(WorldDrawBatch Batch, float Distance, int Band, int MapClass, uint ArrayPage, Guid TextureId, Guid NormalTextureId, int MaterialIdentity)
        {
            /// <summary>Arena cell batch array and position (layer-merge gap bridging); null for other draws.</summary>
            public WorldDrawBatch[]? CellBatches { get; init; }

            public int BatchIndex { get; init; } = -1;

            /// <summary>The arena cell the batch is from; null for other draws.</summary>
            public GpuStaticCell? Cell { get; init; }

            public static DeferredStaticDraw Create(WorldDrawBatch batch, float distance, uint arrayPage, int mapClass)
            {
                var material = batch.Material;
                return new DeferredStaticDraw(
                    batch,
                    distance,
                    // Layer-merge members stay in one band so a group split by distance still merges; the depth
                    // pre-pass already removes the colour-pass overdraw the band ordering was limiting.
                    batch.MergeGroup != 0 || distance - batch.BoundingRadius <= DeferredStaticNearBand ? 0 : 1,
                    mapClass,
                    arrayPage,
                    material.TextureId,
                    material.NormalTextureId,
                    System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(material));
            }

            public static int Compare(DeferredStaticDraw left, DeferredStaticDraw right)
            {
                var order = left.Band.CompareTo(right.Band);
                if (order != 0)
                {
                    return order;
                }

                order = left.MapClass.CompareTo(right.MapClass);
                if (order != 0)
                {
                    return order;
                }

                order = left.ArrayPage.CompareTo(right.ArrayPage);
                if (order != 0)
                {
                    return order;
                }

                // Layer-merge groups: members in one page in index order, so contiguous ranges become one draw.
                // Non-members (group 0) keep the texture order below.
                order = left.Batch.MergeGroup.CompareTo(right.Batch.MergeGroup);
                if (order != 0)
                {
                    return order;
                }

                if (left.Batch.MergeGroup != 0)
                {
                    return left.Batch.DrawStartIndex.CompareTo(right.Batch.DrawStartIndex);
                }

                order = left.TextureId.CompareTo(right.TextureId);
                if (order != 0)
                {
                    return order;
                }

                order = left.NormalTextureId.CompareTo(right.NormalTextureId);
                return order != 0 ? order : left.MaterialIdentity.CompareTo(right.MaterialIdentity);
            }

            /// <summary>Overdraw A/B (opaqueOrder depth): nearest first, ignoring state.</summary>
            public static int CompareByDistance(DeferredStaticDraw left, DeferredStaticDraw right)
            {
                var order = left.Distance.CompareTo(right.Distance);
                return order != 0 ? order : Compare(left, right);
            }
        }

        // Diagnostics A/B (opaqueOrder): 0 = state sort (default), 1 = strict front-to-back. Measures what overdraw
        // costs the GPU against the extra texture changes the depth order costs the CPU.
        private int _opaqueOrderMode;

        public void SetOpaqueOrder(int mode)
        {
            EnsureUiThread();
            _opaqueOrderMode = Math.Clamp(mode, 0, 1);
            RequestNextFrameRendering();
        }

        public int OpaqueOrderMode => _opaqueOrderMode;

        // Depth pre-pass for the main view's static opaque arena batches (renderer-todo A3). London City measured
        // ~7 ms of the 12-19 ms GPU scene stage as per-pixel work and ~half the static colour cost as fragments
        // later hidden: one depth-only multi-draw (no material state) lets early-Z reject them in the colour pass.
        // LIBFOPSLOP_DEPTH_PREPASS=0 or the depthPrepass action turns it off.
        private bool _depthPrepassEnabled = Environment.GetEnvironmentVariable("LIBFOPSLOP_DEPTH_PREPASS") != "0";
        private uint _depthPrepassProgram;
        private int _depthPrepassViewProjectionLocation = -1;
        private int _depthPrepassRanges;
        private int _depthPrepassBatches;
        private int[] _depthPrepassStarts = new int[256];
        private string _depthPrepassStatus = "not created";
        private int[] _depthPrepassCounts = new int[256];
        private IntPtr[] _depthPrepassOffsets = new IntPtr[256];

        public void SetDepthPrepass(bool enabled)
        {
            EnsureUiThread();
            _depthPrepassEnabled = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Depth-only program for the static pre-pass. It must reproduce the world vertex shader's
        /// <c>uViewProjection * (uModel * vec4(p, 1))</c> exactly (both declare <c>invariant gl_Position</c>).
        /// </summary>
        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetDepthPrepassShaderSources(GlProfileType profileType)
        {
            const string Body = """
                uniform mat4 uViewProjection;
                uniform mat4 uModel;
                invariant gl_Position;
                void main()
                {
                    vec4 worldPosition = uModel * vec4(aPosition, 1.0);
                    gl_Position = uViewProjection * worldPosition;
                }
                """;
            const string ModernVertex = "in vec3 aPosition;\n" + Body;
            const string CompatibilityVertex = "attribute vec3 aPosition;\n" + Body;
            const string ModernFragment = """
                out vec4 outputColor;
                void main()
                {
                    outputColor = vec4(0.0);
                }
                """;
            const string CompatibilityFragment = """
                void main()
                {
                    gl_FragColor = vec4(0.0);
                }
                """;
            var sources = new List<(string Name, string VertexShader, string FragmentShader)>
            {
                ("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + ModernVertex, "#version 300 es\nprecision highp float;\nprecision highp int;\n" + ModernFragment),
                ("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + CompatibilityVertex, "#version 100\nprecision mediump float;\n" + CompatibilityFragment),
            };
            if (profileType != GlProfileType.OpenGLES)
            {
                sources.Add(("GLSL 1.50", "#version 150\n" + ModernVertex, "#version 150\n" + ModernFragment));
                sources.Add(("GLSL 1.20", "#version 120\n" + CompatibilityVertex, "#version 120\n" + CompatibilityFragment));
            }

            return sources;
        }

        private void CreateDepthPrepassResources(OpenGlApi api, GlProfileType profileType)
        {
            if (api.PolygonOffset is null)
            {
                _depthPrepassStatus = "unavailable (no glPolygonOffset)";
                return;
            }

            var errors = new List<string>();
            foreach (var sources in GetDepthPrepassShaderSources(profileType))
            {
                try
                {
                    _depthPrepassProgram = CreateLinkedProgram(api, sources.VertexShader, sources.FragmentShader);
                    _depthPrepassStatus = sources.Name;
                    break;
                }
                catch (NotSupportedException exception)
                {
                    errors.Add($"{sources.Name}: {exception.Message}");
                }
            }

            if (_depthPrepassProgram == 0)
            {
                _depthPrepassStatus = "unavailable";
                Trace.TraceWarning($"Depth pre-pass shader unavailable. {string.Join(" | ", errors)}");
                return;
            }

            _depthPrepassViewProjectionLocation = api.GetUniformLocation(_depthPrepassProgram, "uViewProjection");
            api.UseProgram(_depthPrepassProgram);
            // Arena batches carry world-space vertices (identity model), as IsMultiDrawable requires.
            api.UniformMatrix4fv(api.GetUniformLocation(_depthPrepassProgram, "uModel"), 1, false, MatrixToOpenGlColumnMajor(Matrix4x4.Identity));
            api.UseProgram(_program);
        }

        private void DeleteDepthPrepassResources(OpenGlApi api)
        {
            if (_depthPrepassProgram != 0)
            {
                api.DeleteProgram(_depthPrepassProgram);
                _depthPrepassProgram = 0;
            }
        }

        /// <summary>
        /// Lays down depth for the visible opaque arena batches before their colour pass. Only batches whose
        /// fragment shader cannot discard (alpha mode opaque; terrain, water and model-transform batches are not
        /// multi-drawable) take part, every range is back-face culled (the colour pass culls the same faces or
        /// fewer), and a one-unit polygon offset keeps the pre-pass depth just behind the colour pass's, so LEQUAL
        /// always accepts the same surface even if a driver rounds the two programs differently.
        /// </summary>
        private void DrawStaticDepthPrepass(OpenGlApi api, ReadOnlySpan<DeferredStaticDraw> draws, Matrix4x4 viewProjection)
        {
            if (_depthPrepassProgram == 0 || api.PolygonOffset is not { } polygonOffset)
            {
                return;
            }

            var count = 0;
            for (var index = 0; index < draws.Length; index++)
            {
                var batch = draws[index].Batch;
                if (batch.Material.AlphaMode != WorldAlphaMode.Opaque || IsMultiDrawable(batch) == false || batch.IndexCount <= 0)
                {
                    continue;
                }

                if (count == _depthPrepassCounts.Length)
                {
                    Array.Resize(ref _depthPrepassCounts, count * 2);
                    Array.Resize(ref _depthPrepassStarts, count * 2);
                    Array.Resize(ref _depthPrepassOffsets, count * 2);
                }

                _depthPrepassStarts[count] = batch.DrawStartIndex;
                _depthPrepassCounts[count] = batch.IndexCount;
                count++;
            }

            _depthPrepassBatches = count;
            if (count == 0)
            {
                _depthPrepassRanges = 0;
                return;
            }

            // Depth-only draws need no state between batches, so order is free: sort by index start and merge
            // ranges that touch. A cell's batches sit back to back in the arena, so ~1,800 batches collapse to a
            // few hundred ranges (ANGLE's D3D11 multi-draw still issues one DrawIndexed per range).
            var ranges = CoalesceIndexRanges(_depthPrepassStarts, _depthPrepassCounts, count);
            for (var index = 0; index < ranges; index++)
            {
                _depthPrepassOffsets[index] = new IntPtr((long)_depthPrepassStarts[index] * sizeof(uint));
            }

            _depthPrepassRanges = ranges;
            count = ranges;

            SetGpuScenePart(api, GpuScenePart.StaticDepth);
            api.UseProgram(_depthPrepassProgram);
            api.UniformMatrix4fv(_depthPrepassViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.BindVertexArray(_staticArenaVertexArray);
            SetDepthMask(api, true);
            SetCullFace(api, true);
            api.ColorMask(false, false, false, false);
            api.Enable(OpenGlApi.PolygonOffsetFill);
            polygonOffset(1f, 1f);
            api.MultiDrawElements(OpenGlApi.Triangles, _depthPrepassCounts, OpenGlApi.UnsignedInt, _depthPrepassOffsets, count);
            api.Disable(OpenGlApi.PolygonOffsetFill);
            RestoreSceneColorMask(api);
            api.UseProgram(_program);
        }

        // Depth pre-pass for alpha-masked static batches (tree leaves, fences, plant cards). They cannot join the
        // multi-draw above because each needs its texture for the cutoff, so they are drawn one by one with the
        // shadow program, which samples only the base texture's alpha. Leaf cards stack tens of layers deep in
        // build order; with their depth laid down first the colour pass shades one layer instead of every layer
        // that happens to be nearer than the ones drawn before it. LIBFOPSLOP_MASKED_DEPTH_PREPASS=0 or the
        // depthPrepass action (masked=false) turns it off.
        private bool _maskedDepthPrepassEnabled = Environment.GetEnvironmentVariable("LIBFOPSLOP_MASKED_DEPTH_PREPASS") != "0";
        private int _maskedDepthPrepassBatches;

        /// <summary>
        /// Added to a masked batch's cutoff in the pre-pass, so depth is only written where the colour pass is
        /// certain to keep the fragment (it tests the same texel against the plain cutoff, less 1/512 for legacy
        /// materials). A fragment between the two cutoffs is simply shaded without pre-laid depth, as before.
        /// </summary>
        internal const float MaskedDepthPrepassCutoffMargin = 0.02f;

        public void SetMaskedDepthPrepass(bool enabled)
        {
            EnsureUiThread();
            _maskedDepthPrepassEnabled = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// True when a masked arena batch may take part in the masked pre-pass: world-space vertices, and a face
        /// alpha that cannot raise the tested alpha above the texture's (the pre-pass multiplies them in, the
        /// legacy colour path tests the texture alone).
        /// </summary>
        internal static bool IsMaskedDepthPrepassBatch(WorldDrawBatch batch)
        {
            return batch.Material.AlphaMode == WorldAlphaMode.Mask
                && batch.IndexCount > 0
                && IsMultiDrawable(batch) == true
                && batch.Material.Color.W <= 1f
                && batch.Material.AlphaCutoff > 0f
                && batch.Material.AlphaCutoff + MaskedDepthPrepassCutoffMargin < 1f;
        }

        private void DrawStaticMaskedDepthPrepass(OpenGlApi api, ReadOnlySpan<DeferredStaticDraw> draws, Matrix4x4 viewProjection)
        {
            if (_shadowProgram == 0 || api.PolygonOffset is not { } polygonOffset)
            {
                return;
            }

            var count = 0;
            for (var index = 0; index < draws.Length; index++)
            {
                var batch = draws[index].Batch;
                if (IsMaskedDepthPrepassBatch(batch) == false)
                {
                    continue;
                }

                if (count == 0)
                {
                    SetGpuScenePart(api, GpuScenePart.MaskedDepth);
                    api.UseProgram(_shadowProgram);
                    api.UniformMatrix4fv(_shadowViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
                    api.BindVertexArray(_staticArenaVertexArray);
                    SetDepthMask(api, true);
                    api.ColorMask(false, false, false, false);
                    api.Enable(OpenGlApi.PolygonOffsetFill);
                    polygonOffset(1f, 1f);
                }

                SetShadowBatchState(api, batch, maskCutoffMargin: MaskedDepthPrepassCutoffMargin);
                api.DrawElements(OpenGlApi.Triangles, batch.IndexCount, OpenGlApi.UnsignedInt, new IntPtr((long)batch.DrawStartIndex * sizeof(uint)));
                count++;
            }

            _maskedDepthPrepassBatches = count;
            if (count == 0)
            {
                return;
            }

            api.Disable(OpenGlApi.PolygonOffsetFill);
            RestoreSceneColorMask(api);
            SetCullFace(api, true);
            api.UseProgram(_program);
        }

        /// <summary>
        /// Sorts index ranges by start and merges ranges that touch or overlap, in place. Returns the merged count;
        /// the first entries of both arrays then hold the merged starts and lengths.
        /// </summary>
        internal static int CoalesceIndexRanges(int[] starts, int[] counts, int count)
        {
            if (count <= 0)
            {
                return 0;
            }

            Array.Sort(starts, counts, 0, count);
            var ranges = 0;
            var start = starts[0];
            var length = counts[0];
            for (var index = 1; index < count; index++)
            {
                var nextStart = starts[index];
                if (nextStart <= start + length)
                {
                    length = Math.Max(length, nextStart + counts[index] - start);
                    continue;
                }

                starts[ranges] = start;
                counts[ranges] = length;
                ranges++;
                start = nextStart;
                length = counts[index];
            }

            starts[ranges] = start;
            counts[ranges] = length;
            return ranges + 1;
        }

        // Diagnostics only (opaqueStaticExperiment): bounds what a depth pre-pass could save; see DrawDeferredStaticOpaque.
        private int _opaqueStaticExperiment;

        public void SetOpaqueStaticExperiment(int mode)
        {
            EnsureUiThread();
            _opaqueStaticExperiment = Math.Clamp(mode, 0, 8);
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics (<c>opaqueStaticExperiment</c> modes 4 and 5): after the colour pass, the opaque arena
        /// batches once more, every fragment rejected by depth and colour writes off, timed as the StaticDepth part
        /// (the experiment modes run without the pre-pass). Mode 2 does this with the colour programs and their
        /// per-batch state; these two take that apart:
        /// <list type="bullet">
        /// <item>4: the colour program that happens to be bound, the ranges coalesced as in the pre-pass. What
        /// the colour vertex stage costs over the depth-only one, without any state change between draws.</item>
        /// <item>5: the depth-only program, one draw per batch. What the number of draws costs.</item>
        /// <item>6 to 8: coalesced ranges with a vertex stage probe program (WorldViewport.VertexStageProbe.cs).</item>
        /// </list>
        /// </summary>
        private void DrawStaticOpaqueExperimentRedraw(OpenGlApi api, ReadOnlySpan<DeferredStaticDraw> draws, Matrix4x4 viewProjection, int mode)
        {
            if (_depthPrepassProgram == 0)
            {
                return;
            }

            var count = 0;
            for (var index = 0; index < draws.Length; index++)
            {
                var batch = draws[index].Batch;
                if (batch.Material.AlphaMode != WorldAlphaMode.Opaque || IsMultiDrawable(batch) == false || batch.IndexCount <= 0)
                {
                    continue;
                }

                if (count == _depthPrepassCounts.Length)
                {
                    Array.Resize(ref _depthPrepassCounts, count * 2);
                    Array.Resize(ref _depthPrepassStarts, count * 2);
                    Array.Resize(ref _depthPrepassOffsets, count * 2);
                }

                _depthPrepassStarts[count] = batch.DrawStartIndex;
                _depthPrepassCounts[count] = batch.IndexCount;
                count++;
            }

            if (count == 0)
            {
                return;
            }

            if (mode != 5)
            {
                count = CoalesceIndexRanges(_depthPrepassStarts, _depthPrepassCounts, count);
            }

            for (var index = 0; index < count; index++)
            {
                _depthPrepassOffsets[index] = new IntPtr((long)_depthPrepassStarts[index] * sizeof(uint));
            }

            SetGpuScenePart(api, GpuScenePart.StaticDepth);
            if (mode == 5)
            {
                api.UseProgram(_depthPrepassProgram);
                api.UniformMatrix4fv(_depthPrepassViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            }
            else if (mode >= 6 && UseVertexStageProbe(api, mode, viewProjection) == false)
            {
                api.UseProgram(_program);
                return;
            }

            api.BindVertexArray(_staticArenaVertexArray);
            SetCullFace(api, true);
            api.ColorMask(false, false, false, false);
            api.DepthFunc(0x0201);
            api.MultiDrawElements(OpenGlApi.Triangles, _depthPrepassCounts, OpenGlApi.UnsignedInt, _depthPrepassOffsets, count);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            RestoreSceneColorMask(api);
            if (mode >= 5)
            {
                api.UseProgram(_program);
            }

            _depthPrepassRanges = count;
        }

        private bool _staticDrawSortEnabled = true;

        // Multi-draw of same-material arena runs (GL_ANGLE_multi_draw, looped without it).
        // LIBFOPSLOP_STATIC_MULTI_DRAW=0 or the staticMultiDraw diagnostics action turns it off.
        private bool _staticMultiDrawEnabled = Environment.GetEnvironmentVariable("LIBFOPSLOP_STATIC_MULTI_DRAW") != "0";
        private int _deferredStaticOpaqueCalls;
        private readonly List<DeferredStaticDraw> _dynamicOpaqueDraws = [];

        /// <summary>
        /// Which optional material maps a face's draw binds. Shader variants compile absent maps out, so grouping by
        /// this class ahead of the texture keeps program switches to a handful per pass. Opaque-white specular,
        /// emissive and occlusion maps count as absent, as the draw leaves them unbound (BindTexture).
        /// </summary>
        private int DrawMapClass(WorldSurfaceMaterial material)
        {
            if (_surfaceMapsUnread)
            {
                return IsBoundMap(material.PbrEmissiveTextureId) ? 4 : 0;
            }

            var specular = material.SpecularTextureId != Guid.Empty ? material.SpecularTextureId : material.PbrMetallicRoughnessTextureId;
            return (material.NormalTextureId != Guid.Empty ? 1 : 0)
                | (IsBoundMap(specular) ? 2 : 0)
                | (IsBoundMap(material.PbrEmissiveTextureId) ? 4 : 0)
                | (IsBoundMap(material.OcclusionTextureId) ? 8 : 0);
        }

        private bool IsBoundMap(Guid textureId)
        {
            return textureId != Guid.Empty
                && (_whiteMapsUnbound == false
                    || _gpuTextures.TryGetValue(textureId, out var texture) == false
                    || texture.OpaqueWhite == false);
        }

        // Diagnostics A/B (dynamicOpaqueSort): false draws dynamic/avatar opaque batches in mesh order again.
        private bool _dynamicOpaqueSortEnabled = true;

        public void SetDynamicOpaqueSort(bool enabled)
        {
            EnsureUiThread();
            _dynamicOpaqueSortEnabled = enabled;
            RequestNextFrameRendering();
        }
        private int[] _multiDrawCounts = new int[64];
        private IntPtr[] _multiDrawOffsets = new IntPtr[64];

        private void EnsureMultiDrawCapacity(int count)
        {
            if (_multiDrawCounts.Length < count)
            {
                var size = Math.Max(count, _multiDrawCounts.Length * 2);
                _multiDrawCounts = new int[size];
                _multiDrawOffsets = new IntPtr[size];
            }
        }

        /// <summary>
        /// True when everything DrawBatch sets for the batch comes from its (interned) material: arena geometry in
        /// world space, no terrain layer set or water inputs.
        /// </summary>
        private static bool IsMultiDrawable(WorldDrawBatch batch)
        {
            return batch.ModelObjectId == Guid.Empty
                && batch.RenderShift == Vector3.Zero
                && batch.IsTerrain == false
                && batch.Material.IsWater == false;
        }

        // Layer merging (renderer-todo "next submission lever" 3): a contiguous run of arena batches from one merge group
        // (materials equal except the base texture) whose textures share an array page goes out as one draw; each
        // member's layer rides in uMergeLayers0-7 and the vertex's slot byte picks it. LIBFOPSLOP_STATIC_LAYER_MERGE=0
        // (no slots built) or the staticLayerMerge action (draw side only) turns it off.
        private bool _staticLayerMergeEnabled = WorldMeshBuilder.StaticLayerMergeEnabled && s_normalComponents == 4;
        private bool _layerMergedDraw;
        private int _layerMergedDraws;
        private int _layerMergedMembers;
        private int _lastLayerMergedDraws;
        private int _lastLayerMergedMembers;

        public void SetStaticLayerMerge(bool enabled)
        {
            EnsureUiThread();
            _staticLayerMergeEnabled = enabled && s_normalComponents == 4;
            RequestNextFrameRendering();
        }

        private readonly List<WorldDrawBatch> _layerMergeMembers = [];
        private int _layerMergeBridged;
        private int _lastLayerMergeBridged;

        /// <summary>
        /// Main view: true when the batches strictly between two members of one merge group (culled members; the
        /// group is contiguous in the cell's index range) all have their base texture in <paramref name="page"/> and
        /// lie within the draw distance, so the run can include them. Off-screen geometry is clipped and sub-pixel
        /// geometry costs a few vertices, both less than a separate draw. Bridged batches are appended to
        /// <see cref="_layerMergeMembers"/>.
        /// </summary>
        private bool TryBridgeLayerMergeGap(WorldDrawBatch[] cellBatches, int fromIndex, int toIndex, int group, uint page, Vector3 eye, float drawDistance)
        {
            if (fromIndex < 0 || toIndex <= fromIndex + 1 || toIndex >= cellBatches.Length || toIndex - fromIndex > WorldMeshBuilder.StaticLayerMergeSlots)
            {
                return false;
            }

            for (var index = fromIndex + 1; index < toIndex; index++)
            {
                var gap = cellBatches[index];
                if (gap.MergeGroup != group
                    || TryGetBaseTexture(gap.Material.TextureId, out var texture) == false
                    || texture.ArrayPage is not { } texturePage
                    || texturePage.Handle != page
                    || Vector3.Distance(gap.SortCenter, eye) - gap.BoundingRadius > drawDistance)
                {
                    return false;
                }
            }

            for (var index = fromIndex + 1; index < toIndex; index++)
            {
                _layerMergeMembers.Add(cellBatches[index]);
            }

            _layerMergeBridged += toIndex - fromIndex - 1;
            return true;
        }

        /// <summary>
        /// Loads the merge-layer uniforms for a run of one merge group in one array page (<see cref="_layerMergeMembers"/>);
        /// false (draw them one by one) when a member's texture is no longer in that page or the UV checker replaces
        /// base textures.
        /// </summary>
        private bool PrepareLayerMerge(OpenGlApi api, List<WorldDrawBatch> members, uint page)
        {
            if (DebugUvChecker == true || _worldOverrideHandle != 0)
            {
                return false;
            }

            Span<float> layers = stackalloc float[WorldMeshBuilder.StaticLayerMergeSlots];
            layers.Clear();
            var rows = 0u;
            foreach (var batch in members)
            {
                if ((uint)batch.MergeSlot >= (uint)WorldMeshBuilder.StaticLayerMergeSlots
                    || TryGetBaseTexture(batch.Material.TextureId, out var texture) == false
                    || texture.ArrayPage is not { } texturePage
                    || texturePage.Handle != page)
                {
                    return false;
                }

                layers[batch.MergeSlot] = texture.ArrayLayer;
                rows |= 1u << (batch.MergeSlot >> 2);
            }

            // Only the members' own textures were checked above; mark them used like BindTexture does.
            foreach (var member in members)
            {
                if (_gpuTextures.TryGetValue(member.Material.TextureId, out var texture) == true)
                {
                    texture.LastAccess = ++_textureAccessSequence;
                }
            }

            for (var row = 0; row < 8; row++)
            {
                if ((rows & (1u << row)) != 0)
                {
                    var offset = row * 4;
                    SetMaterialUniform4f(
                        api,
                        MaterialUniformSlot.MergeLayers0 + row,
                        _mergeLayersLocations[row],
                        layers[offset],
                        layers[offset + 1],
                        layers[offset + 2],
                        layers[offset + 3]);
                }
            }

            _layerMergedDraws++;
            _layerMergedMembers += members.Count;
            return true;
        }

        /// <summary>Diagnostics A/B: false submits every sorted arena batch with its own glDrawElements.</summary>
        public void SetStaticMultiDraw(bool enabled)
        {
            EnsureUiThread();
            _staticMultiDrawEnabled = enabled;
            RequestNextFrameRendering();
        }

        // A/B switch: false uploads new cells into their own buffers again (existing arena cells stay).
        private bool _staticArenaUploadsEnabled = true;

        private readonly ArenaUploadSplit _arenaUploadSplit = new();

        // Written through a buffer of their own size and copied on the GPU. That works only for an arena that was drawn from
        // before it was filled (MoveArena); without that ANGLE does it in memory of the processor and stalls the next draw, as
        // measured on 2026-12-15. Written directly, every range takes the whole arena through a second copy.
        private void WriteArenaRange(OpenGlApi api, uint arenaBuffer, long offsetBytes, long lengthBytes, IntPtr data)
        {
            // The copy-write target leaves the VAO's element binding and ARRAY_BUFFER untouched.
            api.BindBuffer(OpenGlApi.CopyWriteBuffer, arenaBuffer);
            if (_stagedArenaWrites == true && lengthBytes > 0 && api.CopyBufferSubData is { } copy)
            {
                api.GenBuffers(1, out var staging);
                api.BindBuffer(OpenGlApi.CopyReadBuffer, staging);
                api.BufferData(OpenGlApi.CopyReadBuffer, new IntPtr(lengthBytes), data, OpenGlApi.StaticDraw);
                copy(OpenGlApi.CopyReadBuffer, OpenGlApi.CopyWriteBuffer, IntPtr.Zero, new IntPtr(offsetBytes), new IntPtr(lengthBytes));
                api.BindBuffer(OpenGlApi.CopyReadBuffer, 0);
                api.DeleteBuffers(1, ref staging);
            }
            else
            {
                api.BufferSubData(OpenGlApi.CopyWriteBuffer, new IntPtr(offsetBytes), new IntPtr(lengthBytes), data);
            }

            (arenaBuffer == _staticArenaVertexBuffer || arenaBuffer == _staticArenaIndexBuffer ? _staticArenaSettling : _remoteArenaSettling).Written(leavesCopy: _stagedArenaWrites == false);
        }

        /// <summary>Where arena cell uploads spend their time: vertex BufferSubData, CPU index offset, index BufferSubData.</summary>
        private sealed class ArenaUploadSplit
        {
            private readonly double[] _total = new double[3];
            private readonly double[] _max = new double[3];
            private long _count;

            // Which upload (1-based) took the longest vertex write, its size, and how many writes exceeded 50 ms:
            // tells a one-time first-write cost from recurring stalls.
            private long _vertexMaxOrdinal;
            private long _vertexMaxBytes;
            private long _vertexSpikes;

            public void Add(double vertexMs, double offsetMs, double indexMs, long vertexBytes)
            {
                _count++;
                if (vertexMs > _max[0])
                {
                    _vertexMaxOrdinal = _count;
                    _vertexMaxBytes = vertexBytes;
                }

                if (vertexMs > 50)
                {
                    _vertexSpikes++;
                }

                Span<double> values = [vertexMs, offsetMs, indexMs];
                for (var index = 0; index < 3; index++)
                {
                    _total[index] += values[index];
                    _max[index] = Math.Max(_max[index], values[index]);
                }
            }

            public object Describe() => new
            {
                count = _count,
                vertexSubDataAverageMs = _count == 0 ? 0 : Math.Round(_total[0] / _count, 2),
                vertexSubDataMaxMs = Math.Round(_max[0], 2),
                vertexSubDataMaxOrdinal = _vertexMaxOrdinal,
                vertexSubDataMaxBytes = _vertexMaxBytes,
                vertexSubDataOver50Ms = _vertexSpikes,
                indexOffsetAverageMs = _count == 0 ? 0 : Math.Round(_total[1] / _count, 2),
                indexOffsetMaxMs = Math.Round(_max[1], 2),
                indexSubDataAverageMs = _count == 0 ? 0 : Math.Round(_total[2] / _count, 2),
                indexSubDataMaxMs = Math.Round(_max[2], 2),
            };
        }

        public void SetStaticArenaUploads(bool enabled)
        {
            _staticArenaUploadsEnabled = enabled;
        }

        /// <summary>Diagnostics A/B: false submits arena cells cell by cell instead of texture-sorted.</summary>
        public void SetStaticDrawSort(bool enabled)
        {
            EnsureUiThread();
            _staticDrawSortEnabled = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>Diagnostics for /status: arena occupancy, fragmentation and growth count.</summary>
        private object DescribeStaticArena()
        {
            return new
            {
                enabled = _staticArenaVertexArray != 0,
                vertexCapacity = _staticArenaVertices?.Capacity ?? 0,
                verticesUsed = _staticArenaVertices?.Used ?? 0,
                vertexFreeRanges = _staticArenaVertices?.FreeRangeCount ?? 0,
                indexCapacity = _staticArenaIndices?.Capacity ?? 0,
                indicesUsed = _staticArenaIndices?.Used ?? 0,
                indexFreeRanges = _staticArenaIndices?.FreeRangeCount ?? 0,
                growths = _staticArenaGrowths,
                fallbackCells = _staticArenaFallbackCells,
                lastSortedOpaqueDraws = _deferredStaticOpaqueDraws,
                lastSortedOpaqueCalls = _deferredStaticOpaqueCalls,
                depthPrepass = _depthPrepassEnabled,
                depthPrepassProgram = _depthPrepassStatus,
                lastDepthPrepassBatches = _depthPrepassBatches,
                lastDepthPrepassRanges = _depthPrepassRanges,
                maskedDepthPrepass = _maskedDepthPrepassEnabled,
                lastMaskedDepthPrepassBatches = _maskedDepthPrepassBatches,
                multiDraw = _staticMultiDrawEnabled,
                layerMerge = _staticLayerMergeEnabled,
                lastLayerMergedDraws = _lastLayerMergedDraws,
                lastLayerMergedMembers = _lastLayerMergedMembers,
                lastLayerMergeBridged = _lastLayerMergeBridged,
                joined = DescribeMaterialTable(),
                multiDrawExtension = _multiDrawStatus,
                uploadSplit = _arenaUploadSplit.Describe(),
                cellPatch = _staticCellPatchEnabled,
                cellPatches = _staticCellPatches,
                cellPatchVertexBytes = _staticCellPatchVertexBytes,
                cellPatchSkippedBytes = _staticCellPatchSkippedBytes,
                verify = _staticArenaVerifyResult,
            };
        }

        private bool TryUploadStaticCellToArena(OpenGlApi api, PreparedStaticCell part, out GpuStaticCell cell)
        {
            cell = null!;
            var indexCount = part.IndexCount;
            if (_staticArenaUploadsEnabled == false
                || api.CopyBufferSubData is null
                || part.VertexDataLength <= 0
                || indexCount <= 0
                || part.VertexDataLength % VertexStride != 0)
            {
                return false;
            }

            var vertexCount = part.VertexDataLength / VertexStride;
            if (TryAllocateStaticArena(api, vertexCount, indexCount, out var vertexStart, out var indexStart) == false)
            {
                _staticArenaFallbackCells++;
                return false;
            }

            var splitStart = Stopwatch.GetTimestamp();
            var vertexHandle = GCHandle.Alloc(part.VertexData, GCHandleType.Pinned);
            try
            {
                WriteArenaRange(
                    api,
                    _staticArenaVertexBuffer,
                    (long)vertexStart * VertexStride,
                    part.VertexDataLength,
                    vertexHandle.AddrOfPinnedObject());
            }
            finally
            {
                vertexHandle.Free();
            }

            var vertexDone = Stopwatch.GetTimestamp();
            var offsetDone = vertexDone;
            // The prepared indices may be shared with the CPU cell cache, so offset a pooled copy.
            var offsetIndices = ArrayPool<uint>.Shared.Rent(indexCount);
            var indexHandle = default(GCHandle);
            try
            {
                WorldVolumeMeshBuilder.OffsetIndices(part.Indices.AsSpan(0, indexCount), offsetIndices.AsSpan(0, indexCount), (uint)vertexStart);
                offsetDone = Stopwatch.GetTimestamp();
                indexHandle = GCHandle.Alloc(offsetIndices, GCHandleType.Pinned);
                WriteArenaRange(
                    api,
                    _staticArenaIndexBuffer,
                    indexStart * sizeof(uint),
                    (long)indexCount * sizeof(uint),
                    indexHandle.AddrOfPinnedObject());
            }
            finally
            {
                if (indexHandle.IsAllocated)
                {
                    indexHandle.Free();
                }

                ArrayPool<uint>.Shared.Return(offsetIndices);
            }

            var indexDone = Stopwatch.GetTimestamp();
            _arenaUploadSplit.Add(
                Stopwatch.GetElapsedTime(splitStart, vertexDone).TotalMilliseconds,
                Stopwatch.GetElapsedTime(vertexDone, offsetDone).TotalMilliseconds,
                Stopwatch.GetElapsedTime(offsetDone, indexDone).TotalMilliseconds,
                part.VertexDataLength);

            part.ReleaseVertexData();
            var batches = new WorldDrawBatch[part.Batches.Length];
            for (var index = 0; index < batches.Length; index++)
            {
                var batch = part.Batches[index];
                batches[index] = batch with { StartIndex = checked(batch.StartIndex + (int)indexStart) };
            }

            cell = new GpuStaticCell(
                part.Layout,
                batches,
                _staticArenaVertexArray,
                vertexBuffer: 0,
                indexBuffer: 0,
                indexCount,
                arenaVertexStart: vertexStart,
                arenaVertexCount: vertexCount,
                arenaIndexStart: indexStart)
            {
                BlendFaces = part.BlendFaces,
                VertexContentSerial = part.Layout.VertexContentSerial,
            };
            return true;
        }

        private bool _staticArenaVerifyRequested;
        private object? _staticArenaVerifyResult;

        /// <summary>Diagnostics: on the next frame, read every arena cell back and compare it with its CPU copy.</summary>
        public void RequestStaticArenaVerify()
        {
            EnsureUiThread();
            _staticArenaVerifyRequested = true;
        }

        /// <summary>
        /// Maps each arena cell's vertex and index ranges for reading (forces a GPU sync; diagnostics only) and
        /// compares them with the cell layout's packed vertices and arena-offset local indices. Proves the in-place
        /// cell patches and the arena moves leave exactly the CPU content on the GPU.
        /// </summary>
        private void VerifyStaticArenaIfRequested(OpenGlApi api)
        {
            if (_staticArenaVerifyRequested == false)
            {
                return;
            }

            _staticArenaVerifyRequested = false;
            if (api.MapBufferRange is null || api.UnmapBuffer is null || _staticArenaVertexBuffer == 0)
            {
                _staticArenaVerifyResult = new { error = "glMapBufferRange unavailable or no arena" };
                return;
            }

            var started = Stopwatch.GetTimestamp();
            int cells = 0, vertexMismatches = 0, indexMismatches = 0, skipped = 0, patchedCells = 0;
            long checkedBytes = 0;
            var firstMismatches = new List<object>();
            byte[] scratch = [];
            foreach (var cell in _gpuStaticCells)
            {
                if (cell.InArena == false || cell.ArenaReleased == true || cell.Layout.PackedVertices is not { } packed)
                {
                    skipped++;
                    continue;
                }

                cells++;
                if (cell.Layout.VertexBaseSerial != 0)
                {
                    patchedCells++;
                }

                var vertexBytes = (int)(cell.ArenaVertexCount * VertexStride);
                var indexBytes = cell.IndexCount * sizeof(uint);
                if (scratch.Length < Math.Max(vertexBytes, indexBytes))
                {
                    scratch = new byte[Math.Max(vertexBytes, indexBytes)];
                }

                var vertexEqual = ReadArena(_staticArenaVertexBuffer, cell.ArenaVertexStart * VertexStride, vertexBytes)
                    && packed.Length >= vertexBytes
                    && scratch.AsSpan(0, vertexBytes).SequenceEqual(packed.AsSpan(0, vertexBytes));
                var indexEqual = ReadArena(_staticArenaIndexBuffer, cell.ArenaIndexStart * sizeof(uint), indexBytes)
                    && IndicesMatch(scratch.AsSpan(0, indexBytes), cell.Layout.LocalIndices, (uint)cell.ArenaVertexStart);
                checkedBytes += vertexBytes + indexBytes;
                vertexMismatches += vertexEqual ? 0 : 1;
                indexMismatches += indexEqual ? 0 : 1;
                if ((vertexEqual == false || indexEqual == false) && firstMismatches.Count < 8)
                {
                    firstMismatches.Add(new
                    {
                        cell = cell.Layout.CellIndex,
                        vertexEqual,
                        indexEqual,
                        serial = cell.VertexContentSerial,
                        baseSerial = cell.Layout.VertexBaseSerial,
                        vertices = cell.ArenaVertexCount,
                    });
                }
            }

            _staticArenaVerifyResult = new
            {
                cells,
                patchedCells,
                skipped,
                vertexMismatches,
                indexMismatches,
                checkedMB = Math.Round(checkedBytes / (1024.0 * 1024.0), 1),
                ms = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 1),
                firstMismatches,
            };
            LibFopSLop.Avalonia.Services.DiagnosticsHub.Record("renderer", "Static arena verified.", _staticArenaVerifyResult);

            bool ReadArena(uint buffer, long offset, int length)
            {
                if (length == 0)
                {
                    return true;
                }

                api.BindBuffer(OpenGlApi.CopyReadBuffer, buffer);
                var pointer = api.MapBufferRange!(OpenGlApi.CopyReadBuffer, (IntPtr)offset, (IntPtr)length, OpenGlApi.MapReadBit);
                if (pointer == IntPtr.Zero)
                {
                    api.BindBuffer(OpenGlApi.CopyReadBuffer, 0);
                    return false;
                }

                Marshal.Copy(pointer, scratch, 0, length);
                api.UnmapBuffer!(OpenGlApi.CopyReadBuffer);
                api.BindBuffer(OpenGlApi.CopyReadBuffer, 0);
                return true;
            }

            static bool IndicesMatch(ReadOnlySpan<byte> gpu, uint[] local, uint offset)
            {
                var values = MemoryMarshal.Cast<byte, uint>(gpu);
                if (values.Length > local.Length)
                {
                    return false;
                }

                for (var index = 0; index < values.Length; index++)
                {
                    if (values[index] != local[index] + offset)
                    {
                        return false;
                    }
                }

                return true;
            }
        }

        private long _staticCellPatches;
        private long _staticCellPatchVertexBytes;
        private long _staticCellPatchSkippedBytes;
        private bool _staticCellPatchEnabled = Environment.GetEnvironmentVariable("LIBFOPSLOP_STATIC_CELL_PATCH") != "0";

        public void SetStaticCellPatch(bool enabled) => _staticCellPatchEnabled = enabled;

        /// <summary>
        /// Rewrites a rebuilt cell inside the arena range of the GPU cell it replaces when that range holds exactly the
        /// content the new assembly was diffed against (same vertex and index counts): only the differing vertex blocks
        /// and the (re-sorted) indices are written. Shared assemblies write no vertex bytes at all. The replaced cell
        /// hands its ranges over, so releasing it frees nothing.
        /// </summary>
        private bool TryPatchStaticCellInArena(OpenGlApi api, PreparedStaticCell part, GpuStaticCell replaced, out GpuStaticCell cell, out long writtenBytes)
        {
            cell = null!;
            writtenBytes = 0;
            var layout = part.Layout;
            var indexCount = part.IndexCount;
            if (_staticCellPatchEnabled == false
                || _staticArenaUploadsEnabled == false
                || replaced.ArenaReleased == true
                || layout.VertexBaseSerial == 0
                || layout.DirtyVertexRanges is null
                || replaced.VertexContentSerial != layout.VertexBaseSerial
                || part.VertexDataLength % VertexStride != 0
                || replaced.ArenaVertexCount != part.VertexDataLength / VertexStride
                || replaced.IndexCount != indexCount
                || indexCount <= 0)
            {
                return false;
            }

            var vertexStart = replaced.ArenaVertexStart;
            var indexStart = replaced.ArenaIndexStart;
            var splitStart = Stopwatch.GetTimestamp();
            var ranges = layout.DirtyVertexRanges;
            long vertexBytes = 0;
            if (ranges.Length > 0)
            {
                var vertexHandle = GCHandle.Alloc(part.VertexData, GCHandleType.Pinned);
                try
                {
                    var basePointer = vertexHandle.AddrOfPinnedObject();
                    for (var index = 0; index + 1 < ranges.Length; index += 2)
                    {
                        var rangeBytes = (long)ranges[index + 1] * VertexStride;
                        var rangeOffset = (long)ranges[index] * VertexStride;
                        WriteArenaRange(
                            api,
                            _staticArenaVertexBuffer,
                            (vertexStart * VertexStride) + rangeOffset,
                            rangeBytes,
                            basePointer + (nint)rangeOffset);
                        vertexBytes += rangeBytes;
                    }
                }
                finally
                {
                    vertexHandle.Free();
                }
            }

            var vertexDone = Stopwatch.GetTimestamp();
            var offsetDone = vertexDone;
            var offsetIndices = ArrayPool<uint>.Shared.Rent(indexCount);
            var indexHandle = default(GCHandle);
            try
            {
                WorldVolumeMeshBuilder.OffsetIndices(part.Indices.AsSpan(0, indexCount), offsetIndices.AsSpan(0, indexCount), (uint)vertexStart);
                offsetDone = Stopwatch.GetTimestamp();
                indexHandle = GCHandle.Alloc(offsetIndices, GCHandleType.Pinned);
                WriteArenaRange(
                    api,
                    _staticArenaIndexBuffer,
                    indexStart * sizeof(uint),
                    (long)indexCount * sizeof(uint),
                    indexHandle.AddrOfPinnedObject());
            }
            finally
            {
                if (indexHandle.IsAllocated)
                {
                    indexHandle.Free();
                }

                ArrayPool<uint>.Shared.Return(offsetIndices);
            }

            _arenaUploadSplit.Add(
                Stopwatch.GetElapsedTime(splitStart, vertexDone).TotalMilliseconds,
                Stopwatch.GetElapsedTime(vertexDone, offsetDone).TotalMilliseconds,
                Stopwatch.GetElapsedTime(offsetDone, Stopwatch.GetTimestamp()).TotalMilliseconds,
                (int)vertexBytes);
            part.ReleaseVertexData();
            var batches = new WorldDrawBatch[part.Batches.Length];
            for (var index = 0; index < batches.Length; index++)
            {
                var batch = part.Batches[index];
                batches[index] = batch with { StartIndex = checked(batch.StartIndex + (int)indexStart) };
            }

            // The ranges now belong to the successor; releasing the replaced cell must not free them.
            replaced.ArenaReleased = true;
            cell = new GpuStaticCell(
                layout,
                batches,
                _staticArenaVertexArray,
                vertexBuffer: 0,
                indexBuffer: 0,
                indexCount,
                arenaVertexStart: vertexStart,
                arenaVertexCount: replaced.ArenaVertexCount,
                arenaIndexStart: indexStart)
            {
                BlendFaces = part.BlendFaces,
                VertexContentSerial = layout.VertexContentSerial,
            };
            _staticCellPatches++;
            _staticCellPatchVertexBytes += vertexBytes;
            _staticCellPatchSkippedBytes += part.VertexDataLength - vertexBytes;
            writtenBytes = vertexBytes + ((long)indexCount * sizeof(uint));
            return true;
        }

        private bool TryAllocateStaticArena(OpenGlApi api, long vertexCount, long indexCount, out long vertexStart, out long indexStart)
        {
            vertexStart = -1;
            indexStart = -1;
            if (vertexCount > StaticArenaMaximumVertices || indexCount > StaticArenaMaximumIndices)
            {
                return false;
            }

            if (_staticArenaVertexArray == 0)
            {
                CreateStaticArena(
                    api,
                    Math.Max(StaticArenaInitialVertices, vertexCount),
                    Math.Max(StaticArenaInitialIndices, indexCount));
            }

            var vertices = _staticArenaVertices!;
            var indices = _staticArenaIndices!;
            if (vertices.TryAllocate(vertexCount, out vertexStart) == false)
            {
                var target = Math.Min(vertices.GrowthTarget(vertexCount), StaticArenaMaximumVertices);
                if (target <= vertices.Capacity)
                {
                    return false;
                }

                GrowStaticArenaBuffer(api, OpenGlApi.ArrayBuffer, ref _staticArenaVertexBuffer, vertices.Capacity * VertexStride, target * VertexStride);
                vertices.Grow(target);
                if (vertices.TryAllocate(vertexCount, out vertexStart) == false)
                {
                    return false;
                }
            }

            if (indices.TryAllocate(indexCount, out indexStart) == false)
            {
                var target = Math.Min(indices.GrowthTarget(indexCount), StaticArenaMaximumIndices);
                if (target > indices.Capacity)
                {
                    GrowStaticArenaBuffer(api, OpenGlApi.ElementArrayBuffer, ref _staticArenaIndexBuffer, indices.Capacity * sizeof(uint), target * sizeof(uint));
                    indices.Grow(target);
                }

                if (indices.TryAllocate(indexCount, out indexStart) == false)
                {
                    vertices.Free(vertexStart, vertexCount);
                    vertexStart = -1;
                    return false;
                }
            }

            return true;
        }

        private void CreateStaticArena(OpenGlApi api, long vertexCapacity, long indexCapacity)
        {
            api.GenVertexArrays(1, out _staticArenaVertexArray);
            api.BindVertexArray(_staticArenaVertexArray);
            api.GenBuffers(1, out _staticArenaVertexBuffer);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _staticArenaVertexBuffer);
            api.BufferData(OpenGlApi.ArrayBuffer, new IntPtr(vertexCapacity * VertexStride), IntPtr.Zero, OpenGlApi.StaticDraw);
            ConfigureStaticVertexAttributes(api);
            api.GenBuffers(1, out _staticArenaIndexBuffer);
            api.BindBuffer(OpenGlApi.ElementArrayBuffer, _staticArenaIndexBuffer);
            api.BufferData(OpenGlApi.ElementArrayBuffer, new IntPtr(indexCapacity * sizeof(uint)), IntPtr.Zero, OpenGlApi.StaticDraw);
            _staticArenaFresh = true;
            _staticArenaVertices = new WorldRangeAllocator(vertexCapacity);
            _staticArenaIndices = new WorldRangeAllocator(indexCapacity);
        }

        /// <summary>
        /// Replaces one arena buffer with a larger one, copying the old contents on the GPU so every
        /// live cell keeps its offsets, then re-points the arena VAO at the new buffer.
        /// </summary>
        private void GrowStaticArenaBuffer(OpenGlApi api, uint target, ref uint buffer, long oldBytes, long newBytes)
        {
            api.GenBuffers(1, out var grown);
            api.BindBuffer(OpenGlApi.CopyWriteBuffer, grown);
            api.BufferData(OpenGlApi.CopyWriteBuffer, new IntPtr(newBytes), IntPtr.Zero, OpenGlApi.StaticDraw);
            api.BindBuffer(OpenGlApi.CopyReadBuffer, buffer);
            api.CopyBufferSubData!(OpenGlApi.CopyReadBuffer, OpenGlApi.CopyWriteBuffer, IntPtr.Zero, IntPtr.Zero, new IntPtr(oldBytes));
            api.BindBuffer(OpenGlApi.CopyReadBuffer, 0);
            api.BindBuffer(OpenGlApi.CopyWriteBuffer, 0);
            var old = buffer;
            api.DeleteBuffers(1, ref old);
            buffer = grown;

            api.BindVertexArray(_staticArenaVertexArray);
            if (target == OpenGlApi.ArrayBuffer)
            {
                // Attribute pointers capture the ARRAY_BUFFER bound when they are specified.
                api.BindBuffer(OpenGlApi.ArrayBuffer, grown);
                ConfigureStaticVertexAttributes(api);
                // The sorted-alpha and joined-draw VAOs point at the same vertex buffer.
                _sortedBlendVertexArrayStale = true;
                _materialTableVertexArrayStale = true;
            }
            else
            {
                // The element buffer binding is VAO state.
                api.BindBuffer(OpenGlApi.ElementArrayBuffer, grown);
            }

            _staticArenaGrowths++;
            _staticArenaFresh = true;
        }

        private void FreeStaticArenaCell(GpuStaticCell cell)
        {
            if (cell.ArenaReleased == true)
            {
                return;
            }

            cell.ArenaReleased = true;
            ForgetCellMaterials(cell);
            _staticArenaVertices?.Free(cell.ArenaVertexStart, cell.ArenaVertexCount);
            _staticArenaIndices?.Free(cell.ArenaIndexStart, cell.IndexCount);
        }

        private void DeleteStaticArena(OpenGlApi api)
        {
            if (_staticArenaVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _staticArenaVertexArray);
            }

            if (_staticArenaVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _staticArenaVertexBuffer);
            }

            if (_staticArenaIndexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _staticArenaIndexBuffer);
            }

            DeleteSortedBlendResources(api);
            DeleteMaterialTable(api);
            ResetStaticArenaHandles();
        }

        private void ResetStaticArenaHandles()
        {
            _staticArenaVertexArray = 0;
            _staticArenaVertexBuffer = 0;
            _staticArenaIndexBuffer = 0;
            _staticArenaVertices = null;
            _staticArenaIndices = null;
            ResetSortedBlendHandles();
            ResetMaterialTableHandles();
        }
    }
}
