using System.Collections.Concurrent;
using System.Numerics;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Develop &gt; Render Metadata &gt; Physics Shapes (<c>RENDER_DEBUG_PHYSICS_SHAPES</c>, pipeline.cpp:4368-4420). While
    /// the view is on, a background loop keeps the nearby prims' physics shape types (GetObjectPhysicsData, as
    /// LLViewerObjectList::fetchPhysicsFlags), object costs (GetObjectCost, as updateObjectCost) and mesh decompositions
    /// (physics_convex / physics_mesh) current and rebuilds the overlay only when the scene, that data or the agent's
    /// position changed. Nothing is fetched or allocated while the view is off.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private const int PhysicsShapeMaximumObjects = 4096;
        private const int PhysicsShapeTypeBatch = 256;
        private const int PhysicsShapeCostBatch = 16;
        private const int PhysicsShapeCostBatchesPerTick = 4;
        private const int PhysicsShapeMeshFetchesInFlight = 4;

        private readonly ConcurrentDictionary<Guid, byte> _physicsShapeTypes = new();
        private readonly ConcurrentDictionary<Guid, float> _physicsShapeCosts = new();
        private readonly ConcurrentDictionary<Guid, SecondLifeMeshPhysics?> _physicsShapeMeshes = new();
        private readonly ConcurrentDictionary<Guid, byte> _physicsShapePending = new();
        private bool _worldShowPhysicsShapes;
        private CancellationTokenSource? _physicsShapesCancellation;
        private PhysicsShapeOverlay _worldPhysicsShapeOverlay = PhysicsShapeOverlay.Empty;
        private int _physicsShapeDataRevision;
        private int _physicsShapeMeshFetches;

        /// <summary>Session-only, as the official render debug mask.</summary>
        public bool WorldShowPhysicsShapes
        {
            get => _worldShowPhysicsShapes;
            set
            {
                if (_worldShowPhysicsShapes == value)
                {
                    return;
                }

                _worldShowPhysicsShapes = value;
                _physicsShapesCancellation?.Cancel();
                _physicsShapesCancellation?.Dispose();
                _physicsShapesCancellation = null;
                if (value)
                {
                    var cancellation = new CancellationTokenSource();
                    _physicsShapesCancellation = cancellation;
                    _ = Task.Run(() => RunPhysicsShapesAsync(cancellation.Token));
                }
                else
                {
                    _physicsShapeTypes.Clear();
                    _physicsShapeCosts.Clear();
                    _physicsShapeMeshes.Clear();
                    _physicsShapePending.Clear();
                    WorldPhysicsShapeOverlay = PhysicsShapeOverlay.Empty;
                }

                OnPropertyChanged();
            }
        }

        public PhysicsShapeOverlay WorldPhysicsShapeOverlay
        {
            get => _worldPhysicsShapeOverlay;
            private set
            {
                _worldPhysicsShapeOverlay = value;
                OnPropertyChanged();
            }
        }

        internal int PhysicsShapeTypesKnown => _physicsShapeTypes.Count;

        internal int PhysicsShapeCostsKnown => _physicsShapeCosts.Count;

        internal int PhysicsShapeMeshesKnown => _physicsShapeMeshes.Count;

        private async Task RunPhysicsShapesAsync(CancellationToken token)
        {
            // One builder per run: its unit-shape caches live only while the view is on.
            var builder = new WorldPhysicsShapeBuilder();
            var lastKey = (Static: -1L, Data: -1, Cell: (int.MinValue, int.MinValue, int.MinValue));
            while (token.IsCancellationRequested == false)
            {
                try
                {
                    var client = Client;
                    var candidates = CollectPhysicsShapeCandidates(client, out var agent);
                    if (client is not null)
                    {
                        await FetchPhysicsShapeDataAsync(client, candidates, token).ConfigureAwait(false);
                    }

                    var key = (
                        Static: RenderScene.StaticRevision,
                        Data: Volatile.Read(ref _physicsShapeDataRevision),
                        Cell: ((int)MathF.Floor(agent.X / 8f), (int)MathF.Floor(agent.Y / 8f), (int)MathF.Floor(agent.Z / 8f)));
                    if (key != lastKey)
                    {
                        lastKey = key;
                        var inputs = new List<PhysicsShapeInput>(candidates.Count);
                        foreach (var candidate in candidates)
                        {
                            var worldObject = candidate.Object;
                            inputs.Add(new PhysicsShapeInput(
                                worldObject,
                                candidate.Transform,
                                _physicsShapeTypes.GetValueOrDefault(worldObject.Id, SecondLifePhysicsShapes.ShapeTypePrim),
                                _physicsShapeCosts.GetValueOrDefault(worldObject.Id),
                                IsPhysicsMesh(worldObject) ? _physicsShapeMeshes.GetValueOrDefault(worldObject.GeometryAssetId) : null));
                        }

                        var started = System.Diagnostics.Stopwatch.GetTimestamp();
                        var overlay = builder.Build(inputs);
                        var milliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                        token.ThrowIfCancellationRequested();
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            if (_worldShowPhysicsShapes)
                            {
                                WorldPhysicsShapeOverlay = overlay;
                            }
                        });
                        DiagnosticsHub.Record("physics-shapes", "Physics shapes rebuilt.", new
                        {
                            candidates = candidates.Count,
                            drawn = overlay.ObjectCount,
                            missingDecompositions = overlay.MissingDecompositions,
                            fillVertices = overlay.Fill.Length / 6,
                            lineVertices = overlay.Lines.Length / 6,
                            fillRanges = overlay.FillRanges.Count,
                            types = _physicsShapeTypes.Count,
                            costs = _physicsShapeCosts.Count,
                            meshes = _physicsShapeMeshes.Count,
                            buildMilliseconds = Math.Round(milliseconds, 2),
                        });
                    }

                    await Task.Delay(500, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    DiagnosticsHub.Record("physics-shapes", "Physics shape update failed.", new
                    {
                        type = exception.GetType().Name,
                        message = exception.Message,
                    });
                    await Task.Delay(2000, token).ConfigureAwait(false);
                }
            }
        }

        private static bool IsPhysicsMesh(WorldSceneObject worldObject) => (worldObject.GeometryType & 0x3F) == 5 && worldObject.GeometryAssetId != Guid.Empty;

        /// <summary>
        /// The prims renderPhysicsShapes visits: volumes that are not attachments, flexible or avatars, within draw
        /// distance of the agent, nearest first.
        /// </summary>
        private List<(WorldSceneObject Object, Matrix4x4 Transform, float Distance)> CollectPhysicsShapeCandidates(SecondLifeClient? client, out Vector3 agent)
        {
            var snapshot = RenderScene.Capture(includeAttachmentState: false);
            agent = TryGetAvatarScenePosition(client, SelfId, out var self) ? self : Vector3.Zero;
            var byLocalId = new Dictionary<uint, WorldSceneObject>(snapshot.Objects.Count);
            foreach (var worldObject in snapshot.Objects)
            {
                byLocalId[worldObject.LocalId] = worldObject;
            }

            var range = EffectiveWorldDrawDistance;
            var rangeSquared = range * range;
            var candidates = new List<(WorldSceneObject, Matrix4x4, float)>();
            foreach (var worldObject in snapshot.Objects)
            {
                if (worldObject.Shape is WorldPrimitiveShape.Avatar or WorldPrimitiveShape.Tree or WorldPrimitiveShape.Grass
                    || worldObject.VolatileAttachment
                    || WorldVolumeMeshBuilder.IsFlexible(worldObject)
                    || IsUnderAvatar(worldObject, byLocalId))
                {
                    continue;
                }

                if (RenderScene.TryGetRenderTransform(worldObject.Id, out var sceneTransform) == false)
                {
                    continue;
                }

                var distanceSquared = Vector3.DistanceSquared(sceneTransform.Translation, agent);
                if (distanceSquared > rangeSquared)
                {
                    continue;
                }

                candidates.Add((worldObject, SecondLifeCoordinates.ToRenderSpaceTransform(sceneTransform), distanceSquared));
            }

            candidates.Sort(static (left, right) => left.Item3.CompareTo(right.Item3));
            if (candidates.Count > PhysicsShapeMaximumObjects)
            {
                candidates.RemoveRange(PhysicsShapeMaximumObjects, candidates.Count - PhysicsShapeMaximumObjects);
            }

            return candidates;
        }

        private static bool IsUnderAvatar(WorldSceneObject worldObject, Dictionary<uint, WorldSceneObject> byLocalId)
        {
            var parent = worldObject.ParentLocalId;
            for (var depth = 0; parent != 0 && depth < 64; depth++)
            {
                if (byLocalId.TryGetValue(parent, out var ancestor) == false)
                {
                    return false;
                }

                if (ancestor.Shape == WorldPrimitiveShape.Avatar)
                {
                    return true;
                }

                parent = ancestor.ParentLocalId;
            }

            return false;
        }

        private async Task FetchPhysicsShapeDataAsync(
            SecondLifeClient client,
            List<(WorldSceneObject Object, Matrix4x4 Transform, float Distance)> candidates,
            CancellationToken token)
        {
            // The capabilities answer for the agent's region only (fetchPhysicsFlags uses gAgent.getRegion()).
            var region = _renderRegionHandle;
            var types = new List<Guid>(PhysicsShapeTypeBatch);
            var costs = new List<Guid>(PhysicsShapeCostBatch * PhysicsShapeCostBatchesPerTick);
            foreach (var candidate in candidates)
            {
                var worldObject = candidate.Object;
                if (IsPhysicsMesh(worldObject)
                    && _physicsShapeMeshes.ContainsKey(worldObject.GeometryAssetId) == false
                    && Volatile.Read(ref _physicsShapeMeshFetches) < PhysicsShapeMeshFetchesInFlight
                    && _physicsShapePending.TryAdd(worldObject.GeometryAssetId, 0))
                {
                    Interlocked.Increment(ref _physicsShapeMeshFetches);
                    _ = FetchMeshPhysicsAsync(client, worldObject.GeometryAssetId, token);
                }

                if (region != 0 && worldObject.RegionHandle != 0 && worldObject.RegionHandle != region)
                {
                    continue;
                }

                if (types.Count < PhysicsShapeTypeBatch && _physicsShapeTypes.ContainsKey(worldObject.Id) == false)
                {
                    types.Add(worldObject.Id);
                }

                if (costs.Count < costs.Capacity && _physicsShapeCosts.ContainsKey(worldObject.Id) == false)
                {
                    costs.Add(worldObject.Id);
                }
            }

            if (types.Count > 0)
            {
                try
                {
                    var rows = await client.Objects.GetPhysicsResultsAsync(types, token).ConfigureAwait(false);
                    foreach (var row in rows)
                    {
                        // onPhysicsFlagsFetchFailure leaves the default PRIM type; remember it so the id is not re-asked.
                        _physicsShapeTypes[row.ObjectId] = row.Data?.ShapeType ?? SecondLifePhysicsShapes.ShapeTypePrim;
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // A failed request leaves the batch at the default PRIM type, as the official failure path does.
                    foreach (var id in types)
                    {
                        _physicsShapeTypes.TryAdd(id, SecondLifePhysicsShapes.ShapeTypePrim);
                    }

                    RecordPhysicsFetchFailure("GetObjectPhysicsData", types.Count, exception);
                }

                Interlocked.Increment(ref _physicsShapeDataRevision);
            }

            for (var start = 0; start < costs.Count; start += PhysicsShapeCostBatch)
            {
                var batch = costs.GetRange(start, Math.Min(PhysicsShapeCostBatch, costs.Count - start));
                try
                {
                    var rows = await client.Objects.GetServerCostResultsAsync(batch, token).ConfigureAwait(false);
                    foreach (var row in rows)
                    {
                        _physicsShapeCosts[row.ObjectId] = row.Cost?.ResourceCost ?? 0f;
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    foreach (var id in batch)
                    {
                        _physicsShapeCosts.TryAdd(id, 0f);
                    }

                    RecordPhysicsFetchFailure("GetObjectCost", batch.Count, exception);
                }

                Interlocked.Increment(ref _physicsShapeDataRevision);
            }
        }

        private static void RecordPhysicsFetchFailure(string capability, int count, Exception exception)
        {
            DiagnosticsHub.Record("physics-shapes", "Physics shape data request failed.", new
            {
                capability,
                count,
                type = exception.GetType().Name,
                code = (exception as LibFopSLop.Protocol.Http.GridException)?.Code.ToString(),
                httpStatus = (exception as LibFopSLop.Protocol.Http.GridException)?.HttpStatus,
                message = exception.Message,
            });
        }

        private async Task FetchMeshPhysicsAsync(SecondLifeClient client, Guid assetId, CancellationToken token)
        {
            try
            {
                _physicsShapeMeshes[assetId] = await _worldGeometryAssets.LoadMeshPhysicsAsync(client, assetId, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                _physicsShapeMeshes[assetId] = null;
                DiagnosticsHub.Record("physics-shapes", "Mesh physics fetch failed.", new
                {
                    assetId,
                    type = exception.GetType().Name,
                    message = exception.Message,
                });
            }
            finally
            {
                _physicsShapePending.TryRemove(assetId, out _);
                Interlocked.Decrement(ref _physicsShapeMeshFetches);
            }

            Interlocked.Increment(ref _physicsShapeDataRevision);
        }
    }
}
