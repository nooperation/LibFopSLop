using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Develop &gt; Wireframe (<c>gUseWireframe</c>, llviewermenu.cpp:1350-1365; the scene passes switch
    /// <c>glPolygonMode(GL_LINE)</c>, pipeline.cpp:4015,4138,4151). GLES has no polygon mode, so while the view is on
    /// every triangle element buffer gets a CPU shadow and a GL_LINES twin in which triangle t's three edges are line
    /// indices 6t..6t+5. A triangle draw (start s, count c) is then the line draw (2s, 2c) on the twin, so every draw
    /// path (static arena multi-draws, avatars, flexies, sorted alpha) works unchanged. Buffers that existed before the
    /// toggle are read back once at their first draw; uploads afterwards are mirrored range by range. Nothing is
    /// allocated, and each route costs one null check, while the view is off.
    /// </summary>
    internal sealed partial class OpenGlApi
    {
        private const uint ElementArrayBufferBinding = 0x8895;
        private const uint ArrayBufferBinding = 0x8894;
        private const uint BufferSizeParameter = 0x8764;
        private const int WireframeChunkTriangles = 16384;

        private sealed class WireframeLines
        {
            public uint LineBuffer;
            public int[] Indices = [];
            public int Count;
            public int LineCapacity;
        }

        private Dictionary<uint, WireframeLines>? _wireframe;
        private int[] _wireframeScratch = [];
        private int[] _wireframeCounts = [];
        private IntPtr[] _wireframeOffsets = [];
        private bool _wireframeScope;

        public GlBufferData RawBufferData { get; }
        public GlBufferSubData RawBufferSubData { get; }
        public GlDeleteBuffers RawDeleteBuffers { get; }
        public GlCopyBufferSubData? RawCopyBufferSubData { get; }

        public bool WireframeSupported => GetIntegerv is not null
            && MapBufferRange is not null
            && UnmapBuffer is not null
            && GetBufferParameteriv is not null;

        /// <summary>Allocates (on) or frees (off) the mirrored line buffers.</summary>
        public bool WireframeEnabled
        {
            get => _wireframe is not null;
            set
            {
                if (value == (_wireframe is not null))
                {
                    return;
                }

                if (value)
                {
                    if (WireframeSupported)
                    {
                        _wireframe = new Dictionary<uint, WireframeLines>();
                    }

                    return;
                }

                foreach (var entry in _wireframe!.Values)
                {
                    DeleteLineBuffer(entry);
                }

                _wireframe = null;
                _wireframeScope = false;
                _wireframeScratch = [];
                _wireframeCounts = [];
                _wireframeOffsets = [];
            }
        }

        /// <summary>Set around the main scene geometry passes: indexed triangle draws inside it draw their edges.</summary>
        public bool WireframeScope
        {
            get => _wireframeScope;
            set => _wireframeScope = value && _wireframe is not null;
        }

        public int WireframeBufferCount => _wireframe?.Count ?? 0;

        public long WireframeLineBytes
        {
            get
            {
                if (_wireframe is null)
                {
                    return 0;
                }

                var bytes = 0L;
                foreach (var entry in _wireframe.Values)
                {
                    bytes += (long)entry.LineCapacity * sizeof(uint);
                }

                return bytes;
            }
        }

        /// <summary>Fills <paramref name="lines"/> with the three edges of each triangle, two indices per edge.</summary>
        internal static void ExpandTriangleEdges(ReadOnlySpan<int> triangles, Span<int> lines)
        {
            var triangleCount = triangles.Length / 3;
            for (var triangle = 0; triangle < triangleCount; triangle++)
            {
                var a = triangles[triangle * 3];
                var b = triangles[(triangle * 3) + 1];
                var c = triangles[(triangle * 3) + 2];
                var line = lines.Slice(triangle * 6, 6);
                line[0] = a;
                line[1] = b;
                line[2] = b;
                line[3] = c;
                line[4] = c;
                line[5] = a;
            }
        }

        private void BufferDataRouted(uint target, IntPtr size, IntPtr data, uint usage)
        {
            RawBufferData(target, size, data, usage);
            if (_wireframe is null)
            {
                return;
            }

            var buffer = BoundBuffer(target);
            if (buffer == 0 || (target != ElementArrayBuffer && _wireframe.ContainsKey(buffer) == false))
            {
                return;
            }

            if (_wireframe.TryGetValue(buffer, out var entry) == false)
            {
                entry = new WireframeLines();
                _wireframe[buffer] = entry;
            }

            var count = (int)(size.ToInt64() / sizeof(uint));
            if (entry.Indices.Length < count)
            {
                entry.Indices = new int[count];
            }

            entry.Count = count;
            if (data != IntPtr.Zero)
            {
                Marshal.Copy(data, entry.Indices, 0, count);
            }
            else
            {
                Array.Clear(entry.Indices, 0, count);
            }

            RebuildLines(entry, 0, count, reallocate: true);
        }

        private void BufferSubDataRouted(uint target, IntPtr offset, IntPtr size, IntPtr data)
        {
            RawBufferSubData(target, offset, size, data);
            if (_wireframe is null)
            {
                return;
            }

            var buffer = BoundBuffer(target);
            if (buffer == 0 || _wireframe.TryGetValue(buffer, out var entry) == false)
            {
                // Unknown buffers are read back whole at their first wireframe draw.
                return;
            }

            var start = (int)(offset.ToInt64() / sizeof(uint));
            var count = (int)(size.ToInt64() / sizeof(uint));
            if (start < 0 || start + count > entry.Count || data == IntPtr.Zero)
            {
                ForgetWireframeBuffer(buffer);
                return;
            }

            Marshal.Copy(data, entry.Indices, start, count);
            RebuildLines(entry, start, count, reallocate: false);
        }

        private void CopyBufferSubDataRouted(uint readTarget, uint writeTarget, IntPtr readOffset, IntPtr writeOffset, IntPtr size)
        {
            RawCopyBufferSubData!(readTarget, writeTarget, readOffset, writeOffset, size);
            if (_wireframe is null)
            {
                return;
            }

            var destination = BoundBuffer(writeTarget);
            if (destination == 0 || _wireframe.TryGetValue(destination, out var target) == false)
            {
                return;
            }

            var source = BoundBuffer(readTarget);
            var sourceStart = (int)(readOffset.ToInt64() / sizeof(uint));
            var start = (int)(writeOffset.ToInt64() / sizeof(uint));
            var count = (int)(size.ToInt64() / sizeof(uint));
            if (_wireframe.TryGetValue(source, out var from)
                && sourceStart + count <= from.Count
                && start + count <= target.Count)
            {
                Array.Copy(from.Indices, sourceStart, target.Indices, start, count);
                RebuildLines(target, start, count, reallocate: false);
                return;
            }

            ForgetWireframeBuffer(destination);
        }

        private void DeleteBuffersRouted(int count, ref uint buffers)
        {
            var buffer = buffers;
            RawDeleteBuffers(count, ref buffers);
            if (_wireframe is not null && count == 1)
            {
                ForgetWireframeBuffer(buffer);
            }
        }

        private bool TryDrawWireframe(int count, IntPtr indices)
        {
            if (WireframeEntryForBoundElements(out var elements) is not { } entry)
            {
                return false;
            }

            // Binding the twin changes the bound vertex array's element buffer; it is put back straight after.
            BindBuffer(ElementArrayBuffer, entry.LineBuffer);
            RawDrawElements(Lines, count * 2, UnsignedInt, new IntPtr(indices.ToInt64() * 2));
            BindBuffer(ElementArrayBuffer, elements);
            return true;
        }

        private bool TryMultiDrawWireframe(int[] counts, IntPtr[] offsets, int drawCount)
        {
            if (WireframeEntryForBoundElements(out var elements) is not { } entry)
            {
                return false;
            }

            if (_wireframeCounts.Length < drawCount)
            {
                _wireframeCounts = new int[drawCount];
                _wireframeOffsets = new IntPtr[drawCount];
            }

            for (var index = 0; index < drawCount; index++)
            {
                _wireframeCounts[index] = counts[index] * 2;
                _wireframeOffsets[index] = new IntPtr(offsets[index].ToInt64() * 2);
            }

            BindBuffer(ElementArrayBuffer, entry.LineBuffer);
            if (MultiDrawEnabled && _multiDraw is { } multi && drawCount > 1)
            {
                multi(Lines, _wireframeCounts, UnsignedInt, _wireframeOffsets, drawCount);
            }
            else
            {
                for (var index = 0; index < drawCount; index++)
                {
                    RawDrawElements(Lines, _wireframeCounts[index], UnsignedInt, _wireframeOffsets[index]);
                }
            }

            BindBuffer(ElementArrayBuffer, elements);
            return true;
        }

        private WireframeLines? WireframeEntryForBoundElements(out uint elements)
        {
            GetIntegerv!(ElementArrayBufferBinding, out var bound);
            elements = unchecked((uint)bound);
            if (elements == 0 || _wireframe is null)
            {
                return null;
            }

            return _wireframe.TryGetValue(elements, out var entry) ? entry : ReadBackWireframeBuffer(elements);
        }

        /// <summary>One-time copy of a buffer that was filled before the view was switched on.</summary>
        private WireframeLines? ReadBackWireframeBuffer(uint buffer)
        {
            GetIntegerv!(CopyReadBuffer, out var previous);
            BindBuffer(CopyReadBuffer, buffer);
            GetBufferParameteriv!(CopyReadBuffer, BufferSizeParameter, out var bytes);
            var count = Math.Max(bytes, 0) / sizeof(uint);
            var entry = new WireframeLines { Indices = new int[count], Count = count };
            if (count > 0)
            {
                var mapped = MapBufferRange!(CopyReadBuffer, IntPtr.Zero, new IntPtr(count * sizeof(uint)), MapReadBit);
                if (mapped == IntPtr.Zero)
                {
                    BindBuffer(CopyReadBuffer, unchecked((uint)previous));
                    return null;
                }

                Marshal.Copy(mapped, entry.Indices, 0, count);
                UnmapBuffer!(CopyReadBuffer);
            }

            BindBuffer(CopyReadBuffer, unchecked((uint)previous));
            _wireframe![buffer] = entry;
            RebuildLines(entry, 0, count, reallocate: true);
            return entry;
        }

        /// <summary>Re-expands the triangles that overlap [start, start + count) into the twin.</summary>
        private void RebuildLines(WireframeLines entry, int start, int count, bool reallocate)
        {
            var triangleCount = entry.Count / 3;
            var needed = triangleCount * 6;
            GetIntegerv!(CopyWriteBuffer, out var previous);
            if (entry.LineBuffer == 0)
            {
                GenBuffers(1, out entry.LineBuffer);
                reallocate = true;
            }

            BindBuffer(CopyWriteBuffer, entry.LineBuffer);
            var firstTriangle = Math.Max(start, 0) / 3;
            var endTriangle = Math.Min((start + count + 2) / 3, triangleCount);
            if (reallocate || needed > entry.LineCapacity)
            {
                RawBufferData(CopyWriteBuffer, new IntPtr(Math.Max(needed, 6) * sizeof(uint)), IntPtr.Zero, DynamicDraw);
                entry.LineCapacity = Math.Max(needed, 6);
                firstTriangle = 0;
                endTriangle = triangleCount;
            }

            if (_wireframeScratch.Length < WireframeChunkTriangles * 6)
            {
                _wireframeScratch = new int[WireframeChunkTriangles * 6];
            }

            var handle = GCHandle.Alloc(_wireframeScratch, GCHandleType.Pinned);
            try
            {
                for (var chunk = firstTriangle; chunk < endTriangle; chunk += WireframeChunkTriangles)
                {
                    var triangles = Math.Min(WireframeChunkTriangles, endTriangle - chunk);
                    ExpandTriangleEdges(entry.Indices.AsSpan(chunk * 3, triangles * 3), _wireframeScratch.AsSpan(0, triangles * 6));
                    RawBufferSubData(
                        CopyWriteBuffer,
                        new IntPtr((long)chunk * 6 * sizeof(uint)),
                        new IntPtr((long)triangles * 6 * sizeof(uint)),
                        handle.AddrOfPinnedObject());
                }
            }
            finally
            {
                handle.Free();
            }

            BindBuffer(CopyWriteBuffer, unchecked((uint)previous));
        }

        private void ForgetWireframeBuffer(uint buffer)
        {
            if (_wireframe is not null && _wireframe.Remove(buffer, out var entry))
            {
                DeleteLineBuffer(entry);
            }
        }

        private void DeleteLineBuffer(WireframeLines entry)
        {
            if (entry.LineBuffer != 0)
            {
                var line = entry.LineBuffer;
                RawDeleteBuffers(1, ref line);
                entry.LineBuffer = 0;
            }
        }

        private uint BoundBuffer(uint target)
        {
            var binding = target switch
            {
                ElementArrayBuffer => ElementArrayBufferBinding,
                ArrayBuffer => ArrayBufferBinding,
                CopyReadBuffer => CopyReadBuffer,
                CopyWriteBuffer => CopyWriteBuffer,
                _ => 0u,
            };
            if (binding == 0)
            {
                return 0;
            }

            GetIntegerv!(binding, out var value);
            return unchecked((uint)value);
        }
    }
}
