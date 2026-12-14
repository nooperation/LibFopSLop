using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// In-world debug beacons: the cross hair, 50 m vertical line and 0.1 m cube that the official
    /// viewer draws from LLViewerObjectList::renderObjectBeacons (llglsandbox.cpp:706-796). The
    /// pathfinding floaters and the Beacons floater categories feed the same list. Geometry is
    /// rebuilt each frame as camera-facing ribbons so the line width stays in screen pixels.
    /// </summary>
    public sealed partial class WorldViewport
    {
        private sealed record DebugBeaconEntry(
            WorldDebugBeacon Beacon,
            long ExpiresAt,
            WorldDebugBeaconSource Source);
        private readonly record struct DebugBeaconDrawGroup(
            Vector4 Color,
            int FirstVertex,
            int VertexCount,
            bool DepthTest);

        /// <summary>
        /// One colour/depth bucket. Beacons share the same few category colours, so merging their
        /// ribbons into one draw call keeps a 700-object "Scripted" view at a handful of draws
        /// instead of 1,400.
        /// </summary>
        private sealed class BeaconVertexBuilder
        {
            public Vector4 Color;
            public bool DepthTest;
            public readonly List<float> Vertices = [];
        }

        private const int MaximumRenderedBeacons = 256;
        private readonly List<(DebugBeaconEntry Entry, float Distance)> _debugBeaconCandidates = [];
        private readonly List<DebugBeaconEntry> _debugBeacons = [];
        private readonly List<WorldDebugBeaconSegment> _debugBeaconSegments = [];
        private readonly List<DebugBeaconDrawGroup> _debugBeaconGroups = [];
        private readonly List<float> _debugBeaconVertexScratch = [];
        private readonly List<BeaconVertexBuilder> _debugBeaconBuilderPool = [];
        private readonly Dictionary<ulong, BeaconVertexBuilder> _debugBeaconBuilderIndex = [];
        private int _debugBeaconBuildersUsed;
        private float[] _debugBeaconVertexData = [];
        private uint _debugBeaconVertexArray;
        private uint _debugBeaconVertexBuffer;
        private long _debugBeaconLastPrune;
        private int _debugBeaconLastVertexCount;
        private int _debugBeaconLastGroupCount;
        private int _debugBeaconActiveCount;
        private int _debugBeaconCulledByDistance;
        private int _debugBeaconCulledByFrustum;
        private int _debugBeaconRenderedCount;
        private int _debugBeaconDroppedCount;
        private double _debugBeaconBuildMilliseconds;
        private double _debugBeaconDrawMilliseconds;
        private Vector3 _debugBeaconLastMin;
        private Vector3 _debugBeaconLastMax;
        private Vector2 _debugBeaconCrispNdcMin;
        private Vector2 _debugBeaconCrispNdcMax;

        /// <summary>Number of beacons that have not expired, for diagnostics.</summary>
        internal int DebugBeaconCount => Volatile.Read(ref _debugBeaconActiveCount);

        /// <summary>Diagnostics: vertices uploaded for the last beacon draw.</summary>
        internal int DebugBeaconVertexCount => _debugBeaconLastVertexCount;

        /// <summary>Diagnostics: draw calls issued for the last beacon draw (one per colour/pass).</summary>
        internal int DebugBeaconDrawGroupCount => _debugBeaconLastGroupCount;

        /// <summary>Diagnostics: CPU milliseconds spent building beacon ribbons.</summary>
        internal double DebugBeaconBuildMilliseconds => _debugBeaconBuildMilliseconds;

        /// <summary>Diagnostics: CPU milliseconds spent uploading and drawing beacon ribbons.</summary>
        internal double DebugBeaconDrawMilliseconds => _debugBeaconDrawMilliseconds;

        internal int DebugBeaconCulledByDistance => _debugBeaconCulledByDistance;

        internal int DebugBeaconCulledByFrustum => _debugBeaconCulledByFrustum;

        internal int DebugBeaconRenderedCount => _debugBeaconRenderedCount;

        internal int DebugBeaconDroppedCount => _debugBeaconDroppedCount;

        /// <summary>Diagnostics: render-space bounds of the last uploaded beacon geometry.</summary>
        internal Vector3 DebugBeaconMin => _debugBeaconLastMin;

        internal Vector3 DebugBeaconMax => _debugBeaconLastMax;

        /// <summary>Diagnostics: NDC bounds of the depth-tested crisp cross.</summary>
        internal Vector2 DebugBeaconCrispNdcMin => _debugBeaconCrispNdcMin;

        internal Vector2 DebugBeaconCrispNdcMax => _debugBeaconCrispNdcMax;

        /// <summary>
        /// Adds a beacon. <paramref name="seconds"/> of zero or less keeps it until
        /// <see cref="ClearDebugBeacons"/>; otherwise it disappears after that many seconds.
        /// </summary>
        public void AddDebugBeacon(
            WorldDebugBeacon beacon,
            float seconds = 30f,
            WorldDebugBeaconSource source = WorldDebugBeaconSource.Manual)
        {
            var now = Stopwatch.GetTimestamp();
            var expiresAt = seconds <= 0f
                ? long.MaxValue
                : now + (long)Math.Clamp(seconds, 0.05f, 86400f) * Stopwatch.Frequency;
            _debugBeacons.Add(new DebugBeaconEntry(beacon, expiresAt, source));
            if (_debugBeacons.Count > 256)
            {
                _debugBeacons.RemoveAll(entry => entry.ExpiresAt <= now);
                if (_debugBeacons.Count > 256)
                {
                    _debugBeacons.RemoveRange(0, _debugBeacons.Count - 256);
                }
            }

            UpdateDebugBeaconActiveCount();
            RequestNextFrameRendering();
        }

        public void ClearDebugBeacons()
        {
            if (_debugBeacons.Count == 0)
            {
                return;
            }

            _debugBeacons.Clear();
            _debugBeaconLastVertexCount = 0;
            Volatile.Write(ref _debugBeaconActiveCount, 0);
            RequestNextFrameRendering();
        }

        /// <summary>Removes only the beacons a given producer owns.</summary>
        public void ClearDebugBeacons(WorldDebugBeaconSource source)
        {
            if (_debugBeacons.RemoveAll(entry => entry.Source == source) == 0)
            {
                return;
            }

            UpdateDebugBeaconActiveCount();
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Replaces one producer's beacons; other producers keep theirs. Used by the pathfinding
        /// window's Show beacons checkbox and the Beacons window categories.
        /// </summary>
        public void SetDebugBeacons(
            IReadOnlyList<WorldDebugBeacon> beacons,
            WorldDebugBeaconSource source = WorldDebugBeaconSource.Manual)
        {
            var removed = _debugBeacons.RemoveAll(entry => entry.Source == source);
            if (removed == 0 && beacons.Count == 0)
            {
                return;
            }

            foreach (var beacon in beacons)
            {
                _debugBeacons.Add(new DebugBeaconEntry(beacon, long.MaxValue, source));
            }

            UpdateDebugBeaconActiveCount();
            RequestNextFrameRendering();
        }

        private void UpdateDebugBeaconActiveCount()
        {
            var now = Stopwatch.GetTimestamp();
            var count = 0;
            foreach (var entry in _debugBeacons)
            {
                if (entry.ExpiresAt > now)
                {
                    count++;
                }
            }

            Volatile.Write(ref _debugBeaconActiveCount, count);
        }

        private void PruneDebugBeacons(long now)
        {
            if (now - _debugBeaconLastPrune < Stopwatch.Frequency)
            {
                return;
            }

            _debugBeaconLastPrune = now;
            _debugBeacons.RemoveAll(entry => entry.ExpiresAt <= now);
        }

        /// <summary>
        /// Draws both official passes on the scene depth buffer: the depth-disabled 25%-alpha long
        /// cross (visible through geometry) and the depth-tested crisp cross with the cube.
        /// </summary>
        private void DrawDebugBeacons(
            OpenGlApi api,
            Matrix4x4 viewProjection,
            Vector3 cameraPosition,
            int pixelHeight,
            float maximumDistance)
        {
            _debugBeaconLastVertexCount = 0;
            _debugBeaconLastGroupCount = 0;
            _debugBeaconBuildMilliseconds = 0;
            _debugBeaconDrawMilliseconds = 0;
            _debugBeaconCulledByDistance = 0;
            _debugBeaconCulledByFrustum = 0;
            _debugBeaconRenderedCount = 0;
            _debugBeaconDroppedCount = 0;
            if (_debugBeacons.Count == 0 || _selectionProgram == 0 || pixelHeight <= 0)
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            PruneDebugBeacons(now);
            UpdateDebugBeaconActiveCount();
            if (_debugBeacons.Count == 0)
            {
                return;
            }

            _debugBeaconBuilderIndex.Clear();
            _debugBeaconBuildersUsed = 0;
            var buildStart = Stopwatch.GetTimestamp();
            _debugBeaconCandidates.Clear();
            foreach (var entry in _debugBeacons)
            {
                if (entry.ExpiresAt <= now)
                {
                    continue;
                }

                var position = entry.Beacon.Position;
                var renderPosition = SecondLifeCoordinates.ToRenderPosition(position);
                // The official beacons iterate the cull result, i.e. only objects inside the draw
                // distance and frustum. Building ribbons for every observed object in a busy
                // region measured ~58 ms/frame with 761 scripted beacons.
                var distance = Vector3.Distance(renderPosition, cameraPosition);
                if (distance > maximumDistance)
                {
                    _debugBeaconCulledByDistance++;
                    continue;
                }

                var clip = Vector4.Transform(new Vector4(renderPosition, 1f), viewProjection);
                if (clip.W <= 0.01f
                    || MathF.Abs(clip.X / clip.W) > 1.3f
                    || MathF.Abs(clip.Y / clip.W) > 1.3f)
                {
                    _debugBeaconCulledByFrustum++;
                    continue;
                }

                _debugBeaconCandidates.Add((entry, distance));
            }

            // Keep the nearest markers; ribbon generation is CPU-bound, so 700 visible scripted
            // objects would otherwise cost tens of milliseconds per frame.
            _debugBeaconCandidates.Sort(static (left, right) => left.Distance.CompareTo(right.Distance));
            var rendered = Math.Min(_debugBeaconCandidates.Count, MaximumRenderedBeacons);
            for (var index = 0; index < rendered; index++)
            {
                var entry = _debugBeaconCandidates[index].Entry;
                var position = entry.Beacon.Position;
                AppendDebugBeaconPass(entry.Beacon, position, cameraPosition, pixelHeight, faint: true);
                AppendDebugBeaconPass(entry.Beacon, position, cameraPosition, pixelHeight, faint: false);
            }

            _debugBeaconRenderedCount = rendered;
            _debugBeaconDroppedCount = _debugBeaconCandidates.Count - rendered;

            // Concatenate the colour buckets into one buffer, one draw range per colour/pass.
            _debugBeaconVertexScratch.Clear();
            _debugBeaconGroups.Clear();
            for (var index = 0; index < _debugBeaconBuildersUsed; index++)
            {
                var builder = _debugBeaconBuilderPool[index];
                if (builder.Vertices.Count == 0)
                {
                    continue;
                }

                var firstVertex = _debugBeaconVertexScratch.Count / 6;
                _debugBeaconVertexScratch.AddRange(builder.Vertices);
                _debugBeaconGroups.Add(new DebugBeaconDrawGroup(
                    builder.Color,
                    firstVertex,
                    _debugBeaconVertexScratch.Count / 6 - firstVertex,
                    builder.DepthTest));
            }

            _debugBeaconBuildMilliseconds = Stopwatch.GetElapsedTime(buildStart).TotalMilliseconds;
            _debugBeaconLastGroupCount = _debugBeaconGroups.Count;
            if (_debugBeaconVertexScratch.Count == 0 || EnsureDebugBeaconResources(api) == false)
            {
                return;
            }

            var drawStart = Stopwatch.GetTimestamp();
            var floats = _debugBeaconVertexScratch;
            if (_debugBeaconVertexData.Length < floats.Count)
            {
                _debugBeaconVertexData = new float[Math.Max(floats.Count, _debugBeaconVertexData.Length * 2)];
            }

            floats.CopyTo(_debugBeaconVertexData);
            var minimum = new Vector3(float.MaxValue);
            var maximum = new Vector3(float.MinValue);
            for (var index = 0; index + 2 < floats.Count; index += 6)
            {
                var position = new Vector3(floats[index], floats[index + 1], floats[index + 2]);
                minimum = Vector3.Min(minimum, position);
                maximum = Vector3.Max(maximum, position);
            }

            _debugBeaconLastMin = floats.Count > 0 ? minimum : Vector3.Zero;
            _debugBeaconLastMax = floats.Count > 0 ? maximum : Vector3.Zero;
            _debugBeaconCrispNdcMin = new Vector2(float.MaxValue);
            _debugBeaconCrispNdcMax = new Vector2(float.MinValue);
            foreach (var group in _debugBeaconGroups)
            {
                if (group.DepthTest == false)
                {
                    continue;
                }

                for (var vertex = group.FirstVertex; vertex < group.FirstVertex + group.VertexCount; vertex++)
                {
                    var index = vertex * 6;
                    var clip = Vector4.Transform(
                        new Vector4(
                            _debugBeaconVertexData[index],
                            _debugBeaconVertexData[index + 1],
                            _debugBeaconVertexData[index + 2],
                            1f),
                        viewProjection);
                    if (clip.W <= 0.0001f)
                    {
                        continue;
                    }

                    var ndc = new Vector2(clip.X / clip.W, clip.Y / clip.W);
                    _debugBeaconCrispNdcMin = Vector2.Min(_debugBeaconCrispNdcMin, ndc);
                    _debugBeaconCrispNdcMax = Vector2.Max(_debugBeaconCrispNdcMax, ndc);
                }
            }

            api.UseProgram(_selectionProgram);
            api.UniformMatrix4fv(_selectionViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.UniformMatrix4fv(_selectionModelLocation, 1, false, MatrixToOpenGlColumnMajor(Matrix4x4.Identity));
            api.Uniform1f(_selectionThicknessLocation, 0f);
            api.Uniform1f(_selectionShellScaleLocation, 0f);
            api.BindVertexArray(_debugBeaconVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _debugBeaconVertexBuffer);
            var vertexBytes = floats.Count * sizeof(float);
            var handle = GCHandle.Alloc(_debugBeaconVertexData, GCHandleType.Pinned);
            try
            {
                api.BufferData(
                    OpenGlApi.ArrayBuffer,
                    new IntPtr(vertexBytes),
                    handle.AddrOfPinnedObject(),
                    OpenGlApi.DynamicDraw);
            }
            finally
            {
                handle.Free();
            }

            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            api.DepthMask(false);
            // Ribbons are already camera-facing, but their winding differs between the X/Y/Z cross
            // segments; force culling off directly rather than relying on the cached state helper.
            api.Disable(OpenGlApi.CullFaceCapability);
            _cullFaceEnabled = false;
            var depthTestEnabled = true;
            foreach (var group in _debugBeaconGroups)
            {
                if (group.DepthTest != depthTestEnabled)
                {
                    if (group.DepthTest)
                    {
                        api.Enable(OpenGlApi.DepthTest);
                        api.DepthFunc(OpenGlApi.LessOrEqual);
                    }
                    else
                    {
                        api.Disable(OpenGlApi.DepthTest);
                    }

                    depthTestEnabled = group.DepthTest;
                }

                api.Uniform4f(_selectionColorLocation, group.Color.X, group.Color.Y, group.Color.Z, group.Color.W);
                api.DrawArrays(OpenGlApi.Triangles, group.FirstVertex, group.VertexCount);
            }

            _debugBeaconLastVertexCount = floats.Count / 6;
            // Restore the scene state the following passes expect.
            api.Disable(OpenGlApi.Blend);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(true);
            SetCullFace(api, true);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
            _debugBeaconDrawMilliseconds = Stopwatch.GetElapsedTime(drawStart).TotalMilliseconds;
        }

        private void AppendDebugBeaconPass(
            WorldDebugBeacon beacon,
            Vector3 positionSecondLife,
            Vector3 cameraPosition,
            int pixelHeight,
            bool faint)
        {
            _debugBeaconSegments.Clear();
            WorldDebugBeaconGeometry.AppendSegments(positionSecondLife, faint, _debugBeaconSegments);
            var color = beacon.Color;
            var alpha = faint ? color.W * 0.25f : color.W;
            var builder = GetDebugBeaconBuilder(
                new Vector4(color.X, color.Y, color.Z, alpha),
                depthTest: faint == false);
            foreach (var segment in _debugBeaconSegments)
            {
                // The cross offsets are in Second Life space (Z up); convert each endpoint so the
                // 50 m line is vertical in the renderer's Y-up space too.
                WorldDebugBeaconGeometry.AppendRibbon(
                    builder.Vertices,
                    SecondLifeCoordinates.ToRenderPosition(segment.Start),
                    SecondLifeCoordinates.ToRenderPosition(segment.End),
                    cameraPosition,
                    _currentFieldOfView,
                    pixelHeight,
                    beacon.WidthPixels);
            }
        }

        private BeaconVertexBuilder GetDebugBeaconBuilder(Vector4 color, bool depthTest)
        {
            var key = PackBeaconDrawKey(color, depthTest);
            if (_debugBeaconBuilderIndex.TryGetValue(key, out var existing) == true)
            {
                return existing;
            }

            BeaconVertexBuilder builder;
            if (_debugBeaconBuildersUsed < _debugBeaconBuilderPool.Count)
            {
                builder = _debugBeaconBuilderPool[_debugBeaconBuildersUsed];
                builder.Vertices.Clear();
            }
            else
            {
                builder = new BeaconVertexBuilder();
                _debugBeaconBuilderPool.Add(builder);
            }

            builder.Color = color;
            builder.DepthTest = depthTest;
            _debugBeaconBuildersUsed++;
            _debugBeaconBuilderIndex[key] = builder;
            return builder;
        }

        private static ulong PackBeaconDrawKey(Vector4 color, bool depthTest)
        {
            static uint Channel(float value)
            {
                return (uint)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);
            }

            var packed = (Channel(color.X) << 24)
                | (Channel(color.Y) << 16)
                | (Channel(color.Z) << 8)
                | Channel(color.W);
            return ((ulong)packed << 1) | (depthTest ? 1UL : 0UL);
        }

        /// <summary>
        /// Adds the HUD labels for beacons to the name-tag batch. LLViewerObjectList::addDebugBeacon
        /// creates an LLHUDText at the beacon point with z-compare off, so the labels ignore depth
        /// like the depth-disabled faint cross. The text rasterizer is shared with hover text.
        /// </summary>
        private void CollectDebugBeaconLabels(
            OpenGlApi api,
            Vector3 cameraRender,
            Matrix4x4 viewProjection,
            int pixelWidth,
            int pixelHeight,
            float pixelScale,
            long now,
            List<NameTagDrawItem> items)
        {
            foreach (var entry in _debugBeacons)
            {
                if (entry.ExpiresAt <= now || entry.Beacon.Label.Length == 0)
                {
                    continue;
                }

                var anchor = SecondLifeCoordinates.ToRenderPosition(entry.Beacon.Position);
                var distance = Vector3.Distance(anchor, cameraRender);
                if (WorldAvatarNameTagLayout.TryProjectToScreen(
                        anchor,
                        viewProjection,
                        pixelWidth,
                        pixelHeight,
                        out var screen,
                        out var windowDepth) == false)
                {
                    continue;
                }

                var color = entry.Beacon.TextColor;
                var colorKey = (PackColorByte(color.X) << 24)
                    | (PackColorByte(color.Y) << 16)
                    | (PackColorByte(color.Z) << 8)
                    | PackColorByte(color.W);
                if (GetOrCreateHoverTextTexture(api, entry.Beacon.Label, color, colorKey, pixelScale, now) is not { } texture)
                {
                    continue;
                }

                var height = (float)Math.Max(1, texture.Height);
                var width = height * texture.Width / Math.Max(1, texture.Height);
                if (screen.X + width * 0.5f < 0
                    || screen.X - width * 0.5f > pixelWidth
                    || screen.Y - height > pixelHeight)
                {
                    continue;
                }

                items.Add(new NameTagDrawItem(
                    Guid.Empty,
                    texture.Handle,
                    screen.X - width * 0.5f,
                    screen.Y - height - 4f,
                    width,
                    height,
                    1f,
                    distance,
                    windowDepth,
                    false));
            }
        }

        private bool EnsureDebugBeaconResources(OpenGlApi api)
        {
            if (_debugBeaconVertexArray != 0)
            {
                return true;
            }

            if (_selectionProgram == 0)
            {
                return false;
            }

            api.GenVertexArrays(1, out _debugBeaconVertexArray);
            api.GenBuffers(1, out _debugBeaconVertexBuffer);
            api.BindVertexArray(_debugBeaconVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _debugBeaconVertexBuffer);
            const int stride = 6 * sizeof(float);
            api.EnableVertexAttribArray(0);
            api.VertexAttribPointer(0, 3, OpenGlApi.Float, false, stride, IntPtr.Zero);
            api.EnableVertexAttribArray(1);
            api.VertexAttribPointer(1, 3, OpenGlApi.Float, false, stride, new IntPtr(3 * sizeof(float)));
            return true;
        }

        private void DeleteDebugBeaconResources(OpenGlApi api)
        {
            if (_debugBeaconVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _debugBeaconVertexBuffer);
                _debugBeaconVertexBuffer = 0;
            }

            if (_debugBeaconVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _debugBeaconVertexArray);
                _debugBeaconVertexArray = 0;
            }
        }
    }
}
