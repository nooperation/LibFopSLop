using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Avalonia.Input;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Opt-in loopback HTTP endpoint for renderer feedback. It starts only when
    /// <see cref="DiagnosticsHub.IsEnabled"/> is true, binds 127.0.0.1, and exposes status, scene summaries,
    /// event polling, framebuffer PNG captures, and synthetic viewport input. Normal clients never start it.
    /// </summary>
    public sealed class DiagnosticsServer : IAsyncDisposable
    {
        private const int MaximumHeaderBytes = 64 * 1024;
        private const int MaximumBodyBytes = 1024 * 1024;
        private const int MaximumScreenshotBytes = 32 * 1024 * 1024;

        private readonly MainViewModel _viewModel;
        private readonly Func<WorldViewport?> _viewportAccessor;
        private readonly Action<string> _selectCenterTab;
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _acceptLoop;
        private readonly Lock _clientGate = new();
        private readonly HashSet<Task> _clientTasks = [];

        private DiagnosticsServer(
            MainViewModel viewModel,
            Func<WorldViewport?> viewportAccessor,
            Action<string> selectCenterTab,
            TcpListener listener)
        {
            _viewModel = viewModel;
            _viewportAccessor = viewportAccessor;
            _selectCenterTab = selectCenterTab;
            _listener = listener;
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _acceptLoop = AcceptLoopAsync(_stop.Token);
        }

        public int Port { get; }

        public string Url => $"http://127.0.0.1:{Port}/";

        public static DiagnosticsServer? StartFromEnvironment(
            MainViewModel viewModel,
            Func<WorldViewport?> viewportAccessor,
            Action<string> selectCenterTab)
        {
            ArgumentNullException.ThrowIfNull(viewModel);
            ArgumentNullException.ThrowIfNull(viewportAccessor);
            ArgumentNullException.ThrowIfNull(selectCenterTab);
            if (DiagnosticsHub.IsEnabled == false)
            {
                return null;
            }

            var listener = new TcpListener(IPAddress.Loopback, DiagnosticsHub.RequestedPort);
            try
            {
                listener.Start(16);
            }
            catch (SocketException exception)
            {
                DiagnosticsHub.Record("diagnostics", "Could not start the loopback endpoint.", new
                {
                    port = DiagnosticsHub.RequestedPort,
                    socketError = exception.SocketErrorCode.ToString(),
                });
                try
                {
                    listener.Stop();
                }
                catch (SocketException)
                {
                }

                return null;
            }

            var server = new DiagnosticsServer(viewModel, viewportAccessor, selectCenterTab, listener);
            DiagnosticsHub.Record("diagnostics", "Loopback endpoint listening.", new { url = server.Url });
            return server;
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            try
            {
                _listener.Stop();
            }
            catch (SocketException)
            {
            }

            try
            {
                await _acceptLoop.ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
            }

            Task[] clients;
            lock (_clientGate)
            {
                clients = _clientTasks.ToArray();
            }

            if (clients.Length > 0)
            {
                await Task.WhenAny(Task.WhenAll(clients), Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false);
            }

            _stop.Dispose();
        }

        private async Task AcceptLoopAsync(CancellationToken token)
        {
            while (token.IsCancellationRequested == false)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
                {
                    break;
                }

                var task = HandleClientSafelyAsync(client, token);
                TrackClient(task);
            }
        }

        private void TrackClient(Task task)
        {
            lock (_clientGate)
            {
                _clientTasks.Add(task);
            }

            _ = task.ContinueWith(
                completed =>
                {
                    lock (_clientGate)
                    {
                        _clientTasks.Remove(completed);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        private async Task HandleClientSafelyAsync(TcpClient client, CancellationToken token)
        {
            using (client)
            {
                try
                {
                    client.NoDelay = true;
                    using var stream = client.GetStream();
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(90));
                    var request = await ReadRequestAsync(stream, timeout.Token).ConfigureAwait(false);
                    if (request is null)
                    {
                        return;
                    }

                    var response = await RouteAsync(request, timeout.Token).ConfigureAwait(false);
                    await WriteResponseAsync(stream, response, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
                {
                }
                catch (Exception exception)
                {
                    DiagnosticsHub.Record("diagnostics", "A loopback request failed.", new
                    {
                        type = exception.GetType().Name,
                        message = exception.Message,
                    });
                }
            }
        }

        private async Task<HttpResponse> RouteAsync(HttpRequest request, CancellationToken token)
        {
            if (DiagnosticsHub.AccessToken is { } tokenValue && IsTokenAuthorized(request, tokenValue) == false)
            {
                return JsonResponse(401, new { error = "Unauthorized" });
            }

            try
            {
                return (request.Method, request.Path) switch
                {
                    ("GET", "/") or ("GET", "/status") or ("GET", "/health") => JsonResponse(200, await BuildStatusAsync().ConfigureAwait(false)),
                    ("GET", "/world") => JsonResponse(200, BuildWorldSnapshot()),
                    ("GET", "/events") or ("GET", "/logs") => JsonResponse(200, BuildEventSnapshot(request.Query)),
                    ("GET", "/screenshot") or ("GET", "/screenshot.png") => await CaptureScreenshotAsync(token).ConfigureAwait(false),
                    ("GET", "/texture") => TextureResponse(request.Query),
                    ("GET", "/hudpick") => await HudPickResponse(request.Query).ConfigureAwait(false),
                    ("GET", "/hudmesh") => await HudMeshResponse().ConfigureAwait(false),
                    ("POST", "/input") => await HandleInputAsync(request, token).ConfigureAwait(false),
                    ("GET", "/config") => JsonResponse(200, new
                    {
                        diagnostics = DiagnosticsHub.IsEnabled,
                        port = Port,
                        url = Url,
                        tokenRequired = DiagnosticsHub.AccessToken is not null,
                        environment = new
                        {
                            enable = DiagnosticsHub.EnableEnvironmentVariable,
                            port = DiagnosticsHub.PortEnvironmentVariable,
                            token = DiagnosticsHub.TokenEnvironmentVariable,
                            log = DiagnosticsHub.LogEnvironmentVariable,
                        },
                    }),
                    _ => JsonResponse(404, new { error = "Not found", path = request.Path }),
                };
            }
            catch (HttpRequestException exception)
            {
                return JsonResponse(exception.StatusCode, new { error = exception.Message });
            }
            catch (Exception exception) when (exception is InvalidDataException or JsonException or ArgumentException or InvalidOperationException)
            {
                return JsonResponse(400, new { error = exception.Message });
            }
        }

        private async Task<object> BuildStatusAsync()
        {
            var scene = _viewModel.RenderScene.Capture();
            var renderer = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var viewport = _viewportAccessor();
                return new
                {
                    status = viewport?.StatusText,
                    initializationError = viewport?.InitializationError,
                    failureDetail = viewport?.FailureDetail,
                    selectedObjectText = viewport?.SelectedObjectText,
                    selectedObjectId = viewport?.SelectedObjectId,
                    hasSelection = viewport?.HasSelectedObject,
                    frameCount = viewport?.RenderedFrameCount,
                    meshUploads = viewport?.MeshUploadCount,
                    meshBuilds = viewport?.MeshBuildDiagnostics,
                    textureCache = viewport?.TextureCacheDiagnostics,
                    frameTiming = viewport?.FrameTiming,
                    stages = viewport?.StageTimings,
                    gpuStages = viewport?.GpuStageTimings,
                    gpuTiming = viewport?.GpuTimingDiagnostics,
                    showPerformanceDetails = viewport?.ShowPerformanceDetails,
                    performanceText = viewport?.PerformanceText,
                    frameLoop = viewport?.FrameLoopDiagnostics,
                    bounds = viewport is null
                        ? null
                        : new[] { viewport.Bounds.Width, viewport.Bounds.Height },
                };
            });

            MovementDiagnostics? movementDiagnostics = null;
            AvatarAnimationDiagnostics? animationDiagnostics = null;
            UnhandledObjectMessages? unhandledObjectMessages = null;
            long objectCacheHits = 0;
            long objectCacheMisses = 0;
            long cachedRowsReceived = 0;
            if (_viewModel.IsConnected && _viewModel.Client is { } connectedClient)
            {
                try
                {
                    movementDiagnostics = connectedClient.Movement.Diagnostics;
                    animationDiagnostics = connectedClient.Animations.Diagnostics;
                    unhandledObjectMessages = connectedClient.Objects.UnhandledMessages;
                    objectCacheHits = connectedClient.Objects.ObjectCacheHits;
                    objectCacheMisses = connectedClient.Objects.ObjectCacheMisses;
                    cachedRowsReceived = connectedClient.Objects.CachedRowsReceived;
                }
                catch (InvalidOperationException)
                {
                }
            }

            return new
            {
                timestamp = DateTimeOffset.UtcNow,
                session = new
                {
                    state = _viewModel.State.ToString(),
                    connected = _viewModel.IsConnected,
                    selfId = _viewModel.SelfId,
                    region = _viewModel.RegionName,
                    status = _viewModel.ConnectionStatus,
                    attachments = _viewModel.Client?.Appearance.Self?.Attachments
                        .Select(attachment => new { objectId = attachment.ObjectId, point = attachment.AttachmentPoint })
                        .ToArray() ?? Array.Empty<object>(),
                    hudAttachments = _viewModel.Client?.Appearance.Self?.Attachments
                        .Where(attachment => attachment.AttachmentPoint is >= 31 and <= 38)
                        .Select(attachment => new { objectId = attachment.ObjectId, point = attachment.AttachmentPoint })
                        .ToArray() ?? Array.Empty<object>(),
                },
                camera = CaptureCameraStatus(_viewModel.RenderCamera),
                timers = _viewModel.TimerDiagnostics,
                loadTimeline = _viewModel.RenderLoadDiagnostics,
                objectCache = new
                {
                    hits = objectCacheHits,
                    misses = objectCacheMisses,
                    cachedRows = cachedRowsReceived,
                },
                // Inbound object-property messages this client does not apply yet; a nonzero count explains
                // runtime prim shape/material changes the scene never sees.
                unhandledObjectMessages,
                runtime = new
                {
                    allocatedBytes = GC.GetTotalAllocatedBytes(),
                    gen0 = GC.CollectionCount(0),
                    gen1 = GC.CollectionCount(1),
                    gen2 = GC.CollectionCount(2),
                    heapBytes = GC.GetTotalMemory(forceFullCollection: false),
                    pauseTimePercent = GC.GetGCMemoryInfo().PauseTimePercentage,
                    workingSetBytes = Environment.WorkingSet,
                    threadPoolThreads = ThreadPool.ThreadCount,
                },
                renderer,
                scene = new
                {
                    revision = scene.Revision,
                    generation = scene.Generation,
                    avatarGeometryVersion = _viewModel.RenderScene.AvatarGeometryVersion,
                    objects = scene.Objects.Count,
                    avatars = scene.Objects.Count(worldObject => worldObject.Shape == WorldPrimitiveShape.Avatar),
                    terrainPatches = scene.Terrain.Count,
                    textures = scene.Textures.Count,
                    textureBytes = _viewModel.RenderScene.TextureBytes,
                    texturesReleased = _viewModel.RenderScene.ReleasedTexturePixels,
                    waterHeight = scene.WaterHeight,
                    wornObjects = scene.Objects.Count(worldObject => worldObject.AttachmentPoint != 0),
                    wornWithoutGeometry = scene.Objects.Count(worldObject =>
                        worldObject.AttachmentPoint != 0
                        && worldObject.GeometryAssetId != Guid.Empty
                        && worldObject.Geometry is null),
                    meshObjectsWithoutGeometry = scene.Objects.Count(worldObject =>
                        worldObject.GeometryAssetId != Guid.Empty && worldObject.Geometry is null),
                    missingGeometry = scene.Objects
                        .Where(worldObject => worldObject.GeometryAssetId != Guid.Empty && worldObject.Geometry is null)
                        .Take(8)
                        .Select(worldObject => new
                        {
                            worldObject.Id,
                            worldObject.LocalId,
                            worldObject.ParentLocalId,
                            worldObject.AttachmentPoint,
                            worldObject.GeometryAssetId,
                            worldObject.GeometryType,
                            worldObject.GeometryLod,
                            shape = worldObject.Shape.ToString(),
                            position = new[] { worldObject.Position.X, worldObject.Position.Y, worldObject.Position.Z },
                        })
                        .ToArray(),
                    attachmentTransforms = scene.AvatarAttachmentTransforms.Count,
                    attachmentSkinPalettes = scene.AvatarAttachmentSkins.Count,
                    selfGeometryUpdates = _viewModel.SelfAvatarGeometryUpdateCount,
                    remoteGeometryUpdates = _viewModel.RemoteAvatarGeometryUpdateCount,
                    updates = _viewModel.RenderScene.CaptureUpdateDiagnostics(),
                },
                movement = new
                {
                    mode = _viewModel.MovementModeText,
                    status = _viewModel.MovementStatus,
                    flying = _viewModel.IsFlying,
                    running = _viewModel.IsRunning,
                    seated = _viewModel.IsSeated,
                    protocol = movementDiagnostics,
                },
                animations = animationDiagnostics,
                animationPlayback = _viewModel.AvatarPlaybackDiagnostics,
                avatar = _viewModel.Client is { Avatar.Location: { } avatarLocation } && _viewModel.IsConnected
                    ? new
                    {
                        regionHandle = avatarLocation.RegionHandle,
                        position = new[] { avatarLocation.Position.X, avatarLocation.Position.Y, avatarLocation.Position.Z },
                    }
                    : null,
                login = _viewModel.Client is { } client && _viewModel.IsConnected
                    ? new
                    {
                        appearanceService = client.HasAppearanceService,
                        appearanceServiceStatus = client.GetAppearanceServiceStatus(),
                        appearanceServiceHost = client.GetAppearanceServiceHost(),
                        responseFields = client.LoginResponseFields,
                    }
                    : null,
                diagnostics = new
                {
                    enabled = DiagnosticsHub.IsEnabled,
                    eventCount = DiagnosticsHub.Snapshot().Count,
                    tokenRequired = DiagnosticsHub.AccessToken is not null,
                },
            };
        }

        private object BuildWorldSnapshot()
        {
            var scene = _viewModel.RenderScene.Capture();
            var shapeCounts = scene.Objects
                .GroupBy(worldObject => worldObject.Shape.ToString(), StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            var camera = _viewModel.RenderCamera.Capture().Position;
            var avatarGeometry = _viewModel.RenderScene.CaptureAvatarGeometry();
            var avatars = scene.Objects
                .Where(worldObject => worldObject.Shape == WorldPrimitiveShape.Avatar)
                .Select(worldObject => BuildAvatarSnapshot(worldObject, avatarGeometry))
                .ToArray();
            var geometryAssetCounts = scene.Objects
                .Where(worldObject => worldObject.GeometryAssetId != Guid.Empty)
                .GroupBy(worldObject => worldObject.GeometryAssetId)
                .Select(group => new
                {
                    assetId = group.Key,
                    instances = group.Count(),
                    geometryType = group.First().GeometryType,
                    loaded = group.Any(worldObject => worldObject.Geometry is not null),
                    inView = group.Count(worldObject =>
                        Vector2.Distance(
                            new Vector2(worldObject.Position.X, worldObject.Position.Y),
                            new Vector2(camera.X, camera.Y)) <= 256f),
                })
                .OrderByDescending(entry => entry.instances)
                .Take(64)
                .ToArray();
            var meshObjects = scene.Objects.Count(worldObject => worldObject.Geometry is not null || worldObject.GeometryAssetId != Guid.Empty);
            var skinnedAttachments = scene.Objects.Count(worldObject =>
                worldObject.AttachmentPoint != 0 && worldObject.Geometry?.Skin is not null);
            var attachmentSkinPalettes = scene.AvatarAttachmentSkins.Count;
            var attachmentSkinPaletteIds = scene.AvatarAttachmentSkins.Keys.Take(128).ToArray();
            var geometryObjects = scene.Objects
                .Where(worldObject => worldObject.GeometryAssetId != Guid.Empty)
                .Select(worldObject => new
                {
                    worldObject.Id,
                    worldObject.LocalId,
                    geometryType = worldObject.GeometryType,
                    geometryLod = worldObject.GeometryLod,
                    hasGeometry = worldObject.Geometry is not null,
                    position = new[] { worldObject.Position.X, worldObject.Position.Y, worldObject.Position.Z },
                    distance = Vector3.Distance(worldObject.Position, camera),
                })
                .OrderBy(worldObject => worldObject.distance)
                .Take(64)
                .ToArray();
            var nearbyObjects = scene.Objects
                .Select(worldObject =>
                {
                    // Attachment objects keep their pre-attach position; the posed transform is where they render.
                    var displayPosition = scene.AvatarAttachmentTransforms.TryGetValue(worldObject.Id, out var posedTransform)
                        && Matrix4x4.Decompose(posedTransform, out _, out _, out var posedTranslation) == true
                        ? posedTranslation
                        : worldObject.Position;
                    return new
                    {
                        worldObject.Id,
                        worldObject.LocalId,
                        worldObject.ParentLocalId,
                        shape = worldObject.Shape.ToString(),
                        worldObject.GeometryAssetId,
                        worldObject.GeometryType,
                        geometryLod = worldObject.GeometryLod,
                        hasGeometry = worldObject.Geometry is not null,
                        hasSkin = worldObject.Geometry?.Skin is not null,
                        skinJointCount = worldObject.Geometry?.Skin?.JointNames.Length ?? 0,
                        hasSkinWeights = worldObject.Geometry?.SkinWeights is not null,
                        attachmentPoint = worldObject.AttachmentPoint,
                        hasParticles = worldObject.Particles is not null,
                        hasLight = worldObject.Light is not null,
                        hasFlexible = worldObject.Flexible is not null,
                        isMoving = worldObject.IsMoving,
                        sculptType = worldObject.SculptType,
                        prim = new
                        {
                            pathCurve = worldObject.Parameters.PathCurve,
                            profileCurve = worldObject.Parameters.ProfileCurve,
                            pathBegin = worldObject.Parameters.PathBegin,
                            pathEnd = worldObject.Parameters.PathEnd,
                            pathScaleX = worldObject.Parameters.PathScaleX,
                            pathScaleY = worldObject.Parameters.PathScaleY,
                            profileBegin = worldObject.Parameters.ProfileBegin,
                            profileEnd = worldObject.Parameters.ProfileEnd,
                            profileHollow = worldObject.Parameters.ProfileHollow,
                        },
                        position = new[] { worldObject.Position.X, worldObject.Position.Y, worldObject.Position.Z },
                        displayPosition = new[] { displayPosition.X, displayPosition.Y, displayPosition.Z },
                        scale = new[] { worldObject.Scale.X, worldObject.Scale.Y, worldObject.Scale.Z },
                        distance = Vector3.Distance(displayPosition, camera),
                        faceMaterials = Enumerable.Range(0, worldObject.FaceMaterials.Count)
                        .Select(face => new
                        {
                            face,
                            pbrMaterialId = worldObject.FaceMaterials[face].PbrMaterialId,
                            alphaMode = worldObject.FaceMaterials[face].AlphaMode.ToString(),
                            planarMapping = worldObject.FaceMaterials[face].PlanarMapping,
                            textureId = worldObject.FaceMaterials[face].TextureId,
                            textureLoaded = worldObject.FaceMaterials[face].TextureId != Guid.Empty
                                && scene.Textures.ContainsKey(worldObject.FaceMaterials[face].TextureId),
                            color = new[]
                            {
                                worldObject.FaceMaterials[face].Color.X,
                                worldObject.FaceMaterials[face].Color.Y,
                                worldObject.FaceMaterials[face].Color.Z,
                                worldObject.FaceMaterials[face].Color.W,
                            },
                            textureAnimation = worldObject.FaceMaterials[face].TextureAnimation is { } animation
                                ? new
                                {
                                    animation.Mode,
                                    animation.Face,
                                    animation.SizeX,
                                    animation.SizeY,
                                    animation.Start,
                                    animation.Length,
                                    animation.Rate,
                                }
                                : null,
                        })
                        .Where(face => face.textureId != Guid.Empty || face.pbrMaterialId != Guid.Empty || face.color[0] != 1f || face.color[1] != 1f || face.color[2] != 1f)
                        .ToArray(),
                    };
                })
                .OrderBy(worldObject => worldObject.distance)
                .Take(48)
                .ToArray();
            var textures = scene.Textures.Values
                .OrderBy(texture => texture.Id)
                .Select(texture => new
                {
                    texture.Id,
                    texture.Width,
                    texture.Height,
                    texture.HasAlpha,
                    bytes = texture.Rgba.Length,
                })
                .ToArray();
            var terrainMinHeight = scene.Terrain.Count == 0 ? 0f : scene.Terrain.Min(patch => patch.Heights.Min());
            var terrainMaxHeight = scene.Terrain.Count == 0 ? 0f : scene.Terrain.Max(patch => patch.Heights.Max());
            var cameraPatch = scene.Terrain.FirstOrDefault(patch =>
                camera.X >= patch.PatchX * patch.Size
                && camera.X < (patch.PatchX + 1) * patch.Size
                && camera.Y >= patch.PatchY * patch.Size
                && camera.Y < (patch.PatchY + 1) * patch.Size);
            float? cameraTerrainHeight = cameraPatch is null
                ? null
                : cameraPatch.HeightAt(
                    Math.Clamp((int)MathF.Floor(camera.X - cameraPatch.PatchX * cameraPatch.Size), 0, cameraPatch.Size - 1),
                    Math.Clamp((int)MathF.Floor(camera.Y - cameraPatch.PatchY * cameraPatch.Size), 0, cameraPatch.Size - 1));
            var nearestTerrainPatch = scene.Terrain
                .OrderBy(patch =>
                {
                    var x = (patch.PatchX + 0.5f) * patch.Size - camera.X;
                    var y = (patch.PatchY + 0.5f) * patch.Size - camera.Y;
                    return x * x + y * y;
                })
                .FirstOrDefault();

            return new
            {
                revision = scene.Revision,
                generation = scene.Generation,
                avatarGeometryVersion = _viewModel.RenderScene.AvatarGeometryVersion,
                shapeCounts,
                meshObjects,
                geometryAssetCounts,
                skinnedAttachments,
                attachmentSkinPalettes,
                attachmentSkinPaletteIds,
                terrainPatches = scene.Terrain.Count,
                terrainMinHeight,
                terrainMaxHeight,
                terrainCameraHeight = cameraTerrainHeight,
                terrainCamera = new[] { camera.X, camera.Y, camera.Z },
                terrainPatchSample = scene.Terrain
                    .OrderBy(patch => patch.PatchX)
                    .ThenBy(patch => patch.PatchY)
                    .Take(4)
                    .Select(patch => new[] { patch.PatchX, patch.PatchY, patch.Size })
                    .ToArray(),
                terrainPatchXRange = scene.Terrain.Count == 0
                    ? Array.Empty<int>()
                    : new[] { scene.Terrain.Min(patch => patch.PatchX), scene.Terrain.Max(patch => patch.PatchX) },
                terrainPatchYRange = scene.Terrain.Count == 0
                    ? Array.Empty<int>()
                    : new[] { scene.Terrain.Min(patch => patch.PatchY), scene.Terrain.Max(patch => patch.PatchY) },
                terrainNearestPatch = nearestTerrainPatch is null
                    ? null
                    : new
                    {
                        x = nearestTerrainPatch.PatchX,
                        y = nearestTerrainPatch.PatchY,
                        size = nearestTerrainPatch.Size,
                        center = new[]
                        {
                            (nearestTerrainPatch.PatchX + 0.5f) * nearestTerrainPatch.Size,
                            (nearestTerrainPatch.PatchY + 0.5f) * nearestTerrainPatch.Size,
                        },
                    },
                terrainPatchesAboveWater = scene.WaterHeight is { } waterHeight
                    ? scene.Terrain.Count(patch => patch.Heights.Any(height => height > waterHeight))
                    : 0,
                waterHeight = scene.WaterHeight,
                avatars,
                nearbyObjects,
                attachmentTransforms = scene.AvatarAttachmentTransforms
                    .Select(pair =>
                    {
                        var position = Vector3.Transform(Vector3.Zero, pair.Value);
                        return new
                        {
                            objectId = pair.Key,
                            position = new[] { position.X, position.Y, position.Z },
                        };
                    })
                    .OrderBy(entry => entry.position[0])
                    .ToArray(),
                geometryObjects,
                capabilities = _viewModel.Client?.Capabilities.GetGranted() ?? Array.Empty<string>(),
                terrainMaterial = new
                {
                    scene.TerrainMaterial.PbrAdvertised,
                    scene.TerrainMaterial.PbrTransformsAdvertised,
                    pbrMaterials = scene.TerrainMaterial.PbrMaterials
                        .Select(material => material is null ? null : new
                        {
                            material.PbrMaterialId,
                            baseColorTextureId = material.TextureId,
                            material.NormalTextureId,
                            material.PbrMetallicRoughnessTextureId,
                            material.PbrEmissiveTextureId,
                        })
                        .ToArray(),
                    textureIds = scene.TerrainMaterial.LegacyTextureIds
                        .Select(textureId => new
                        {
                            textureId,
                            loaded = scene.Textures.ContainsKey(textureId),
                        })
                        .ToArray(),
                    heightStarts = scene.TerrainMaterial.HeightStarts,
                    heightRanges = scene.TerrainMaterial.HeightRanges,
                },
                textures,
            };
        }

        private static uint ComputeGeometryHash(WorldAvatarGeometry geometry)
        {
            var hash = 2166136261u;
            foreach (var position in geometry.Positions)
            {
                hash = (hash ^ BitConverter.SingleToUInt32Bits(position.X)) * 16777619u;
                hash = (hash ^ BitConverter.SingleToUInt32Bits(position.Y)) * 16777619u;
                hash = (hash ^ BitConverter.SingleToUInt32Bits(position.Z)) * 16777619u;
            }

            return hash;
        }

        private object BuildAvatarSnapshot(
            WorldSceneObject worldObject,
            IReadOnlyDictionary<Guid, WorldAvatarGeometry> geometries)
        {
            geometries.TryGetValue(worldObject.Id, out var geometry);
            return new
            {
                id = worldObject.Id,
                localId = worldObject.LocalId,
                position = new[] { worldObject.Position.X, worldObject.Position.Y, worldObject.Position.Z },
                rotation = new[] { worldObject.Rotation.X, worldObject.Rotation.Y, worldObject.Rotation.Z, worldObject.Rotation.W },
                scale = new[] { worldObject.Scale.X, worldObject.Scale.Y, worldObject.Scale.Z },
                hasTrueGeometry = geometry is { VertexCount: > 0 },
                visualParameterCount = _viewModel.GetAvatarVisualParameterCount(worldObject.Id),
                vertexCount = geometry?.VertexCount ?? 0,
                triangleCount = geometry?.TriangleCount ?? 0,
                geometryHash = geometry is { VertexCount: > 0 } hashGeometry ? ComputeGeometryHash(hashGeometry) : 0,
                materialFaces = geometry is null
                    ? Array.Empty<int>()
                    : geometry.MaterialSlots.Distinct().OrderBy(face => face).ToArray(),
                faceBounds = geometry is { VertexCount: > 0 } liveGeometry
                    ? (object)liveGeometry.MaterialSlots
                        .Select((face, index) => (face, position: liveGeometry.Positions[index]))
                        .GroupBy(item => item.face)
                        .OrderBy(group => group.Key)
                        .Select(group => new
                        {
                            face = group.Key,
                            min = new[]
                            {
                                group.Min(item => item.position.X),
                                group.Min(item => item.position.Y),
                                group.Min(item => item.position.Z),
                            },
                            max = new[]
                            {
                                group.Max(item => item.position.X),
                                group.Max(item => item.position.Y),
                                group.Max(item => item.position.Z),
                            },
                        })
                        .ToArray()
                    : Array.Empty<object>(),
                faceTextures = Enumerable.Range(0, worldObject.FaceMaterials.Count)
                    .Where(face => worldObject.FaceMaterials[face].TextureId != Guid.Empty)
                    .Select(face => new
                    {
                        face,
                        textureId = worldObject.FaceMaterials[face].TextureId,
                        color = new[]
                        {
                            worldObject.FaceMaterials[face].Color.X,
                            worldObject.FaceMaterials[face].Color.Y,
                            worldObject.FaceMaterials[face].Color.Z,
                            worldObject.FaceMaterials[face].Color.W,
                        },
                    })
                    .ToArray(),
                physicsDrivenWeights = _viewModel.GetAvatarPhysicsDrivenWeights(worldObject.Id)
                    .OrderBy(pair => pair.Key)
                    .Select(pair => new { id = pair.Key, weight = pair.Value })
                    .ToArray(),
                hairMorphs = _viewModel.GetAvatarHairMorphDiagnostics(worldObject.Id),
            };
        }

        private static object BuildEventSnapshot(IReadOnlyDictionary<string, string> query)
        {
            long after = 0;
            if (query.TryGetValue("after", out var afterText) == true)
            {
                _ = long.TryParse(afterText, out after);
            }

            var events = DiagnosticsHub.Snapshot(Math.Max(0, after))
                .Select(entry => new
                {
                    sequence = entry.Sequence,
                    timestamp = entry.Timestamp,
                    category = entry.Category,
                    message = entry.Message,
                    data = entry.Data,
                })
                .ToArray();
            return new { events };
        }

        private async Task<HttpResponse> CaptureScreenshotAsync(CancellationToken token)
        {
            WorldViewportCapture? capture;
            try
            {
                capture = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor();
                    return viewport is null
                        ? Task.FromResult<WorldViewportCapture?>(null)
                        : viewport.CaptureFrameAsync(TimeSpan.FromSeconds(10), token);
                }).ConfigureAwait(false);
            }
            catch (NotSupportedException exception)
            {
                return JsonResponse(501, new { error = exception.Message });
            }

            if (capture is null)
            {
                return JsonResponse(503, new
                {
                    error = "The 3D viewport did not render a capturable frame. Select the World tab and wait for the scene to load.",
                });
            }

            if (capture.Width > 4096 || capture.Height > 4096)
            {
                return JsonResponse(413, new { error = "The viewport is too large to capture." });
            }

            var png = PngEncoder.EncodeRgbaBottomUp(capture.Width, capture.Height, capture.RgbaPixelsBottomUp);
            if (png.Length > MaximumScreenshotBytes)
            {
                return JsonResponse(413, new { error = "The encoded screenshot is too large." });
            }

            DiagnosticsHub.Record("screenshot", "Captured the 3D viewport.", new
            {
                width = capture.Width,
                height = capture.Height,
                bytes = png.Length,
            });
            return new HttpResponse(200, "image/png", png);
        }

        /// <summary>Diagnostics: lists every HUD triangle under a viewport point, nearest first.</summary>
        private async Task<HttpResponse> HudPickResponse(IReadOnlyDictionary<string, string> query)
        {
            var x = query.TryGetValue("x", out var xText)
                && double.TryParse(xText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsedX)
                ? parsedX
                : double.NaN;
            var y = query.TryGetValue("y", out var yText)
                && double.TryParse(yText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsedY)
                ? parsedY
                : double.NaN;
            if (double.IsFinite(x) == false || double.IsFinite(y) == false)
            {
                return JsonResponse(400, new { error = "Pass the viewport point as ?x=<pixels>&y=<pixels>." });
            }

            var result = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var viewport = _viewportAccessor();
                return viewport is null
                    ? (object)new { available = false, hits = Array.Empty<object>() }
                    : viewport.DescribeHudPick(x, y);
            });
            return JsonResponse(200, result);
        }

        private async Task<HttpResponse> HudMeshResponse()
        {
            var result = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var viewport = _viewportAccessor();
                return viewport is null
                    ? (object)new { available = false, groups = Array.Empty<object>(), batches = Array.Empty<object>() }
                    : viewport.DescribeHudMesh();
            });
            return JsonResponse(200, result);
        }

        private HttpResponse TextureResponse(IReadOnlyDictionary<string, string> query)
        {
            if (query.TryGetValue("id", out var idText) == false
                || Guid.TryParse(idText, out var textureId) == false
                || textureId == Guid.Empty)
            {
                return JsonResponse(400, new { error = "Pass the loaded texture id as ?id=<uuid>." });
            }

            var scene = _viewModel.RenderScene.Capture();
            if (scene.Textures.TryGetValue(textureId, out var texture) == false)
            {
                return JsonResponse(404, new { error = "The texture is not loaded in the scene cache.", textureId });
            }

            try
            {
                if (texture.Rgba.LongLength < (long)texture.Width * texture.Height * 4)
                {
                    return JsonResponse(409, new
                    {
                        error = "The scene released this texture's CPU pixels after its compressed GPU upload.",
                        textureId,
                    });
                }

                var png = PngEncoder.EncodeRgbaTopDown(texture.Width, texture.Height, texture.Rgba);
                return new HttpResponse(200, "image/png", png);
            }
            catch (ArgumentException exception)
            {
                return JsonResponse(409, new { error = exception.Message, textureId });
            }
        }

        private async Task<HttpResponse> HandleInputAsync(HttpRequest request, CancellationToken token)
        {
            using var document = JsonDocument.Parse(request.Body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("The input body must be a JSON object.");
            }

            var action = ReadString(root, "action");
            if (string.Equals(action, "teleport", StringComparison.Ordinal) == true)
            {
                return await HandleTeleportAsync(root, token).ConfigureAwait(false);
            }
            if (string.Equals(action, "turn", StringComparison.Ordinal) == true)
            {
                var client = _viewModel.Client ?? throw new HttpRequestException(503, "The viewer is not connected.");
                var direction = new Vector3(
                    (float)ReadNumber(root, "x"),
                    (float)ReadNumber(root, "y"),
                    (float)ReadNumber(root, "z"));
                await client.Movement.TurnTowardAsync(direction, token).ConfigureAwait(false);
                return JsonResponse(200, new { ok = true, action = "turn" });
            }
            if (string.Equals(action, "walk", StringComparison.Ordinal) == true)
            {
                var client = _viewModel.Client ?? throw new HttpRequestException(503, "The viewer is not connected.");
                await client.Movement.SetInputAsync(MovementControls.Forward, token).ConfigureAwait(false);
                return JsonResponse(200, new { ok = true, action = "walk" });
            }
            if (string.Equals(action, "stopWalking", StringComparison.Ordinal) == true)
            {
                var client = _viewModel.Client ?? throw new HttpRequestException(503, "The viewer is not connected.");
                await client.Movement.StopAsync(token).ConfigureAwait(false);
                return JsonResponse(200, new { ok = true, action = "stopWalking" });
            }
            if (string.Equals(action, "stand", StringComparison.Ordinal) == true)
            {
                var client = _viewModel.Client ?? throw new HttpRequestException(503, "The viewer is not connected.");
                await client.Movement.StandAsync(token).ConfigureAwait(false);
                return JsonResponse(200, new { ok = true, action = "stand" });
            }

            if (string.Equals(action, "quality", StringComparison.Ordinal) == true)
            {
                var level = (int)Math.Clamp(ReadNumber(root, "level"), 0, 3);
                await Dispatcher.UIThread.InvokeAsync(() => _viewModel.WorldQualityLevel = level);
                return JsonResponse(200, new { ok = true, action = "quality", level });
            }

            if (string.Equals(action, "login", StringComparison.Ordinal) == true)
            {
                var started = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var command = _viewModel.Login.ConnectCommand;
                    if (_viewModel.IsConnected == true || command.CanExecute(null) == false)
                    {
                        return false;
                    }

                    command.Execute(null);
                    return true;
                });
                return JsonResponse(200, new { ok = started, action = "login" });
            }

            if (string.Equals(action, "physicsTest", StringComparison.Ordinal) == true)
            {
                var physicsTestEnabled = root.TryGetProperty("enabled", out var physicsTestProperty) == true
                    && physicsTestProperty.ValueKind == JsonValueKind.True;
                await Dispatcher.UIThread.InvokeAsync(
                    () => _viewModel.SetPhysicsTestEnabled(physicsTestEnabled));
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "physicsTest",
                    enabled = physicsTestEnabled,
                });
            }

            if (string.Equals(action, "touchHud", StringComparison.Ordinal) == true)
            {
                return await HandleTouchHudAsync(root, token).ConfigureAwait(false);
            }

            if (string.Equals(action, "objectFlags", StringComparison.Ordinal) == true)
            {
                var objectId = Guid.Parse(ReadString(root, "objectId"));
                var client = _viewModel.Client ?? throw new HttpRequestException(503, "The viewer is not connected.");
                var snapshot = client.Objects.GetObserved().FirstOrDefault(item => item.Id == objectId);
                return JsonResponse(200, new
                {
                    ok = snapshot is not null,
                    objectId,
                    snapshot?.LocalId,
                    flags = snapshot?.Flags.ToString(),
                    touchable = snapshot?.Flags.HasFlag(ObjectFlags.HandlesTouch),
                    clickAction = snapshot?.ClickAction?.ToString(),
                    attachmentItemId = snapshot?.AttachmentItemId,
                    nameValues = snapshot?.NameValues,
                });
            }

            var result = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var viewport = _viewportAccessor();
                if (action is "selectWorld" or "selectChat")
                {
                    _selectCenterTab(action == "selectWorld" ? "world" : "chat");
                    viewport = _viewportAccessor();
                }
                else if (viewport is null)
                {
                    throw new HttpRequestException(503, "The 3D viewport is not available.");
                }

                WorldViewport RequireViewport()
                {
                    return viewport ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                }

                Guid? avatarPickId = null;
                switch (action)
                {
                    case "selectWorld":
                    case "selectChat":
                        break;
                    case "press":
                        RequireViewport().InjectPointerPressed(
                            ReadNumber(root, "x"),
                            ReadNumber(root, "y"),
                            ReadString(root, "button", "left"),
                            ReadCameraModifiers(root));
                        break;
                    case "move":
                        RequireViewport().InjectPointerMoved(ReadNumber(root, "x"), ReadNumber(root, "y"), ReadCameraModifiers(root));
                        break;
                    case "release":
                        RequireViewport().InjectPointerReleased();
                        break;
                    case "wheel":
                        RequireViewport().InjectWheel(ReadNumber(root, "deltaY"));
                        break;
                    case "orbit":
                        RequireViewport().Camera?.Orbit((float)ReadNumber(root, "yaw"), (float)ReadNumber(root, "pitch"));
                        break;
                    case "zoom":
                        RequireViewport().Camera?.Zoom((float)ReadNumber(root, "amount"));
                        break;
                    case "resetCamera":
                        RequireViewport().Camera?.ResetView();
                        break;
                    case "pickAvatar":
                        avatarPickId = RequireViewport().TryPickAvatarAt(
                            ReadNumber(root, "x"),
                            ReadNumber(root, "y"),
                            out var pickedAvatarId) == true
                            ? pickedAvatarId
                            : null;
                        break;
                    case "pointShadows":
                        var pointShadowsEnabled = root.TryGetProperty("enabled", out var enabledProperty) == true
                            && enabledProperty.ValueKind == JsonValueKind.True;
                        RequireViewport().SetPointShadowsEnabled(pointShadowsEnabled);
                        break;
                    case "directionalShadows":
                        var directionalShadowsEnabled = root.TryGetProperty("enabled", out var directionalProperty) == true
                            && directionalProperty.ValueKind == JsonValueKind.True;
                        RequireViewport().SetDirectionalShadowsEnabled(directionalShadowsEnabled);
                        break;
                    case "terrainDebug":
                        var terrainDebugEnabled = root.TryGetProperty("enabled", out var terrainDebugProperty) == true
                            && terrainDebugProperty.ValueKind == JsonValueKind.True;
                        RequireViewport().SetTerrainDebugEnabled(terrainDebugEnabled);
                        break;
                    case "performanceOverlay":
                        var performanceOverlayEnabled = root.TryGetProperty("enabled", out var performanceProperty) == true
                            && performanceProperty.ValueKind == JsonValueKind.True;
                        RequireViewport().ShowPerformanceDetails = performanceOverlayEnabled;
                        break;
                    case "bloom":
                        var bloomEnabled = root.TryGetProperty("enabled", out var bloomProperty) == true
                            && bloomProperty.ValueKind == JsonValueKind.True;
                        RequireViewport().SetBloomEnabled(bloomEnabled);
                        break;
                    case "attachmentBones":
                        var attachmentBonesEnabled = root.TryGetProperty("enabled", out var attachmentProperty) == true
                            && attachmentProperty.ValueKind == JsonValueKind.True;
                        _viewModel.SetAttachmentBonesEnabled(attachmentBonesEnabled);
                        break;
                    case "water":
                        var waterEnabled = root.TryGetProperty("enabled", out var waterProperty) == true
                            && waterProperty.ValueKind == JsonValueKind.True;
                        RequireViewport().SetWaterEnabled(waterEnabled);
                        break;
                    default:
                        throw new ArgumentException($"Unknown input action '{action}'.");
                }

                return new
                {
                    ok = true,
                    action,
                    selectedObjectText = viewport?.SelectedObjectText,
                    selectedObjectId = viewport?.SelectedObjectId,
                    hasSelection = viewport?.HasSelectedObject,
                    avatarObjectId = avatarPickId,
                    status = viewport?.StatusText,
                    camera = viewport?.Camera is { } camera ? CaptureCameraStatus(camera) : null,
                };
            });

            DiagnosticsHub.Record("input", "Synthetic viewport input.", new
            {
                action,
                request.Body.Length,
            });
            return JsonResponse(200, result);
        }

        /// <summary>
        /// Diagnostics: touches the HUD surface under a viewport point with a caller-adjustable SurfaceInfo.
        /// The pick supplies the face and the ST/UV the real click path would send; optional flip flags and
        /// explicit stU/stV/uvU/uvV values let a caller exercise the llDetectedTouchFace/ST/UV conventions
        /// without rebuilding or moving the pointer.
        /// </summary>
        private async Task<HttpResponse> HandleTouchHudAsync(JsonElement root, CancellationToken token)
        {
            var x = ReadNumber(root, "x");
            var y = ReadNumber(root, "y");
            int? face = TryReadNumber(root, "face", out var faceValue)
                ? (int)faceValue
                : null;
            var cullBackFaces = ReadFlag(root, "includeBackFaces") == false;
            var pick = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var viewport = _viewportAccessor()
                    ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                return viewport.PickHudForDiagnostics(x, y, face, cullBackFaces);
            });
            if (pick is not { } hit)
            {
                return JsonResponse(404, new { error = "No HUD surface under the point.", x, y, face });
            }

            var localId = _viewModel.RenderScene.Capture().Objects
                .FirstOrDefault(worldObject => worldObject.Id == hit.ObjectId)?.LocalId ?? 0;
            var st = hit.StCoordinate;
            var uv = hit.UvCoordinate;
            if (ReadFlag(root, "stFlipU") == true)
            {
                st.X = 1 - st.X;
            }

            if (ReadFlag(root, "stFlipV") == true)
            {
                st.Y = 1 - st.Y;
            }

            if (ReadFlag(root, "uvFlipU") == true)
            {
                uv.X = 1 - uv.X;
            }

            if (ReadFlag(root, "uvFlipV") == true)
            {
                uv.Y = 1 - uv.Y;
            }

            if (TryReadNumber(root, "stU", out var stU) == true)
            {
                st.X = (float)stU;
            }

            if (TryReadNumber(root, "stV", out var stV) == true)
            {
                st.Y = (float)stV;
            }

            if (TryReadNumber(root, "uvU", out var uvU) == true)
            {
                uv.X = (float)uvU;
            }

            if (TryReadNumber(root, "uvV", out var uvV) == true)
            {
                uv.Y = (float)uvV;
            }

            var surfaceFace = TryReadNumber(root, "surfaceFace", out var surfaceFaceValue)
                ? (int)surfaceFaceValue
                : hit.FaceIndex;
            if (ReadFlag(root, "menuTouch") == true)
            {
                // The viewer's menu touch sends the uninitialized pick; use it to separate a surface
                // convention problem from touches never reaching the script at all.
                await _viewModel.TouchObjectAsync(hit.ObjectId, "HUD object", announce: false).ConfigureAwait(false);
                DiagnosticsHub.Record("touch-hud", "Diagnostics HUD menu touch sent.", new
                {
                    objectId = hit.ObjectId,
                });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "touchHud",
                    objectId = hit.ObjectId,
                    localId,
                    menuTouch = true,
                });
            }

            var position = new Vector3(
                TryReadNumber(root, "posX", out var posX) ? (float)posX : 0,
                TryReadNumber(root, "posY", out var posY) ? (float)posY : 0,
                TryReadNumber(root, "posZ", out var posZ) ? (float)posZ : 0);
            var normal = new Vector3(
                TryReadNumber(root, "normalX", out var normalX) ? (float)normalX : 0,
                TryReadNumber(root, "normalY", out var normalY) ? (float)normalY : 0,
                TryReadNumber(root, "normalZ", out var normalZ) ? (float)normalZ : 1);
            var binormal = new Vector3(
                TryReadNumber(root, "binormalX", out var binormalX) ? (float)binormalX : 1,
                TryReadNumber(root, "binormalY", out var binormalY) ? (float)binormalY : 0,
                TryReadNumber(root, "binormalZ", out var binormalZ) ? (float)binormalZ : 0);
            var surface = new TouchSurfaceInfo(
                new Vector3(uv.X, uv.Y, 0),
                new Vector3(st.X, st.Y, 0),
                surfaceFace,
                position,
                normal,
                binormal);
            await _viewModel.TouchObjectAsync(hit.ObjectId, "HUD object", surface, announce: false).ConfigureAwait(false);
            DiagnosticsHub.Record("touch-hud", "Diagnostics HUD touch sent.", new
            {
                objectId = hit.ObjectId,
                face = surfaceFace,
                stU = st.X,
                stV = st.Y,
                uvU = uv.X,
                uvV = uv.Y,
            });
            return JsonResponse(200, new
            {
                ok = true,
                action = "touchHud",
                objectId = hit.ObjectId,
                localId,
                face = surfaceFace,
                st = new[] { st.X, st.Y },
                uv = new[] { uv.X, uv.Y },
                pickedSt = new[] { hit.StCoordinate.X, hit.StCoordinate.Y },
                pickedUv = new[] { hit.UvCoordinate.X, hit.UvCoordinate.Y },
            });
        }

        private async Task<HttpResponse> HandleTeleportAsync(JsonElement root, CancellationToken token)
        {
            var client = _viewModel.Client ?? throw new HttpRequestException(503, "The viewer is not connected.");
            var position = new Vector3(
                (float)ReadNumber(root, "x"),
                (float)ReadNumber(root, "y"),
                (float)ReadNumber(root, "z"));
            Vector3? lookAt = null;
            if (TryReadNumber(root, "lookAtX", out var lookAtX) == true
                && TryReadNumber(root, "lookAtY", out var lookAtY) == true
                && TryReadNumber(root, "lookAtZ", out var lookAtZ) == true)
            {
                lookAt = new Vector3((float)lookAtX, (float)lookAtY, (float)lookAtZ);
            }

            DiagnosticsHub.Record("input", "Teleport requested.", new
            {
                position = new[] { position.X, position.Y, position.Z },
            });
            using var teleportTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            teleportTimeout.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                await client.Movement.StandAsync(teleportTimeout.Token).ConfigureAwait(false);
                var result = await client.Movement.TeleportWithinRegionAsync(position, lookAt, teleportTimeout.Token).ConfigureAwait(false);
                DiagnosticsHub.Record("input", "Teleported within region.", new
                {
                    position = new[] { position.X, position.Y, position.Z },
                    result = new[] { result.Position.X, result.Position.Y, result.Position.Z },
                });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "teleport",
                    regionHandle = result.RegionHandle,
                    position = new[] { result.Position.X, result.Position.Y, result.Position.Z },
                    lookAt = new[] { result.LookAt.X, result.LookAt.Y, result.LookAt.Z },
                });
            }

            catch (OperationCanceledException) when (teleportTimeout.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                DiagnosticsHub.Record("input", "Teleport timed out.", new
                {
                    position = new[] { position.X, position.Y, position.Z },
                });
                return JsonResponse(503, new { error = "The simulator did not confirm the teleport in time." });
            }
            catch (Exception exception) when (exception is LocalTeleportException or InvalidOperationException or ArgumentException)
            {
                DiagnosticsHub.Record("input", "Teleport failed.", new
                {
                    type = exception.GetType().Name,
                    message = exception.Message,
                });
                return JsonResponse(409, new { error = exception.Message });
            }
        }

        private static KeyModifiers ReadCameraModifiers(JsonElement root)
        {
            var value = ReadString(root, "modifiers", "None");
            if (Enum.TryParse<KeyModifiers>(value, ignoreCase: true, out var modifiers) == false
                || (modifiers & ~(KeyModifiers.Alt | KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Meta)) != 0)
            {
                throw new ArgumentException("Camera modifiers must be comma-separated Alt, Control, Shift, or Meta names.");
            }
            return modifiers;
        }

        private static object CaptureCameraStatus(WorldCamera camera)
        {
            var view = camera.CaptureView();
            var pose = camera.CapturePose();
            return new
            {
                position = new[] { view.Position.X, view.Position.Y, view.Position.Z },
                heading = new[] { view.Heading.X, view.Heading.Y, view.Heading.Z },
                orbitYaw = view.OrbitYaw,
                orbitPitch = view.OrbitPitch,
                distance = view.Distance,
                focusDistance = Vector3.Distance(pose.Eye, pose.Focus),
                eye = new[] { pose.Eye.X, pose.Eye.Y, pose.Eye.Z },
                focus = new[] { pose.Focus.X, pose.Focus.Y, pose.Focus.Z },
                followingAvatar = camera.IsFollowingAvatar,
            };
        }

        private static bool TryReadNumber(JsonElement element, string name, out double value)
        {
            value = 0;
            return element.TryGetProperty(name, out var property) == true
                && property.ValueKind == JsonValueKind.Number
                && property.TryGetDouble(out value) == true
                && double.IsFinite(value) == true;
        }

        private static bool IsTokenAuthorized(HttpRequest request, string expectedToken)
        {
            if (request.Headers.TryGetValue("Authorization", out var authorization) == true)
            {
                const string Prefix = "Bearer ";
                if (authorization.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) == true
                    && string.Equals(authorization[Prefix.Length..].Trim(), expectedToken, StringComparison.Ordinal) == true)
                {
                    return true;
                }
            }

            if (request.Headers.TryGetValue("X-Diagnostics-Token", out var directToken) == true
                && string.Equals(directToken, expectedToken, StringComparison.Ordinal) == true)
            {
                return true;
            }

            return request.Query.TryGetValue("token", out var queryToken) == true
                && string.Equals(queryToken, expectedToken, StringComparison.Ordinal) == true;
        }

        private static string ReadString(JsonElement element, string name, string? defaultValue = null)
        {
            if (element.TryGetProperty(name, out var property) == true && property.ValueKind == JsonValueKind.String)
            {
                return property.GetString() ?? string.Empty;
            }

            return defaultValue ?? throw new InvalidDataException($"The input body must include a string '{name}'.");
        }

        private static bool ReadFlag(JsonElement element, string name)
        {
            return element.TryGetProperty(name, out var property) == true
                && property.ValueKind == JsonValueKind.True;
        }

        private static double ReadNumber(JsonElement element, string name)
        {
            if (element.TryGetProperty(name, out var property) == true
                && property.ValueKind == JsonValueKind.Number
                && property.TryGetDouble(out var value) == true
                && double.IsFinite(value) == true)
            {
                return value;
            }

            throw new InvalidDataException($"The input body must include a finite number '{name}'.");
        }

        private static HttpResponse JsonResponse(int statusCode, object value)
        {
            return new HttpResponse(statusCode, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(value));
        }

        private static async Task<HttpRequest?> ReadRequestAsync(NetworkStream stream, CancellationToken token)
        {
            var headerBuffer = new MemoryStream();
            var chunk = new byte[4096];
            var headerEnd = -1;
            while (headerEnd < 0)
            {
                if (headerBuffer.Length > MaximumHeaderBytes)
                {
                    return null;
                }

                var read = await stream.ReadAsync(chunk, token).ConfigureAwait(false);
                if (read == 0)
                {
                    return null;
                }

                headerBuffer.Write(chunk, 0, read);
                headerEnd = FindHeaderEnd(headerBuffer.GetBuffer(), checked((int)headerBuffer.Length));
            }

            var allBytes = headerBuffer.ToArray();
            var headerText = Encoding.ASCII.GetString(allBytes, 0, headerEnd);
            var lines = headerText.Split("\r\n", StringSplitOptions.None);
            var requestLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (requestLine.Length < 2)
            {
                return null;
            }

            var method = requestLine[0].ToUpperInvariant();
            var target = requestLine[1];
            var queryIndex = target.IndexOf('?');
            var path = queryIndex < 0 ? target : target[..queryIndex];
            var query = queryIndex < 0 ? string.Empty : target[(queryIndex + 1)..];
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var index = 1; index < lines.Length; index++)
            {
                var separator = lines[index].IndexOf(':');
                if (separator > 0)
                {
                    headers[lines[index][..separator].Trim()] = lines[index][(separator + 1)..].Trim();
                }
            }

            var contentLength = 0;
            if (headers.TryGetValue("Content-Length", out var lengthText) == true
                && int.TryParse(lengthText, out var parsedLength) == true)
            {
                contentLength = parsedLength;
            }

            if (contentLength < 0 || contentLength > MaximumBodyBytes)
            {
                return null;
            }

            var bodyOffset = headerEnd + 4;
            var availableBody = allBytes.Length - bodyOffset;
            var body = new byte[contentLength];
            if (availableBody > 0)
            {
                Array.Copy(allBytes, bodyOffset, body, 0, Math.Min(availableBody, contentLength));
            }

            var remaining = contentLength - Math.Min(availableBody, contentLength);
            var bodyOffsetWritten = Math.Min(availableBody, contentLength);
            while (remaining > 0)
            {
                var read = await stream.ReadAsync(body.AsMemory(bodyOffsetWritten, remaining), token).ConfigureAwait(false);
                if (read == 0)
                {
                    return null;
                }

                bodyOffsetWritten += read;
                remaining -= read;
            }

            return new HttpRequest(method, Uri.UnescapeDataString(path), ParseQuery(query), headers, body);
        }

        private static int FindHeaderEnd(byte[] buffer, int length)
        {
            for (var index = 0; index + 3 < length; index++)
            {
                if (buffer[index] == '\r' && buffer[index + 1] == '\n' && buffer[index + 2] == '\r' && buffer[index + 3] == '\n')
                {
                    return index;
                }
            }

            return -1;
        }

        private static Dictionary<string, string> ParseQuery(string query)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(query) == true)
            {
                return values;
            }

            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = pair.IndexOf('=');
                var key = separator < 0 ? pair : pair[..separator];
                var value = separator < 0 ? string.Empty : pair[(separator + 1)..];
                values[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(value);
            }

            return values;
        }

        private static async Task WriteResponseAsync(NetworkStream stream, HttpResponse response, CancellationToken token)
        {
            var reason = response.StatusCode switch
            {
                200 => "OK",
                400 => "Bad Request",
                401 => "Unauthorized",
                404 => "Not Found",
                409 => "Conflict",
                413 => "Payload Too Large",
                501 => "Not Implemented",
                503 => "Service Unavailable",
                _ => "Error",
            };
            var headers = $"HTTP/1.1 {response.StatusCode} {reason}\r\n"
                + $"Content-Type: {response.ContentType}\r\n"
                + $"Content-Length: {response.Body.Length}\r\n"
                + "Cache-Control: no-store\r\n"
                + "Connection: close\r\n"
                + "\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), token).ConfigureAwait(false);
            if (response.Body.Length > 0)
            {
                await stream.WriteAsync(response.Body, token).ConfigureAwait(false);
            }
        }

        private sealed record HttpRequest(
            string Method,
            string Path,
            IReadOnlyDictionary<string, string> Query,
            IReadOnlyDictionary<string, string> Headers,
            byte[] Body);

        private sealed record HttpResponse(int StatusCode, string ContentType, byte[] Body);

        private sealed class HttpRequestException : Exception
        {
            public HttpRequestException(int statusCode, string message) : base(message)
            {
                StatusCode = statusCode;
            }

            public int StatusCode { get; }
        }
    }
}
