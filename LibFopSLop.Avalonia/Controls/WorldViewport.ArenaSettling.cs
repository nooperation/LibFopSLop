using System.Diagnostics;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Gives memory back once the geometry around the user has settled. An arena is made larger than its contents, so that what
    /// arrives fits, and ANGLE keeps a second copy, in memory of the processor, of a buffer that was written before it was drawn
    /// from; every later write goes through the whole of it. So the contents move into a new buffer (on the GPU, every range keeps
    /// its place): the static arena as soon as it was made or grew, and both, into one that fits, when nothing was written for a while.
    /// </summary>
    public sealed partial class WorldViewport
    {
        private const double ArenaQuietSeconds = 30;

        // Not worth a copy below this
        private const long ArenaSettleMinimumBytes = 4L << 20;

        private readonly ArenaSettling _staticArenaSettling = new();
        private readonly ArenaSettling _remoteArenaSettling = new();
        private bool _arenaSettlingEnabled = Environment.GetEnvironmentVariable("LIBFOPSLOP_ARENA_SETTLING") != "0";
        private bool _arenaSettleRequested;
        // Made or grown since the last frame
        private bool _staticArenaFresh;
        private bool _stagedArenaWrites = Environment.GetEnvironmentVariable("LIBFOPSLOP_STAGED_ARENA_WRITES") != "0";

        private sealed class ArenaSettling
        {
            private long _written;

            public bool IsPending { get; private set; }

            public int Count { get; set; }

            public long BytesBefore { get; set; }

            public long BytesAfter { get; set; }

            public double Milliseconds { get; set; }

            public bool HasCopy { get; private set; }

            /// <param name="leavesCopy">Whether the write went into a buffer that has no memory of the graphics card yet, or in parts.</param>
            public void Written(bool leavesCopy)
            {
                _written = Stopwatch.GetTimestamp();
                IsPending = true;
                HasCopy |= leavesCopy;
            }

            public bool IsDue => IsPending && Stopwatch.GetElapsedTime(_written).TotalSeconds >= ArenaQuietSeconds;

            public void Done(bool isMoved, bool isQuiet)
            {
                IsPending &= isQuiet == false;
                HasCopy &= isMoved == false;
            }

            public object Describe() => new { pending = IsPending, hasCopy = HasCopy, count = Count, bytesBefore = BytesBefore, bytesAfter = BytesAfter, milliseconds = Milliseconds };
        }

        /// <summary>Diagnostics: turns the settling or the writes through a small buffer on or off, or settles with the next frame.</summary>
        public void SettleArenas(bool? enabled, bool now, bool? staged)
        {
            EnsureUiThread();
            _stagedArenaWrites = staged ?? _stagedArenaWrites;
            _arenaSettlingEnabled = enabled ?? _arenaSettlingEnabled;
            _arenaSettleRequested = now;
            RequestNextFrameRendering();
        }

        /// <summary>What an arena keeps free for the next arrival.</summary>
        internal static long SettledCapacity(long end, long minimum) => Math.Max(minimum, end + (end / 8));

        private void SettleQuietArenas(OpenGlApi api)
        {
            var isForced = _arenaSettleRequested;
            _arenaSettleRequested = false;
            if ((_arenaSettlingEnabled == false && isForced == false) || api.CopyBufferSubData is null)
            {
                return;
            }

            var isStaticFresh = _staticArenaFresh;
            _staticArenaFresh = false;
            var isMoved = false;
            if (_staticArenaVertices is { } vertices && _staticArenaIndices is { } indices && (isForced || isStaticFresh || _staticArenaSettling.IsDue))
            {
                var started = Stopwatch.GetTimestamp();
                var before = (vertices.Capacity * VertexStride) + (indices.Capacity * sizeof(uint));
                var isQuiet = isForced || _staticArenaSettling.IsDue;
                var (vertexCapacity, indexCapacity) = (SettledCapacity(vertices.End, 1024), SettledCapacity(indices.End, 1024));
                isMoved = isForced || isStaticFresh || IsWorthMoving(_staticArenaSettling, before, (vertexCapacity * VertexStride) + (indexCapacity * sizeof(uint)));
                if (isMoved)
                {
                    if (isQuiet)
                    {
                        vertices.Shrink(vertexCapacity);
                        indices.Shrink(indexCapacity);
                    }

                    MoveArena(
                        api,
                        _staticArenaVertexArray,
                        ref _staticArenaVertexBuffer,
                        (vertices.End * VertexStride, vertices.Capacity * VertexStride),
                        ref _staticArenaIndexBuffer,
                        (indices.End * sizeof(uint), indices.Capacity * sizeof(uint)),
                        isSkinned: false);
                    // They point at the vertex buffer too
                    _sortedBlendVertexArrayStale = true;
                    _materialTableVertexArrayStale = true;
                    Record(_staticArenaSettling, before, (vertices.Capacity * VertexStride) + (indices.Capacity * sizeof(uint)), started);
                }

                _staticArenaSettling.Done(isMoved, isQuiet);
            }

            // One arena a frame
            if ((isMoved == false || isForced) && (isForced || _remoteArenaSettling.IsDue)
                && _remoteArena.HasStorage && _remoteAvatarVertexBuffer != 0 && _remoteAvatarIndexBuffer != 0)
            {
                var started = Stopwatch.GetTimestamp();
                var before = (_remoteArena.VertexCapacity * SkinnedVertexStride) + (_remoteArena.IndexCapacity * sizeof(uint));
                var (vertexCapacity, indexCapacity) = (SettledCapacity(_remoteArena.VertexEnd, RemoteArenaMinimumVertices), SettledCapacity(_remoteArena.IndexEnd, RemoteArenaMinimumIndices));
                isMoved = isForced || IsWorthMoving(_remoteArenaSettling, before, (vertexCapacity * SkinnedVertexStride) + (indexCapacity * sizeof(uint)));
                if (isMoved)
                {
                    _remoteArena.Shrink(vertexCapacity, indexCapacity);
                    MoveArena(
                        api,
                        _remoteAvatarVertexArray,
                        ref _remoteAvatarVertexBuffer,
                        (_remoteArena.VertexEnd * SkinnedVertexStride, _remoteArena.VertexCapacity * SkinnedVertexStride),
                        ref _remoteAvatarIndexBuffer,
                        (_remoteArena.IndexEnd * sizeof(uint), _remoteArena.IndexCapacity * sizeof(uint)),
                        isSkinned: true);
                    Record(_remoteArenaSettling, before, (_remoteArena.VertexCapacity * SkinnedVertexStride) + (_remoteArena.IndexCapacity * sizeof(uint)), started);
                }

                _remoteArenaSettling.Done(isMoved, isQuiet: true);
            }
        }

        /// <summary>
        /// Replaces both buffers of an arena by ones of another size; the first bytes are copied on the GPU. ANGLE copies into
        /// memory of the processor, and keeps that, unless the target has been drawn from: so one triangle that leaves no trace
        /// is drawn from the empty buffers first.
        /// </summary>
        private void MoveArena(
            OpenGlApi api,
            uint vertexArray,
            ref uint vertexBuffer,
            (long Used, long Size) vertexBytes,
            ref uint indexBuffer,
            (long Used, long Size) indexBytes,
            bool isSkinned)
        {
            api.GenBuffers(1, out var vertices);
            api.GenBuffers(1, out var indices);
            api.BindVertexArray(vertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, vertices);
            api.BufferData(OpenGlApi.ArrayBuffer, new IntPtr(vertexBytes.Size), IntPtr.Zero, OpenGlApi.StaticDraw);
            ConfigureSkinnedVertexAttributes(api, isSkinned);
            api.BindBuffer(OpenGlApi.ElementArrayBuffer, indices);
            api.BufferData(OpenGlApi.ElementArrayBuffer, new IntPtr(indexBytes.Size), IntPtr.Zero, OpenGlApi.StaticDraw);

            DrawFromEmptyArena(api);

            CopyInto(vertexBuffer, vertices, vertexBytes.Used);
            CopyInto(indexBuffer, indices, indexBytes.Used);
            api.BindBuffer(OpenGlApi.CopyReadBuffer, 0);
            api.BindBuffer(OpenGlApi.CopyWriteBuffer, 0);
            var (oldVertices, oldIndices) = (vertexBuffer, indexBuffer);
            api.DeleteBuffers(1, ref oldVertices);
            api.DeleteBuffers(1, ref oldIndices);
            (vertexBuffer, indexBuffer) = (vertices, indices);

            void CopyInto(uint from, uint to, long bytes)
            {
                if (bytes > 0)
                {
                    api.BindBuffer(OpenGlApi.CopyReadBuffer, from);
                    api.BindBuffer(OpenGlApi.CopyWriteBuffer, to);
                    api.CopyBufferSubData!(OpenGlApi.CopyReadBuffer, OpenGlApi.CopyWriteBuffer, IntPtr.Zero, IntPtr.Zero, new IntPtr(bytes));
                }
            }
        }

        /// <summary>Gives the buffers of the bound vertex array memory of the graphics card.</summary>
        private void DrawFromEmptyArena(OpenGlApi api)
        {
            api.ColorMask(false, false, false, false);
            api.DepthMask(false);
            api.DrawElements(OpenGlApi.Triangles, 3, OpenGlApi.UnsignedInt, IntPtr.Zero);
            api.DepthMask(true);
            RestoreSceneColorMask(api);
        }

        private static bool IsWorthMoving(ArenaSettling settling, long bytes, long fittingBytes)
        {
            return bytes >= ArenaSettleMinimumBytes && (settling.HasCopy || bytes - fittingBytes >= ArenaSettleMinimumBytes);
        }

        private static void Record(ArenaSettling settling, long before, long after, long started)
        {
            settling.Count++;
            settling.BytesBefore = before;
            settling.BytesAfter = after;
            settling.Milliseconds = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 2);
        }
    }
}
