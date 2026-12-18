using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Per-flexie geometry refresh between dynamic-mesh builds (FX2), the counterpart of the official
    /// <c>LLVolumeImplFlexible::doIdleUpdate</c> marking only a due flexie for <c>REBUILD_POSITION</c>
    /// (llflexibleobject.cpp:345-415). Each frame every loose flexible-path prim of the active dynamic mesh checks the
    /// simulator's period test; only when its update period came up (1-32 virtual frames at 60 Hz, by pixel area) is it
    /// re-tessellated on its own, its vertex range rewritten in the retained packed mirror, and the buffer orphaned and
    /// refilled once for the frame (see <see cref="FlexiblePatchUploadMode"/>). The full dynamic
    /// build keeps its cadence for structure, LOD and moving prims; between builds near flexies now move at their own
    /// rate instead of the build's 5-10 Hz.
    /// </summary>
    public sealed partial class WorldViewport
    {
        /// <summary>CPU budget for one frame's flexie refresh; the rest resume next frame (missed periods stay due).</summary>
        private const double FlexiblePatchBudgetMilliseconds = 2.0;

        private readonly List<WorldVertex> _flexiblePatchVertices = new(1024);
        private readonly List<uint> _flexiblePatchIndices = new(4096);
        private readonly Dictionary<Guid, (Matrix4x4 Root, Matrix4x4 Inverse)> _flexiblePatchRoots = new();
        private int _flexiblePatchCursor;

        /// <summary>
        /// How refreshed ranges reach the GPU; an A/B diagnostic (<c>flexiblePatch</c> <c>uploadMode</c>). Live Ahern (54 worn
        /// flexies, 522 KB buffer, refreshes landing in ~7-10 frames/s): orphan 0.02 ms upload CPU per frame against
        /// 0.5-0.6 for union and 0.5-0.8 for per-range <c>glBufferSubData</c>, with no scene-time cost; ANGLE turns a
        /// sub-data write into a still-referenced buffer into a staging copy, while an orphan maps a fresh one.
        /// </summary>
        internal enum FlexiblePatchUploadMode
        {
            /// <summary>One <c>glBufferSubData</c> per refreshed flexie.</summary>
            Range,

            /// <summary>One <c>glBufferSubData</c> covering every range refreshed this frame.</summary>
            Union,

            /// <summary>Orphan and refill the whole flexible buffer from the packed mirror.</summary>
            Orphan,
        }

        private volatile FlexiblePatchUploadMode _flexiblePatchUploadMode = FlexiblePatchUploadMode.Orphan;

        // The active flexible mesh's packed bytes, kept after its upload while it has patchable flexies so a refresh
        // writes straight into the same layout the GPU holds (and the union/orphan modes can send any span of it).
        private PreparedMesh? _flexiblePackedMirror;
        private volatile bool _flexiblePatchEnabled = true;

        // Set when a refreshed flexie emitted a different vertex count (its section count changed with distance):
        // the next dynamic build runs without waiting for its cadence.
        private volatile bool _flexibleRebuildRequested;

        private long _flexiblePatchUploads;
        private long _flexiblePatchUploadedVertices;
        private long _flexiblePatchMismatches;
        private long _flexiblePatchSkippedBusy;
        private long _flexiblePatchTicks;
        private int _flexiblePatchLastFrameCount;
        private long _flexiblePatchNotDue;
        private long _flexiblePatchRebuildTicks;
        private long _flexiblePatchUploadTicks;
        private long _flexiblePatchTessellateTicks;
        private long _flexiblePatchUploadCalls;
        private long _flexiblePatchUploadedBytes;
        private long _flexiblePatchFailed;
        private float _flexiblePatchLastRootDelta;

        /// <summary>Diagnostics A/B: off leaves flexies at the dynamic build's cadence (<c>flexiblePatch</c> action).</summary>
        public void SetFlexiblePatchEnabled(bool enabled) => _flexiblePatchEnabled = enabled;

        /// <summary>Diagnostics A/B of the upload strategy; false when the name is unknown.</summary>
        public bool SetFlexiblePatchUploadMode(string mode)
        {
            if (Enum.TryParse<FlexiblePatchUploadMode>(mode, ignoreCase: true, out var parsed) == false)
            {
                return false;
            }

            _flexiblePatchUploadMode = parsed;
            return true;
        }

        /// <summary>Keeps the new flexible mesh's packed bytes when it has patchable flexies; returns the old ones.</summary>
        private void RetainFlexiblePackedMirror(PreparedMesh prepared)
        {
            _flexiblePackedMirror?.ReleaseVertexData();
            _flexiblePackedMirror = null;
            if (prepared.Mesh.FlexiblePatches.Count > 0 && prepared.DeferredPacking is null)
            {
                _flexiblePackedMirror = prepared;
            }
            else
            {
                prepared.ReleaseVertexData();
            }
        }

        private void ReleaseFlexiblePackedMirror()
        {
            _flexiblePackedMirror?.ReleaseVertexData();
            _flexiblePackedMirror = null;
        }

        private object CaptureFlexiblePatchStatus() => new
        {
            enabled = _flexiblePatchEnabled,
            uploadMode = _flexiblePatchUploadMode.ToString(),
            coversAnimation = _activeFlexibleMesh?.AnimationCoveredByFlexiblePatches ?? false,
            mirrorBytes = _flexiblePackedMirror?.VertexDataLength ?? 0,
            uploadCalls = Interlocked.Read(ref _flexiblePatchUploadCalls),
            uploadedBytes = Interlocked.Read(ref _flexiblePatchUploadedBytes),
            patches = _activeFlexibleMesh?.FlexiblePatches.Count ?? 0,
            uploads = Interlocked.Read(ref _flexiblePatchUploads),
            uploadedVertices = Interlocked.Read(ref _flexiblePatchUploadedVertices),
            mismatches = Interlocked.Read(ref _flexiblePatchMismatches),
            skippedBusy = Interlocked.Read(ref _flexiblePatchSkippedBusy),
            lastFrameCount = _flexiblePatchLastFrameCount,
            notDue = Interlocked.Read(ref _flexiblePatchNotDue),
            failed = Interlocked.Read(ref _flexiblePatchFailed),
            lastRootDelta = _flexiblePatchLastRootDelta,
            rebuildMs = Math.Round(Interlocked.Read(ref _flexiblePatchRebuildTicks) * 1000.0 / Stopwatch.Frequency, 2),
            uploadMs = Math.Round(Interlocked.Read(ref _flexiblePatchUploadTicks) * 1000.0 / Stopwatch.Frequency, 2),
            tessellateMs = Math.Round(Interlocked.Read(ref _flexiblePatchTessellateTicks) * 1000.0 / Stopwatch.Frequency, 2),
            totalMs = Math.Round(Interlocked.Read(ref _flexiblePatchTicks) * 1000.0 / Stopwatch.Frequency, 2),
        };

        /// <summary>
        /// Re-tessellates the due flexies of the active dynamic mesh and uploads their vertex ranges. Runs on the render
        /// thread after the mesh upload stage, and only while no dynamic build is in flight or waiting: builds reuse the
        /// active mesh's CPU arrays, so a concurrent build could be writing the attributes copied here.
        /// </summary>
        private void PatchFlexibleVertices(OpenGlApi api)
        {
            _flexiblePatchLastFrameCount = 0;
            var mesh = _activeFlexibleMesh;
            var mirror = _flexiblePackedMirror;
            if (_flexiblePatchEnabled == false
                || mesh is null
                || mirror is null
                || ReferenceEquals(mirror.Mesh, mesh) == false
                || mirror.VertexDataLength != mesh.Vertices.Length * VertexStride
                || mesh.FlexiblePatches.Count == 0
                || _timeFrozen == true
                || _frameHasFlexibleObjects == false
                || mesh.Skinning is { } skins && skins.Length == mesh.Vertices.Length)
            {
                return;
            }

            if (_flexibleMeshBuild is { IsCompleted: false } || Volatile.Read(ref _pendingFlexibleMesh) is not null)
            {
                _flexiblePatchSkippedBusy++;
                return;
            }

            var scene = Scene;
            var camera = Camera;
            if (scene is null || camera is null)
            {
                return;
            }

            var started = Stopwatch.GetTimestamp();
            var budgetTicks = (long)(FlexiblePatchBudgetMilliseconds * Stopwatch.Frequency / 1000.0);
            var frame = new WorldFlexibleFrame(
                _flexibleSimulator,
                camera.CapturePose().Eye,
                scene.GetWind(),
                FlexibleAnimationTime(started));
            var patches = mesh.FlexiblePatches;
            var vertices = mesh.Vertices;
            _flexiblePatchRoots.Clear();
            var count = patches.Count;
            var start = _flexiblePatchCursor % count;
            var patched = 0;
            var mirrorBytes = mirror.VertexData;
            var dirtyLow = int.MaxValue;
            var dirtyHigh = 0;
            var rangeMode = _flexiblePatchUploadMode == FlexiblePatchUploadMode.Range;
            var rangesPinned = default(GCHandle);
            for (var step = 0; step < count; step++)
            {
                var patchIndex = (start + step) % count;
                if (step > 0 && Stopwatch.GetTimestamp() - started > budgetTicks)
                {
                    // Resume here next frame so distant entries are not starved behind near ones.
                    _flexiblePatchCursor = patchIndex;
                    break;
                }

                var patch = patches[patchIndex];
                if (patch.FirstVertex < 0 || patch.FirstVertex + patch.VertexCount > vertices.Length)
                {
                    continue;
                }

                var worn = patch.OwnerAvatarId != Guid.Empty;
                var transform = patch.Transform;
                var inverseRoot = Matrix4x4.Identity;
                if (worn)
                {
                    // The wearer's presented root this frame (the one its dynamic batches draw with), so the
                    // simulation follows the avatar between builds instead of a build-time anchor.
                    if (_flexiblePatchRoots.TryGetValue(patch.OwnerAvatarId, out var root) == false)
                    {
                        var rootMatrix = _selfSkin.State.TryGetRootMatrix(patch.OwnerAvatarId, out var presented) == true
                            || _remoteSkin.State.TryGetRootMatrix(patch.OwnerAvatarId, out presented) == true
                                ? presented
                                : patch.BuildRoot;
                        root = Matrix4x4.Invert(rootMatrix, out var inverse) == true
                            ? (rootMatrix, inverse)
                            : (patch.BuildRoot, Matrix4x4.Identity);
                        _flexiblePatchRoots[patch.OwnerAvatarId] = root;
                    }

                    transform = patch.AttachmentLocal * root.Root;
                    inverseRoot = root.Inverse;
                    _flexiblePatchLastRootDelta = Vector3.Distance(root.Root.Translation, patch.BuildRoot.Translation);
                }

                // doIdleUpdate's period test first: most flexies are not due on a given frame (or are frozen under
                // 256 px), and building their path just to learn that cost ~18 us each live.
                if (Matrix4x4.Decompose(transform, out var objectScale, out _, out var objectPosition) == false
                    || _flexibleSimulator.IsStepDue(
                        patch.Object.Id,
                        objectScale,
                        Vector3.Distance(frame.CameraPosition, objectPosition),
                        frame.TimeSeconds,
                        patch.Object.ParentLocalId != 0 ? patch.Object.ParentLocalId : patch.Object.LocalId) == false)
                {
                    _flexiblePatchNotDue++;
                    continue;
                }

                var rebuildStarted = Stopwatch.GetTimestamp();
                _flexiblePatchVertices.Clear();
                _flexiblePatchIndices.Clear();
                var result = WorldVolumeMeshBuilder.RebuildFlexible(
                    _flexiblePatchVertices,
                    _flexiblePatchIndices,
                    patch.Object,
                    transform,
                    patch.Materials.Count,
                    frame,
                    patch.Detail);
                _flexiblePatchTessellateTicks += Stopwatch.GetTimestamp() - rebuildStarted;
                if (result != WorldVolumeMeshBuilder.FlexibleRebuild.Rebuilt)
                {
                    if (result == WorldVolumeMeshBuilder.FlexibleRebuild.NotDue)
                    {
                        _flexiblePatchNotDue++;
                    }
                    else
                    {
                        _flexiblePatchFailed++;
                    }

                    continue;
                }

                if (_flexiblePatchVertices.Count != patch.VertexCount)
                {
                    // A new render resolution changes the topology; only a full build can place it.
                    _flexiblePatchMismatches++;
                    _flexibleRebuildRequested = true;
                    continue;
                }

                if (worn == false)
                {
                    WorldMeshBuilder.ApplyPlanarMapping(_flexiblePatchVertices, 0, patch.Object, transform, patch.Materials, 0);
                }
                var byteCount = patch.VertexCount * VertexStride;
                var byteOffset = patch.FirstVertex * VertexStride;
                var destination = mirrorBytes.AsSpan(byteOffset, byteCount);
                for (var index = 0; index < patch.VertexCount; index++)
                {
                    // Keep the build's slot, object ids, colour and secondary UVs; take the new shape.
                    var source = _flexiblePatchVertices[index];
                    ref var target = ref vertices[patch.FirstVertex + index];
                    if (worn)
                    {
                        // As the build does: avatar-root local, render axes; texture coordinates stay baked.
                        var (localPosition, localNormal) = WorldMeshBuilder.ToAvatarLocal(source.Position, source.Normal, inverseRoot);
                        target = target with { Position = localPosition, Normal = localNormal };
                    }
                    else
                    {
                        target = target with
                        {
                            Position = source.Position,
                            Normal = source.Normal,
                            TextureCoordinate = source.TextureCoordinate,
                        };
                    }
                    WorldVertexPacker.Write(destination, index * VertexStride, in target);
                }

                var uploadStarted = Stopwatch.GetTimestamp();
                if (rangeMode)
                {
                    if (rangesPinned.IsAllocated == false)
                    {
                        api.BindBuffer(OpenGlApi.ArrayBuffer, _flexibleVertexBuffer);
                        rangesPinned = GCHandle.Alloc(mirrorBytes, GCHandleType.Pinned);
                    }

                    api.BufferSubData(
                        OpenGlApi.ArrayBuffer,
                        new IntPtr(byteOffset),
                        new IntPtr(byteCount),
                        rangesPinned.AddrOfPinnedObject() + byteOffset);
                    _flexiblePatchUploadCalls++;
                    _flexiblePatchUploadedBytes += byteCount;
                }

                dirtyLow = Math.Min(dirtyLow, byteOffset);
                dirtyHigh = Math.Max(dirtyHigh, byteOffset + byteCount);
                patched++;
                _flexiblePatchUploadTicks += Stopwatch.GetTimestamp() - uploadStarted;
                _flexiblePatchRebuildTicks += uploadStarted - rebuildStarted;
                _flexiblePatchUploads++;
                _flexiblePatchUploadedVertices += patch.VertexCount;
            }

            if (rangesPinned.IsAllocated)
            {
                rangesPinned.Free();
            }

            if (patched > 0 && rangeMode == false)
            {
                var uploadStarted = Stopwatch.GetTimestamp();
                api.BindBuffer(OpenGlApi.ArrayBuffer, _flexibleVertexBuffer);
                var handle = GCHandle.Alloc(mirrorBytes, GCHandleType.Pinned);
                try
                {
                    if (_flexiblePatchUploadMode == FlexiblePatchUploadMode.Union)
                    {
                        api.BufferSubData(
                            OpenGlApi.ArrayBuffer,
                            new IntPtr(dirtyLow),
                            new IntPtr(dirtyHigh - dirtyLow),
                            handle.AddrOfPinnedObject() + dirtyLow);
                        _flexiblePatchUploadedBytes += dirtyHigh - dirtyLow;
                    }
                    else
                    {
                        api.BufferData(
                            OpenGlApi.ArrayBuffer,
                            new IntPtr(mirror.VertexDataLength),
                            handle.AddrOfPinnedObject(),
                            OpenGlApi.DynamicDraw);
                        _flexiblePatchUploadedBytes += mirror.VertexDataLength;
                    }
                }
                finally
                {
                    handle.Free();
                }

                _flexiblePatchUploadCalls++;
                _flexiblePatchUploadTicks += Stopwatch.GetTimestamp() - uploadStarted;
            }

            if (patched > 0)
            {
                // Cached sun-shadow cascades hold the previous flexible pose (G6).
                _shadowNeedsDynamicCapture = true;
                RequestNextFrameRendering();
            }

            _flexiblePatchLastFrameCount = patched;
            _flexiblePatchTicks += Stopwatch.GetTimestamp() - started;
        }
    }
}
