using System.Diagnostics;
using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Nothing is loaded for the 3D view while it is out of sight: in a busy region the downloads and decodes kept one to
    /// three processors busy behind the Chat tab. Objects still arrive; their assets are asked for when the view is back.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private const double WorldWakeSliceMilliseconds = 8;

        private readonly WorldRestClock _worldRestClock = new();
        // Also the lock for _isWorldResting: an object handler must not add to the set after the view came back
        private readonly HashSet<Guid> _restDeferredAssets = [];
        private readonly Queue<Guid> _worldWakeQueue = new();
        private bool _isWorldResting;
        private bool _mayWorldRest = true;
        private long _worldRestDeferredTotal;
        private int _worldRests;
        private long _worldRestingSince;
        private bool _isWorldMemoryFreed;
        private long _worldBytesFreed;

        internal bool IsWorldResting => Volatile.Read(ref _isWorldResting);

        /// <summary>Diagnostics turn it off to compare.</summary>
        internal bool MayWorldRest
        {
            get => _mayWorldRest;
            set
            {
                _mayWorldRest = value;
                TickWorldRest();
            }
        }

        internal object WorldRestDiagnostics
        {
            get
            {
                lock (_restDeferredAssets)
                {
                    return new
                    {
                        isResting = _isWorldResting,
                        mayRest = _mayWorldRest,
                        rests = _worldRests,
                        deferredObjects = _restDeferredAssets.Count,
                        deferredTotal = _worldRestDeferredTotal,
                        wakeQueue = _worldWakeQueue.Count,
                        isMemoryFreed = _isWorldMemoryFreed,
                        bytesFreed = _worldBytesFreed,
                    };
                }
            }
        }

        private void TickWorldRest()
        {
            var isShown = IsWorldViewVisible == true && IsMinimized == false;
            SetWorldResting(_worldRestClock.ShouldRest(isShown || _mayWorldRest == false, IsConnected ? _renderRegionHandle : 0, Stopwatch.GetTimestamp()) || IsTextOnly);
            if (IsWorldResting == false)
            {
                return;
            }

            lock (_restDeferredAssets)
            {
                // Objects that left the scene since
                if (_restDeferredAssets.Count > RenderScene.ObjectCount + 4096)
                {
                    _restDeferredAssets.RemoveWhere(id => RenderScene.TryGetObject(id, out _) == false);
                }
            }
        }

        private void SetWorldResting(bool isResting)
        {
            Guid[] deferred;
            lock (_restDeferredAssets)
            {
                if (_isWorldResting == isResting)
                {
                    return;
                }

                _isWorldResting = isResting;
                deferred = isResting ? [] : [.. _restDeferredAssets];
                _restDeferredAssets.Clear();
            }

            _worldTextureAssets.SetPaused(isResting);
            _worldGeometryAssets.SetPaused(isResting);
            _renderObjectLodScanRequested = true;
            if (isResting == true)
            {
                _worldRests++;
                _worldRestingSince = Stopwatch.GetTimestamp();
                _isWorldMemoryFreed = false;
                // Would keep a whole old scene alive
                _renderObjectLodScanActive = false;
                _renderObjectLodScanScene = null;
            }
            else
            {
                QueueWorldWake(deferred);
            }

            DiagnosticsHub.Record("world-rest", isResting ? "The 3D view is out of sight: loading for it stops." : "Loading for the 3D view goes on.", new { objects = deferred.Length });
        }

        /// <summary>
        /// The loaded textures, once nothing was loaded for the view for <paramref name="kept"/>. Only for a view that is out of
        /// the window. They come from the disk cache when it is back (the official viewer lowers its textures in the
        /// background too, llviewertexture.cpp:593-622).
        /// </summary>
        internal void FreeUnseenWorldMemory(TimeSpan kept)
        {
            if (IsWorldResting == false || _isWorldMemoryFreed || Stopwatch.GetElapsedTime(_worldRestingSince) < kept)
            {
                return;
            }

            _isWorldMemoryFreed = true;
            var (count, bytes) = RenderScene.ReleaseUnseenTextures();
            ((ITrimmableCache)_worldTextureAssets).Trim(MemoryPressure.Critical);
            ((ITrimmableCache)_worldGeometryAssets).Trim(MemoryPressure.Critical);
            // Otherwise the renderer sees to it, which does not run now
            DecoderBufferTrim.Instance.Trim(MemoryPressure.Critical);
            MeshUploadBuffers.Instance.Trim(MemoryPressure.Critical);
            WorldAvatarOverlayBuilder.DropUnitScratch();
            _worldBytesFreed += bytes;
            MemoryBudget.Shared.CollectSoon("world-view-out-of-sight");
            DiagnosticsHub.Record("world-rest", "The 3D view was out of sight for long: its textures are out of memory.", new { textures = count, bytes });
        }

        /// <summary>True when the view is out of sight and the object's assets wait until it is back.</summary>
        private bool DeferAssetsForRest(Guid objectId)
        {
            if (IsWorldResting == false)
            {
                return false;
            }

            lock (_restDeferredAssets)
            {
                if (_isWorldResting == false)
                {
                    return false;
                }

                if (_restDeferredAssets.Add(objectId) == true)
                {
                    _worldRestDeferredTotal++;
                }

                return true;
            }
        }

        private void QueueWorldWake(Guid[] deferred)
        {
            var eye = RenderCamera.CapturePose().Eye;
            var distances = new Dictionary<Guid, float>(deferred.Length);
            foreach (var id in deferred)
            {
                if (RenderScene.TryGetObject(id, out var worldObject) == true && worldObject is not null)
                {
                    distances[id] = Vector3.DistanceSquared(eye, RootPosition(worldObject));
                }
            }

            foreach (var (id, _) in distances.OrderBy(static pair => pair.Value))
            {
                _worldWakeQueue.Enqueue(id);
            }
        }

        private Vector3 RootPosition(WorldSceneObject worldObject)
        {
            // An attachment's parent is an avatar, whose own parent can be a seat
            for (var depth = 0; depth < 4 && worldObject.ParentLocalId != 0; depth++)
            {
                if (RenderScene.TryGetObjectByLocalId(worldObject.ParentLocalId, out var parent) == false || parent is null)
                {
                    break;
                }

                worldObject = parent;
            }

            return worldObject.Position;
        }

        /// <summary>A slice of what waited, on the 100 ms timer: a busy region has thousands of objects.</summary>
        private void AdvanceWorldWake()
        {
            if (_worldWakeQueue.Count == 0)
            {
                return;
            }

            if (_session.Client is not { } client)
            {
                _worldWakeQueue.Clear();
                return;
            }

            var started = Stopwatch.GetTimestamp();
            while (_worldWakeQueue.TryDequeue(out var id) == true)
            {
                if (RenderScene.TryGetObject(id, out var worldObject) == true && worldObject is not null)
                {
                    QueueRenderAssets(client, worldObject);
                }

                if (Stopwatch.GetElapsedTime(started).TotalMilliseconds >= WorldWakeSliceMilliseconds)
                {
                    return;
                }
            }
        }
    }
}
