using System.Buffers;
using System.Diagnostics;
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
    public sealed partial class WorldViewport
    {
        /// <summary>Initial arena size: 1M vertices (44 MB) and 4M indices (16 MB).</summary>
        private const long StaticArenaInitialVertices = 1L << 20;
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
        /// One visible opaque static batch with its state-sort key. Draws sort by distance band, then
        /// base texture, normal map and material identity: a texture change is the dominant per-draw
        /// driver cost (ANGLE re-syncs the program's samplers on any binding change), and equal
        /// materials back to back skip every material uniform through the existing caches.
        /// </summary>
        private readonly record struct DeferredStaticDraw(WorldDrawBatch Batch, int Band, Guid TextureId, Guid NormalTextureId, int MaterialIdentity)
        {
            public static DeferredStaticDraw Create(WorldDrawBatch batch, float distance)
            {
                var material = batch.Material;
                return new DeferredStaticDraw(
                    batch,
                    distance - batch.BoundingRadius <= DeferredStaticNearBand ? 0 : 1,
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

                order = left.TextureId.CompareTo(right.TextureId);
                if (order != 0)
                {
                    return order;
                }

                order = left.NormalTextureId.CompareTo(right.NormalTextureId);
                return order != 0 ? order : left.MaterialIdentity.CompareTo(right.MaterialIdentity);
            }
        }

        private bool _staticDrawSortEnabled = true;

        // A/B switch: false uploads new cells into their own buffers again (existing arena cells stay).
        private bool _staticArenaUploadsEnabled = true;

        private readonly ArenaUploadSplit _arenaUploadSplit = new();

        // Arena ranges are written directly. A staging buffer + glCopyBufferSubData was tried (2026-12-15): the
        // BufferSubData call itself dropped from 10–32 ms to ~1.3 ms per cell, but ANGLE moved the stall into the
        // next draw submissions (48–53 ms submit spikes), so it bought nothing and was removed.
        private void WriteArenaRange(OpenGlApi api, uint arenaBuffer, long offsetBytes, long lengthBytes, IntPtr data)
        {
            // The copy-write target leaves the VAO's element binding and ARRAY_BUFFER untouched.
            api.BindBuffer(OpenGlApi.CopyWriteBuffer, arenaBuffer);
            api.BufferSubData(OpenGlApi.CopyWriteBuffer, new IntPtr(offsetBytes), new IntPtr(lengthBytes), data);
        }

        /// <summary>Where arena cell uploads spend their time: vertex BufferSubData, CPU index offset, index BufferSubData.</summary>
        private sealed class ArenaUploadSplit
        {
            private readonly double[] _total = new double[3];
            private readonly double[] _max = new double[3];
            private long _count;

            public void Add(double vertexMs, double offsetMs, double indexMs)
            {
                _count++;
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
                uploadSplit = _arenaUploadSplit.Describe(),
            };
        }

        private bool TryUploadStaticCellToArena(OpenGlApi api, PreparedStaticCell part, out GpuStaticCell cell)
        {
            cell = null!;
            var indexCount = part.Indices.Length;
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
                WorldVolumeMeshBuilder.OffsetIndices(part.Indices, offsetIndices.AsSpan(0, indexCount), (uint)vertexStart);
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
                Stopwatch.GetElapsedTime(offsetDone, indexDone).TotalMilliseconds);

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
            };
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
                // The sorted-alpha VAO points at the same vertex buffer.
                _sortedBlendVertexArrayStale = true;
            }
            else
            {
                // The element buffer binding is VAO state.
                api.BindBuffer(OpenGlApi.ElementArrayBuffer, grown);
            }

            _staticArenaGrowths++;
        }

        private void FreeStaticArenaCell(GpuStaticCell cell)
        {
            if (cell.ArenaReleased == true)
            {
                return;
            }

            cell.ArenaReleased = true;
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
        }
    }
}
