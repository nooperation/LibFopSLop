using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Runtime;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.ViewModels;
using SkiaSharp;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Opt-in loopback HTTP endpoint for renderer feedback. It starts only when
    /// <see cref="DiagnosticsHub.IsEnabled"/> is true, binds 127.0.0.1, and exposes status, scene summaries,
    /// event polling, framebuffer PNG captures, and synthetic viewport input. Normal clients never start it.
    /// </summary>
    public sealed partial class DiagnosticsServer : IAsyncDisposable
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
        // Managed allocation and GC counts since the last resetPerformance/benchmark action. Frame
        // percentiles alone cannot distinguish steady-state GC churn from a slow draw pass; pairing the
        // two windows makes "audit every frame stage for allocations" a single GET /status.
        private readonly Lock _performanceWindowGate = new();
        private long _performanceWindowTimestamp;
        private long _performanceWindowAllocatedBytes;
        private int _performanceWindowGen0;
        private int _performanceWindowGen1;
        private int _performanceWindowGen2;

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
            ResetPerformanceWindow();
            _acceptLoop = AcceptLoopAsync(_stop.Token);
        }

        public int Port { get; }

        public string Url => $"http://127.0.0.1:{Port}/";

        /// <summary>Set by the main window; focuses the World tab's bottom nearby-chat bar.</summary>
        public Action? FocusWorldChat { get; set; }

        /// <summary>Set by the main window; reports whether the world chat bar owns keyboard focus.</summary>
        public Func<bool>? WorldChatFocused { get; set; }

        /// <summary>Set by the app; the main window for UI-tree diagnostics even when the World tab is not attached.</summary>
        public Func<TopLevel?>? TopLevelAccessor { get; set; }

        private TopLevel? GetUiTopLevel()
        {
            return TopLevelAccessor?.Invoke()
                ?? (_viewportAccessor() is { } viewport ? TopLevel.GetTopLevel(viewport) : null);
        }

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
                    ("GET", "/memory") => await MemoryResponse().ConfigureAwait(false),
                    ("GET", "/nativememory") => await NativeMemoryResponse(request.Query).ConfigureAwait(false),
                    ("GET", "/allocations") => await AllocationsResponse(request).ConfigureAwait(false),
                    ("GET", "/world") => JsonResponse(200, BuildWorldSnapshot(request.Query)),
                    ("GET", "/environment") => await EnvironmentResponse(request.Query, token).ConfigureAwait(false),
                    ("GET", "/events") or ("GET", "/logs") => JsonResponse(200, BuildEventSnapshot(request.Query)),
                    ("GET", "/chat") => await ChatResponseAsync(request.Query).ConfigureAwait(false),
                    ("GET", "/rlv") => JsonResponse(200, await Dispatcher.UIThread.InvokeAsync(_viewModel.RlvSnapshot)),
                    ("GET", "/ui") => await UiResponseAsync(request.Query).ConfigureAwait(false),
                    ("GET", "/screenshot") or ("GET", "/screenshot.png") => await CaptureScreenshotAsync(token).ConfigureAwait(false),
                    ("GET", "/snapshot") => await CaptureSnapshotAsync(request.Query, token).ConfigureAwait(false),
                    ("GET", "/texture") => await TextureResponse(request.Query, token).ConfigureAwait(false),
                    ("GET", "/material") => await MaterialAssetResponse(request.Query, token).ConfigureAwait(false),
                    ("GET", "/pbr") => await PbrMaterialResponse(request.Query, token).ConfigureAwait(false),
                    ("GET", "/textures") => await TexturesResponse(request.Query).ConfigureAwait(false),
                    ("GET", "/avatars") => await AvatarsResponse(request.Query).ConfigureAwait(false),
                    ("GET", "/pathfinding") => await PathfindingResponse(request.Query).ConfigureAwait(false),
                    ("GET", "/avatarxml") => AvatarXmlResponse(request.Query),
                    ("GET", "/objects") => await ObjectsResponse(request.Query).ConfigureAwait(false),
                    ("GET", "/parcel") => await ParcelResponse().ConfigureAwait(false),
                    ("GET", "/scriptprompts") => await ScriptPromptsResponseAsync().ConfigureAwait(false),
                    ("GET", "/offers") => await OffersResponseAsync().ConfigureAwait(false),
                    ("GET", "/gestures") => GesturesResponse(),
                    ("GET", "/animations") => await AnimationsResponseAsync().ConfigureAwait(false),
                    ("GET", "/animesh") => await AnimeshResponseAsync().ConfigureAwait(false),
                    ("GET", "/animation") => await AnimationInspectionResponseAsync(request.Query).ConfigureAwait(false),
                    ("GET", "/skeleton") => await SkeletonResponseAsync(request.Query).ConfigureAwait(false),
                    ("GET", "/effects") => EffectsResponse(),
                    ("GET", "/hover") => HoverResponse(),
                    ("GET", "/lookat") => JsonResponse(200, new
                    {
                        // What our own effect currently sends (after timeouts), and every retained row.
                        sent = _viewModel.Client?.Effects.LookAtTarget.ToString(),
                        rows = _viewModel.CaptureLookAtStates().Select(row => new
                        {
                            avatarId = row.AvatarId,
                            targetId = row.TargetId,
                            targetType = row.TargetType,
                            usesObjectTarget = row.UsesObjectTarget,
                            hasHeadMotion = row.HasHeadMotion,
                            offset = new[] { row.Offset.X, row.Offset.Y, row.Offset.Z },
                        }).ToArray(),
                    }),
                    ("GET", "/inventory") => await InventoryResponseAsync(request.Query, token).ConfigureAwait(false),
                    ("GET", "/sculptmap") => SculptMapResponse(request.Query),
                    ("GET", "/object") => ObjectResponse(request.Query),
                    ("GET", "/objectinventory") => await ObjectInventoryResponseAsync(request.Query, token).ConfigureAwait(false),
                    ("GET", "/pose") => AvatarPoseResponse(request.Query),
                    ("GET", "/overrides") => AvatarOverridesResponse(request.Query),
                    ("GET", "/hudpick") => await HudPickResponse(request.Query).ConfigureAwait(false),
                    ("GET", "/pick") => await PickResponse(request.Query).ConfigureAwait(false),
                    ("GET", "/camera") => await CameraResponse().ConfigureAwait(false),
                    ("GET", "/lights") => await LightsResponse().ConfigureAwait(false),
                    ("GET", "/frames") => await FramesResponse(request).ConfigureAwait(false),
                    ("GET", "/crash") => CrashResponse(),
                    ("GET", "/materials") => MaterialsResponse(request),
                    ("GET", "/impostor") => await ImpostorResponse(request).ConfigureAwait(false),
                    ("GET", "/hudmesh") => await HudMeshResponse().ConfigureAwait(false),
                    ("GET", "/batches") => await DrawBatchesResponse(request.Query).ConfigureAwait(false),
                    ("GET", "/cells") => request.Query.TryGetValue("census", out _) == true ? StaticCensusResponse() : StaticCellsResponse(),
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
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                // Grid/Object/Protocol failures used to escape the dispatcher, which closed the
                // connection with an empty body and left the agent with no diagnostic. Answer with
                // the exception type and message instead (loopback-only, token-gated endpoint).
                return JsonResponse(500, new
                {
                    error = exception.Message,
                    type = exception.GetType().Name,
                    // Grid/object failures carry the reason in their own fields, not the message.
                    code = exception switch
                    {
                        GridException grid => grid.Code.ToString(),
                        ObjectException objectError => objectError.Code,
                        _ => null,
                    },
                    httpStatus = (exception as GridException)?.HttpStatus,
                    detail = exception switch
                    {
                        GridException grid => grid.ServerMessage,
                        ObjectException objectError => objectError.Detail,
                        _ => null,
                    },
                    // Top frames name the failing step when one action chains several grid calls.
                    stack = exception.StackTrace?
                        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Where(frame => frame.StartsWith("at LibFopSLop.", StringComparison.Ordinal))
                        .Take(8)
                        .ToArray(),
                });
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
                    selectedObjectIds = viewport?.SelectedRootIds,
                    selectionFamilyIds = viewport?.SelectionFamilyIds,
                    selectionRootCount = viewport?.SelectedRootCount,
                    hasSelection = viewport?.HasSelectedObject,
                    selectionContext = viewport?.SelectionIsContext,
                    selectionGeometryIndices = viewport?.SelectionIndexCount,
                    selectionGeometryTriangles = viewport?.SelectionTriangleIndexCount,
                    selectionGeometryLineIndices = viewport?.SelectionLineIndexCount,
                    selectionGeometryLines = viewport?.SelectionUsesLines,
                    selectionClearReason = viewport?.LastSelectionClearReason,
                    // Per-selection stall attribution (input/pick/commit/events, UI gap, first frames) and
                    // the overlay program warm-up result.
                    selectionTiming = viewport?.SelectionTimingDiagnostics,
                    pickStages = viewport?.PickStageDiagnostics,
                    hoverPicks = viewport?.HoverPickDiagnostics,
                    editLinkedParts = viewport?.EditLinkedParts,
                    faceSelection = viewport?.FaceSelectionEnabled,
                    selectionFilters = viewport is null ? null : new
                    {
                        ownedOnly = viewport.SelectOwnedOnly,
                        movableOnly = viewport.SelectMovableOnly,
                        invisible = viewport.SelectInvisibleObjects,
                        reflectionProbes = viewport.SelectReflectionProbes,
                        surround = viewport.RectangleSelectInclusive,
                    },
                    selectedFaces = viewport?.SelectedFaces,
                    selectedFaceCount = viewport?.SelectedFaceCount,
                    faceHighlightIndices = viewport?.FaceHighlightIndexCount,
                    faceHighlightStaticExtractions = viewport?.FaceHighlightStaticExtractionCount,
                    showHiddenSelection = viewport?.ShowHiddenSelection,
                    highlightTransparent = viewport?.HighlightTransparent,
                    transparentHighlightBatches = viewport?.TransparentHighlightBatchCount,
                    cloudsPaused = viewport?.CloudsPaused,
                    cloudScrollDelta = viewport is null ? null : new[] { viewport.CloudScrollDelta.X, viewport.CloudScrollDelta.Y },
                    wireframe = viewport?.Wireframe,
                    wireframeActive = viewport?.WireframeActive,
                    attachedEffects = viewport?.AttachedEffectsDiagnostics,
                    autoTune = viewport?.AutoTuneDiagnostics,
                    liteMode = viewport?.LiteModeDiagnostics,
                    nameTagMode = viewport is null ? (int?)null : viewport.ShowNameTags == false ? 0 : viewport.BriefNameTags ? 2 : 1,
                    briefNameTagTimers = viewport?.BriefNameTagTimers,
                    nameTagsDrawn = viewport?.NameTagsDrawn,
                    voiceDotsDrawn = viewport?.VoiceDotsDrawn,
                    voiceWavesDrawn = viewport?.VoiceWavesDrawn,
                    wireframeBuffers = viewport?.WireframeBufferCount,
                    wireframeLineBytes = viewport?.WireframeLineBytes,
                    physicsShapes = _viewModel.WorldShowPhysicsShapes,
                    physicsShapeObjects = viewport?.PhysicsShapeObjectCount,
                    physicsShapeFillVertices = viewport?.PhysicsShapeFillVertices,
                    physicsShapeLineVertices = viewport?.PhysicsShapeLineVertices,
                    physicsShapeTypesKnown = _viewModel.PhysicsShapeTypesKnown,
                    physicsShapeCostsKnown = _viewModel.PhysicsShapeCostsKnown,
                    physicsShapeMeshesKnown = _viewModel.PhysicsShapeMeshesKnown,
                    showLightRadius = viewport?.ShowLightRadius,
                    lightRadiusSpheres = viewport?.LightRadiusSphereCount,
                    showReflectionProbeVolumes = viewport?.ShowReflectionProbeVolumes,
                    reflectionProbeVolumeCount = viewport?.ReflectionProbeVolumeCount,
                    showSelectionOutlines = viewport?.ShowSelectionOutlines,
                    showSelectionBeam = viewport?.ShowSelectionBeam,
                    mouselookAltGrab = viewport?.MouselookAltGrab,
                    rectSelectActive = viewport?.RectangleSelectionActive,
                    rectSelectEngaged = viewport?.RectangleSelectionEngaged,
                    rectSelectCandidates = viewport?.RectangleSelectionCandidateCount,
                    rectSelectHighlighted = viewport?.RectangleSelectionHighlightCount,
                    rectSelectCommit = viewport?.LastRectangleSelectionCommit,
                    manipulator = viewport?.DescribeManipulator(),
                    derenderedObjectCount = viewport?.HiddenObjects?.Count ?? 0,
                    showPropertyLines = viewport?.ShowParcelPropertyLines,
                    propertyLineOverlayAvailable = viewport?.PropertyLineOverlayAvailable,
                    propertyLineOverlayRevision = viewport?.PropertyLineOverlayRevision,
                    propertyLineOverlayChunks = viewport?.PropertyLineOverlayChunks,
                    propertyLineVertices = viewport?.PropertyLineVertexCount,
                    propertyLineIndices = viewport?.PropertyLineIndexCount,
                    propertyLineGroups = viewport?.PropertyLineGroupCount,
                    showParcelOwners = viewport?.ShowParcelOwners,
                    parcelOwnersTextureReady = viewport?.ParcelOwnersTextureReady,
                    parcelOwnersTerrainBatches = viewport?.ParcelOwnersTerrainBatchCount,
                    parcelOwnersOverlayRevision = viewport?.ParcelOwnersOverlayRevision,
                    frameCount = viewport?.RenderedFrameCount,
                    meshUploads = viewport?.MeshUploadCount,
                    meshBuilds = viewport?.MeshBuildDiagnostics,
                    textureCache = viewport?.TextureCacheDiagnostics,
                    frameTiming = viewport?.FrameTiming,
                    stages = viewport?.StageTimings,
                    // Since the last resetPerformance action: the mean CPU stage timings and the
                    // frame-timing percentiles above cover the same measurement window.
                    stagesAverage = viewport?.StageAverages,
                    stageSamples = viewport?.StageSampleCount,
                    gpuStages = viewport?.GpuStageTimings,
                    // Mean GPU stages since the same reset window; use this (not the instantaneous
                    // gpuStages) for effect-by-effect A/Bs while gpuTiming is enabled.
                    gpuStagesAverage = viewport?.GpuStageAverages,
                    gpuTiming = viewport?.GpuTimingDiagnostics,
                    // GPU time of the main scene pass by draw class (gpuSceneSplit action); null parts until enabled.
                    gpuSceneSplit = viewport?.GpuSceneSplitDiagnostics,
                    // Sky drawn after the opaque geometry with the depth test on (lateSky action).
                    lateSky = viewport?.LateSkyDiagnostics,
                    showPerformanceDetails = viewport?.ShowPerformanceDetails,
                    performanceText = viewport?.PerformanceText,
                    frameLoop = viewport?.FrameLoopDiagnostics,
                    // GPU-aware dynamic resolution controller: scale/target, smoothed GPU and CPU ms, the
                    // GPU source (frame-queries, stage-queries, unsupported, forced-cpu) and the last reason.
                    dynamicResolution = viewport?.DynamicResolutionDiagnostics,
                    qualityResources = viewport?.QualityResourceDiagnostics,
                    environmentTime = _viewModel.WorldEnvironmentTime,
                    environmentPosition = _viewModel.RenderEnvironmentLighting?.Position,
                    environmentDaylight = _viewModel.RenderEnvironmentLighting?.Daylight,
                    // Non-null while a region/parcel environment transition is blending (0..1). The
                    // official viewer blends a crossing over 5 s and a teleport over 1 s.
                    environmentTransition = _viewModel.EnvironmentTransitionProgress,
                    environmentName = _viewModel.ActiveEnvironmentName,
                    environmentRegionHandle = _viewModel.EnvironmentRegionHandle,
                    // Which selection layer drives the sky: a parcel's own day cycle wins over the
                    // region's (LLEnvironment selection order ENV_PARCEL then ENV_REGION).
                    environmentSource = _viewModel.ActiveEnvironmentSource,
                    environmentParcelId = _viewModel.ActiveEnvironmentParcelId,
                    environmentExperienceId = _viewModel.ActiveEnvironmentExperience,
                    environmentTrack = _viewModel.EnvironmentTrack,
                    // Script Debug window state (SD1-SD3): tabs with line counts and the live error icons.
                    scriptDebug = new
                    {
                        sources = _viewModel.ScriptDebug.Sources.Select(source => new { source.ObjectId, source.Label, lines = source.LineCount }).ToArray(),
                        icons = _viewModel.ScriptErrorIcons.Select(icon => icon.ObjectId).ToArray(),
                        drawnIcons = viewport?.ScriptErrorIconDiagnostics,
                        selected = _viewModel.ScriptDebug.SelectedSource.Label,
                    },
                    avatarDrawInfo = new
                    {
                        enabled = _viewModel.ShowAvatarDrawInfo,
                        avatars = _viewModel.AvatarDrawInfo.Avatars.Count,
                        drawnLines = viewport?.AvatarDrawInfoDrawnLines ?? 0,
                        maxComplexity = _viewModel.AvatarDrawInfo.MaxComplexity,
                    },
                    useChatBubbles = _viewModel.WorldUseChatBubbles,
                    chatBubbles = _viewModel.ChatBubbleDirectory.Count,
                    avatarComplexityLimit = _viewModel.WorldAvatarMaxComplexity,
                    avatarComplexityMode = _viewModel.WorldAvatarComplexityMode.ToString(),
                    avatarSurfaceAreaLimit = Math.Round(_viewModel.WorldAvatarMaxAttachmentArea, 1),
                    jellyAvatars = _viewModel.JellyAvatarColors.Count,
                    avatarRenderModes = _viewModel.AvatarRenderModes.Count,
                    colorizeJellyDolls = _viewModel.ColorizeJellyDolls,
                    hiddenAvatars = _viewModel.HiddenAvatars.Count,
                    // Effective direct-light colour (after daylight scaling and atmospheric extinction).
                    environmentLightColor = viewport is null
                        ? null
                        : new[] { viewport.EnvironmentLightColor.X, viewport.EnvironmentLightColor.Y, viewport.EnvironmentLightColor.Z },
                    cloudModel = viewport?.CloudModelMode,
                    bounds = viewport is null
                        ? null
                        : new[] { viewport.Bounds.Width, viewport.Bounds.Height },
                    hasMovingObjects = _viewModel.RenderScene.HasMovingObjects,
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
                voice = await Dispatcher.UIThread.InvokeAsync(() => _viewModel.VoiceStatusDiagnostics()),
                timers = _viewModel.TimerDiagnostics,
                workBudget = WorldWorkBudget.Snapshot(),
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
                    processId = Environment.ProcessId,
                    processors = Environment.ProcessorCount,
                    // What the JIT has cost so far, on every thread. A cold start on two processors spends a
                    // large share of its first seconds here; `tieredPgo` says whether dynamic PGO (a second,
                    // instrumented compile of every hot method) is on.
                    jit = new
                    {
                        methods = System.Runtime.JitInfo.GetCompiledMethodCount(),
                        compileMs = Math.Round(System.Runtime.JitInfo.GetCompilationTime().TotalMilliseconds),
                        ilBytes = System.Runtime.JitInfo.GetCompiledILBytes(),
                        tieredPgo = Services.RuntimeTuning.TieredPgoEnabled
                    },
                    // Session caches with bounded entries; watch these plus scene.textureBytes when
                    // diagnosing long-session growth.
                    textureImageDownloads = _viewModel.Textures.CachedDownloadCount,
                    mapTiles = _viewModel.MapTiles.CachedTileCount,
                    // Generation sizes, LOH and fragmentation split a large heap into small-object
                    // retention versus large-array churn/fragmentation (texture decodes, mesh builds).
                    gc = CaptureGcInfo(),
                    window = CapturePerformanceWindow(),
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
                    // Neighbour patches are offset outside the current region's 0..(256/size) patch grid
                    // (WorldTerrainCoordinates.TryGetPatchOffset). Zero here while connected neighbours
                    // exist means the child circuits have not delivered their LayerData yet.
                    neighbourTerrainPatches = scene.Terrain.Count(patch =>
                        patch.Size > 0
                        && (patch.PatchX < 0
                            || patch.PatchY < 0
                            || patch.PatchX >= WorldTerrainCoordinates.RegionSize / patch.Size
                            || patch.PatchY >= WorldTerrainCoordinates.RegionSize / patch.Size)),
                    connectedRegions = _viewModel.ConnectedRegionGrids
                        .Select(grid => new { x = grid.X, y = grid.Y })
                        .ToArray(),
                    // Connected regions that have delivered a WindLight layer; particles sample their
                    // emitter's region from this map (flexible prims always use the agent region).
                    windRegions = _viewModel.RenderScene.GetRegionWinds().Count,
                    // Bumped when the environment settles and the viewport must recapture reflection
                    // probes; a steady scene keeps this constant.
                    probeRevision = _viewModel.RenderScene.GetProbeRevision(),
                    // Each simulator owns its water body; the renderer currently draws one plane at the
                    // agent region's height, so a differing neighbour explains a border water seam.
                    neighbourWaterHeights = _viewModel.NeighborWaterHeights
                        .Select(pair => new { regionHandle = pair.Key, waterHeight = pair.Value })
                        .ToArray(),
                    textures = scene.Textures.Count,
                    textureBytes = _viewModel.RenderScene.TextureBytes,
                    textureCompressedBytes = _viewModel.RenderScene.TextureCompressedBytes,
                    texturesReleased = _viewModel.RenderScene.ReleasedTexturePixels,
                    dynamicBasisReuses = _viewModel.RenderScene.DynamicBasisReuses,
                    overlayBasisReuses = _viewModel.RenderScene.OverlayBasisReuses,
                    waterHeight = scene.WaterHeight,
                    waterBodies = scene.WaterBodies.Count,
                    // Terrain materials supplied for neighbour regions (the agent region is the default).
                    regionTerrainMaterials = scene.TerrainMaterials.Count,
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
                    lod = _viewModel.DescribeAvatarLod(),
                    updates = _viewModel.RenderScene.CaptureUpdateDiagnostics(),
                },
                movement = new
                {
                    mode = _viewModel.MovementModeText,
                    status = _viewModel.MovementStatus,
                    flying = _viewModel.IsFlying,
                    running = _viewModel.IsRunning,
                    seated = _viewModel.IsSeated,
                    // AGENT_STATE_TYPING as sent in the latest AgentUpdate (LLAgent::startTyping).
                    typing = movementDiagnostics?.Typing,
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
                // Sign-in form state, so a live-test agent can see why a `login` action did not connect
                // (the account name comes from the isolated settings file; the password itself is never
                // exposed, only whether one is present).
                loginView = new
                {
                    accountName = _viewModel.Login.AccountName,
                    rememberPassword = _viewModel.Login.RememberPassword,
                    hasPassword = _viewModel.Login.Password.Length > 0,
                    busy = _viewModel.Login.IsBusy,
                    status = _viewModel.Login.StatusText,
                    error = _viewModel.Login.ErrorMessage,
                },
                diagnostics = new
                {
                    enabled = DiagnosticsHub.IsEnabled,
                    eventCount = DiagnosticsHub.Snapshot().Count,
                    tokenRequired = DiagnosticsHub.AccessToken is not null,
                },
            };
        }

        /// <summary>
        /// Diagnostics: the region's environment document as the client parses it, plus the legacy
        /// EnvironmentSettings sky/water fallback when the grid still grants it. <c>?position=0..1</c> resolves an
        /// arbitrary day-cycle position for A/B captures; the renderer follows the estate clock unless the World
        /// tab's Environment time selector or the <c>environmentPosition</c> action overrides it.
        /// </summary>
        private async Task<HttpResponse> EnvironmentResponse(IReadOnlyDictionary<string, string>? query, CancellationToken token)
        {
            double? forcedPosition = null;
            if (query?.TryGetValue("position", out var positionText) == true
                && double.TryParse(positionText, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedPosition) == true
                && double.IsFinite(parsedPosition))
            {
                forcedPosition = parsedPosition;
            }

            var client = _viewModel.Client ?? throw new HttpRequestException(503, "The viewer is not connected.");
            object? region = null;
            string? regionError = null;
            WorldEnvironmentLighting? current = null;
            // The viewer's sky-track selection uses the agent's region-local altitude, not the camera's.
            var altitude = client.Avatar.Location?.Position.Z ?? 0;
            // Resolve `current` from the document that actually drives the renderer (experience push,
            // parcel or region), not always the region document, so this endpoint matches the sky on
            // screen. `region` below still describes the region's own document for comparison.
            var activeDocument = _viewModel.ActiveEnvironmentDocument;
            int? track = null;
            try
            {
                var settings = await client.Environment.GetRegionAsync(token).ConfigureAwait(false);
                var lightingSettings = activeDocument ?? settings;
                track = WorldEnvironment.CalculateSkyTrackForAltitude(lightingSettings.TrackAltitudes, altitude);
                current = WorldEnvironment.Resolve(lightingSettings, DateTimeOffset.UtcNow, forcedPosition, altitude);
                if (current is not null)
                {
                    // Reflect the diagnostics optics overrides so captures can be interpreted.
                    current = _viewModel.ApplyAtmosphereOverrides(current);
                }
                region = new
                {
                    settings.Name,
                    settings.IsDefault,
                    settings.DayLength,
                    settings.DayOffset,
                    settings.DayName,
                    settings.DayAssetId,
                    settings.FrameCount,
                    trackAltitudes = settings.TrackAltitudes,
                    frames = settings.Frames.ToDictionary(pair => pair.Key, pair => SummarizeLlsd(pair.Value)),
                    tracks = settings.Tracks.Select((track, index) => new
                    {
                        index,
                        keyframes = track.Keyframes.Select(keyframe => new
                        {
                            keyframe.Position,
                            keyframe.KeyName,
                            keyframe.Type,
                            keyframe.AssetId,
                        }).ToArray(),
                    }).ToArray(),
                };
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                regionError = exception.Message;
            }

            // The agent parcel's document: the viewer selects it over the region's when it defines a
            // day cycle (LLEnvironment selection order ENV_PARCEL then ENV_REGION). A response that
            // omits/negates parcel_id means the parcel inherits the region environment.
            object? parcel = null;
            string? parcelError = null;
            var parcelId = _viewModel.CurrentParcel is { LocalId: > 0 } currentParcelProperty
                ? currentParcelProperty.LocalId
                : (int?)null;
            if (parcelId is { } currentParcelId)
            {
                try
                {
                    var settings = await client.Environment.GetParcelAsync(currentParcelId, token).ConfigureAwait(false);
                    parcel = new
                    {
                        settings.Name,
                        settings.ParcelId,
                        settings.IsDefault,
                        settings.DayLength,
                        settings.DayOffset,
                        settings.FrameCount,
                        definesItsOwnDayCycle = MainViewModel.ParcelEnvironmentDefinesItsOwnDayCycle(settings, currentParcelId),
                        tracks = settings.Tracks.Select(track => new
                        {
                            keyframes = track.Keyframes.Count,
                            types = track.Keyframes.Select(keyframe => keyframe.Type).Distinct().ToArray(),
                        }).ToArray(),
                    };
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    parcelError = exception.Message;
                }
            }

            object? legacy = null;
            string? legacyError = null;
            try
            {
                var settings = await client.Environment.GetLegacyAsync(token).ConfigureAwait(false);
                if (settings is not null)
                {
                    legacy = new
                    {
                        settings.RegionId,
                        settings.MatchesRegion,
                        sky = SummarizeLlsd(settings.Sky),
                        water = SummarizeLlsd(settings.Water),
                    };
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                legacyError = exception.Message;
            }

            return JsonResponse(200, new
            {
                ok = true,
                forcedPosition,
                altitude,
                track,
                current = current is null
                    ? null
                    : new
                    {
                        current.Position,
                        sunDirection = new[] { current.SunDirection.X, current.SunDirection.Y, current.SunDirection.Z },
                        sunlightColor = new[] { current.SunlightColor.X, current.SunlightColor.Y, current.SunlightColor.Z },
                        horizonColor = new[] { current.HorizonColor.X, current.HorizonColor.Y, current.HorizonColor.Z },
                        zenithColor = new[] { current.ZenithColor.X, current.ZenithColor.Y, current.ZenithColor.Z },
                        current.Daylight,
                        current.SunIsUp,
                        current.MoonIsUp,
                        moonDirection = new[] { current.MoonDirection.X, current.MoonDirection.Y, current.MoonDirection.Z },
                        current.MoonBrightness,
                        current.StarBrightness,
                        lightDirection = new[] { current.LightDirection.X, current.LightDirection.Y, current.LightDirection.Z },
                        lightColor = new[] { current.LightColor.X, current.LightColor.Y, current.LightColor.Z },
                        atmosphericHorizonColor = new[] { current.AtmosphericHorizonColor.X, current.AtmosphericHorizonColor.Y, current.AtmosphericHorizonColor.Z },
                        atmosphericSunHorizonColor = new[] { current.AtmosphericSunHorizonColor.X, current.AtmosphericSunHorizonColor.Y, current.AtmosphericSunHorizonColor.Z },
                        atmosphericZenithColor = new[] { current.AtmosphericZenithColor.X, current.AtmosphericZenithColor.Y, current.AtmosphericZenithColor.Z },
                        rainbowTextureId = current.RainbowTextureId == Guid.Empty ? null : current.RainbowTextureId.ToString("D"),
                        haloTextureId = current.HaloTextureId == Guid.Empty ? null : current.HaloTextureId.ToString("D"),
                        sunTextureId = current.SunTextureId == Guid.Empty ? null : current.SunTextureId.ToString("D"),
                        cloudColor = new[] { current.CloudColor.X, current.CloudColor.Y, current.CloudColor.Z },
                        cloudTextureId = current.CloudTextureId == Guid.Empty ? null : current.CloudTextureId.ToString("D"),
                        moonTextureId = current.MoonTextureId == Guid.Empty ? null : current.MoonTextureId.ToString("D"),
                        waterNormalTextureId = current.WaterNormalTextureId == Guid.Empty ? null : current.WaterNormalTextureId.ToString("D"),
                        waterFogColor = new[] { current.WaterColor.X, current.WaterColor.Y, current.WaterColor.Z },
                        current.WaterFogDensity,
                        current.CloudScale,
                        cloudPosDensity1 = new[] { current.CloudPosDensity1.X, current.CloudPosDensity1.Y, current.CloudPosDensity1.Z, current.CloudPosDensity1.W },
                        cloudPosDensity2 = new[] { current.CloudPosDensity2.X, current.CloudPosDensity2.Y, current.CloudPosDensity2.Z, current.CloudPosDensity2.W },
                        cloudScrollRate = new[] { current.CloudScrollRate.X, current.CloudScrollRate.Y },
                        current.CloudVariance,
                        current.CloudShadow,
                        // Raw legacy_haze coefficients and derived atmosphere values used by the
                        // per-fragment skyF.glsl model and the cloudsF.glsl density model.
                        atmosphereAmbient = new[] { current.AtmosphereAmbient.X, current.AtmosphereAmbient.Y, current.AtmosphereAmbient.Z },
                        atmosphereSunlight = new[] { current.AtmosphereSunlight.X, current.AtmosphereSunlight.Y, current.AtmosphereSunlight.Z },
                        atmosphereBlueHorizon = new[] { current.AtmosphereBlueHorizon.X, current.AtmosphereBlueHorizon.Y, current.AtmosphereBlueHorizon.Z },
                        atmosphereBlueDensity = new[] { current.AtmosphereBlueDensity.X, current.AtmosphereBlueDensity.Y, current.AtmosphereBlueDensity.Z },
                        current.AtmosphereHazeHorizon,
                        current.AtmosphereHazeDensity,
                        current.AtmosphereDensityMultiplier,
                        current.AtmosphereDistanceMultiplier,
                        current.AtmosphereMaxY,
                        atmosphereGlow = new[] { current.AtmosphereGlow.X, current.AtmosphereGlow.Y, current.AtmosphereGlow.Z },
                        current.AtmosphereSunGlowFactor,
                        current.AtmosphereCloudShadow,
                        current.MoistureLevel,
                        current.DropletRadius,
                        current.IceLevel,
                    },
                region,
                regionError,
                parcelId,
                parcel,
                parcelError,
                activeSource = _viewModel.ActiveEnvironmentSource,
                activeEnvironmentName = _viewModel.ActiveEnvironmentName,
                activeEnvironmentParcelId = _viewModel.ActiveEnvironmentParcelId,
                activeExperienceId = _viewModel.ActiveEnvironmentExperience,
                activeDocumentFrames = activeDocument?.FrameCount,
                activeDocumentTracks = activeDocument?.Tracks.Count,
                legacy,
                legacyError,
            });
        }

        private static object? SummarizeLlsd(LlsdXml.Value? value, int depth = 0)
        {
            if (value is null || depth > 4)
            {
                return null;
            }

            return value switch
            {
                LlsdXml.Map map => map.Entries.ToDictionary(pair => pair.Key, pair => SummarizeLlsd(pair.Value, depth + 1)),
                LlsdXml.Array array => array.Items.Take(128).Select(item => SummarizeLlsd(item, depth + 1)).ToArray(),
                LlsdXml.Scalar<string> text => text.Data,
                LlsdXml.Scalar<int> integer => integer.Data,
                LlsdXml.Scalar<uint> unsigned => unsigned.Data,
                LlsdXml.Scalar<double> real => real.Data,
                LlsdXml.Scalar<bool> boolean => boolean.Data,
                LlsdXml.Scalar<Guid> id => id.Data.ToString("D"),
                LlsdXml.Scalar<Uri> uri => uri.Data.ToString(),
                LlsdXml.Scalar<DateTimeOffset> date => date.Data.ToString("O"),
                _ => value.ToString(),
            };
        }

        private object BuildWorldSnapshot(IReadOnlyDictionary<string, string>? query = null)
        {
            // The default 48 nearest objects is tuned for a compact status page; investigations of a
            // specific avatar's linkset can ask for more (?nearby=1024).
            var nearbyCount = 48;
            if (query is not null
                && query.TryGetValue("nearby", out var nearbyText) == true
                && int.TryParse(nearbyText, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var requestedNearby) == true)
            {
                nearbyCount = Math.Clamp(requestedNearby, 1, 4096);
            }

            var scene = _viewModel.RenderScene.Capture();
            var shapeCounts = scene.Objects
                .GroupBy(worldObject => worldObject.Shape.ToString(), StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            var camera = _viewModel.RenderCamera.Capture().Position;
            // Child prims store linkset-local positions. /world's nearby/geometry lists sort and
            // report where things render, so compose the region-scoped parent chain for them
            // (TryGetObjectByLocalId is deliberately not used: local ids repeat across regions).
            var sceneByRegionLocalId = new Dictionary<(ulong RegionHandle, uint LocalId), WorldSceneObject>();
            foreach (var candidate in scene.Objects)
            {
                if (candidate.LocalId != 0)
                {
                    sceneByRegionLocalId[(candidate.RegionHandle, candidate.LocalId)] = candidate;
                }
            }

            var worldPositionCache = new Dictionary<Guid, Vector3>();
            Vector3 ResolveWorldPosition(WorldSceneObject candidate)
            {
                if (worldPositionCache.TryGetValue(candidate.Id, out var cached))
                {
                    return cached;
                }

                var matrix = Matrix4x4.CreateScale(candidate.Scale)
                    * Matrix4x4.CreateFromQuaternion(candidate.Rotation)
                    * Matrix4x4.CreateTranslation(candidate.Position);
                var parentLocalId = candidate.ParentLocalId;
                var visited = new HashSet<uint>();
                while (parentLocalId != 0
                    && visited.Add(parentLocalId)
                    && sceneByRegionLocalId.TryGetValue(
                        (candidate.RegionHandle, parentLocalId),
                        out var parent))
                {
                    matrix *= Matrix4x4.CreateFromQuaternion(parent.Rotation)
                        * Matrix4x4.CreateTranslation(parent.Position);
                    parentLocalId = parent.ParentLocalId;
                }

                var position = matrix.Translation;
                worldPositionCache[candidate.Id] = position;
                return position;
            }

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
                    displayPosition = new[]
                    {
                        ResolveWorldPosition(worldObject).X,
                        ResolveWorldPosition(worldObject).Y,
                        ResolveWorldPosition(worldObject).Z,
                    },
                    distance = Vector3.Distance(ResolveWorldPosition(worldObject), camera),
                })
                .OrderBy(worldObject => worldObject.distance)
                .Take(64)
                .ToArray();
            var nearbyObjects = scene.Objects
                .Select(worldObject =>
                {
                    // Attachment objects keep their pre-attach position; the posed transform is where they render.
                    // Linkset children keep linkset-local positions; compose their parent chain.
                    var displayPosition = scene.AvatarAttachmentTransforms.TryGetValue(worldObject.Id, out var posedTransform)
                        && Matrix4x4.Decompose(posedTransform, out _, out _, out var posedTranslation) == true
                        ? posedTranslation
                        : ResolveWorldPosition(worldObject);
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
                        // llSetText hover text and its RGBA (drawn by the hover-text pass).
                        hoverText = worldObject.HoverText,
                        hoverTextColor = new[]
                        {
                            worldObject.HoverTextColor.X,
                            worldObject.HoverTextColor.Y,
                            worldObject.HoverTextColor.Z,
                            worldObject.HoverTextColor.W,
                        },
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
                .Take(nearbyCount)
                .ToArray();
            var textures = scene.Textures.Values
                .OrderBy(texture => texture.Id)
                .Select(texture => new
                {
                    texture.Id,
                    texture.Width,
                    texture.Height,
                    texture.HasAlpha,
                    texture.IsAlphaMask,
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

        private static float[][] SkinnedBounds(Vector3[] positions, Matrix4x4 bindShape, WorldMeshSkinWeights weights, Matrix4x4[] palette)
        {
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            for (var index = 0; index < positions.Length; index += 8)
            {
                var bind = Vector3.Transform(positions[index], bindShape);
                var skinned = Vector3.Zero;
                var sum = 0f;
                for (var influence = 0; influence < 4; influence++)
                {
                    var amount = weights.Weights[index][influence];
                    if (amount <= 0f)
                    {
                        continue;
                    }

                    var joint = Math.Min(weights.JointIndices[index * 4 + influence], palette.Length - 1);
                    skinned += Vector3.Transform(bind, palette[joint]) * amount;
                    sum += amount;
                }

                var point = sum > 0.000001f ? skinned / sum : bind;
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }

            return [[min.X, min.Y, min.Z], [max.X, max.Y, max.Z]];
        }

        private static object BuildEventSnapshot(IReadOnlyDictionary<string, string> query)
        {
            long after = 0;
            if (query.TryGetValue("after", out var afterText) == true)
            {
                _ = long.TryParse(afterText, out after);
            }

            string? category = null;
            if (query.TryGetValue("category", out var categoryText) == true && string.IsNullOrWhiteSpace(categoryText) == false)
            {
                category = categoryText.Trim();
            }

            int? count = null;
            if (query.TryGetValue("count", out var countText) == true
                && int.TryParse(countText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedCount))
            {
                count = Math.Clamp(parsedCount, 1, 20_000);
            }

            // A streaming region records thousands of frame-hitch and texture rows; filtering by
            // category keeps the diagnostic under investigation readable without paging through them.
            var snapshot = DiagnosticsHub.Snapshot(Math.Max(0, after));
            IEnumerable<DiagnosticsEvent> filtered = snapshot;
            if (category is not null)
            {
                filtered = filtered.Where(entry => string.Equals(entry.Category, category, StringComparison.OrdinalIgnoreCase));
            }
            if (count is { } limit)
            {
                filtered = filtered.TakeLast(limit);
            }

            var events = filtered
                .Select(entry => new
                {
                    sequence = entry.Sequence,
                    timestamp = entry.Timestamp,
                    category = entry.Category,
                    message = entry.Message,
                    data = entry.Data,
                })
                .ToArray();
            return new { events, category, count };
        }

        /// <summary>
        /// File > Snapshot through the offscreen path: <c>width</c>/<c>height</c> (default window size), <c>ui</c>/<c>hud</c>
        /// (0/1) and <c>format</c> png|jpeg|bmp with <c>quality</c>. Returns the encoded image; render time and size
        /// are recorded in the <c>snapshot</c> event category.
        /// </summary>
        private async Task<HttpResponse> CaptureSnapshotAsync(IReadOnlyDictionary<string, string> query, CancellationToken token)
        {
            static int Int(IReadOnlyDictionary<string, string> query, string key, int fallback) =>
                query.TryGetValue(key, out var text) && int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : fallback;

            var format = query.TryGetValue("format", out var formatText) ? formatText.ToLowerInvariant() switch
            {
                "jpg" or "jpeg" => SnapshotFormat.Jpeg,
                "bmp" => SnapshotFormat.Bmp,
                _ => SnapshotFormat.Png,
            } : SnapshotFormat.Png;
            WorldViewportCapture? capture;
            double renderMilliseconds;
            try
            {
                (capture, renderMilliseconds) = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var viewport = _viewportAccessor();
                    if (viewport is null)
                    {
                        return ((WorldViewportCapture?)null, 0.0);
                    }

                    var scaling = TopLevel.GetTopLevel(viewport)?.RenderScaling ?? 1;
                    var options = new WorldSnapshotOptions(
                        Int(query, "width", (int)Math.Round(viewport.Bounds.Width * scaling)),
                        Int(query, "height", (int)Math.Round(viewport.Bounds.Height * scaling)),
                        Int(query, "ui", 0) != 0,
                        Int(query, "hud", 0) != 0);
                    var result = await viewport.CaptureSnapshotAsync(options, TimeSpan.FromSeconds(20), token);
                    return (result, viewport.LastSnapshotMilliseconds);
                }).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException)
            {
                return JsonResponse(501, new { error = exception.Message });
            }

            if (capture is null)
            {
                return JsonResponse(503, new { error = "The 3D viewport did not render a snapshot. Select the World tab and wait for the scene to load." });
            }

            var encodeStart = Stopwatch.GetTimestamp();
            var bytes = await Task.Run(() => SnapshotEncoder.Encode(capture, format, Int(query, "quality", 90)), token).ConfigureAwait(false);
            DiagnosticsHub.Record("snapshot", "Rendered an offscreen snapshot.", new
            {
                width = capture.Width,
                height = capture.Height,
                format = format.ToString(),
                bytes = bytes.Length,
                renderMs = Math.Round(renderMilliseconds, 2),
                encodeMs = Math.Round(Stopwatch.GetElapsedTime(encodeStart).TotalMilliseconds, 2),
                frame = capture.Frame,
            });
            var contentType = format switch
            {
                SnapshotFormat.Jpeg => "image/jpeg",
                SnapshotFormat.Bmp => "image/bmp",
                _ => "image/png",
            };
            return new HttpResponse(200, contentType, bytes);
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
                // Rendered-frame counter of the captured pixels: match against /frames `frame`.
                frame = capture.Frame,
            });
            return new HttpResponse(200, "image/png", png);
        }

        /// <summary>
        /// Diagnostics: the script dialogs and permission prompts currently waiting for an answer.
        /// Modal windows block an agent, so this exposes their ids, buttons and requested permission
        /// flags; the scriptDialog and scriptPermission input actions answer them.
        /// </summary>
        private async Task<HttpResponse> ScriptPromptsResponseAsync()
        {
            var payload = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var dialogs = _viewModel.PendingScriptDialogs
                    .Select(request => new
                    {
                        id = request.Id,
                        objectId = request.ObjectId,
                        objectName = request.ObjectName,
                        owner = $"{request.OwnerFirstName} {request.OwnerLastName}".Trim(),
                        message = request.Message,
                        channel = request.Channel,
                        hasTextBox = request.IsTextBox,
                        buttons = request.Buttons
                            .Where(button => button != LibFopSLop.Protocol.Wire.SimMessages.ScriptTextBoxMarker)
                            .ToArray(),
                        expiresAt = request.ExpiresAt,
                    })
                    .ToArray();
                var permissions = _viewModel.PendingScriptPermissions
                    .Select(request => new
                    {
                        id = request.Id,
                        objectId = request.ObjectId,
                        objectName = request.ObjectName,
                        owner = request.OwnerName,
                        requested = Enum.GetValues<ScriptPermissions>()
                            .Where(value => value != ScriptPermissions.None && (request.Requested & value) == value)
                            .Select(value => value.ToString())
                            .ToArray(),
                        requestedMask = (uint)request.Requested,
                        experienceId = request.ExperienceId,
                        expiresAt = request.ExpiresAt,
                    })
                    .ToArray();
                return new
                {
                    dialogs,
                    permissions,
                    hint = "Answer with POST /input {\"action\":\"scriptDialog\",\"id\":…,\"button\":…|\"buttonIndex\":…|\"text\":…|\"dismiss\":true} or {\"action\":\"scriptPermission\",\"id\":…,\"granted\":[names]|\"deny\":true}.",
                };
            });
            return JsonResponse(200, payload);
        }

        /// <summary>
        /// Diagnostics: the friendship offers currently waiting for an answer, so an agent can accept
        /// or decline them without the modal window. The friendRespond input action answers by agent id.
        /// </summary>
        private async Task<HttpResponse> OffersResponseAsync()
        {
            var payload = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var friendship = _viewModel.PendingFriendshipOffers
                    .Select(offer => new
                    {
                        agentId = offer.SenderId,
                        name = offer.SenderName,
                        transactionId = offer.TransactionId,
                        text = offer.Text,
                        offline = offer.IsOffline,
                    })
                    .ToArray();
                var inventory = _viewModel.PendingInventoryOffers
                    .Select(offer => new
                    {
                        transactionId = offer.TransactionId,
                        senderId = offer.SenderId,
                        senderName = offer.SenderName,
                        source = offer.Source.ToString(),
                        assetType = offer.AssetType,
                        itemId = offer.ItemId,
                        text = offer.Text,
                    })
                    .ToArray();
                var teleports = _viewModel.PendingTeleportOffers
                    .Select(offer => new
                    {
                        transactionId = offer.TransactionId,
                        senderId = offer.SenderId,
                        senderName = offer.SenderName,
                        text = offer.Text,
                        regionHandle = offer.RegionHandle,
                        regionPosition = offer.RegionPosition is { } position
                            ? new[] { position.X, position.Y, position.Z }
                            : null,
                        requiresMaturityIncrease = offer.RequiresMaturityIncrease,
                        godlike = offer.Godlike,
                    })
                    .ToArray();
                return new
                {
                    friendship,
                    inventory,
                    teleports,
                    hint = "Answer with POST /input: friendRespond {agent, accept}; inventoryRespond {transactionId, accept}; teleportRespond {transactionId, accept}. Send offers with friendOffer {agent, message}. Remove friendships with friendRemove {agent}.",
                };
            });
            return JsonResponse(200, payload);
        }

        /// <summary>
        /// Diagnostics: one inventory folder's folders, items and links, so an agent can find the item
        /// ids needed by inventoryOffer and the other inventory flows. The root is the default; pass
        /// ?folder= to page and ?tree=1 to include every skeleton folder. Fetched through the same
        /// capability the inventory browser uses.
        /// </summary>
        private async Task<HttpResponse> InventoryResponseAsync(
            IReadOnlyDictionary<string, string> query,
            CancellationToken token)
        {
            var client = _viewModel.Client ?? throw new HttpRequestException(503, "Not connected.");
            var skeleton = client.Inventory.GetSkeleton();
            if (skeleton is null)
            {
                throw new InvalidOperationException("The inventory skeleton has not loaded yet.");
            }

            var includeTree = query.TryGetValue("tree", out var treeText) == true && treeText == "1";
            var limit = 200;
            if (query.TryGetValue("limit", out var limitText) == true && int.TryParse(limitText, out var parsedLimit))
            {
                limit = Math.Clamp(parsedLimit, 1, 1000);
            }

            var folderId = skeleton.RootId;
            if (query.TryGetValue("folder", out var folderText) == true
                && Guid.TryParse(folderText, out var parsedFolder) == true)
            {
                folderId = parsedFolder;
            }

            var contents = await client.Inventory
                .FetchFolderAsync(folderId, InventorySource.Personal, token)
                .ConfigureAwait(false);
            var payload = new
            {
                folder = new
                {
                    id = contents.Folder.Id,
                    parentId = contents.Folder.ParentId,
                    name = contents.Folder.Name,
                    preferredType = contents.Folder.PreferredType,
                },
                folders = contents.Folders
                    .Take(limit)
                    .Select(folder => new
                    {
                        id = folder.Id,
                        parentId = folder.ParentId,
                        name = folder.Name,
                        preferredType = folder.PreferredType,
                    })
                    .ToArray(),
                items = contents.Items
                    .Take(limit)
                    .Select(item => new
                    {
                        id = item.Id,
                        parentId = item.ParentId,
                        name = item.Name,
                        description = item.Description,
                        assetType = item.AssetType,
                        inventoryType = item.InventoryType,
                        flags = item.Flags,
                        assetId = item.AssetId,
                        creatorId = item.CreatorId,
                        ownerId = item.OwnerId,
                    })
                    .ToArray(),
                links = contents.Links
                    .Take(limit)
                    .Select(link => new
                    {
                        id = link.Id,
                        name = link.Name,
                        targetId = link.TargetId,
                        isFolderLink = link.IsFolderLink,
                    })
                    .ToArray(),
                totals = new
                {
                    folders = contents.Folders.Count,
                    items = contents.Items.Count,
                    links = contents.Links.Count,
                },
                tree = includeTree
                    ? skeleton.Folders
                        .Select(folder => new
                        {
                            id = folder.Id,
                            parentId = folder.ParentId,
                            name = folder.Name,
                            preferredType = folder.PreferredType,
                        })
                        .ToArray()
                    : null,
                hint = "Pass ?folder=<uuid>&limit=<n> to page and ?tree=1 for every skeleton folder. Offer an item with POST /input {\"action\":\"inventoryOffer\",\"agent\":…,\"item\":…}.",
            };
            return JsonResponse(200, payload);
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

        /// <summary>
        /// Diagnostics: the nearest world or HUD hit at a viewport point, without selecting it. Combines
        /// the renderer pick (object id, hit point, distance, face/ST/UV) with the observed object's
        /// local id/flags/name values so an agent can identify what a screen point corresponds to.
        /// </summary>
        /// <summary>
        /// AI-facing camera inspector: the live pose (eye/focus/up), avatar position and heading, orbit
        /// angles, follow/focus state, mouselook, held camera keys, collision plane, roll and rear-view
        /// height offsets.
        /// </summary>
        private async Task<HttpResponse> CameraResponse()
        {
            var state = await Dispatcher.UIThread.InvokeAsync(() => _viewportAccessor()?.CaptureCameraState());
            if (state is null)
            {
                return JsonResponse(503, new { error = "The 3D viewport is not available." });
            }

            var pose = state.Pose;
            return JsonResponse(200, new
            {
                pose = new
                {
                    eye = new[] { pose.Eye.X, pose.Eye.Y, pose.Eye.Z },
                    focus = new[] { pose.Focus.X, pose.Focus.Y, pose.Focus.Z },
                    up = new[] { pose.Up.X, pose.Up.Y, pose.Up.Z },
                },
                avatar = new
                {
                    position = new[] { state.AvatarPosition.X, state.AvatarPosition.Y, state.AvatarPosition.Z },
                    heading = new[] { state.Heading.X, state.Heading.Y, state.Heading.Z },
                },
                orbit = new { yaw = state.OrbitYaw, pitch = state.OrbitPitch, distance = state.Distance },
                followingAvatar = state.FollowingAvatar,
                mouselook = state.Mouselook,
                mouselookPointerMode = state.ViewportMouselook,
                mouselookEyeHeight = state.MouselookEyeHeight,
                flycam = state.Flycam,
                focusObjectId = state.FocusObjectId == Guid.Empty ? (Guid?)null : state.FocusObjectId,
                heldCameraInput = state.HeldInput.ToString(),
                heldFlycamInput = state.HeldFlycamInput.ToString(),
                constraintPlane = state.ConstraintPlane is { } plane
                    ? new[] { plane.X, plane.Y, plane.Z, plane.W }
                    : null,
                roll = state.Roll,
                focusHeightOffset = state.FocusHeightOffset,
                cameraHeightOffset = state.CameraHeightOffset,
            });
        }

        /// <summary>
        /// Memory census: managed heap composition plus the retained bytes of every large cache the
        /// viewer owns. Use it with the collectGarbage action; a cache that keeps growing across a
        /// session points at the leak, and the gap between the sum and runtime.gc.heapSizeBytes names
        /// the size of the still-unattributed retention.
        /// </summary>
        /// <summary>D4: process commit attribution (VirtualQuery/HeapSummary) plus a GL buffer census.</summary>
        private async Task<HttpResponse> NativeMemoryResponse(IReadOnlyDictionary<string, string> query)
        {
            var top = query.TryGetValue("top", out var topText) && int.TryParse(topText, out var parsedTop) ? parsedTop : 16;
            var process = await Task.Run<object?>(() => NativeMemoryCensus.Capture(top)).ConfigureAwait(false);
            var glBuffers = await Dispatcher.UIThread.InvokeAsync(async () => _viewportAccessor() is { } viewport
                ? await viewport.CaptureGlBufferCensusAsync(TimeSpan.FromSeconds(5))
                : null);
            return JsonResponse(200, new { process, glBuffers });
        }

        private async Task<HttpResponse> MemoryResponse()
        {
            var renderer = await Dispatcher.UIThread.InvokeAsync(() => _viewportAccessor()?.CaptureRenderMemoryDiagnostics());
            var avatars = await Dispatcher.UIThread.InvokeAsync(() => _viewModel.CaptureAvatarMemoryDiagnostics());
            var scene = _viewModel.RenderScene;
            var textures = _viewModel.WorldTextureAssets;
            return JsonResponse(200, new
            {
                managed = new
                {
                    heapBytes = GC.GetTotalMemory(forceFullCollection: false),
                    workingSetBytes = Environment.WorkingSet,
                    gc = CaptureGcInfo(),
                },
                scene = new
                {
                    textures = scene.TextureCount,
                    textureBytes = scene.TextureBytes,
                    textureCompressedBytes = scene.TextureCompressedBytes,
                    texturesReleased = scene.ReleasedTexturePixels,
                    idleInactiveEvicted = scene.IdleInactiveTexturesEvicted,
                    idleInactiveBytesEvicted = scene.IdleInactiveTextureBytesEvicted,
                    idleInactiveChainsReleased = scene.IdleInactiveChainsReleased.Count,
                    idleInactiveChainBytesReleased = scene.IdleInactiveChainsReleased.Bytes,
                    inactiveEvictedReactivated = scene.InactiveEvictedTexturesReactivated,
                    decoderPoolIdleTrims = DecoderBufferTrim.Instance.IdleTrims,
                    decoderPoolPressureTrims = DecoderBufferTrim.Instance.Trims,
                },
                textureService = new
                {
                    entries = textures.CachedEntryCount,
                    bytes = textures.CachedBytes,
                    upgradedBytes = textures.UpgradedBytes,
                    liveResultBytes = textures.LiveResultBytes,
                },
                geometryService = new
                {
                    entries = _viewModel.WorldGeometryAssets.CachedEntryCount,
                    liveResultBytes = _viewModel.WorldGeometryAssets.LiveResultBytes,
                },
                animationService = new
                {
                    entries = _viewModel.WorldAnimations.CachedEntryCount,
                    liveResultBytes = _viewModel.WorldAnimations.LiveResultBytes,
                },
                renderer,
                avatars,
                meshAssets = _viewModel.CaptureMeshAssetMemoryDiagnostics(),
                client = new
                {
                    // A large reader backlog means the client is behind the simulator and the queue
                    // itself holds datagram buffers; it is not scene memory.
                    inboxPending = _viewModel.Client?.InboxPending ?? 0,
                },
                aux = new
                {
                    textureImageDownloads = _viewModel.Textures.CachedDownloadCount,
                    mapTiles = _viewModel.MapTiles.CachedTileCount,
                },
                // Process budget, pressure level and per-cache trims (Services/MemoryBudget.cs).
                memoryBudget = MemoryBudget.Shared.Describe(),
            });
        }

        private async Task<HttpResponse> PickResponse(IReadOnlyDictionary<string, string> query)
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

            var pick = await Dispatcher.UIThread.InvokeAsync(() => _viewportAccessor()?.DescribePickAt(x, y));
            if (pick is not { } result || result.Available == false)
            {
                return JsonResponse(200, new { available = false });
            }

            object? observed = null;
            if (result.Hit && _viewModel.Client is { } client)
            {
                var snapshot = client.Objects.FindObserved(result.ObjectId);
                observed = snapshot is null
                    ? null
                    : new
                    {
                        snapshot.LocalId,
                        flags = snapshot.Flags.ToString(),
                        touchable = snapshot.Flags.HasFlag(ObjectFlags.HandlesTouch),
                        clickAction = snapshot.ClickAction?.ToString(),
                        attachmentItemId = snapshot.AttachmentItemId,
                        nameValues = snapshot.NameValues,
                    };
            }

            return JsonResponse(200, new
            {
                available = true,
                result.Hit,
                objectId = result.Hit ? result.ObjectId : (Guid?)null,
                result.IsHud,
                position = result.Hit
                    ? new[] { result.Position.X, result.Position.Y, result.Position.Z }
                    : null,
                distance = result.Distance,
                surface = result.Hit
                    ? new
                    {
                        face = result.FaceIndex,
                        st = new[] { result.StCoordinate.X, result.StCoordinate.Y },
                        uv = new[] { result.UvCoordinate.X, result.UvCoordinate.Y },
                    }
                    : null,
                // Per-mesh picks before the nearest-distance merge. A click can miss an avatar mesh
                // while still hitting a prim behind it; comparing these fields shows which mesh won.
                staticMesh = MeshHit(result.StaticMesh),
                avatarSurface = MeshHit(result.AvatarSurface),
                avatarHull = MeshHit(result.AvatarHull),
                remoteAvatar = MeshHit(result.RemoteAvatar),
                flexibleMesh = MeshHit(result.FlexibleMesh),
                pickStats = new
                {
                    cellsTested = WorldMeshPicker.LastSurfacePickStats.CellsTested,
                    cellsCulled = WorldMeshPicker.LastSurfacePickStats.CellsCulled,
                    batchesTested = WorldMeshPicker.LastSurfacePickStats.BatchesTested,
                    batchesCulled = WorldMeshPicker.LastSurfacePickStats.BatchesCulled,
                    trianglesTested = WorldMeshPicker.LastSurfacePickStats.TrianglesTested,
                    elapsedMilliseconds = WorldMeshPicker.LastSurfacePickStats.ElapsedMilliseconds,
                    // CPU skin resolves for avatar overlay picks: cache hits reuse the overlay skinned
                    // for the current palette version; misses pay one full overlay skin.
                    skinResolveHits = WorldSkinPalette.PickResolveHits,
                    skinResolveMisses = WorldSkinPalette.PickResolveMisses,
                    skinResolveLastMs = Math.Round(WorldSkinPalette.LastPickResolveMilliseconds, 3),
                },
                observed,
            });

            static object? MeshHit(WorldViewport.WorldPickMeshHit? hit)
            {
                return hit is { } value
                    ? new { objectId = value.ObjectId, distance = value.Distance }
                    : null;
            }
        }

        private async Task<HttpResponse> LightsResponse()
        {
            var result = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var viewport = _viewportAccessor();
                return viewport is null
                    ? (object)new { available = false, pointLights = Array.Empty<object>(), spotLights = Array.Empty<object>(), probes = Array.Empty<object>() }
                    : viewport.DescribeLights();
            });
            return JsonResponse(200, result);
        }

        /// <summary>
        /// Ordered per-frame timeline for pacing diagnosis. `?count=N` returns the most recent N frames
        /// (default 120, max 240); unlike the percentiles in /status it preserves order so periodic or
        /// collection-clustered 33 ms frames are visible.
        /// </summary>
        /// <summary>
        /// Region-wide material discovery: `?feature=pbr|normal|bump|glow|fullbright|blend|mask|planar|legacy|animation`
        /// (default pbr, `?count=1..256` matching objects) scans every scene object, not just the nearest set, and
        /// returns per-feature face totals plus the matching objects ordered by distance. Use it to find live
        /// content for a renderer path (for example PBR or bump-mapped faces) before trying to verify it visually.
        /// </summary>
        private HttpResponse MaterialsResponse(HttpRequest request)
        {
            var feature = request.Query.TryGetValue("feature", out var featureText) == true
                && string.IsNullOrWhiteSpace(featureText) == false
                ? featureText.Trim().ToLowerInvariant()
                : "pbr";
            if (feature is not ("pbr" or "normal" or "specular" or "bump" or "glow" or "fullbright" or "blend" or "mask" or "planar" or "legacy" or "animation" or "exclusion" or "invisible"))
            {
                throw new InvalidDataException(
                    "feature must be one of pbr, normal, specular, bump, glow, fullbright, blend, mask, planar, legacy, animation, exclusion.");
            }

            var limit = 64;
            if (request.Query.TryGetValue("count", out var countText) == true
                && int.TryParse(countText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedCount) == true)
            {
                limit = Math.Clamp(parsedCount, 1, 256);
            }

            var scene = _viewModel.RenderScene.Capture();
            var camera = _viewModel.RenderCamera.CapturePose().Eye;
            var objectsByLocalId = new Dictionary<uint, WorldSceneObject>(scene.Objects.Count);
            foreach (var worldObject in scene.Objects)
            {
                objectsByLocalId[worldObject.LocalId] = worldObject;
            }
            var totalFaces = 0;
            var pbrFaces = 0;
            var normalFaces = 0;
            var specularFaces = 0;
            var bumpFaces = 0;
            var glowFaces = 0;
            var fullbrightFaces = 0;
            var blendFaces = 0;
            var maskFaces = 0;
            var planarFaces = 0;
            var legacyMaterialFaces = 0;
            var animatedFaces = 0;
            var matches = new List<(double Distance, object Entry)>();
            var matchingFaces = 0;
            foreach (var worldObject in scene.Objects)
            {
                var faces = worldObject.FaceMaterials;
                if (faces.Count == 0)
                {
                    continue;
                }

                var matched = new List<int>();
                for (var index = 0; index < faces.Count; index++)
                {
                    var material = faces[index];
                    totalFaces++;
                    if (material.PbrMaterialId != Guid.Empty)
                    {
                        pbrFaces++;
                    }
                    if (material.NormalTextureId != Guid.Empty)
                    {
                        normalFaces++;
                    }
                    if (material.SpecularTextureId != Guid.Empty)
                    {
                        specularFaces++;
                    }
                    if (material.Bump != 0)
                    {
                        bumpFaces++;
                    }
                    if (material.Glow > 0)
                    {
                        glowFaces++;
                    }
                    if (material.Fullbright == true)
                    {
                        fullbrightFaces++;
                    }
                    if (material.AlphaMode == WorldAlphaMode.Blend)
                    {
                        blendFaces++;
                    }
                    if (material.AlphaMode == WorldAlphaMode.Mask)
                    {
                        maskFaces++;
                    }
                    if (material.PlanarMapping == true)
                    {
                        planarFaces++;
                    }
                    if (material.LegacyMaterialId != Guid.Empty)
                    {
                        legacyMaterialFaces++;
                    }
                    if (material.TextureAnimation is not null)
                    {
                        animatedFaces++;
                    }
                    if (MatchesFeature(feature, material) == true)
                    {
                        matched.Add(index);
                    }
                }

                if (matched.Count == 0)
                {
                    continue;
                }

                matchingFaces += matched.Count;
                var sampleMaterial = faces[matched[0]];
                // Worn objects keep their pre-attach position; the posed transform is where they render.
                // Static child prims store linkset-local positions, so compose the root chain for both
                // the reported position and the distance used for ordering.
                var displayPosition = scene.AvatarAttachmentTransforms.TryGetValue(worldObject.Id, out var posedTransform)
                    && Matrix4x4.Decompose(posedTransform, out _, out _, out var posedTranslation) == true
                    ? posedTranslation
                    : Vector3.Transform(Vector3.Zero, SecondLifeCoordinates.ResolveObjectTransform(worldObject, objectsByLocalId));
                var distance = Vector3.Distance(displayPosition, camera);
                matches.Add((distance, new
                {
                    worldObject.Id,
                    worldObject.LocalId,
                    attachmentPoint = worldObject.AttachmentPoint,
                    position = new[] { displayPosition.X, displayPosition.Y, displayPosition.Z },
                    distance = Math.Round(distance, 2),
                    faceMatchCount = matched.Count,
                    faces = matched.Take(32).ToArray(),
                    material = new
                    {
                        textureId = sampleMaterial.TextureId,
                        pbrMaterialId = sampleMaterial.PbrMaterialId,
                        normalTextureId = sampleMaterial.NormalTextureId,
                        specularTextureId = sampleMaterial.SpecularTextureId,
                        pbrMetallicRoughnessTextureId = sampleMaterial.PbrMetallicRoughnessTextureId,
                        pbrEmissiveTextureId = sampleMaterial.PbrEmissiveTextureId,
                        occlusionTextureId = sampleMaterial.OcclusionTextureId,
                        baseColor = new[]
                        {
                            sampleMaterial.Color.X,
                            sampleMaterial.Color.Y,
                            sampleMaterial.Color.Z,
                            sampleMaterial.Color.W,
                        },
                        emissiveColor = new[]
                        {
                            sampleMaterial.EmissiveColor.X,
                            sampleMaterial.EmissiveColor.Y,
                            sampleMaterial.EmissiveColor.Z,
                        },
                        unlit = sampleMaterial.IsUnlit,
                        bump = sampleMaterial.Bump,
                        glow = sampleMaterial.Glow,
                        fullbright = sampleMaterial.Fullbright,
                        alphaMode = sampleMaterial.AlphaMode.ToString(),
                        doubleSided = sampleMaterial.DoubleSided,
                        planarMapping = sampleMaterial.PlanarMapping,
                        legacyMaterialId = sampleMaterial.LegacyMaterialId,
                        specularColor = new[]
                        {
                            sampleMaterial.SpecularColor.X,
                            sampleMaterial.SpecularColor.Y,
                            sampleMaterial.SpecularColor.Z,
                        },
                        specularStrength = sampleMaterial.SpecularStrength,
                        specularGlossiness = sampleMaterial.SpecularGlossiness,
                        environmentIntensity = sampleMaterial.EnvironmentIntensity,
                        normalScale = sampleMaterial.NormalScale,
                        metallic = sampleMaterial.Metallic,
                        roughness = sampleMaterial.Roughness,
                        textureAnimation = sampleMaterial.TextureAnimation is not null,
                    },
                }));
            }

            return JsonResponse(200, new
            {
                feature,
                objectCount = scene.Objects.Count,
                faceCount = totalFaces,
                matchingObjects = matches.Count,
                matchingFaces,
                totals = new
                {
                    pbrFaces,
                    normalFaces,
                    specularFaces,
                    bumpFaces,
                    glowFaces,
                    fullbrightFaces,
                    blendFaces,
                    maskFaces,
                    planarFaces,
                    legacyMaterialFaces,
                    animatedFaces,
                },
                objects = matches
                    .OrderBy(match => match.Distance)
                    .Take(limit)
                    .Select(match => match.Entry)
                    .ToArray(),
            });
        }

        /// <summary>
        /// Diagnostics: bakes one avatar overlay into a 256x256 PNG with the world program, avatar VAO and
        /// skin palette, the same path billboard impostors will use. Without an id the self overlay is baked;
        /// with <c>?id=</c> the avatar must be in the current remote overlay. The presented frame is unaffected
        /// because the bake renders into its own framebuffer and the scene target is restored before the scene
        /// draw continues.
        /// </summary>
        private async Task<HttpResponse> ImpostorResponse(HttpRequest request)
        {
            var avatarId = Guid.Empty;
            if (request.Query.TryGetValue("id", out var idText))
            {
                if (Guid.TryParse(idText, out var parsedId) == false)
                {
                    return JsonResponse(400, new { error = "id must be a UUID." });
                }

                avatarId = parsedId;
            }

            byte[]? png;
            try
            {
                png = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor();
                    return viewport is null
                        ? Task.FromResult<byte[]?>(null)
                        : viewport.BakeAvatarAsync(
                            avatarId,
                            TimeSpan.FromSeconds(10),
                            card: request.Query.TryGetValue("card", out var cardText) && cardText is "1" or "true");
                }).ConfigureAwait(false);
            }
            catch (InvalidOperationException exception)
            {
                return JsonResponse(409, new { error = exception.Message });
            }
            catch (NotSupportedException exception)
            {
                return JsonResponse(503, new { error = exception.Message });
            }

            return png is null || png.Length == 0
                ? JsonResponse(503, new { error = "The avatar bake did not complete." })
                : new HttpResponse(200, "image/png", png);
        }

        private static bool MatchesFeature(string feature, WorldSurfaceMaterial material)
        {
            return feature switch
            {
                "pbr" => material.PbrMaterialId != Guid.Empty || material.PbrMetallicRoughnessTextureId != Guid.Empty,
                "normal" => material.NormalTextureId != Guid.Empty,
                "specular" => material.SpecularTextureId != Guid.Empty,
                "bump" => material.Bump != 0,
                "glow" => material.Glow > 0,
                "fullbright" => material.Fullbright == true,
                "blend" => material.AlphaMode == WorldAlphaMode.Blend,
                "mask" => material.AlphaMode == WorldAlphaMode.Mask,
                "planar" => material.PlanarMapping == true,
                "legacy" => material.LegacyMaterialId != Guid.Empty,
                "animation" => material.TextureAnimation is not null,
                "exclusion" or "invisible" => material.WaterExclusion,
                _ => material.PbrMaterialId != Guid.Empty,
            };
        }

        /// <summary>
        /// Samples allocations for `seconds` (default 10, max 120) and reports the top `top` (default 25) types,
        /// threads and thread/type pairs by sampled bytes; see <see cref="AllocationSampler"/>.
        /// </summary>
        private async Task<HttpResponse> AllocationsResponse(HttpRequest request)
        {
            var seconds = 10.0;
            if (request.Query.TryGetValue("seconds", out var secondsText) == true
                && double.TryParse(secondsText, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedSeconds) == true)
            {
                seconds = Math.Clamp(parsedSeconds, 1, 120);
            }

            var top = 25;
            if (request.Query.TryGetValue("top", out var topText) == true
                && int.TryParse(topText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedTop) == true)
            {
                top = Math.Clamp(parsedTop, 1, 200);
            }

            await Dispatcher.UIThread.InvokeAsync(() => AllocationSampler.NameCurrentThread("ui"));
            var result = await AllocationSampler.SampleAsync(TimeSpan.FromSeconds(seconds), top).ConfigureAwait(false);
            return JsonResponse(200, result);
        }

        private async Task<HttpResponse> FramesResponse(HttpRequest request)
        {
            var count = 120;
            if (request.Query.TryGetValue("count", out var countText) == true
                && int.TryParse(countText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) == true)
            {
                count = parsed;
            }

            var result = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var viewport = _viewportAccessor();
                return viewport is null
                    ? (object)new { available = false, frames = Array.Empty<object>() }
                    : viewport.DescribeFrameTimeline(count);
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

        /// <summary>
        /// Diagnostics: the active static mesh's per-cell storage. Static-builder cells keep their
        /// vertices GPU-packed (44 bytes) plus one 4-byte pick tag per vertex instead of the 112-byte
        /// WorldVertex struct, so the totals here are the retained-memory floor; per-cell rows expose
        /// vertex/index/batch counts, pick objects, legacy vertex arrays and camera-tolerance reuse.
        /// </summary>
        /// <summary>
        /// Diagnostics (<c>/cells?census=1</c>): triangles of the tessellated static objects by geometry kind and
        /// level of detail (see <see cref="WorldMeshBuilder.StaticCensus"/>).
        /// </summary>
        private static HttpResponse StaticCensusResponse()
        {
            var rows = WorldMeshBuilder.StaticCensus();
            return JsonResponse(200, new
            {
                objects = rows.Sum(row => row.Objects),
                triangles = rows.Sum(row => row.Triangles),
                rows = rows.Select(row => new { kind = row.Kind, lod = row.Lod, objects = row.Objects, triangles = row.Triangles }),
                // Prims only, by what their shape parameters make of them (census=2 in the docs; always listed).
                prims = WorldMeshBuilder.StaticPrimCensus().Select(row => new { form = row.Form, objects = row.Objects, triangles = row.Triangles, largest = row.Largest }),
            });
        }

        private HttpResponse StaticCellsResponse()
        {
            object diagnostics = _viewportAccessor()?.StaticCellDiagnostics ?? new
            {
                available = false,
                cells = 0,
                reused = 0,
                vertices = 0L,
                indices = 0L,
                batches = 0L,
                packedVertexBytes = 0L,
                pickTagBytes = 0L,
                legacyVertices = 0L,
                pickObjects = 0L,
                effectiveVertexCount = 0,
                rows = Array.Empty<object>(),
            };
            return JsonResponse(200, diagnostics);
        }

        /// <summary>
        /// Diagnostics: the built draw batches with material identity and sizes. `?limit=N` (default 64,
        /// max 1024) caps the returned rows; `?sort=triangles|index|smallest` orders them (triangles
        /// descending is the default, smallest ascending shows the tiny-batch tail); `?kind=static|self|
        /// remote|flexible` narrows both the totals and the rows to one mesh. Totals include per-kind
        /// counts, distinct/shared material counts and tiny batches, which indicate how much batch
        /// merging or instancing could remove.
        /// </summary>
        private async Task<HttpResponse> DrawBatchesResponse(IReadOnlyDictionary<string, string> query)
        {
            var limit = 64;
            if (query.TryGetValue("limit", out var limitText) == true
                && int.TryParse(limitText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLimit) == true)
            {
                limit = Math.Clamp(parsedLimit, 1, 1024);
            }

            var sort = query.TryGetValue("sort", out var sortText) == true ? sortText : null;
            var kind = query.TryGetValue("kind", out var kindText) == true ? kindText : null;
            Guid? avatar = query.TryGetValue("avatar", out var avatarText) == true && Guid.TryParse(avatarText, out var avatarId) ? avatarId : null;
            var result = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var viewport = _viewportAccessor();
                return viewport is null
                    ? (object)new { available = false, batches = Array.Empty<object>() }
                    : viewport.DescribeDrawBatches(limit, sort, kind, avatar);
            });
            return JsonResponse(200, result);
        }

        /// <summary>
        /// The editor's shape fields in display units, with the shape-dependent scale label (top
        /// size for box/cylinder/prism, dimple for a sphere, hole size otherwise).
        /// </summary>
        private static object DescribeShapeDisplay(ObjectShapeParameters shape, PrimitiveKind? kind)
        {
            return new
            {
                pathCutBegin = ObjectShapeParameterConversion.CutBegin(shape),
                pathCutEnd = ObjectShapeParameterConversion.CutEnd(shape),
                sliceBegin = ObjectShapeParameterConversion.SliceBegin(shape),
                sliceEnd = ObjectShapeParameterConversion.SliceEnd(shape),
                hollow = ObjectShapeParameterConversion.Hollow(shape),
                holeShape = ObjectShapeParameterConversion.HoleShape(shape),
                twistBeginDegrees = ObjectShapeParameterConversion.TwistBeginDegrees(shape),
                twistDegrees = ObjectShapeParameterConversion.TwistDegrees(shape),
                twistMaxDegrees = ObjectShapeParameterConversion.TwistMaxDegrees(shape),
                taperX = ObjectShapeParameterConversion.TaperX(shape),
                taperY = ObjectShapeParameterConversion.TaperY(shape),
                shearX = ObjectShapeParameterConversion.ShearX(shape),
                shearY = ObjectShapeParameterConversion.ShearY(shape),
                scaleX = ObjectShapeParameterConversion.DisplayScaleX(shape, kind),
                scaleY = ObjectShapeParameterConversion.DisplayScaleY(shape, kind),
                scaleLabel = ObjectShapeParameterConversion.ScaleIsTopSize(kind)
                    ? "topSize"
                    : kind == PrimitiveKind.Sphere ? "dimple" : "holeSize",
                revolutions = ObjectShapeParameterConversion.Revolutions(shape),
                skew = ObjectShapeParameterConversion.Skew(shape),
                radiusOffset = ObjectShapeParameterConversion.RadiusOffset(shape),
            };
        }

        /// <summary>
        /// Diagnostics: one object's observed wire state plus its current scene state in a single call.
        /// Agents debugging prims/sculpts need the decoded volume parameters (path/profile curves),
        /// the sculpt extra parameter and the texture-entry faces side by side; this avoids joining
        /// /world rows with separate /input textureEntry calls and makes a "shape silently stayed at
        /// the defaults" bug obvious through <c>shapeIsDefault</c> plus <c>sculpt</c>.
        /// </summary>
        private HttpResponse ObjectResponse(IReadOnlyDictionary<string, string> query)
        {
            var client = _viewModel.Client;
            if (client is null)
            {
                return JsonResponse(503, new { error = "The viewer is not connected." });
            }

            var observed = client.Objects.GetObserved();
            WorldObjectSnapshot? snapshot = null;
            if (query.TryGetValue("id", out var idText) && Guid.TryParse(idText, out var objectId))
            {
                snapshot = observed.FirstOrDefault(item => item.Id == objectId);
            }
            else if (query.TryGetValue("localId", out var localText) && uint.TryParse(localText, out var localId))
            {
                snapshot = observed.FirstOrDefault(item => item.LocalId == localId);
            }

            if (snapshot is null)
            {
                return JsonResponse(404, new { error = "Pass ?id=<uuid> or ?localId=<uint> for an observed object." });
            }

            var shape = snapshot.Shape;
            var sculpt = snapshot.ExtraParams?.Sculpt;
            var sceneObject = _viewModel.RenderScene.Capture().Objects.FirstOrDefault(item => item.Id == snapshot.Id);
            var materialOverride = client.Objects.GetMaterialOverride(snapshot.RegionHandle, snapshot.LocalId);
            object[]? faces = null;
            if (snapshot.TextureEntry is { Length: > 0 } textureEntry)
            {
                try
                {
                    var declaredFaces = snapshot.Properties?.TextureIds.Count ?? 0;
                    var decoded = ObjectSurfaceCodec.DecodeTextureEntry(
                        textureEntry,
                        declaredFaces > 0 ? declaredFaces : 45);
                    faces = decoded.Select((face, index) => (object)new
                    {
                        index,
                        textureId = face.TextureId,
                        color = new[] { face.Red, face.Green, face.Blue, face.Alpha },
                        scaleS = face.ScaleS,
                        scaleT = face.ScaleT,
                        offsetS = face.OffsetS,
                        offsetT = face.OffsetT,
                        rotation = face.Rotation,
                        bump = face.Bumpmap,
                        shiny = face.Shiny,
                        fullbright = face.Fullbright,
                        glow = face.Glow,
                        materialId = face.MaterialId,
                        texGen = face.TexGen,
                    }).ToArray();
                }
                catch (Exception exception) when (exception is ObjectException or ArgumentException or InvalidOperationException)
                {
                    faces = null;
                }
            }

            return JsonResponse(200, new
            {
                ok = true,
                id = snapshot.Id,
                localId = snapshot.LocalId,
                parentLocalId = snapshot.ParentLocalId,
                regionHandle = snapshot.RegionHandle,
                pcode = snapshot.Pcode,
                kind = snapshot.Kind?.ToString(),
                flags = snapshot.Flags.ToString(),
                clickAction = snapshot.ClickAction?.ToString(),
                material = snapshot.Material?.ToString(),
                materialFlags = snapshot.MaterialFlags,
                extendedMeshFlags = snapshot.ExtraParams?.ExtendedMesh?.Flags,
                attachmentState = snapshot.AttachmentState,
                attachmentItemId = snapshot.AttachmentItemId,
                ownerId = snapshot.OwnerId,
                position = snapshot.Position is { } position ? new[] { position.X, position.Y, position.Z } : null,
                rotation = snapshot.Rotation is { } rotation ? new[] { rotation.X, rotation.Y, rotation.Z, rotation.W } : null,
                scale = snapshot.Scale is { } scale ? new[] { scale.X, scale.Y, scale.Z } : null,
                velocity = snapshot.Velocity is { } velocity ? new[] { velocity.X, velocity.Y, velocity.Z } : null,
                nameValues = snapshot.NameValues,
                shape = shape is null ? null : new
                {
                    pathCurve = shape.PathCurve,
                    profileCurve = shape.ProfileCurve,
                    pathBegin = shape.PathBegin,
                    pathEnd = shape.PathEnd,
                    pathScaleX = shape.PathScaleX,
                    pathScaleY = shape.PathScaleY,
                    pathShearX = shape.PathShearX,
                    pathShearY = shape.PathShearY,
                    pathTwist = shape.PathTwist,
                    pathTwistBegin = shape.PathTwistBegin,
                    pathRadiusOffset = shape.PathRadiusOffset,
                    pathTaperX = shape.PathTaperX,
                    pathTaperY = shape.PathTaperY,
                    pathRevolutions = shape.PathRevolutions,
                    pathSkew = shape.PathSkew,
                    profileBegin = shape.ProfileBegin,
                    profileEnd = shape.ProfileEnd,
                    profileHollow = shape.ProfileHollow,
                },
                // The default line/square shape is what the decoder produced when it silently skipped the
                // volume block; a sculpted object still on the defaults is the signature of that bug.
                shapeIsDefault = shape is null || shape == new ObjectShapeParameters(),
                // The same values the editor's shape fields show (display units, not wire quanta).
                shapeDisplay = shape is null ? null : DescribeShapeDisplay(shape, snapshot.Kind),
                sculpt = sculpt is null ? null : new
                {
                    textureId = sculpt.TextureId,
                    sculptType = sculpt.SculptType,
                    topology = sculpt.SculptType & 0x3F,
                    mirror = (sculpt.SculptType & 0x80) != 0,
                    invert = (sculpt.SculptType & 0x40) != 0,
                },
                textureEntryLength = snapshot.TextureEntry?.Length ?? 0,
                textureFaces = faces,
                // The glTF material override stream is applied on top of the stored material asset.
                // A baked sentinel in any of its texture slots is what turns a worn PBR face into a
                // Bakes-on-Mesh face, so expose the parsed override next to the composed materials.
                materialOverride = materialOverride is null
                    ? null
                    : new
                    {
                        faces = materialOverride.Faces.Take(32).Select(face => new
                        {
                            face = face.Face,
                            textures = face.Textures,
                            baseColor = face.BaseColor,
                            emissiveColor = face.EmissiveColor,
                            metallic = face.MetallicFactor,
                            roughness = face.RoughnessFactor,
                            alphaMode = face.AlphaMode,
                            alphaCutoff = face.AlphaCutoff,
                            doubleSided = face.DoubleSided,
                        }).ToArray(),
                    },
                scene = sceneObject is null ? null : new
                {
                    shape = sceneObject.Shape.ToString(),
                    geometryAssetId = sceneObject.GeometryAssetId,
                    hasGeometry = sceneObject.Geometry is not null,
                    hasSkin = sceneObject.Geometry?.Skin is not null,
                    // Rigged-mesh debugging needs the asset's joint names: a name the skeleton does not
                    // know is silently scrubbed to mPelvis during palette setup, which freezes the part.
                    skinJointNames = sceneObject.Geometry?.Skin?.JointNames,
                    hasSkinWeights = sceneObject.Geometry?.SkinWeights is not null,
                    pelvisOffset = sceneObject.Geometry?.Skin?.PelvisOffset,
                    hasAltInverseBindMatrices = sceneObject.Geometry?.Skin?.AltInverseBindMatrices is not null,
                    isAnimatedMesh = sceneObject.IsAnimatedMesh,
                    sculptType = sceneObject.SculptType,
                    attachmentPoint = sceneObject.AttachmentPoint,
                    materialFaces = sceneObject.FaceMaterials.Count,
                    // The composed face materials decide whether a Bakes-on-Mesh sentinel in a PBR
                    // texture slot resolved to the avatar bake, and which texture the face draws.
                    faceMaterials = sceneObject.FaceMaterials.Take(32).Select(material => new
                    {
                        textureId = material.TextureId,
                        color = new[] { material.Color.X, material.Color.Y, material.Color.Z, material.Color.W },
                        pbrMaterialId = material.PbrMaterialId,
                        metallic = material.Metallic,
                        roughness = material.Roughness,
                        normalTextureId = material.NormalTextureId,
                        specularTextureId = material.SpecularTextureId,
                        pbrMetallicRoughnessTextureId = material.PbrMetallicRoughnessTextureId,
                        pbrEmissiveTextureId = material.PbrEmissiveTextureId,
                        occlusionTextureId = material.OcclusionTextureId,
                        alphaMode = material.AlphaMode.ToString(),
                        unlit = material.IsUnlit,
                    }).ToArray(),
                },
            });
        }

        /// <summary>
        /// The target object's task inventory (the object-contents window's data). Reads through the same
        /// library path the window uses (AIS inventory with the legacy RequestInventory fallback) and
        /// reports the allowOpen verdict next to it so agents can test the Open click gate without the UI.
        /// </summary>
        private async Task<HttpResponse> ObjectInventoryResponseAsync(
            IReadOnlyDictionary<string, string> query,
            CancellationToken token)
        {
            var client = _viewModel.Client ?? throw new HttpRequestException(503, "Not connected.");
            if (query.TryGetValue("id", out var idText) == false
                || Guid.TryParse(idText, out var objectId) == false
                || objectId == Guid.Empty)
            {
                throw new InvalidOperationException("Pass ?id=<uuid> for an object.");
            }

            var canOpen = _viewModel.CanOpenObject(objectId);
            var snapshot = await client.Objects.GetInventoryAsync(objectId, token).ConfigureAwait(false);
            return JsonResponse(200, new
            {
                ok = true,
                id = objectId,
                serial = snapshot.Serial,
                canOpen,
                items = snapshot.Items.Select(item => new
                {
                    id = item.Details.Item.Id,
                    name = item.Details.Item.Name,
                    description = item.Details.Item.Description,
                    assetId = item.Details.AssetId,
                    assetType = item.Details.AssetTypeName,
                    inventoryType = item.Details.InventoryTypeName,
                    creatorId = item.Details.CreatorId,
                    ownerId = item.Details.OwnerId,
                    baseMask = item.Details.BaseMask,
                    ownerMask = item.Details.OwnerMask,
                    groupMask = item.Details.GroupMask,
                    everyoneMask = item.Details.EveryoneMask,
                    nextOwnerMask = item.Details.NextOwnerMask,
                    running = item.Running,
                    faulted = item.Faulted,
                    runtime = item.Runtime,
                }).ToArray(),
                hint = "canOpen is LLViewerObject::allowOpen on the root: inventory present and owned/modify. The Open click action consumes the click either way.",
            });
        }

        /// <summary>
        /// Diagnostics: the blended animation sample most recently posed for an avatar, joint by joint.
        /// A part that never moves can be caused by the animation list (no channels), the skeleton mapping
        /// (unknown names scrubbed to mPelvis), or the blend (priority fold). This shows which joints the
        /// pose actually carries; the mTail joints are also reported separately because bento tails are
        /// the usual "stuck in bind pose" case on furry avatars.
        /// </summary>
        private HttpResponse AvatarPoseResponse(IReadOnlyDictionary<string, string> query)
        {
            var scene = _viewModel.RenderScene.Capture();
            var avatarId = Guid.Empty;
            if (query.TryGetValue("id", out var idText) && Guid.TryParse(idText, out var id))
            {
                avatarId = id;
            }
            else if (query.TryGetValue("localId", out var localText) && uint.TryParse(localText, out var localId))
            {
                avatarId = scene.Objects
                    .FirstOrDefault(worldObject => worldObject.LocalId == localId && worldObject.Shape == WorldPrimitiveShape.Avatar)?.Id
                    ?? Guid.Empty;
            }

            if (avatarId == Guid.Empty)
            {
                return JsonResponse(404, new { error = "Pass ?id=<uuid> or ?localId=<uint> for an avatar." });
            }

            var sample = _viewModel.GetAvatarAnimationSample(avatarId);
            var skeleton = SecondLifeAvatarGeometryBuilder.Skeleton;
            var animated = new List<object>();
            object[] tail;
            if (sample is null)
            {
                tail = Array.Empty<object>();
            }
            else
            {
                var tailEntries = new List<object>();
                for (var index = 0; index < skeleton.Bones.Count; index++)
                {
                    var bone = skeleton.Bones[index];
                    var rotation = sample.RotationFor(index);
                    var position = sample.PositionFor(index);
                    var isTail = bone.Name.StartsWith("mTail", StringComparison.Ordinal);
                    if (rotation is not null || position is not null)
                    {
                        object entry = new
                        {
                            name = bone.Name,
                            index,
                            rotation = rotation is { } rotationValue
                                ? new[] { rotationValue.X, rotationValue.Y, rotationValue.Z, rotationValue.W }
                                : null,
                            position = position is { } positionValue
                                ? new[] { positionValue.X, positionValue.Y, positionValue.Z }
                                : null,
                        };
                        animated.Add(entry);
                        if (isTail == true)
                        {
                            tailEntries.Add(entry);
                        }
                    }
                    else if (isTail == true)
                    {
                        tailEntries.Add(new { name = bone.Name, index, animated = false });
                    }
                }

                tail = tailEntries.ToArray();
            }

            return JsonResponse(200, new
            {
                ok = true,
                avatarId,
                hasSample = sample is not null,
                animatedCount = animated.Count,
                animated = animated.ToArray(),
                tail,
            });
        }

        /// <summary>
        /// Diagnostics: the worn-mesh joint and attachment-point overrides currently applied to an
        /// avatar. A rigged mesh can carry alternate inverse bind matrices that replace joint positions
        /// (and, for joints named after an attachment point, the attachment offset). An override that
        /// differs from the official result deforms the skinned body relative to rigid prim attachments,
        /// which shows up as parts poking through each other.
        /// </summary>
        private HttpResponse AvatarOverridesResponse(IReadOnlyDictionary<string, string> query)
        {
            var scene = _viewModel.RenderScene.Capture();
            var avatarId = Guid.Empty;
            if (query.TryGetValue("id", out var idText) && Guid.TryParse(idText, out var id))
            {
                avatarId = id;
            }
            else if (query.TryGetValue("localId", out var localText) && uint.TryParse(localText, out var localId))
            {
                avatarId = scene.Objects
                    .FirstOrDefault(worldObject => worldObject.LocalId == localId && worldObject.Shape == WorldPrimitiveShape.Avatar)?.Id
                    ?? Guid.Empty;
            }

            if (avatarId == Guid.Empty)
            {
                return JsonResponse(404, new { error = "Pass ?id=<uuid> or ?localId=<uint> for an avatar." });
            }

            var overrides = _viewModel.GetAvatarJointOverrides(avatarId);
            if (overrides is null)
            {
                return JsonResponse(404, new { error = "No joint overrides have been built for this avatar yet.", avatarId });
            }

            var skeleton = SecondLifeAvatarGeometryBuilder.Skeleton;
            var bones = new List<object>();
            for (var index = 0; index < skeleton.Bones.Count; index++)
            {
                var position = overrides.PositionFor(index);
                var scaleLocked = overrides.IsScaleLocked(index);
                if (position is null && scaleLocked == false)
                {
                    continue;
                }

                bones.Add(new
                {
                    name = skeleton.Bones[index].Name,
                    index,
                    position = position is { } value ? new[] { value.X, value.Y, value.Z } : null,
                    scaleLocked,
                });
            }

            var attachmentPoints = new List<object>();
            for (byte pointId = 1; pointId <= 60; pointId++)
            {
                var point = SecondLifeAvatarGeometryBuilder.GetAttachmentPoint(pointId);
                if (point is null || overrides.TryGetAttachmentPointPosition(point.Name, out var position) == false)
                {
                    continue;
                }

                attachmentPoints.Add(new
                {
                    id = (int)pointId,
                    name = point.Name,
                    position = new[] { position.X, position.Y, position.Z },
                    defaultPosition = new[] { point.Position.X, point.Position.Y, point.Position.Z },
                });
            }

            return JsonResponse(200, new
            {
                ok = true,
                avatarId,
                pelvisFixup = overrides.PelvisFixup,
                bones,
                attachmentPoints,
            });
        }

        private async Task<HttpResponse> TextureResponse(IReadOnlyDictionary<string, string> query, CancellationToken token)
        {
            if (query.TryGetValue("id", out var idText) == false
                || Guid.TryParse(idText, out var textureId) == false
                || textureId == Guid.Empty)
            {
                return JsonResponse(400, new { error = "Pass the texture id as ?id=<uuid>." });
            }

            var scene = _viewModel.RenderScene.Capture();
            WorldTextureAsset? texture = scene.Textures.TryGetValue(textureId, out var sceneTexture) ? sceneTexture : null;
            if (texture is null || texture.Rgba.LongLength < (long)texture.Width * texture.Height * 4)
            {
                // Not a scene texture (environment sky/water assets), or one whose CPU pixels the scene released
                // after the compressed upload: fetch it through the same texture service so diagnostics can
                // inspect arbitrary grid textures by id.
                try
                {
                    texture = await _viewModel.LoadDiagnosticTextureAsync(textureId, token).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is GridException or InvalidOperationException or HttpRequestException)
                {
                    return JsonResponse(502, new { error = exception.Message, textureId });
                }

                if (texture is null)
                {
                    return JsonResponse(404, new { error = "The texture could not be loaded.", textureId });
                }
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

        /// <summary>
        /// Diagnostics: the authored GLTF JSON of a PBR material asset. This separates a renderer bug
        /// (texture ids parsed but not loaded) from authored content (the material genuinely has no
        /// textures) when a live PBR face looks wrong.
        /// </summary>
        private async Task<HttpResponse> MaterialAssetResponse(
            IReadOnlyDictionary<string, string> query,
            CancellationToken token)
        {
            if (query.TryGetValue("id", out var idText) == false
                || Guid.TryParse(idText, out var materialId) == false
                || materialId == Guid.Empty)
            {
                return JsonResponse(400, new { error = "Pass the material asset id as ?id=<uuid>." });
            }

            try
            {
                var json = await _viewModel.LoadDiagnosticMaterialAssetAsync(materialId, token).ConfigureAwait(false);
                if (json is null)
                {
                    return JsonResponse(404, new { error = "The material asset returned no GLTF document.", materialId });
                }

                return new HttpResponse(200, "application/json", Encoding.UTF8.GetBytes(json));
            }
            catch (Exception exception) when (exception is GridException or FormatException or InvalidDataException or HttpRequestException or InvalidOperationException)
            {
                return JsonResponse(502, new { error = exception.Message, materialId });
            }
        }

        /// <summary>
        /// Diagnostics: the base PBR material and any live override for each face of one object.
        /// This is the read path an agent needs before editing: overrides are only applied to faces
        /// that already have a base material, and a face's alpha mode uses the glTF wire enum
        /// (OPAQUE=0, BLEND=1, MASK=2). Pass ?asset=1 to fetch each material asset's raw glTF.
        /// </summary>
        private async Task<HttpResponse> PbrMaterialResponse(
            IReadOnlyDictionary<string, string> query,
            CancellationToken token)
        {
            if (query.TryGetValue("object", out var objectText) == false
                || Guid.TryParse(objectText, out var objectId) == false
                || objectId == Guid.Empty)
            {
                return JsonResponse(400, new { error = "Pass the object id as ?object=<uuid>." });
            }

            var client = _viewModel.Client;
            if (client is null)
            {
                return JsonResponse(503, new { error = "The viewer is not connected." });
            }

            var snapshot = client.Objects.FindObserved(objectId);
            if (snapshot is null)
            {
                return JsonResponse(404, new { error = "The object is not observed in this region.", objectId });
            }

            var includeAsset = query.TryGetValue("asset", out var assetText)
                && (assetText == "1" || assetText.Equals("true", StringComparison.OrdinalIgnoreCase));
            var includeCodec = query.TryGetValue("codec", out var codecText)
                && (codecText == "1" || codecText.Equals("true", StringComparison.OrdinalIgnoreCase));
            var assetCache = new Dictionary<Guid, string?>();
            var faces = client.Objects.GetPbrMaterialFaces(objectId);
            var overrideEvent = client.Objects.GetMaterialOverride(objectId);
            var rows = new List<object>(faces.Count);
            foreach (var face in faces)
            {
                string? assetJson = null;
                string? assetError = null;
                if ((includeAsset || includeCodec)
                    && face.MaterialId != Guid.Empty
                    && face.MaterialId != MaterialCodec.BlankAssetId)
                {
                    if (assetCache.TryGetValue(face.MaterialId, out var cachedAsset) == false)
                    {
                        try
                        {
                            cachedAsset = await _viewModel.LoadDiagnosticMaterialAssetAsync(face.MaterialId, token)
                                .ConfigureAwait(false);
                        }
                        catch (Exception exception) when (exception is GridException or FormatException
                            or InvalidDataException or HttpRequestException or InvalidOperationException
                            or OperationCanceledException)
                        {
                            assetError = $"{exception.GetType().Name}: {exception.Message}";
                        }

                        assetCache[face.MaterialId] = cachedAsset;
                    }

                    assetJson = cachedAsset;
                }

                var faceOverride = overrideEvent?.Faces.FirstOrDefault(candidate => candidate.Face == face.Face);
                string? effectiveJson = null;
                string? codecError = null;
                if (includeCodec)
                {
                    if (face.MaterialId == Guid.Empty || face.MaterialId == MaterialCodec.BlankAssetId)
                    {
                        codecError = "BaseMaterialMissing";
                    }
                    else if (assetJson is null)
                    {
                        codecError = assetError ?? "BaseMaterialUnavailable";
                    }
                    else
                    {
                        try
                        {
                            // The editor loads the base asset and applies the simulator's override
                            // delta; the encoded result is the document it would send back.
                            var baseMaterial = PbrMaterialOverrideCodec.Decode(assetJson);
                            effectiveJson = PbrMaterialOverrideCodec.Encode(
                                PbrMaterialMerge.Apply(baseMaterial, faceOverride));
                        }
                        catch (FormatException exception)
                        {
                            codecError = $"BaseMaterialInvalid: {exception.Message}";
                        }
                    }
                }

                rows.Add(new
                {
                    face = (int)face.Face,
                    materialId = face.MaterialId,
                    blank = face.MaterialId == MaterialCodec.BlankAssetId,
                    hasBaseMaterial = true,
                    hasOverride = faceOverride is not null,
                    @override = DescribePbrOverride(faceOverride),
                    assetJson,
                    assetError,
                    effectiveJson,
                    codecError,
                });
            }

            var baseFaces = faces.Select(face => face.Face).ToHashSet();
            var overrideOnlyFaces = overrideEvent?.Faces
                .Where(face => baseFaces.Contains(face.Face) == false)
                .Select(face => new { face = (int)face.Face, @override = DescribePbrOverride(face) })
                .ToArray();

            return JsonResponse(200, new
            {
                ok = true,
                objectId,
                name = snapshot.Properties?.Name,
                regionHandle = snapshot.RegionHandle,
                localId = snapshot.LocalId,
                canModify = snapshot.Flags.HasFlag(ObjectFlags.CanModify),
                hasBaseMaterial = faces.Count > 0,
                alphaModeWireValues = new Dictionary<string, int>
                {
                    ["opaque"] = 0,
                    ["blend"] = 1,
                    ["mask"] = 2,
                },
                faces = rows,
                overrideOnlyFaces,
            });
        }

        private static object? DescribePbrOverride(ObjectMaterialFaceOverride? face)
        {
            return face is null
                ? null
                : new
                {
                    alphaMode = face.AlphaMode,
                    alphaModeName = face.AlphaMode switch
                    {
                        0 => "Opaque",
                        1 => "Blend",
                        2 => "Mask",
                        _ => null,
                    },
                    alphaCutoff = face.AlphaCutoff,
                    doubleSided = face.DoubleSided,
                    textures = face.Textures.ToArray(),
                    baseColor = face.BaseColor.ToArray(),
                    emissiveColor = face.EmissiveColor.ToArray(),
                    metallicFactor = face.MetallicFactor,
                    roughnessFactor = face.RoughnessFactor,
                };
        }

        /// <summary>One row of the texture residency inspector.</summary>
        private readonly record struct TextureInspectionEntry(
            Guid Id,
            int Width,
            int Height,
            bool HasAlpha,
            bool IsAlphaMask,
            long Bytes,
            bool Preview,
            int? DemandBucket,
            bool Resident,
            int GpuWidth,
            int GpuHeight,
            int UploadedDimension,
            long GpuBytes,
            bool Compressed);

        /// <summary>
        /// Diagnostics: the scene texture cache joined with each texture's current demand bucket and GPU
        /// residency. Agents use this to find soft previews awaiting refinement (<c>?preview=1</c>),
        /// non-resident or evicted textures (<c>?resident=false</c> is not supported; use the field), the
        /// biggest cache entries (<c>?sort=bytes</c>), and textures claimed by the world but never uploaded.
        /// Filters: <c>limit</c> (default 100, max 1000), <c>sort=bytes|demand|size|id</c>, <c>preview=1</c>,
        /// <c>resident=1</c>, and <c>bucket=N</c> (0 near/large through 4 off-screen).
        /// </summary>
        private async Task<HttpResponse> TexturesResponse(IReadOnlyDictionary<string, string> query)
        {
            var limit = 100;
            if (query.TryGetValue("limit", out var limitText) == true && int.TryParse(limitText, out var parsedLimit))
            {
                limit = Math.Clamp(parsedLimit, 1, 1000);
            }

            var sort = query.TryGetValue("sort", out var sortText) == true ? sortText.ToLowerInvariant() : "bytes";
            var previewOnly = QueryFlag(query, "preview");
            var residentOnly = QueryFlag(query, "resident");
            // inactive=1: textures no active mesh references; users=1 adds up to three scene objects whose faces use
            // each returned texture (a full object scan, diagnostics only).
            var inactiveOnly = QueryFlag(query, "inactive");
            var withUsers = QueryFlag(query, "users");
            int? bucketFilter = query.TryGetValue("bucket", out var bucketText) == true
                && int.TryParse(bucketText, out var parsedBucket)
                ? parsedBucket
                : null;

            var payload = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var textures = _viewModel.RenderScene.CaptureTextureAssets();
                var demand = _viewModel.CaptureTextureDemand();
                var viewport = _viewportAccessor();
                var buckets = new int[6];
                // Held scene bytes (payloads/pixels) of textures not on the GPU, by demand bucket, and whether an
                // active mesh references them: the D4 question of what the never-uploaded payload memory is.
                var heldNotResidentBytesByBucket = new long[6];
                long heldNotResidentActiveBytes = 0;
                long heldNotResidentInactiveBytes = 0;
                long heldResidentBytes = 0;
                var entries = new List<TextureInspectionEntry>(textures.Length);
                long sceneBytes = 0;
                long gpuBytes = 0;
                var previews = 0;
                var residents = 0;
                foreach (var texture in textures)
                {
                    var hasBucket = demand.TryGetValue(texture.Id, out var bucket);
                    var bucketIndex = hasBucket && bucket >= 0 && bucket <= 4 ? bucket : 5;
                    buckets[bucketIndex]++;
                    if (texture.Preview)
                    {
                        previews++;
                    }

                    var resident = viewport?.GetResidentTexture(texture.Id);
                    if (resident is not null)
                    {
                        residents++;
                        gpuBytes += resident.ByteCount;
                    }

                    var bytes = texture.RetainedByteCount;
                    sceneBytes += bytes;
                    if (resident is not null)
                    {
                        heldResidentBytes += bytes;
                    }
                    else
                    {
                        heldNotResidentBytesByBucket[bucketIndex] += bytes;
                        if (viewport?.IsActiveTexture(texture.Id) == true)
                        {
                            heldNotResidentActiveBytes += bytes;
                        }
                        else
                        {
                            heldNotResidentInactiveBytes += bytes;
                        }
                    }
                    entries.Add(new TextureInspectionEntry(
                        texture.Id,
                        texture.Width,
                        texture.Height,
                        texture.HasAlpha,
                        texture.IsAlphaMask,
                        bytes,
                        texture.Preview,
                        hasBucket ? bucket : null,
                        resident is not null,
                        resident?.AssetWidth ?? 0,
                        resident?.AssetHeight ?? 0,
                        resident?.UploadedDimension ?? 0,
                        resident?.ByteCount ?? 0,
                        resident?.Compressed ?? false));
                }

                IEnumerable<TextureInspectionEntry> filtered = entries;
                if (previewOnly)
                {
                    filtered = filtered.Where(entry => entry.Preview);
                }

                if (residentOnly)
                {
                    filtered = filtered.Where(entry => entry.Resident);
                }

                if (inactiveOnly)
                {
                    filtered = filtered.Where(entry => viewport?.IsActiveTexture(entry.Id) != true);
                }

                if (bucketFilter is int wantedBucket)
                {
                    filtered = filtered.Where(entry => entry.DemandBucket == wantedBucket);
                }

                filtered = sort switch
                {
                    "demand" => filtered
                        .OrderBy(entry => entry.DemandBucket ?? int.MaxValue)
                        .ThenByDescending(entry => entry.Bytes),
                    "size" => filtered
                        .OrderByDescending(entry => Math.Max(entry.Width, entry.Height))
                        .ThenByDescending(entry => entry.Bytes),
                    "id" => filtered.OrderBy(entry => entry.Id),
                    _ => filtered.OrderByDescending(entry => entry.Bytes),
                };
                var pageEntries = filtered.Take(limit).ToArray();
                Dictionary<Guid, List<object>>? users = null;
                if (withUsers)
                {
                    users = pageEntries.ToDictionary(entry => entry.Id, _ => new List<object>());
                    foreach (var worldObject in _viewModel.RenderScene.Capture().Objects)
                    {
                        for (var face = 0; face < worldObject.FaceMaterials.Count; face++)
                        {
                            var material = worldObject.FaceMaterials[face];
                            if (material is null)
                            {
                                continue;
                            }

                            foreach (var textureId in (ReadOnlySpan<Guid>)[material.TextureId, material.NormalTextureId, material.SpecularTextureId, material.PbrEmissiveTextureId, material.PbrMetallicRoughnessTextureId])
                            {
                                if (textureId != Guid.Empty && users.TryGetValue(textureId, out var list) && list.Count < 3)
                                {
                                    list.Add(new
                                    {
                                        id = worldObject.Id,
                                        localId = worldObject.LocalId,
                                        parentLocalId = worldObject.ParentLocalId,
                                        attachmentPoint = worldObject.AttachmentPoint,
                                        shape = worldObject.Shape.ToString(),
                                        position = new[] { worldObject.Position.X, worldObject.Position.Y, worldObject.Position.Z },
                                        scale = new[] { worldObject.Scale.X, worldObject.Scale.Y, worldObject.Scale.Z },
                                        face,
                                        alpha = material.Color.W,
                                        hasGeometry = worldObject.Geometry is not null,
                                    });
                                }
                            }
                        }
                    }
                }

                var page = pageEntries.Select(entry => new
                {
                    id = entry.Id,
                    width = entry.Width,
                    height = entry.Height,
                    hasAlpha = entry.HasAlpha,
                    isAlphaMask = entry.IsAlphaMask,
                    bytes = entry.Bytes,
                    preview = entry.Preview,
                    demandBucket = entry.DemandBucket,
                    resident = entry.Resident,
                    gpuWidth = entry.GpuWidth,
                    gpuHeight = entry.GpuHeight,
                    uploadedDimension = entry.UploadedDimension,
                    gpuBytes = entry.GpuBytes,
                    compressed = entry.Compressed,
                    users = users?.GetValueOrDefault(entry.Id),
                }).ToArray();

                return new
                {
                    total = entries.Count,
                    returned = page.Length,
                    totals = new
                    {
                        sceneBytes,
                        gpuBytes,
                        previews,
                        residents,
                        heldResidentBytes,
                        heldNotResidentActiveBytes,
                        heldNotResidentInactiveBytes,
                        heldNotResidentBytesByBucket,
                    },
                    demandBuckets = new
                    {
                        near = buckets[0],
                        large = buckets[1],
                        medium = buckets[2],
                        small = buckets[3],
                        offScreen = buckets[4],
                        unknown = buckets[5],
                    },
                    textures = page,
                };
            });
            return JsonResponse(200, payload);
        }

        private static bool QueryFlag(IReadOnlyDictionary<string, string> query, string key)
        {
            return query.TryGetValue(key, out var value) == true
                && (value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Diagnostics: the region object list the Objects window shows, joined with owner and flags.
        /// <c>owned=1</c> keeps the agent's own roots (find content to attach/duplicate), <c>worn=1</c>
        /// keeps worn attachments, <c>name</c> filters by display name and <c>limit</c> caps the rows
        /// (default 200, max 5000). Use this to locate test content before driving the context menu.
        /// </summary>
        private async Task<HttpResponse> ObjectsResponse(IReadOnlyDictionary<string, string> query)
        {
            var limit = 200;
            if (query.TryGetValue("limit", out var limitText) == true && int.TryParse(limitText, out var parsedLimit))
            {
                limit = Math.Clamp(parsedLimit, 1, 5000);
            }

            var ownedOnly = query.TryGetValue("owned", out var ownedText) == true
                && (ownedText == "1" || ownedText.Equals("true", StringComparison.OrdinalIgnoreCase));
            var wornOnly = query.TryGetValue("worn", out var wornText) == true
                && (wornText == "1" || wornText.Equals("true", StringComparison.OrdinalIgnoreCase));
            // ?observed=1 ignores the radar's 300-row window and scans every observed object, so an
            // agent can find owned/scripted content anywhere in the region, not just the nearest 300.
            var observedScan = query.TryGetValue("observed", out var observedText) == true
                && (observedText == "1" || observedText.Equals("true", StringComparison.OrdinalIgnoreCase));
            query.TryGetValue("name", out var nameFilter);
            // click=<ObjectClickAction> keeps one click action (e.g. click=Sit); near=x,y,z,r keeps region positions within r metres.
            ObjectClickAction? clickFilter = query.TryGetValue("click", out var clickText)
                && Enum.TryParse<ObjectClickAction>(clickText, ignoreCase: true, out var parsedClick) ? parsedClick : null;
            Vector4? nearFilter = null;
            if (query.TryGetValue("near", out var nearText))
            {
                var parts = nearText.Split(',');
                if (parts.Length == 4
                    && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var nearX)
                    && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var nearY)
                    && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var nearZ)
                    && float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var nearR))
                {
                    nearFilter = new Vector4(nearX, nearY, nearZ, nearR);
                }
            }

            var (total, rows) = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (observedScan)
                {
                    var selfId = _viewModel.SelfId;
                    var observed = _viewModel.Client?.Objects.GetObserved()
                        ?? Array.Empty<WorldObjectSnapshot>();
                    var observedRows = new List<object>();
                    foreach (var item in observed)
                    {
                        var ownerId = item.Properties?.OwnerId ?? item.OwnerId;
                        var ownedBySelf = item.Flags.HasFlag(ObjectFlags.OwnedByYou)
                            || (selfId != Guid.Empty && ownerId == selfId);
                        var worn = item.AttachmentState is > 0;
                        if (ownedOnly && ownedBySelf == false)
                        {
                            continue;
                        }

                        if (wornOnly && worn == false)
                        {
                            continue;
                        }

                        var name = item.Properties?.Name ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(nameFilter) == false
                            && name.Contains(nameFilter, StringComparison.OrdinalIgnoreCase) == false)
                        {
                            continue;
                        }

                        if (clickFilter is { } wantedClick && item.ClickAction != wantedClick)
                        {
                            continue;
                        }

                        if (nearFilter is { } near
                            && (_viewModel.Client?.Objects.TryGetObservedPosition(item.Id, out var nearPosition) != true
                                || Vector3.Distance(nearPosition, new Vector3(near.X, near.Y, near.Z)) > near.W))
                        {
                            continue;
                        }

                        observedRows.Add(new
                        {
                            clickAction = item.ClickAction?.ToString(),
                            regionHandle = item.RegionHandle,
                            id = item.Id,
                            localId = item.LocalId,
                            name,
                            ownerId,
                            ownedBySelf,
                            wornBySelf = worn && ownedBySelf,
                            wornByOther = worn && ownedBySelf == false,
                            scripted = item.Flags.HasFlag(ObjectFlags.Scripted),
                            attachmentPoint = item.AttachmentState,
                            flags = (uint)item.Flags,
                            parentLocalId = item.ParentLocalId,
                            position = item.Position is { } observedPosition
                                ? FormattableString.Invariant(
                                    $"{observedPosition.X:0.###}, {observedPosition.Y:0.###}, {observedPosition.Z:0.###}")
                                : null,
                            rotation = item.Rotation is { } observedRotation
                                ? new[] { observedRotation.X, observedRotation.Y, observedRotation.Z, observedRotation.W }
                                : null,
                            scale = item.Scale is { } observedScale
                                ? new[] { observedScale.X, observedScale.Y, observedScale.Z }
                                : null,
                        });
                        if (observedRows.Count >= limit)
                        {
                            break;
                        }
                    }

                    return (Total: observed.Count, Rows: observedRows);
                }

                var source = _viewModel.NearbyObjects;
                var result = new List<object>();
                foreach (var item in source)
                {
                    if (ownedOnly && item.IsOwnedByMe == false)
                    {
                        continue;
                    }

                    if (wornOnly && item.IsWornByMe == false && item.IsWornByOther == false)
                    {
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(nameFilter) == false
                        && item.DisplayName.Contains(nameFilter, StringComparison.OrdinalIgnoreCase) == false)
                    {
                        continue;
                    }

                    result.Add(new
                    {
                        id = item.ObjectId,
                        localId = item.LocalId,
                        name = item.DisplayName,
                        ownerId = item.OwnerId,
                        ownerName = item.OwnerName,
                        ownedBySelf = item.IsOwnedByMe,
                        wornBySelf = item.IsWornByMe,
                        wornByOther = item.IsWornByOther,
                        clickable = item.IsClickable,
                        sittable = item.IsSittable,
                        takesMoney = item.TakesMoney,
                        distance = item.Distance,
                        position = item.PositionText,
                    });
                    if (result.Count >= limit)
                    {
                        break;
                    }
                }

                return (Total: source.Count, Rows: result);
            });

            return JsonResponse(200, new
            {
                total,
                returned = rows.Count,
                rows,
            });
        }

        /// <summary>
        /// The agent's current parcel and its build flags. Agents use this before attempting
        /// createObject: an infohub parcel usually denies PF_ALLOW_CREATE_OBJECTS, which surfaces as
        /// ObjectCreationTimeout rather than a simulator error.
        /// </summary>
        private async Task<HttpResponse> ParcelResponse()
        {
            var payload = await Dispatcher.UIThread.InvokeAsync<object?>(() =>
            {
                var parcel = _viewModel.CurrentParcel;
                if (parcel is null)
                {
                    return null;
                }

                return new
                {
                    canBuild = _viewModel.ResolveLandInteraction().CanBuild,
                    localId = parcel.LocalId,
                    name = parcel.Name,
                    ownerId = parcel.OwnerId,
                    groupOwned = parcel.IsGroupOwned,
                    flags = parcel.ParcelFlags,
                    allowsCreateObjects = parcel.AllowsCreateObjects,
                    allowsGroupObjects = parcel.AllowsGroupObjects,
                    allowsAllObjectEntry = parcel.AllowsAllObjectEntry,
                    maxPrims = parcel.MaxPrims,
                    totalPrims = parcel.TotalPrims,
                    ownerPrims = parcel.OwnerPrims,
                    groupPrims = parcel.GroupPrims,
                    otherPrims = parcel.OtherPrims,
                };
            });
            return JsonResponse(200, new { parcel = payload });
        }

        /// <summary>One row of the avatar render-state inspector.</summary>
        private readonly record struct AvatarInspectionRow(
            Guid Id,
            uint LocalId,
            string? Name,
            string? UserName,
            bool Self,
            Vector3 Position,
            float Distance,
            string Tier,
            int FullBatches,
            int FullIndices,
            bool Impostor,
            int ImpostorBakes,
            double? LastBakeAgeMs,
            int ProxyVertices,
            int WornObjects,
            float HoverHeight,
            IReadOnlyDictionary<string, string>? NameValues,
            Vector3? RenderRoot,
            Vector3? FrameRoot,
            bool Clouded);

        /// <summary>
        /// Diagnostics: every avatar in the scene joined with its render tier (self/full/impostor/proxy/none),
        /// full-overlay batch/index counts, impostor bake age, proxy vertices, worn-object count and name.
        /// Sorted nearest first; <c>limit</c> (default 100, max 1000) caps the rows.
        /// </summary>
        /// <summary>
        /// menu_avatar_*.xml "Dump XML": returns the avatar's genepool XML (and optionally writes it
        /// to the account logs directory) without opening the context menu.
        /// </summary>
        private HttpResponse AvatarXmlResponse(IReadOnlyDictionary<string, string> query)
        {
            if (query.TryGetValue("id", out var idText) == false
                || Guid.TryParse(idText, out var avatarId) == false
                || avatarId == Guid.Empty)
            {
                return JsonResponse(400, new { error = "Pass the avatar id as ?id=<uuid>." });
            }

            var writeFile = query.TryGetValue("write", out var writeText)
                && (writeText == "1" || writeText.Equals("true", StringComparison.OrdinalIgnoreCase));
            var dump = Dispatcher.UIThread.InvokeAsync(
                () => _viewModel.DumpAvatarXml(avatarId, writeFile)).GetAwaiter().GetResult();
            if (dump is null)
            {
                return JsonResponse(404, new { error = "The avatar is not in the rendered scene.", avatarId });
            }

            return JsonResponse(200, new
            {
                ok = true,
                avatarId = dump.AvatarId,
                name = dump.Name,
                parameters = dump.ParameterCount,
                textures = dump.TextureCount,
                path = dump.Path,
                xml = dump.Xml,
            });
        }

        /// <summary>
        /// Pathfinding inspector: the region's linksets (RegionObjects) or characters
        /// (CharacterProperties), the same data behind the object menu's "Show in Region
        /// Objects"/"Show in characters". A region without RetrieveNavMeshSrc reports available=false
        /// instead of an error so agents can distinguish unsupported land from a failed fetch.
        /// </summary>
        private async Task<HttpResponse> PathfindingResponse(IReadOnlyDictionary<string, string> query)
        {
            var client = _viewModel.Client;
            if (client is null)
            {
                return JsonResponse(503, new { error = "The viewer is not connected." });
            }

            var kind = query.TryGetValue("kind", out var kindText)
                ? kindText.ToLowerInvariant()
                : "linksets";
            var available = _viewModel.IsPathfindingEnabled;
            try
            {
                if (kind is "characters" or "character")
                {
                    var characters = await client.Features.GetPathfindingCharactersAsync()
                        .ConfigureAwait(false);
                    return JsonResponse(200, new
                    {
                        ok = true,
                        kind = "characters",
                        available,
                        count = characters.Count,
                        rows = characters.Select(character => new
                        {
                            id = character.Id,
                            name = character.Name,
                            description = character.Description,
                            ownerId = character.OwnerId,
                            ownerIsGroup = character.OwnerIsGroup,
                            position = new[] { character.Position.X, character.Position.Y, character.Position.Z },
                            cpuTime = character.CpuTime,
                            horizontal = character.Horizontal,
                            length = character.Length,
                            radius = character.Radius,
                        }).ToArray(),
                    });
                }

                var linksets = await client.Features.GetPathfindingLinksetsAsync()
                    .ConfigureAwait(false);
                return JsonResponse(200, new
                {
                    ok = true,
                    kind = "linksets",
                    available,
                    count = linksets.Count,
                    rows = linksets.Select(linkset => new
                    {
                        id = linkset.Id,
                        name = linkset.Name,
                        description = linkset.Description,
                        ownerId = linkset.OwnerId,
                        ownerIsGroup = linkset.OwnerIsGroup,
                        position = new[] { linkset.Position.X, linkset.Position.Y, linkset.Position.Z },
                        landImpact = linkset.LandImpact,
                        modifiable = linkset.Modifiable,
                        isScripted = linkset.IsScripted,
                        phantom = linkset.Phantom,
                        navMeshCategory = linkset.NavMeshCategory,
                        canBeVolume = linkset.CanBeVolume,
                        use = linkset.Use.ToString(),
                        walkability = new[]
                        {
                            linkset.WalkabilityA,
                            linkset.WalkabilityB,
                            linkset.WalkabilityC,
                            linkset.WalkabilityD,
                        },
                    }).ToArray(),
                });
            }
            catch (Exception exception) when (exception is GridException or InvalidOperationException)
            {
                return JsonResponse(200, new
                {
                    ok = false,
                    kind,
                    available,
                    error = exception.Message,
                });
            }
        }

        private async Task<HttpResponse> AvatarsResponse(IReadOnlyDictionary<string, string> query)
        {
            var limit = 100;
            if (query.TryGetValue("limit", out var limitText) == true && int.TryParse(limitText, out var parsedLimit))
            {
                limit = Math.Clamp(parsedLimit, 1, 1000);
            }

            // ?worn=1 adds each avatar's worn objects and their composed face textures. The payload is
            // large in crowded regions, so it stays opt-in; 40 objects and 8 faces each are enough to
            // find the mesh body/head and check a Bakes-on-Mesh substitution.
            var includeWorn = query.TryGetValue("worn", out var wornOption) == true
                && (wornOption == "1" || wornOption.Equals("true", StringComparison.OrdinalIgnoreCase));
            // ?complexity=1 adds an ARC-style estimated render cost per avatar (see
            // WorldAvatarComplexityEstimator); the worn grouping is shared with ?worn=1.
            var includeComplexity = query.TryGetValue("complexity", out var complexityOption) == true
                && (complexityOption == "1" || complexityOption.Equals("true", StringComparison.OrdinalIgnoreCase));

            var payload = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var scene = _viewModel.RenderScene.Capture(includeAttachmentState: false);
                var viewport = _viewportAccessor();
                var cameraPose = viewport?.Camera?.CapturePose();
                // The smoke fixture signs in with no session self id; the self overlay still knows which
                // avatar it belongs to, so fall back to that root for the render-tier label.
                var selfId = _viewModel.SelfId != Guid.Empty
                    ? _viewModel.SelfId
                    : viewport?.SelfOverlayAvatarId ?? Guid.Empty;
                var objects = scene.Objects;
                var byLocalId = new Dictionary<uint, WorldSceneObject>(objects.Count);
                foreach (var worldObject in objects)
                {
                    byLocalId[worldObject.LocalId] = worldObject;
                }

                var avatarObjects = new List<WorldSceneObject>();
                var avatarIds = new HashSet<Guid>();
                foreach (var worldObject in objects)
                {
                    if (worldObject.Shape == WorldPrimitiveShape.Avatar)
                    {
                        avatarObjects.Add(worldObject);
                        avatarIds.Add(worldObject.Id);
                    }
                }

                // Resolve every non-avatar object's avatar ancestor once, memoised by local id.
                var owners = new Dictionary<uint, Guid>();
                var worn = new Dictionary<Guid, int>();
                var wornByAvatar = new Dictionary<Guid, List<WorldSceneObject>>();
                var path = new List<WorldSceneObject>();
                foreach (var worldObject in objects)
                {
                    if (avatarIds.Contains(worldObject.Id))
                    {
                        continue;
                    }

                    var owner = ResolveOwner(worldObject);
                    if (owner != Guid.Empty)
                    {
                        worn[owner] = worn.TryGetValue(owner, out var count) ? count + 1 : 1;
                        if (includeWorn || includeComplexity)
                        {
                            if (wornByAvatar.TryGetValue(owner, out var wornList) == false)
                            {
                                wornByAvatar[owner] = wornList = [];
                            }

                            wornList.Add(worldObject);
                        }
                    }
                }

                Guid ResolveOwner(WorldSceneObject worldObject)
                {
                    path.Clear();
                    var current = worldObject;
                    for (var depth = 0; depth < 32; depth++)
                    {
                        if (avatarIds.Contains(current.Id))
                        {
                            foreach (var entry in path)
                            {
                                owners[entry.LocalId] = current.Id;
                            }

                            return current.Id;
                        }

                        if (owners.TryGetValue(current.LocalId, out var known))
                        {
                            foreach (var entry in path)
                            {
                                owners[entry.LocalId] = known;
                            }

                            return known;
                        }

                        if (current.ParentLocalId == 0
                            || byLocalId.TryGetValue(current.ParentLocalId, out var parent) == false)
                        {
                            foreach (var entry in path)
                            {
                                owners[entry.LocalId] = Guid.Empty;
                            }

                            return Guid.Empty;
                        }

                        path.Add(current);
                        current = parent;
                    }

                    return Guid.Empty;
                }

                var batchInfo = new Dictionary<Guid, WorldViewport.RemoteAvatarBatchInfo>();
                if (viewport is not null)
                {
                    foreach (var info in viewport.DescribeRemoteAvatarBatches())
                    {
                        batchInfo[info.AvatarId] = info;
                    }
                }

                var cardInfo = new Dictionary<Guid, WorldViewport.ImpostorCardInfo>();
                if (viewport is not null)
                {
                    foreach (var info in viewport.DescribeImpostorCards())
                    {
                        cardInfo[info.AvatarId] = info;
                    }
                }

                var renderRoots = new Dictionary<Guid, Vector3>();
                if (viewport is not null)
                {
                    foreach (var info in viewport.DescribeAvatarRenderRoots())
                    {
                        renderRoots[info.AvatarId] = info.RenderPosition;
                    }
                }

                var frameRoots = new Dictionary<Guid, Vector3>();
                if (viewport is not null)
                {
                    foreach (var info in viewport.DescribeAvatarFrameRoots())
                    {
                        frameRoots[info.AvatarId] = info.RenderPosition;
                    }
                }

                // Avatar FirstName/LastName/Title arrive in the scene avatar updates; expose the
                // UI-thread snapshot so an agent can verify the group-title name-tag line.
                var directory = viewport?.NameTagDirectory;
                var cameraEye = cameraPose?.Eye;
                var rows = new List<AvatarInspectionRow>(avatarObjects.Count);
                foreach (var avatar in avatarObjects)
                {
                    var isSelf = avatar.Id == selfId;
                    var hasBatches = batchInfo.TryGetValue(avatar.Id, out var batch) && batch.Batches > 0;
                    var hasCard = cardInfo.TryGetValue(avatar.Id, out var card);
                    var proxyVertices = viewport?.CountAvatarProxyVertices(avatar.Id) ?? 0;
                    var tier = isSelf
                        ? "self"
                        : hasCard
                            ? "impostor"
                            : hasBatches
                                ? "full"
                                : proxyVertices > 0 ? "proxy" : "none";
                    string? name = null;
                    string? userName = null;
                    if (directory is not null && directory.TryGet(avatar.Id, out var tag))
                    {
                        name = tag.PrimaryLine;
                        userName = tag.SecondaryLine;
                    }

                    rows.Add(new AvatarInspectionRow(
                        avatar.Id,
                        avatar.LocalId,
                        name,
                        userName,
                        isSelf,
                        avatar.Position,
                        cameraEye is Vector3 eye ? Vector3.Distance(eye, avatar.Position) : float.PositiveInfinity,
                        tier,
                        hasBatches ? batch.Batches : 0,
                        hasBatches ? batch.Indices : 0,
                        hasCard,
                        hasCard ? card.Bakes : 0,
                        hasCard && double.IsFinite(card.AgeMilliseconds) ? card.AgeMilliseconds : null,
                        proxyVertices,
                        worn.TryGetValue(avatar.Id, out var wornCount) ? wornCount : 0,
                        avatar.AvatarHoverHeight,
                        _viewModel.GetAvatarNameValues(avatar.Id),
                        renderRoots.TryGetValue(avatar.Id, out var renderRoot) ? renderRoot : null,
                        frameRoots.TryGetValue(avatar.Id, out var frameRoot) ? frameRoot : null,
                        avatar.AppearanceLoaded == false));
                }

                rows.Sort(static (left, right) => left.Distance.CompareTo(right.Distance));
                var full = rows.Count(row => row.Tier == "full");
                var impostors = rows.Count(row => row.Tier == "impostor");
                var proxies = rows.Count(row => row.Tier == "proxy");

                object[]? DescribeWorn(Guid avatarId)
                {
                    if (wornByAvatar.TryGetValue(avatarId, out var wornList) == false)
                    {
                        return null;
                    }

                    return wornList
                        .OrderBy(wornObject => wornObject.AttachmentPoint)
                        .ThenBy(wornObject => wornObject.LocalId)
                        .Take(40)
                        .Select(wornObject => (object)new
                        {
                            id = wornObject.Id,
                            localId = wornObject.LocalId,
                            parentLocalId = wornObject.ParentLocalId,
                            attachmentPoint = wornObject.AttachmentPoint,
                            geometryAssetId = wornObject.GeometryAssetId,
                            hasGeometry = wornObject.Geometry is not null,
                            hasSkin = wornObject.Geometry?.Skin is not null,
                            materialFaces = wornObject.FaceMaterials.Count,
                            faceMaterials = wornObject.FaceMaterials.Take(8).Select(material => new
                            {
                                textureId = material.TextureId,
                                pbrMaterialId = material.PbrMaterialId,
                                metallic = material.Metallic,
                                roughness = material.Roughness,
                                normalTextureId = material.NormalTextureId,
                                pbrMetallicRoughnessTextureId = material.PbrMetallicRoughnessTextureId,
                            }).ToArray(),
                        })
                        .ToArray();
                }

                object? DescribeComplexity(Guid avatarId)
                {
                    var wornList = wornByAvatar.TryGetValue(avatarId, out var list)
                        ? list
                        : (IReadOnlyList<WorldSceneObject>)Array.Empty<WorldSceneObject>();
                    var estimate = WorldAvatarComplexityEstimator.Estimate(wornList, scene.Textures);
                    return new
                    {
                        total = estimate.Total,
                        bodyParts = estimate.BodyParts,
                        visibleTriangles = estimate.VisibleTriangles,
                        surfaceArea = MathF.Round(estimate.SurfaceArea, 2),
                        attachmentSurfaceArea = MathF.Round(
                            WorldAvatarComplexityEstimator.AttachmentSurfaceArea(wornList),
                            2),
                        attachments = estimate.Attachments
                            .Take(includeWorn ? 40 : 8)
                            .Select(attachment => new
                            {
                                id = attachment.ObjectId,
                                localId = attachment.LocalId,
                                cost = attachment.Cost,
                                triangles = attachment.Triangles,
                                surfaceArea = MathF.Round(attachment.SurfaceArea, 2),
                                textures = attachment.TextureCount,
                            })
                            .ToArray(),
                    };
                }

                var page = rows
                    .Take(limit)
                    .Select(row => new
                    {
                        id = row.Id,
                        localId = row.LocalId,
                        name = row.Name,
                        userName = row.UserName,
                        self = row.Self,
                        position = new[] { row.Position.X, row.Position.Y, row.Position.Z },
                        distance = float.IsFinite(row.Distance) ? MathF.Round(row.Distance, 2) : (float?)null,
                        tier = row.Tier,
                        fullBatches = row.FullBatches,
                        fullIndices = row.FullIndices,
                        impostor = row.Impostor,
                        impostorBakes = row.ImpostorBakes,
                        lastBakeAgeMs = row.LastBakeAgeMs is { } age ? Math.Round(age, 1) : (double?)null,
                        card = viewport?.DescribeImpostorCardWindow(row.Id),
                        proxyVertices = row.ProxyVertices,
                        wornObjects = row.WornObjects,
                        clouded = row.Clouded,
                        cloudReason = row.Clouded ? _viewModel.AvatarCloudReason(row.Id) : null,
                        jelly = _viewModel.JellyAvatarColors.ContainsKey(row.Id),
                        hidden = _viewModel.HiddenAvatars.Contains(row.Id),
                        renderMode = _viewModel.AvatarRenderModeFor(row.Id).ToString(),
                        friend = _viewModel.IsFriend(row.Id),
                        hoverHeight = Math.Round(row.HoverHeight, 3),
                        nameValues = row.NameValues,
                        renderRoot = row.RenderRoot is { } presented
                            ? new[] { presented.X, presented.Y, presented.Z }
                            : null,
                        frameRoot = row.FrameRoot is { } published
                            ? new[] { published.X, published.Y, published.Z }
                            : null,
                        complexity = includeComplexity ? DescribeComplexity(row.Id) : null,
                        worn = includeWorn ? DescribeWorn(row.Id) : null,
                    })
                    .ToArray();

                return new
                {
                    total = rows.Count,
                    returned = page.Length,
                    totals = new
                    {
                        avatars = rows.Count,
                        full,
                        impostors,
                        proxies,
                        none = rows.Count - full - impostors - proxies,
                        wornObjects = rows.Sum(row => row.WornObjects),
                        remoteIndices = rows.Sum(row => row.FullIndices),
                        pendingSeats = _viewModel.PendingSeatedAvatarCount,
                    },
                    avatars = page,
                };
            });
            return JsonResponse(200, payload);
        }

        /// <summary>
        /// Diagnostics: the decoded RGB sculpt map one prim's surface was generated from, as PNG. Sculpt
        /// maps are position data, so this shows the exact shape a worn sculpt samples (nose, muzzle, ear)
        /// without reconstructing it from the rendered mesh.
        /// </summary>
        private HttpResponse SculptMapResponse(IReadOnlyDictionary<string, string> query)
        {
            if (query.TryGetValue("localId", out var localText) == false
                || uint.TryParse(localText, out var localId) == false)
            {
                return JsonResponse(400, new { error = "Pass the sculpted object's ?localId=<uint>." });
            }

            var sceneObject = _viewModel.RenderScene.Capture().Objects
                .FirstOrDefault(worldObject => worldObject.LocalId == localId);
            var sculptMap = sceneObject?.Geometry?.SculptMap;
            if (sculptMap is null || sculptMap.Width <= 0 || sculptMap.Height <= 0)
            {
                return JsonResponse(404, new { error = "The object is not a loaded sculpted prim.", localId });
            }

            var png = PngEncoder.EncodeRgbaTopDown(sculptMap.Width, sculptMap.Height, sculptMap.Rgba);
            return new HttpResponse(200, "image/png", png);
        }

        /// <summary>
        /// Diagnostics: received ViewerEffect rows (teleport spirals, inventory/texture beams) in render
        /// scene coordinates, plus the renderer's live particle/vertex counts.
        /// </summary>
        /// <summary>
        /// Diagnostics: every animated avatar's raw simulator-signaled animation set and the playback
        /// entries chosen from it, with the locally selected stand/walk/run base marked. The packet
        /// counters from the animation stream are included so reception and playback can be separated.
        /// </summary>
        /// <summary>
        /// The last composed skeleton pose for one avatar (?id=) or the list of posed avatars. Joint
        /// world/local positions and rotations make animation, point-at and attachment-anchor problems
        /// inspectable without a capture.
        /// </summary>
        private async Task<HttpResponse> SkeletonResponseAsync(IReadOnlyDictionary<string, string> query)
        {
            var avatarId = Guid.Empty;
            if (query.TryGetValue("id", out var idText) == true
                && Guid.TryParse(idText, out var parsed) == true)
            {
                avatarId = parsed;
            }

            var skeleton = await Dispatcher.UIThread.InvokeAsync(() => _viewModel.CaptureAvatarSkeleton(avatarId));
            return JsonResponse(200, skeleton);
        }

        /// <summary>
        /// Loads one .anm asset and reports its header, hand pose and per-joint curve counts, so an agent
        /// can tell a parser problem from authored content when a pose or hand pose looks wrong.
        /// </summary>
        private async Task<HttpResponse> AnimationInspectionResponseAsync(IReadOnlyDictionary<string, string> query)
        {
            if (query.TryGetValue("id", out var idText) == false
                || Guid.TryParse(idText, out var animationId) == false
                || animationId == Guid.Empty)
            {
                throw new HttpRequestException(400, "Pass id=<animation-uuid>.");
            }

            var animation = await _viewModel.GetAnimationAsync(animationId).ConfigureAwait(false);
            if (animation is null)
            {
                return JsonResponse(200, new
                {
                    id = animationId,
                    loaded = false,
                });
            }

            SecondLifeSkeleton? skeleton = null;
            try
            {
                skeleton = SecondLifeSkeleton.LoadDefault();
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException)
            {
            }
            var animatedJointNames = animation.Joints
                .Select(joint => joint.JointName)
                .ToHashSet(StringComparer.Ordinal);

            return JsonResponse(200, new
            {
                id = animationId,
                loaded = true,
                basePriority = animation.BasePriority,
                duration = animation.Duration,
                loop = animation.Loop,
                loopInPoint = animation.LoopInPoint,
                loopOutPoint = animation.LoopOutPoint,
                easeInDuration = animation.EaseInDuration,
                easeOutDuration = animation.EaseOutDuration,
                handPose = animation.HandPose,
                handPoseName = animation.HandPose < SecondLifeAnimation.HandPoseNames.Length
                    ? SecondLifeAnimation.HandPoseNames[animation.HandPose]
                    : "unknown",
                jointCount = animation.Joints.Count,
                joints = animation.Joints.Select(joint => new
                {
                    name = joint.JointName,
                    joint.Priority,
                    rotationKeys = joint.RotationKeys.Count,
                    positionKeys = joint.PositionKeys.Count,
                }).ToArray(),
                // LLKeyframeMotion joint constraints (IK chains). Parsed for inspection; the renderer
                // does not solve them yet, so constrained animations play their keyframes unmodified.
                constraintCount = animation.Constraints.Count,
                constraints = animation.Constraints.Select(constraint =>
                {
                    // The solver's chain comes from the source volume's parent joints, which must all
                    // be animated by this motion (LLKeyframeMotion::deserialize). Null means the
                    // constraint could not be resolved against the default skeleton.
                    IReadOnlyList<string>? resolvedChain = null;
                    if (skeleton is not null
                        && SecondLifeConstraintChain.TryResolve(
                            skeleton,
                            constraint.SourceVolume,
                            constraint.ChainLength,
                            animatedJointNames,
                            out var chain) == true)
                    {
                        resolvedChain = chain!.JointNames;
                    }

                    return new
                    {
                        chainLength = constraint.ChainLength,
                        constraintType = constraint.ConstraintType,
                        sourceVolume = constraint.SourceVolume,
                        sourceOffset = new[] { constraint.SourceOffset.X, constraint.SourceOffset.Y, constraint.SourceOffset.Z },
                        targetVolume = constraint.TargetVolume,
                        targetType = constraint.IsGroundTarget ? "ground" : "body",
                        // A non-zero target direction is the viewer's mUseTargetOffset flag.
                        useTargetOffset = constraint.UsesTargetDirection,
                        targetOffset = new[] { constraint.TargetOffset.X, constraint.TargetOffset.Y, constraint.TargetOffset.Z },
                        targetDirection = new[] { constraint.TargetDirection.X, constraint.TargetDirection.Y, constraint.TargetDirection.Z },
                        easeInStart = constraint.EaseInStart,
                        easeInStop = constraint.EaseInStop,
                        easeOutStart = constraint.EaseOutStart,
                        easeOutStop = constraint.EaseOutStop,
                        resolvedChain,
                    };
                }).ToArray(),
            });
        }

        /// <summary>
        /// Animesh/ObjectAnimation inspection: the simulator's per-object animation state joined with
        /// the scene object's skin so an agent can tell parsed animation data from rendered motion. The
        /// renderer currently draws skinned prims in their bind pose; see renderer-todo.
        /// </summary>
        private async Task<HttpResponse> AnimeshResponseAsync()
        {
            var client = _viewModel.Client;
            if (client is null)
            {
                return JsonResponse(200, new
                {
                    connected = false,
                    count = 0,
                    objects = Array.Empty<object>(),
                });
            }

            IReadOnlyList<ObjectAnimationState> states;
            try
            {
                states = client.Animations.GetObjectStates();
            }
            catch (InvalidOperationException)
            {
                states = Array.Empty<ObjectAnimationState>();
            }

            var rows = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var palettes = _viewModel.AnimeshPalettes;
                var animeshScene = _viewModel.RenderScene.Capture();
                var objectsByLocalId = WorldSnapshotIndex.ObjectsByLocalId(animeshScene);
                var attachmentWorld = _viewModel.RenderScene.CaptureAvatarAttachmentTransforms();
                var list = new List<object>(states.Count);
                foreach (var state in states)
                {
                    var inScene = _viewModel.RenderScene.TryGetObject(state.ObjectId, out var worldObject) == true
                        && worldObject is not null;
                    var geometry = worldObject?.Geometry;
                    var animated = palettes.TryGetValue(state.ObjectId, out var palette);
                    var playback = _viewModel.CaptureAnimeshPlayback(state.ObjectId);
                    var worn = false;
                    var ownerAvatarId = (Guid?)null;
                    if (worldObject is not null)
                    {
                        worn = WorldAttachmentHierarchy.TryFindAvatarAncestor(worldObject, objectsByLocalId, out var ownerAvatar);
                        ownerAvatarId = worn ? ownerAvatar.Id : null;
                    }
                    list.Add(new
                    {
                        objectId = state.ObjectId,
                        animations = state.Animations
                            .Select(pair => new { id = pair.Key, sequence = pair.Value })
                            .ToArray(),
                        inScene,
                        localId = worldObject?.LocalId,
                        position = worldObject is null
                            ? null
                            : new[] { worldObject.Position.X, worldObject.Position.Y, worldObject.Position.Z },
                        // A worn attachment reports the avatar whose linkset owns it; region animesh
                        // objects report worn=false so the two render paths are distinguishable.
                        worn,
                        avatarId = ownerAvatarId,
                        skinned = geometry?.Skin is not null,
                        skinJoints = geometry?.Skin?.JointNames.Length ?? 0,
                        hasSkinWeights = geometry?.SkinWeights is not null,
                        vertexCount = geometry?.Positions.Length ?? 0,
                        // The viewport is currently skinning this object with this palette.
                        animated,
                        paletteJoints = animated ? palette!.Length : 0,
                        // Playback state: signaled ids versus assets actually loaded and in flight.
                        // loadedAnimations below signaledAnimations means a download is pending or
                        // failed (the animesh event category records unavailable assets).
                        signaledAnimations = playback?.SignaledAnimations ?? state.Animations.Count,
                        loadedAnimations = playback?.LoadedAnimations ?? 0,
                        loadingAnimations = playback?.LoadingAnimations ?? 0,
                        missingAnimations = playback?.MissingAnimations ?? 0,
                        // Rigged linkset prims skinned by this control avatar, and the getNewConstraintFixups result.
                        riggedMembers = playback?.RiggedMembers ?? 0,
                        constraintTranslation = playback is null
                            ? null
                            : new[] { playback.ConstraintTranslation.X, playback.ConstraintTranslation.Y, playback.ConstraintTranslation.Z },
                        constraintScale = playback?.ConstraintScale ?? 1f,
                        // A worn root's posed world transform (attachment point frame plus its local offset): the
                        // control avatar root of a worn animesh.
                        attachmentWorldPosition = attachmentWorld.TryGetValue(state.ObjectId, out var wornWorld)
                            ? new[] { wornWorld.M41, wornWorld.M42, wornWorld.M43 }
                            : null,
                        // Skinned vertex bounds in the control skeleton's space (before the root transform), from
                        // every 8th vertex: where the palette puts the mesh relative to the animesh root.
                        skinnedBounds = animated && geometry is { Skin: { } boundsSkin, SkinWeights: { } boundsWeights }
                            ? SkinnedBounds(geometry.Positions, boundsSkin.BindShapeMatrix, boundsWeights, palette!)
                            : null,
                        hasPlayback = playback is not null,
                        paletteUpdates = playback?.PaletteUpdates ?? 0,
                    });
                }

                return list;
            });

            return JsonResponse(200, new
            {
                connected = true,
                count = rows.Count,
                objects = rows,
            });
        }

        private async Task<HttpResponse> AnimationsResponseAsync()
        {
            var client = _viewModel.Client;
            if (client is null)
            {
                return JsonResponse(200, new
                {
                    connected = false,
                    packets = (object?)null,
                    playback = (object?)null,
                });
            }

            var playback = await Dispatcher.UIThread.InvokeAsync(() => _viewModel.CaptureAnimationDebug());
            AvatarAnimationDiagnostics? packets = null;
            try
            {
                packets = client.Animations.Diagnostics;
            }
            catch (InvalidOperationException)
            {
            }

            return JsonResponse(200, new
            {
                connected = true,
                packets,
                playback,
            });
        }

        /// <summary>
        /// Diagnostics: the last hovered target and the tooltip text the shell showed. Null when the
        /// pointer is not over a tooltip target (or hover tips are disabled).
        /// </summary>
        private HttpResponse HoverResponse()
        {
            var hover = _viewModel.LastHoverTip;
            return JsonResponse(200, new
            {
                enabled = _viewModel.HoverTipsEnabled,
                landEnabled = _viewModel.LandHoverTipsEnabled,
                hovering = hover is not null,
                objectId = hover?.ObjectId,
                isLand = hover?.IsLand ?? false,
                position = hover is not null
                    ? new[] { hover.Position.X, hover.Position.Y, hover.Position.Z }
                    : null,
                text = hover?.Text,
                name = hover?.Name,
                description = hover?.Description,
                ownerName = hover?.OwnerName,
                forSale = hover?.ForSale ?? false,
                salePrice = hover?.SalePrice,
                ageSeconds = hover is null
                    ? (double?)null
                    : Math.Round(Stopwatch.GetElapsedTime(hover.Timestamp).TotalSeconds, 2),
            });
        }

        /// <summary>
        /// Diagnostics: received ViewerEffect rows (teleport spirals, inventory/texture beams) in render
        /// scene coordinates, plus the renderer's live particle/vertex counts.
        /// </summary>
        private HttpResponse EffectsResponse()
        {
            var viewport = _viewportAccessor();
            var effects = _viewModel.CaptureViewerEffects();
            return JsonResponse(200, new
            {
                count = effects.Length,
                effects,
                renderer = new
                {
                    ready = viewport?.ViewerEffectRendererReady,
                    particles = viewport?.ViewerEffectParticleCount,
                    vertices = viewport?.ViewerEffectVertexCount,
                    models = viewport?.ViewerEffectModelCount,
                },
            });
        }

        /// <summary>
        /// Diagnostics: the active gesture set (login gesture list + Current Outfit Folder links), each with
        /// its trigger, stored key/mask, parsed steps and playing state. Pair with the gestureRefresh and
        /// gesture input actions to exercise trigger, key and step behavior without the chat UI.
        /// </summary>
        private HttpResponse GesturesResponse()
        {
            var client = _viewModel.Client;
            if (client is null)
            {
                return JsonResponse(200, new
                {
                    connected = false,
                    loaded = false,
                    loading = false,
                    count = 0,
                    gestures = Array.Empty<object>(),
                });
            }

            var gestures = client.Gestures.Active.Select(gesture => (object)new
            {
                itemId = gesture.ItemId,
                assetId = gesture.AssetId,
                gesture.Name,
                gesture.Trigger,
                gesture.ReplaceText,
                key = gesture.Key,
                mask = gesture.Mask,
                keyText = MainViewModel.DescribeGestureKey(gesture.Key, gesture.Mask),
                playing = client.Gestures.IsPlaying(gesture.ItemId),
                steps = gesture.Steps.Select(DescribeGestureStep).ToArray(),
            }).ToArray();
            return JsonResponse(200, new
            {
                connected = true,
                loaded = client.Gestures.IsLoaded,
                loading = client.Gestures.IsLoading,
                count = gestures.Length,
                gestures,
            });
        }

        private static object DescribeGestureStep(GestureStep step)
        {
            return step switch
            {
                GestureAnimationStep animation => new
                {
                    kind = "animation",
                    animation.AnimationName,
                    animation.AnimationAssetId,
                    stop = (animation.Flags & 0x01) != 0,
                    animation.Flags,
                },
                GestureSoundStep sound => new
                {
                    kind = "sound",
                    sound.SoundName,
                    sound.SoundAssetId,
                    sound.Flags,
                },
                GestureChatStep chat => new
                {
                    kind = "chat",
                    chat.ChatText,
                    chat.Flags,
                },
                GestureWaitStep wait => new
                {
                    kind = "wait",
                    wait.WaitSeconds,
                    time = (wait.Flags & 0x01) != 0,
                    allAnimations = (wait.Flags & 0x02) != 0,
                    keyRelease = (wait.Flags & 0x04) != 0,
                    wait.Flags,
                },
                _ => (object)new { kind = step.Kind.ToString(), step.Flags },
            };
        }

        /// <summary>
        /// Diagnostics: the open chat conversations with their recent messages, drafts, unread counts and
        /// typing text, so an agent can verify what the GUI actually displays after a chat/gesture action.
        /// </summary>
        private async Task<HttpResponse> ChatResponseAsync(IReadOnlyDictionary<string, string> query)
        {
            var count = 20;
            if (query.TryGetValue("count", out var countText)
                && int.TryParse(countText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedCount))
            {
                count = Math.Clamp(parsedCount, 1, 200);
            }

            var snapshot = await Dispatcher.UIThread.InvokeAsync(() => _viewModel.CaptureChatDiagnostics(count));
            return JsonResponse(200, snapshot);
        }

        /// <summary>
        /// Diagnostics: the main window's visual tree with automation names/ids, x:Name, focus state,
        /// visibility, top-level bounds and text, plus the currently focused control. Filters:
        /// <c>?name=</c> (contains, automation name or x:Name) and <c>?id=</c> (automation id or
        /// x:Name), <c>?limit=</c>. This is how agents find and verify UI elements (composer focus,
        /// menu bars, the world chat bar) without external UI Automation.
        /// </summary>
        private async Task<HttpResponse> UiResponseAsync(IReadOnlyDictionary<string, string> query)
        {
            var nameFilter = query.TryGetValue("name", out var nameValue) ? nameValue : null;
            var idFilter = query.TryGetValue("id", out var idValue) ? idValue : null;
            var limit = 200;
            if (query.TryGetValue("limit", out var limitText)
                && int.TryParse(limitText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLimit))
            {
                limit = Math.Clamp(parsedLimit, 1, 2000);
            }

            var snapshot = await Dispatcher.UIThread.InvokeAsync(() => DescribeUi(nameFilter, idFilter, limit));
            return JsonResponse(200, snapshot);
        }

        private object DescribeUi(string? nameFilter, string? idFilter, int limit)
        {
            var top = GetUiTopLevel();
            if (top is not Visual root)
            {
                return new { available = false, error = "The main window is not available." };
            }

            var nodes = new List<object>();
            Control? focused = null;
            void Walk(Visual visual, int depth)
            {
                if (depth > 64)
                {
                    return;
                }

                if (visual is Control control)
                {
                    var automationName = AutomationProperties.GetName(control);
                    var automationId = AutomationProperties.GetAutomationId(control);
                    var xName = control.Name;
                    if (control is InputElement { IsFocused: true })
                    {
                        focused ??= control;
                    }

                    var matchesId = string.IsNullOrEmpty(idFilter)
                        || string.Equals(automationId, idFilter, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(xName, idFilter, StringComparison.OrdinalIgnoreCase);
                    var matchesName = string.IsNullOrEmpty(nameFilter)
                        || (automationName?.Contains(nameFilter, StringComparison.OrdinalIgnoreCase) ?? false)
                        || (xName?.Contains(nameFilter, StringComparison.OrdinalIgnoreCase) ?? false);
                    if (matchesId && matchesName && nodes.Count < limit)
                    {
                        var origin = control.TranslatePoint(new Point(0, 0), root) ?? default;
                        nodes.Add(new
                        {
                            type = control.GetType().Name,
                            name = string.IsNullOrEmpty(automationName) ? xName : automationName,
                            automationName,
                            automationId,
                            xName,
                            focused = control is InputElement input && input.IsFocused,
                            visible = control.IsEffectivelyVisible,
                            bounds = new[] { origin.X, origin.Y, control.Bounds.Width, control.Bounds.Height },
                            text = control switch
                            {
                                TextBox textBox => TruncateUiText(textBox.Text),
                                TextBlock textBlock => TruncateUiText(textBlock.Text),
                                _ => null,
                            },
                        });
                    }
                }

                foreach (var child in visual.GetVisualChildren())
                {
                    Walk(child, depth + 1);
                }
            }

            Walk(root, 0);
            // Tool windows (Performance, Snapshot, Lag meter, ...) are owned by the main window.
            if (root is Window mainWindow)
            {
                foreach (var owned in mainWindow.OwnedWindows)
                {
                    Walk(owned, 0);
                }
            }

            var focusedInfo = focused is null
                ? null
                : new
                {
                    type = focused.GetType().Name,
                    name = AutomationProperties.GetName(focused),
                    automationId = AutomationProperties.GetAutomationId(focused),
                    xName = focused.Name,
                };
            return new { available = true, nodeCount = nodes.Count, focused = focusedInfo, nodes };
        }

        private static string? TruncateUiText(string? text)
        {
            return string.IsNullOrEmpty(text)
                ? text
                : text.Length <= 120 ? text : text[..120];
        }

        /// <summary>Finds the first control matching an automation id/x:Name and/or automation name.</summary>
        private Control? FindUiControl(string? id, string? name)
        {
            var top = GetUiTopLevel();
            if (top is not Visual root || (string.IsNullOrEmpty(id) && string.IsNullOrEmpty(name)))
            {
                return null;
            }

            Control? found = null;
            void Walk(Visual visual, int depth)
            {
                if (found is not null || depth > 64)
                {
                    return;
                }

                if (visual is Control control)
                {
                    var automationName = AutomationProperties.GetName(control);
                    var automationId = AutomationProperties.GetAutomationId(control);
                    var matchesId = string.IsNullOrEmpty(id)
                        || string.Equals(automationId, id, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(control.Name, id, StringComparison.OrdinalIgnoreCase);
                    var matchesName = string.IsNullOrEmpty(name)
                        || (automationName?.Contains(name, StringComparison.OrdinalIgnoreCase) ?? false)
                        || (control.Name?.Contains(name, StringComparison.OrdinalIgnoreCase) ?? false);
                    if (matchesId && matchesName)
                    {
                        found = control;
                        return;
                    }
                }

                foreach (var child in visual.GetVisualChildren())
                {
                    Walk(child, depth + 1);
                }
            }

            Walk(root, 0);
            return found;
        }

        private async Task<HttpResponse> HandleInputAsync(HttpRequest request, CancellationToken token)
        {
            // Scripted input is user activity too: a benchmark must not trip the idle compaction.
            MemoryBudget.Shared.NotifyUserActivity();
            using var document = JsonDocument.Parse(request.Body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("The input body must be a JSON object.");
            }

            var action = ReadString(root, "action");
            if (string.Equals(action, "dumpAvatarXml", StringComparison.Ordinal) == true)
            {
                // menu_avatar_*.xml "Dump XML": write the appearance genepool XML for an avatar
                // (default: self) to the account logs directory.
                var dumpId = Guid.Empty;
                if (Guid.TryParse(ReadString(root, "id", string.Empty), out var parsedDumpId))
                {
                    dumpId = parsedDumpId;
                }

                if (dumpId == Guid.Empty)
                {
                    dumpId = _viewModel.SelfId;
                }

                var writeFile = root.TryGetProperty("write", out var writeProperty) == false
                    || writeProperty.ValueKind != JsonValueKind.False;
                var dump = await Dispatcher.UIThread.InvokeAsync(
                    () => _viewModel.DumpAvatarXml(dumpId, writeFile));
                return dump is null
                    ? JsonResponse(404, new { error = "The avatar is not in the rendered scene.", avatarId = dumpId })
                    : JsonResponse(200, new
                    {
                        ok = true,
                        action = "dumpAvatarXml",
                        avatarId = dump.AvatarId,
                        name = dump.Name,
                        parameters = dump.ParameterCount,
                        textures = dump.TextureCount,
                        path = dump.Path,
                        xml = dump.Xml,
                    });
            }

            if (string.Equals(action, "teleport", StringComparison.Ordinal) == true)
            {
                return await HandleTeleportAsync(root, token).ConfigureAwait(false);
            }
            if (string.Equals(action, "voiceCall", StringComparison.Ordinal) == true)
            {
                // V12 calls: op start {id, name} places a p2p call, accept/decline answer the pending invitation,
                // hangup ends the call. Records "Voice call." with the call block of /status.voice.
                var op = ReadString(root, "op");
                var callResult = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    switch (op)
                    {
                        case "start":
                            return await _viewModel.StartVoiceCallAsync(Guid.Parse(ReadString(root, "id")),
                                root.TryGetProperty("name", out var callName) && callName.ValueKind == JsonValueKind.String ? callName.GetString()! : "resident");
                        case "conversation":
                            {
                                // The selected conversation's Call button (or `id` picks a conversation by target id).
                                var conversation = root.TryGetProperty("id", out var conversationId) && Guid.TryParse(conversationId.GetString(), out var targetId)
                                    ? _viewModel.Conversations.FirstOrDefault(item => item.TargetId == targetId)
                                    : _viewModel.SelectedConversation;
                                return conversation is { CanVoiceCall: true }
                                    ? await _viewModel.StartConversationVoiceCallAsync(conversation)
                                    : "No conversation with a call.";
                            }
                        case "startGroup":
                            return await _viewModel.StartGroupVoiceCallAsync(Guid.Parse(ReadString(root, "id")),
                                root.TryGetProperty("name", out var groupName) && groupName.ValueKind == JsonValueKind.String ? groupName.GetString()! : "group");
                        case "accept":
                            return await _viewModel.AcceptVoiceCallAsync();
                        case "decline":
                            await _viewModel.DeclineVoiceCallAsync();
                            return "Declined.";
                        case "hangup":
                            _viewModel.HangUpVoiceCall();
                            return "Hung up.";
                        default:
                            throw new HttpRequestException(400, "op must be start, startGroup, conversation, accept, decline or hangup.");
                    }
                });
                var call = await Dispatcher.UIThread.InvokeAsync(_viewModel.VoiceCallDiagnostics);
                DiagnosticsHub.Record("voice", "Voice call.", new { op, result = callResult, call });
                return JsonResponse(200, new { ok = true, action = "voiceCall", op, result = callResult, call });
            }
            if (string.Equals(action, "logout", StringComparison.Ordinal) == true)
            {
                // The Sign out command: leaves voice (break per voice server), then logs out. The "Voice left." event has the breaks.
                await Dispatcher.UIThread.InvokeAsync(() => _viewModel.SignOutAsync());
                return JsonResponse(200, new { ok = true, action = "logout", state = _viewModel.State.ToString() });
            }
            if (string.Equals(action, "teleportRegion", StringComparison.Ordinal) == true)
            {
                return await HandleTeleportRegionAsync(root, token).ConfigureAwait(false);
            }
            if (string.Equals(action, "teleportRegionByName", StringComparison.Ordinal) == true)
            {
                return await HandleTeleportRegionByNameAsync(root, token).ConfigureAwait(false);
            }
            if (string.Equals(action, "playAnimation", StringComparison.Ordinal) == true)
            {
                // Starts or stops an animation on the self agent through AgentAnimation: {id: guid, playing?: bool}.
                // Used to signal built-in motions (gun aim, gestures) that drive procedural avatar motions.
                var client = _viewModel.Client ?? throw new HttpRequestException(503, "The viewer is not connected.");
                if (Guid.TryParse(ReadString(root, "id"), out var playAnimationId) == false || playAnimationId == Guid.Empty)
                {
                    throw new HttpRequestException(400, "playAnimation needs an animation GUID in id.");
                }

                var playing = root.TryGetProperty("playing", out var playingProperty) == false
                    || playingProperty.ValueKind != JsonValueKind.False;
                await client.Animations.SetPlayingAsync(playAnimationId, playing, token).ConfigureAwait(false);
                return JsonResponse(200, new { ok = true, action = "playAnimation", id = playAnimationId, playing });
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
                if (_viewModel.Client is null)
                {
                    throw new HttpRequestException(503, "The viewer is not connected.");
                }

                // Go through the view model command so IsSeated and the movement status update;
                // calling client.Movement.StandAsync directly left the UI state seated forever.
                await Dispatcher.UIThread.InvokeAsync(() => _viewModel.StandCommand.Execute(null));
                return JsonResponse(200, new { ok = true, action = "stand" });
            }

            if (string.Equals(action, "chatLinks", StringComparison.Ordinal) == true)
            {
                // Chat links: {text?} describes the links found in text; {rows?} reports the selected conversation's
                // links; {open?} (text or url) clicks the first link in it, {confirm?} answering a teleport question
                // (true teleports, false cancels; absent shows the dialog); {menu?} lists the context menu headers;
                // {trusted?} clicks as trusted text (default false, like chat); {windows?} lists the links shown by
                // link text in every open window; {hover?} shows the hover of the last transcript link whose address holds
                // that text ("" ends it); {mentionSound?} sets PlaySoundChatMention for the session. The result
                // lists each conversation's unread and unread-mention state and the UI sound count.
                var linkText = ReadString(root, "text", string.Empty);
                var linkMentionSound = ReadOptionalFlag(root, "mentionSound");
                var linkTrusted = ReadOptionalFlag(root, "trusted") ?? false;
                var linkWindows = ReadOptionalFlag(root, "windows") ?? false;
                var linkOpen = ReadString(root, "open", string.Empty);
                var linkMenu = ReadString(root, "menu", string.Empty);
                var linkRows = root.TryGetProperty("rows", out var linkRowsProperty) && linkRowsProperty.TryGetInt32(out var linkRowsValue) ? linkRowsValue : 20;
                var linkConfirm = ReadOptionalFlag(root, "confirm");
                var linkResult = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var main = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                    if (linkMentionSound is { } mentionSound)
                    {
                        _viewModel.Settings.PlaySoundChatMention = mentionSound;
                    }

                    object? described = linkText.Length == 0
                        ? null
                        : _viewModel.DescribeChatLinks(linkText).Select(entry => new
                        {
                            kind = entry.Match.Kind.ToString(),
                            start = entry.Match.Start,
                            length = entry.Match.Length,
                            url = entry.Match.Url,
                            label = entry.Label,
                            query = entry.Match.Query,
                            tooltip = entry.Match.Tooltip,
                            isLink = entry.Match.IsLink,
                            underline = entry.Match.Underline.ToString(),
                            id = entry.Match.Id,
                            official = entry.Safety.IsOfficial,
                            warnings = entry.Safety.Warnings.ToString(),
                            badge = LibFopSLop.Avalonia.Views.LinkMarks.For(entry.Safety).Trim('\u2060', '\u00A0'),
                            hover = LibFopSLop.Avalonia.Views.LinkBadges.DescribeHover(entry.Match, entry.Safety),
                        }).ToArray();
                    string? opened = null;
                    if (linkOpen.Length > 0)
                    {
                        opened = await main.OpenChatLinkTextAsync(linkOpen, linkConfirm, linkTrusted);
                    }

                    var menuHeaders = linkMenu.Length > 0 ? main.DescribeChatLinkMenu(linkMenu) : null;
                    bool? hovering = root.TryGetProperty("hover", out _) == true ? main.HoverTranscriptLink(ReadString(root, "hover", string.Empty)) : null;
                    var windows = linkWindows == true ? LibFopSLop.Avalonia.Views.LinkText.DescribeOpenWindows() : null;
                    return new
                    {
                        described,
                        opened,
                        trusted = linkTrusted,
                        keyboardMode = _viewModel.ChatLinkNames.KeyboardMode,
                        menu = menuHeaders,
                        hovering,
                        windows,
                        mentionSound = _viewModel.Settings.PlaySoundChatMention,
                        uiSoundsPlayed = _viewModel.UiSoundsPlayed,
                        conversations = _viewModel.Conversations.Select(conversation => new
                        {
                            title = conversation.Title,
                            kind = conversation.Kind.ToString(),
                            unread = conversation.UnreadCount,
                            unreadMention = conversation.HasUnreadMention,
                        }).ToArray(),
                        transcript = main.DescribeTranscriptLinks(linkRows),
                    };
                });
                return JsonResponse(200, new { ok = true, action = "chatLinks", result = linkResult });
            }

            if (string.Equals(action, "urlRules", StringComparison.Ordinal) == true)
            {
                // Address rules and questions (UF1): {add?: text, allow?, use?: Music|WebLink|RequestedPage} adds a rule as
                // typed in the rules window; {remove?: pattern}; {evaluate?: url, use?} asks the lists; {answer?: Allow|
                // AllowDomain|AllowAddress|Block|BlockDomain|BlockAddress, stopAsking?} presses a button of the open question;
                // {auto?: choice or "off"} answers every later question by itself; {browser?: false} records pages instead of
                // opening them; {confirmLinks?} sets ConfirmWebLinks; {request?: url, message?, object?} acts out an
                // llLoadURL; {window?} opens the rules window. Reports the rules, the open question and ConfirmWebLinks.
                var rulesResult = await Dispatcher.UIThread.InvokeAsync(() => RunUrlRules(root));
                return JsonResponse(200, new { ok = true, action = "urlRules", result = rulesResult });
            }

            if (string.Equals(action, "parcelMusic", StringComparison.Ordinal) == true)
            {
                // Parcel music (UF2): {play?: true for the current parcel's stream, or a url} goes through the address
                // question; {stop?}. Does not wait for the question: poll the reported state, source and byte count.
                var musicResult = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var main = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                    if (ReadOptionalFlag(root, "stop") == true)
                    {
                        main.StopParcelMusic();
                    }

                    if (root.TryGetProperty("play", out var playProperty) == true)
                    {
                        var playUrl = playProperty.ValueKind == JsonValueKind.String ? playProperty.GetString() : _viewModel.CurrentParcel?.MusicUrl;
                        _ = main.PlayParcelMusicAsync(playUrl);
                    }

                    return main.DescribeParcelMusic();
                });
                return JsonResponse(200, new { ok = true, action = "parcelMusic", result = musicResult });
            }

            if (string.Equals(action, "chatAlerts", StringComparison.Ordinal) == true)
            {
                // Chat text alerts (TA1): {texts?: [..], sound?, highlight?} change them for the session; {sample?: text}
                // adds an incoming nearby line on this computer only. Reports the settings, the UI sound count and the
                // highlighted parts of the transcript.
                var alertsResult = await Dispatcher.UIThread.InvokeAsync(() => RunChatAlerts(root));
                return JsonResponse(200, new { ok = true, action = "chatAlerts", result = alertsResult });
            }

            if (string.Equals(action, "rlvEnable", StringComparison.Ordinal) == true)
            {
                // Turns RLV on or off for the session and saves the preference: {enabled}.
                var rlvEnabled = ReadOptionalFlag(root, "enabled") ?? true;
                await Dispatcher.UIThread.InvokeAsync(() => _viewModel.SetRlvEnabled(rlvEnabled));
                DiagnosticsHub.Record("rlv", rlvEnabled ? "RLV enabled by diagnostics." : "RLV disabled by diagnostics.", new { enabled = rlvEnabled });
                return JsonResponse(200, new { ok = true, action = "rlvEnable", enabled = rlvEnabled });
            }

            if (string.Equals(action, "rlvCommand", StringComparison.Ordinal) == true)
            {
                // Runs an RLV command line as if an object had sent it with llOwnerSay:
                // {command, sender? (object id), senderName?}. Restrictions from a sender that is not an object in
                // the scene expire after about five minutes, as they do for an object that went away.
                var rlvCommand = ReadString(root, "command");
                if (string.IsNullOrWhiteSpace(rlvCommand) == true)
                {
                    throw new HttpRequestException(400, "rlvCommand needs command.");
                }

                var rlvSenderText = ReadString(root, "sender", string.Empty);
                var rlvSender = Guid.TryParse(rlvSenderText, out var parsedSender) == true
                    ? parsedSender
                    : new Guid("0d1a6e00-0000-4000-8000-00000000d1a6");
                var rlvSenderName = ReadString(root, "senderName", "Diagnostics");
                try
                {
                    var succeeded = await _viewModel.RunRlvCommandAsync(rlvCommand, rlvSender, rlvSenderName, token).ConfigureAwait(false);
                    var rlvState = await Dispatcher.UIThread.InvokeAsync(_viewModel.RlvSnapshot);
                    DiagnosticsHub.Record("rlv", "RLV command run by diagnostics.", new { command = rlvCommand, sender = rlvSender, succeeded });
                    return JsonResponse(200, new { ok = true, action = "rlvCommand", succeeded, sender = rlvSender, state = rlvState });
                }
                catch (InvalidOperationException exception)
                {
                    throw new HttpRequestException(409, exception.Message);
                }
            }

            if (string.Equals(action, "say", StringComparison.Ordinal) == true)
            {
                // Nearby chat from the local avatar for AI-driven conversation tests:
                // {text, kind? = normal|whisper|shout}. The chat client queues it on the session.
                if (_viewModel.Client is not { } sayClient)
                {
                    throw new HttpRequestException(503, "The viewer is not connected.");
                }

                var sayText = ReadString(root, "text");
                if (string.IsNullOrWhiteSpace(sayText) == true)
                {
                    throw new HttpRequestException(400, "say needs text.");
                }

                var sayKind = ReadString(root, "kind", "normal") switch
                {
                    "whisper" => NearbyChatKind.Whisper,
                    "shout" => NearbyChatKind.Shout,
                    _ => NearbyChatKind.Normal,
                };
                await sayClient.Chat.SendNearbyAsync(sayText, sayKind, token).ConfigureAwait(false);
                return JsonResponse(200, new { ok = true, action = "say", kind = sayKind.ToString() });
            }

            if (string.Equals(action, "worldChat", StringComparison.Ordinal) == true)
            {
                // The World tab's bottom nearby-chat bar: {text?, focus?, send?}. Text and send go
                // through the bar's own view-model path; focus uses the window delegate so an agent can
                // verify the Enter-from-world target without UI automation.
                if (root.TryGetProperty("text", out _) == true)
                {
                    var worldChatText = ReadString(root, "text");
                    await Dispatcher.UIThread.InvokeAsync(() => _viewModel.WorldChatText = worldChatText);
                }

                if (root.TryGetProperty("focus", out var worldChatFocusProperty) == true
                    && worldChatFocusProperty.ValueKind == JsonValueKind.True)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => FocusWorldChat?.Invoke());
                }

                if (root.TryGetProperty("send", out var worldChatSendProperty) == true
                    && worldChatSendProperty.ValueKind == JsonValueKind.True)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => _viewModel.SendWorldChatAsync());
                }

                var worldChatFocused = await Dispatcher.UIThread.InvokeAsync(
                    () => WorldChatFocused?.Invoke() ?? false);
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "worldChat",
                    text = _viewModel.WorldChatText,
                    focused = worldChatFocused,
                    open = _viewModel.WorldChatOpen,
                    canSend = _viewModel.CanSendWorldChat,
                });
            }

            if (string.Equals(action, "exposure", StringComparison.Ordinal) == true)
            {
                // On-demand 1x1 readback of the HDR eye-adaptation map plus the fixed RenderExposure.
                // The read stalls the GL pipeline; do not poll this per frame.
                var viewport = _viewportAccessor()
                    ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                var requestedAt = viewport.AutoExposureSampleTimestamp;
                // RequestNextFrameRendering touches Avalonia state and must run on the UI thread.
                await Dispatcher.UIThread.InvokeAsync(viewport.RequestAutoExposureReadback);
                // The GL read runs on the render thread; wait for a sample newer than the request.
                for (var attempt = 0; attempt < 100; attempt++)
                {
                    if (viewport.AutoExposureSampleTimestamp > requestedAt)
                    {
                        break;
                    }

                    await Task.Delay(20).ConfigureAwait(false);
                }

                var value = viewport.ReadAutoExposureValue();
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "exposure",
                    active = viewport.AutoExposureActive,
                    value,
                });
            }

            if (string.Equals(action, "uiFocus", StringComparison.Ordinal) == true)
            {
                // Focus the first control matching {id (automation id/x:Name) or name (automation
                // name contains)}. Lets agents verify the composer/world-bar focus paths with the
                // `key` action without external UI Automation.
                var uiId = root.TryGetProperty("id", out _) ? ReadString(root, "id") : null;
                var uiName = root.TryGetProperty("name", out _) ? ReadString(root, "name") : null;
                if (string.IsNullOrWhiteSpace(uiId) && string.IsNullOrWhiteSpace(uiName))
                {
                    throw new HttpRequestException(400, "uiFocus needs id or name.");
                }

                var focused = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var control = FindUiControl(uiId, uiName);
                    return control?.Focus() == true;
                });
                return JsonResponse(200, new
                {
                    ok = focused,
                    action = "uiFocus",
                    id = uiId,
                    name = uiName,
                    focused,
                });
            }

            if (string.Equals(action, "composer", StringComparison.Ordinal) == true)
            {
                // Drives the main Chat composer: {text?, focus?, send?}. Text sets the bound
                // InputText, focus targets the composer TextBox, and send runs SendCommand. Pair it
                // with `key key=Enter sourceId=MessageComposer` to verify the Enter tunnel handler.
                if (root.TryGetProperty("text", out _))
                {
                    var composerText = ReadString(root, "text");
                    await Dispatcher.UIThread.InvokeAsync(() => _viewModel.InputText = composerText);
                }

                if (root.TryGetProperty("focus", out var composerFocus) && composerFocus.ValueKind == JsonValueKind.True)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        FindUiControl("MessageComposer", null)?.Focus();
                    });
                }

                if (root.TryGetProperty("send", out var composerSend) && composerSend.ValueKind == JsonValueKind.True)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (_viewModel.SendCommand.CanExecute(null))
                        {
                            _viewModel.SendCommand.Execute(null);
                        }
                    });
                }

                var composerFocused = await Dispatcher.UIThread.InvokeAsync(
                    () => FindUiControl("MessageComposer", null) is InputElement { IsFocused: true });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "composer",
                    text = _viewModel.InputText,
                    focused = composerFocused,
                    canSend = _viewModel.CanSend,
                });
            }

            if (string.Equals(action, "derender", StringComparison.Ordinal) == true)
            {
                // Client-side Derender: {id} or {localId} hides the object's observed linkset family;
                // {clear:true} restores everything. Reports the resulting hidden-object count.
                var derenderClear = root.TryGetProperty("clear", out var clearProperty)
                    && clearProperty.ValueKind == JsonValueKind.True;
                var derenderIdText = root.TryGetProperty("id", out _) ? ReadString(root, "id")
                    : root.TryGetProperty("objectId", out _) ? ReadString(root, "objectId")
                    : null;
                var derenderLocalId = root.TryGetProperty("localId", out _)
                    ? (uint)ReadNumber(root, "localId")
                    : (uint?)null;
                var derenderResult = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (derenderClear)
                    {
                        _viewModel.ClearDerenderedObjects();
                        return (Ok: true, Id: Guid.Empty, Error: (string?)null);
                    }

                    var objectId = Guid.Empty;
                    if (string.IsNullOrWhiteSpace(derenderIdText) == false
                        && Guid.TryParse(derenderIdText, out var parsedId))
                    {
                        objectId = parsedId;
                    }
                    else if (derenderLocalId is { } localId && _viewModel.Client is { } derenderClient)
                    {
                        objectId = derenderClient.Objects.GetObserved()
                            .FirstOrDefault(candidate => candidate.LocalId == localId)?.Id ?? Guid.Empty;
                    }

                    if (objectId == Guid.Empty)
                    {
                        return (Ok: false, Id: Guid.Empty, Error: (string?)"No object matched id/localId.");
                    }

                    _viewModel.DerenderObject(objectId);
                    return (Ok: true, Id: objectId, Error: (string?)null);
                });
                return JsonResponse(200, new
                {
                    ok = derenderResult.Ok,
                    action = "derender",
                    id = derenderResult.Id == Guid.Empty ? (Guid?)null : derenderResult.Id,
                    error = derenderResult.Error,
                    count = _viewModel.DerenderedObjects.Count,
                    cleared = derenderClear,
                });
            }

            if (string.Equals(action, "contextMenu", StringComparison.Ordinal) == true)
            {
                // Resolve the object menu without opening the UI: {id}. Verifies entry order, labels
                // and predicates for agents (the `context-menu` event only covers real right-clicks).
                // selection:true feeds the viewport's current multi-selection into the menu so the
                // combined/separate take variants are testable.
                // avatar:<uuid> builds the avatar menus instead (self or other), and with attachment:<uuid> the
                // attachment menus (menu_attachment_self.xml / menu_attachment_other.xml).
                Guid.TryParse(ReadString(root, "avatar", string.Empty), out var contextAvatarId);
                Guid.TryParse(ReadString(root, "attachment", string.Empty), out var contextAttachmentId);
                Guid contextMenuId = contextAvatarId;
                if (contextAvatarId == Guid.Empty && Guid.TryParse(ReadString(root, "id", string.Empty), out contextMenuId) == false)
                {
                    throw new HttpRequestException(400, "contextMenu needs an object id GUID (or avatar).");
                }

                var useContextSelection = root.TryGetProperty("selection", out var selectionProperty)
                    && selectionProperty.ValueKind == JsonValueKind.True;
                var contextItems = await Dispatcher.UIThread.InvokeAsync(
                    () => contextAvatarId != Guid.Empty
                        ? _viewModel.BuildAvatarContextMenu(contextAvatarId, contextAttachmentId)
                        : _viewModel.BuildObjectContextMenu(
                            contextMenuId,
                            useContextSelection ? _viewportAccessor()?.SelectedRootIds : null));
                if (contextItems.Count == 0)
                {
                    throw new HttpRequestException(404, "No observed object or avatar matched that id.");
                }

                // invoke:"Label" runs that leaf, searched depth-first, through the click handler (object menus run without a
                // clicked surface, so Touch and Build are not meaningful there).
                var contextInvoke = ReadString(root, "invoke", string.Empty);
                string? contextInvoked = null;
                if (contextInvoke.Length > 0)
                {
                    static WorldContextMenuItem? FindLeaf(IReadOnlyList<WorldContextMenuItem> items, string label)
                    {
                        foreach (var item in items)
                        {
                            if (item.Children is { Count: > 0 } children)
                            {
                                if (FindLeaf(children, label) is { } nested)
                                {
                                    return nested;
                                }
                            }
                            else if (string.Equals(item.Label, label, StringComparison.Ordinal))
                            {
                                return item;
                            }
                        }

                        return null;
                    }

                    var leaf = FindLeaf(contextItems, contextInvoke)
                        ?? throw new HttpRequestException(404, $"No menu entry is labelled '{contextInvoke}'.");
                    if (leaf.IsEnabled == false)
                    {
                        throw new HttpRequestException(409, $"'{contextInvoke}' is disabled.");
                    }

                    // autoConfirm answers the next yes/no prompt with yes; choice:0|1|-1 answers the next three-button
                    // prompt (Freeze/Unfreeze, Eject/Eject and Ban). Both are one-shot because the actions run in the
                    // background after this returns.
                    var autoConfirm = ReadFlag(root, "autoConfirm");
                    var contextChoice = root.TryGetProperty("choice", out var choiceProperty) && choiceProperty.TryGetInt32(out var choiceValue)
                        ? choiceValue
                        : (int?)null;
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (autoConfirm)
                        {
                            var savedConfirm = _viewModel.ConfirmAsync;
                            _viewModel.ConfirmAsync = (_, _) =>
                            {
                                _viewModel.ConfirmAsync = savedConfirm;
                                return Task.FromResult(true);
                            };
                        }

                        if (contextChoice is { } answer)
                        {
                            var savedChoose = _viewModel.ChooseAsync;
                            _viewModel.ChooseAsync = (_, _, _, _) =>
                            {
                                _viewModel.ChooseAsync = savedChoose;
                                return Task.FromResult(answer);
                            };
                        }

                        var invokeMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                        if (contextAvatarId != Guid.Empty)
                        {
                            invokeMain.InvokeAvatarMenuEntryForDiagnostics(contextAvatarId, contextAttachmentId, leaf);
                        }
                        else
                        {
                            invokeMain.InvokeObjectMenuEntryForDiagnostics(contextMenuId, leaf);
                        }
                    });
                    contextInvoked = leaf.Action.ToString();
                }

                // Nested entries (Put on > Attach > Head) are flattened depth-first, so an agent can
                // assert on the leaves and their attachment points.
                static object[] Flatten(IReadOnlyList<WorldContextMenuItem> items)
                {
                    var flat = new List<object>(items.Count);
                    foreach (var item in items)
                    {
                        if (item.Action == WorldContextMenuAction.Separator)
                        {
                            continue;
                        }

                        flat.Add(new
                        {
                            action = item.Action.ToString(),
                            item.Label,
                            item.IsEnabled,
                            item.IsChecked,
                            attachPoint = item.AttachPoint?.ToString(),
                            primitive = item.Primitive?.ToString(),
                            targetId = item.TargetId == Guid.Empty ? (Guid?)null : item.TargetId,
                            item.Tag,
                        });
                        if (item.Children is { Count: > 0 } children)
                        {
                            flat.AddRange(Flatten(children));
                        }
                    }

                    return [.. flat];
                }

                return JsonResponse(200, new
                {
                    ok = true,
                    action = "contextMenu",
                    id = contextMenuId,
                    invoked = contextInvoked,
                    items = Flatten(contextItems),
                });
            }

            if (string.Equals(action, "transform", StringComparison.Ordinal) == true)
            {
                // Applies an absolute linkset-root transform through the Edit window's library path:
                // {id, x/y/z?, rx/ry/rz? degrees, sx/sy/sz?}. Omitted groups keep the observed value.
                var transformClient = _viewModel.Client
                    ?? throw new HttpRequestException(503, "Not connected.");
                if (Guid.TryParse(ReadString(root, "id", string.Empty), out var transformId) == false
                    || transformId == Guid.Empty)
                {
                    throw new HttpRequestException(400, "transform needs an object id GUID.");
                }

                var observed = transformClient.Objects.GetObserved()
                    .FirstOrDefault(candidate => candidate.Id == transformId)
                    ?? throw new HttpRequestException(404, "No observed object matched that id.");
                if (observed.ParentLocalId != 0)
                {
                    throw new HttpRequestException(400, "transform needs a linkset root id.");
                }

                var currentPosition = observed.Position ?? Vector3.Zero;
                var currentScale = observed.Scale ?? Vector3.One;
                var currentEuler = SecondLifeRotation.ToEulerDegrees(observed.Rotation ?? Quaternion.Identity);
                var hasPosition = root.TryGetProperty("x", out _)
                    || root.TryGetProperty("y", out _)
                    || root.TryGetProperty("z", out _);
                var hasRotation = root.TryGetProperty("rx", out _)
                    || root.TryGetProperty("ry", out _)
                    || root.TryGetProperty("rz", out _);
                var hasScale = root.TryGetProperty("sx", out _)
                    || root.TryGetProperty("sy", out _)
                    || root.TryGetProperty("sz", out _);
                if (hasPosition == false && hasRotation == false && hasScale == false)
                {
                    throw new HttpRequestException(400, "transform needs x/y/z, rx/ry/rz or sx/sy/sz.");
                }

                var position = new Vector3(
                    TryReadNumber(root, "x", out var transformX) ? (float)transformX : currentPosition.X,
                    TryReadNumber(root, "y", out var transformY) ? (float)transformY : currentPosition.Y,
                    TryReadNumber(root, "z", out var transformZ) ? (float)transformZ : currentPosition.Z);
                var euler = new Vector3(
                    TryReadNumber(root, "rx", out var transformRx) ? (float)transformRx : currentEuler.X,
                    TryReadNumber(root, "ry", out var transformRy) ? (float)transformRy : currentEuler.Y,
                    TryReadNumber(root, "rz", out var transformRz) ? (float)transformRz : currentEuler.Z);
                var scale = new Vector3(
                    TryReadNumber(root, "sx", out var transformSx) ? (float)transformSx : currentScale.X,
                    TryReadNumber(root, "sy", out var transformSy) ? (float)transformSy : currentScale.Y,
                    TryReadNumber(root, "sz", out var transformSz) ? (float)transformSz : currentScale.Z);
                // Optional {ids:[...]} edits a whole Shift selection: the anchor keeps the requested
                // absolute values and every other root receives the same delta, matching the window.
                var transformRoots = new List<Guid> { transformId };
                if (root.TryGetProperty("ids", out var idsProperty) && idsProperty.ValueKind == JsonValueKind.Array)
                {
                    foreach (var element in idsProperty.EnumerateArray())
                    {
                        if (element.ValueKind == JsonValueKind.String
                            && Guid.TryParse(element.GetString(), out var parsedId)
                            && parsedId != Guid.Empty)
                        {
                            transformRoots.Add(parsedId);
                        }
                    }
                }

                transformRoots = transformRoots
                    .Distinct()
                    .OrderBy(id => id == transformId ? 0 : 1)
                    .ToList();
                var rotation = SecondLifeRotation.FromEulerDegrees(euler);
                if (transformRoots.Count > 1)
                {
                    var batch = await _viewModel.ApplyObjectGroupTransformAsync(
                        transformId,
                        transformRoots,
                        position,
                        rotation,
                        scale).ConfigureAwait(false);
                    return JsonResponse(batch.Success ? 200 : 409, new
                    {
                        ok = batch.Success,
                        action = "transform",
                        id = transformId,
                        ids = transformRoots,
                        rootCount = transformRoots.Count,
                        position = new[] { position.X, position.Y, position.Z },
                        rotationDegrees = new[] { euler.X, euler.Y, euler.Z },
                        scale = new[] { scale.X, scale.Y, scale.Z },
                        localIds = batch.Snapshots?.Select(snapshot => snapshot.LocalId).ToArray(),
                        error = batch.Error,
                    });
                }

                var outcome = await _viewModel.ApplyObjectTransformAsync(
                    transformId,
                    position,
                    rotation,
                    scale).ConfigureAwait(false);
                return JsonResponse(outcome.Success ? 200 : 409, new
                {
                    ok = outcome.Success,
                    action = "transform",
                    id = transformId,
                    position = new[] { position.X, position.Y, position.Z },
                    rotationDegrees = new[] { euler.X, euler.Y, euler.Z },
                    scale = new[] { scale.X, scale.Y, scale.Z },
                    localId = outcome.Snapshot?.LocalId,
                    flags = outcome.Snapshot?.Flags.ToString(),
                    error = outcome.Error,
                });
            }

            if (string.Equals(action, "mouselook", StringComparison.Ordinal) == true)
            {
                // Enters/leaves first person without relying on the M key route. Matches the key
                // binding's preconditions: entering clears the world selection and pointer mode.
                var mouselookEnabled = root.TryGetProperty("enabled", out var mouselookEnabledProperty) == false
                    || mouselookEnabledProperty.ValueKind != JsonValueKind.False;
                var mouselookState = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor()
                        ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                    if (mouselookEnabled)
                    {
                        viewport.ClearSelection();
                    }

                    _viewModel.SetMouselook(mouselookEnabled);
                    // An RLV restriction can refuse mouselook; the viewport follows what the view model did.
                    viewport.MouselookMode = _viewModel.IsMouselook;
                    return new
                    {
                        enabled = viewport.MouselookMode,
                        selectionRootCount = viewport.SelectedRootCount,
                    };
                });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "mouselook",
                    mouselook = mouselookState,
                });
            }

            if (string.Equals(action, "mouselookLook", StringComparison.Ordinal) == true)
            {
                // Feeds a screen-space mouse delta (pixels, +y down) through the same LookMouselook path the
                // recentred cursor uses, then reports the view so the pitch direction can be checked (CM1).
                var lookDx = TryReadNumber(root, "deltaX", out var lookDxValue) ? (float)lookDxValue : 0f;
                var lookDy = TryReadNumber(root, "deltaY", out var lookDyValue) ? (float)lookDyValue : 0f;
                var lookState = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor()
                        ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                    var before = _viewModel.MouselookPitch;
                    _viewModel.LookMouselook(lookDx, lookDy);
                    return new
                    {
                        mouselook = viewport.MouselookMode,
                        deltaX = lookDx,
                        deltaY = lookDy,
                        pitchBeforeDegrees = before * (180f / MathF.PI),
                        pitchAfterDegrees = _viewModel.MouselookPitch * (180f / MathF.PI),
                    };
                });
                DiagnosticsHub.Record("camera", "Mouselook look injected.", lookState);
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "mouselookLook",
                    look = lookState,
                });
            }

            if (string.Equals(action, "linkedParts", StringComparison.Ordinal) == true)
            {
                // Build-floater Tools.EditLinkedParts switch. Toggling clears the selection because the
                // stored selection topology (root vs child prim) changes with the tool.
                var linkedEnabled = root.TryGetProperty("enabled", out var linkedEnabledProperty) == false
                    || linkedEnabledProperty.ValueKind != JsonValueKind.False;
                var linkedParts = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor()
                        ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                    viewport.EditLinkedParts = linkedEnabled;
                    return new
                    {
                        enabled = viewport.EditLinkedParts,
                        selectionRootCount = viewport.SelectedRootCount,
                        selectedObjectIds = viewport.SelectedRootIds,
                    };
                });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "linkedParts",
                    linkedParts,
                });
            }

            if (string.Equals(action, "faceMode", StringComparison.Ordinal) == true)
            {
                // Build-floater Select Face tool switch (LLToolFace / Tools.SelectFace).
                var faceModeEnabled = root.TryGetProperty("enabled", out var faceModeProperty) == false
                    || faceModeProperty.ValueKind != JsonValueKind.False;
                var faceMode = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor()
                        ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                    viewport.FaceSelectionEnabled = faceModeEnabled;
                    return new
                    {
                        enabled = viewport.FaceSelectionEnabled,
                        selectedFaceCount = viewport.SelectedFaceCount,
                        selectedFaces = viewport.SelectedFaces,
                    };
                });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "faceMode",
                    faceMode,
                });
            }

            if (string.Equals(action, "faceSelect", StringComparison.Ordinal) == true)
            {
                // Selects a texture entry without a pointer pick, for agents driving LLToolFace.
                // id defaults to the current selection's object; extend toggles like Shift+click.
                var clearFaces = root.TryGetProperty("clear", out var clearFacesProperty)
                    && clearFacesProperty.ValueKind == JsonValueKind.True;
                var faceExtend = root.TryGetProperty("extend", out var faceExtendProperty)
                    && faceExtendProperty.ValueKind == JsonValueKind.True;
                Guid faceObjectId = Guid.Empty;
                if (root.TryGetProperty("id", out var faceIdProperty) && faceIdProperty.ValueKind == JsonValueKind.String)
                {
                    Guid.TryParse(faceIdProperty.GetString(), out faceObjectId);
                }

                var hasFace = TryReadNumber(root, "face", out var faceNumber);
                var faceSelection = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor()
                        ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                    if (clearFaces)
                    {
                        viewport.ClearSelectedFaces();
                    }
                    else
                    {
                        var targetId = faceObjectId != Guid.Empty ? faceObjectId : viewport.SelectedObjectId ?? Guid.Empty;
                        if (hasFace == false || targetId == Guid.Empty)
                        {
                            throw new HttpRequestException(400, "faceSelect needs a face index and an object id (or a current selection).");
                        }

                        if (viewport.SelectFace(targetId, (int)faceNumber, faceExtend) == false)
                        {
                            throw new HttpRequestException(409, "The object is not selectable for face selection (missing, avatar, or negative face).");
                        }
                    }

                    return new
                    {
                        enabled = viewport.FaceSelectionEnabled,
                        selectedFaceCount = viewport.SelectedFaceCount,
                        selectedFaces = viewport.SelectedFaces,
                        highlightIndices = viewport.FaceHighlightIndexCount,
                        selectedObjectIds = viewport.SelectedRootIds,
                    };
                });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "faceSelect",
                    faceSelection,
                });
            }

            if (string.Equals(action, "manipulator", StringComparison.Ordinal) == true)
            {
                // Toggles the build move axes and returns the same diagnostics the status block carries.
                var enabled = root.TryGetProperty("enabled", out var enabledProperty) == false
                    || enabledProperty.ValueKind != JsonValueKind.False;
                // Diagnostics-only: allow the gizmo to capture a drag even without effective move
                // rights; the commit still goes through the library permission gate and rolls back.
                var forceDrag = root.TryGetProperty("forceDrag", out var forceProperty)
                    && forceProperty.ValueKind == JsonValueKind.True;
                int? modeIndex = null;
                if (root.TryGetProperty("mode", out var modeProperty) && modeProperty.ValueKind == JsonValueKind.String)
                {
                    modeIndex = modeProperty.GetString()?.ToLowerInvariant() switch
                    {
                        "rotate" or "rotation" => 1,
                        "stretch" or "scale" => 2,
                        "move" or "translate" => 0,
                        _ => null,
                    };
                }

                if (root.TryGetProperty("modeIndex", out var modeIndexProperty)
                    && modeIndexProperty.ValueKind == JsonValueKind.Number
                    && modeIndexProperty.TryGetInt32(out var parsedModeIndex))
                {
                    modeIndex = Math.Clamp(parsedModeIndex, 0, 2);
                }

                bool? snap = null;
                if (root.TryGetProperty("snap", out var snapProperty)
                    && snapProperty.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    snap = snapProperty.ValueKind == JsonValueKind.True;
                }

                var manipulator = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor()
                        ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                    viewport.ManipulatorEnabled = enabled;
                    viewport.ManipulatorForceDrag = forceDrag;
                    if (modeIndex is { } index)
                    {
                        viewport.ManipulatorModeIndex = index;
                    }

                    if (snap is { } snapEnabled)
                    {
                        viewport.ManipulatorSnapEnabled = snapEnabled;
                    }

                    return viewport.DescribeManipulator();
                });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "manipulator",
                    manipulator,
                });
            }

            if (string.Equals(action, "openObjects", StringComparison.Ordinal) == true)
            {
                // Agent tooling: open the Nearby Objects window so Edit/Properties can be exercised
                // through UI Automation without a world right-click.
                await Dispatcher.UIThread.InvokeAsync(() => _viewModel.ShowObjectsCommand.Execute(null));
                return JsonResponse(200, new { ok = true, action = "openObjects" });
            }

            if (string.Equals(action, "edit", StringComparison.Ordinal) == true)
            {
                // Opens the scoped object Edit window for the current selection (or an explicit {id}).
                // The viewport selection accessor and the window event must run on the UI thread.
                Guid? editId = null;
                if (Guid.TryParse(ReadString(root, "id", string.Empty), out var requestedEditId)
                    && requestedEditId != Guid.Empty)
                {
                    editId = requestedEditId;
                }

                var editInfo = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor();
                    var roots = _viewModel.ResolveTransformRootIds(
                        viewport?.SelectedRootIds ?? [],
                        includeParts: viewport?.EditLinkedParts == true);
                    if (editId is { } explicitRoot && roots.Contains(explicitRoot) == false)
                    {
                        roots = _viewModel.ResolveTransformRootIds(
                            [explicitRoot],
                            includeParts: viewport?.EditLinkedParts == true);
                    }

                    var target = editId
                        ?? (viewport?.SelectedObjectId is { } selected && roots.Contains(selected)
                            ? selected
                            : roots.Count > 0
                                ? roots[0]
                                : viewport?.SelectedObjectId);
                    if (target is not { } editTarget || editTarget == Guid.Empty)
                    {
                        return (Opened: false, Id: Guid.Empty, Roots: (IReadOnlyList<Guid>)Array.Empty<Guid>(), Name: string.Empty);
                    }

                    var ordered = roots.Where(id => id != editTarget).Prepend(editTarget).ToArray();
                    var name = _viewModel.ResolveObjectDisplayName(editTarget);
                    _viewModel.RequestObjectEdit(
                        editTarget,
                        string.IsNullOrWhiteSpace(name) ? "object" : name,
                        ordered);
                    return (Opened: true, Id: editTarget, Roots: (IReadOnlyList<Guid>)ordered, Name: name);
                });
                if (editInfo.Opened == false)
                {
                    throw new HttpRequestException(400, "edit needs an id or a selected object.");
                }

                return JsonResponse(200, new
                {
                    ok = true,
                    action = "edit",
                    id = editInfo.Id,
                    selectedObjectIds = editInfo.Roots,
                    selectionRootCount = editInfo.Roots.Count,
                    name = editInfo.Name,
                });
            }

            if (string.Equals(action, "pbrOverride", StringComparison.Ordinal) == true)
            {
                // Agent-facing PBR write path: a full glTF override document (or clear:true) for
                // one face. The codec validates the document first, then the library sends
                // ModifyMaterialParams. Read it back with /pbr?object=...&codec=1.
                var pbrClient = _viewModel.Client
                    ?? throw new HttpRequestException(503, "Not connected.");
                if (Guid.TryParse(ReadString(root, "objectId"), out var pbrObjectId) == false
                    || pbrObjectId == Guid.Empty)
                {
                    throw new HttpRequestException(400, "pbrOverride needs objectId.");
                }

                var pbrFace = TryReadNumber(root, "face", out var pbrFaceValue) ? (int)pbrFaceValue : 0;
                if (pbrFace is < 0 or > 255)
                {
                    throw new HttpRequestException(400, "face must be 0-255.");
                }

                var pbrClear = ReadFlag(root, "clear");
                if (Guid.TryParse(ReadString(root, "materialId", string.Empty), out var pbrMaterialId)
                    && pbrMaterialId != Guid.Empty)
                {
                    // Base-material assignment (the editor's material picker): replaces the face's
                    // material asset and clears any override.
                    await pbrClient.Objects.ApplyMaterialAssetAsync(
                        pbrObjectId,
                        pbrFace,
                        pbrMaterialId,
                        null,
                        token).ConfigureAwait(false);
                    return JsonResponse(200, new
                    {
                        ok = true,
                        action = "pbrOverride",
                        objectId = pbrObjectId,
                        face = pbrFace,
                        assignedMaterialId = pbrMaterialId,
                    });
                }

                var pbrJson = ReadString(root, "json", string.Empty);
                object? decoded = null;
                if (pbrClear == false)
                {
                    if (string.IsNullOrWhiteSpace(pbrJson))
                    {
                        throw new HttpRequestException(400, "pbrOverride needs json or clear:true.");
                    }

                    var material = PbrMaterialOverrideCodec.Decode(pbrJson);
                    decoded = new
                    {
                        alphaMode = material.AlphaMode.ToString(),
                        alphaCutoff = material.AlphaCutoff,
                        doubleSided = material.DoubleSided,
                        metallic = material.MetallicFactor,
                        roughness = material.RoughnessFactor,
                        baseColorTexture = material.BaseColorTexture.State.ToString(),
                        normalTexture = material.NormalTexture.State.ToString(),
                        metallicRoughnessTexture = material.MetallicRoughnessTexture.State.ToString(),
                        emissiveTexture = material.EmissiveTexture.State.ToString(),
                    };
                }

                if (pbrClear)
                {
                    await pbrClient.Objects.ClearMaterialOverrideAsync(pbrObjectId, pbrFace, token).ConfigureAwait(false);
                }
                else
                {
                    await pbrClient.Objects.SetMaterialOverrideAsync(pbrObjectId, pbrFace, pbrJson, token).ConfigureAwait(false);
                }

                return JsonResponse(200, new
                {
                    ok = true,
                    action = "pbrOverride",
                    objectId = pbrObjectId,
                    face = pbrFace,
                    cleared = pbrClear,
                    jsonLength = pbrJson.Length,
                    decoded,
                });
            }

            if (string.Equals(action, "shapeParams", StringComparison.Ordinal) == true)
            {
                // Agent-facing volume-parameter write path: display-unit values matching the Object
                // Edit Features tab. Missing fields keep the observed value, so a single parameter can
                // be changed at a time. Read the wire result with /object?id=...
                var shapeClient = _viewModel.Client
                    ?? throw new HttpRequestException(503, "Not connected.");
                if (Guid.TryParse(ReadString(root, "objectId"), out var shapeObjectId) == false
                    || shapeObjectId == Guid.Empty)
                {
                    throw new HttpRequestException(400, "shapeParams needs objectId.");
                }

                var observed = shapeClient.Objects.FindObserved(shapeObjectId)
                    ?? throw new HttpRequestException(400, "The object is not observed.");
                if (observed.Shape is not { } baseline)
                {
                    throw new HttpRequestException(400, "The object's shape parameters are not observed yet.");
                }

                float ReadShape(string key, Func<ObjectShapeParameters, float> read)
                {
                    return TryReadNumber(root, key, out var value) ? (float)value : read(baseline);
                }

                var newShape = baseline with
                {
                    PathBegin = ObjectShapeParameterConversion.WireCutBegin(
                        ReadShape("pathCutBegin", ObjectShapeParameterConversion.CutBegin)),
                    PathEnd = ObjectShapeParameterConversion.WireCutEnd(
                        ReadShape("pathCutEnd", ObjectShapeParameterConversion.CutEnd)),
                    ProfileBegin = ObjectShapeParameterConversion.WireSliceBegin(
                        ReadShape("sliceBegin", ObjectShapeParameterConversion.SliceBegin)),
                    ProfileEnd = ObjectShapeParameterConversion.WireSliceEnd(
                        ReadShape("sliceEnd", ObjectShapeParameterConversion.SliceEnd)),
                    ProfileHollow = ObjectShapeParameterConversion.WireHollow(
                        ReadShape("hollow", ObjectShapeParameterConversion.Hollow)),
                    PathTwistBegin = ObjectShapeParameterConversion.WireTwistBegin(
                        ReadShape("twistBegin", ObjectShapeParameterConversion.TwistBeginDegrees),
                        ObjectShapeParameterConversion.TwistMaxDegrees(baseline)),
                    PathTwist = ObjectShapeParameterConversion.WireTwist(
                        ReadShape("twist", ObjectShapeParameterConversion.TwistDegrees),
                        ObjectShapeParameterConversion.TwistMaxDegrees(baseline)),
                    PathTaperX = ObjectShapeParameterConversion.WireTaperX(
                        ReadShape("taperX", ObjectShapeParameterConversion.TaperX)),
                    PathTaperY = ObjectShapeParameterConversion.WireTaperY(
                        ReadShape("taperY", ObjectShapeParameterConversion.TaperY)),
                    PathShearX = ObjectShapeParameterConversion.WireShearX(
                        ReadShape("shearX", ObjectShapeParameterConversion.ShearX)),
                    PathShearY = ObjectShapeParameterConversion.WireShearY(
                        ReadShape("shearY", ObjectShapeParameterConversion.ShearY)),
                    PathScaleX = ObjectShapeParameterConversion.WireDisplayScaleX(
                        ReadShape("holeSizeX", snapshot => ObjectShapeParameterConversion.DisplayScaleX(snapshot, observed.Kind)),
                        observed.Kind),
                    PathScaleY = ObjectShapeParameterConversion.WireDisplayScaleY(
                        ReadShape("holeSizeY", snapshot => ObjectShapeParameterConversion.DisplayScaleY(snapshot, observed.Kind)),
                        observed.Kind),
                    PathRevolutions = ObjectShapeParameterConversion.WireRevolutions(
                        ReadShape("revolutions", ObjectShapeParameterConversion.Revolutions)),
                    PathSkew = ObjectShapeParameterConversion.WireSkew(
                        ReadShape("skew", ObjectShapeParameterConversion.Skew)),
                    PathRadiusOffset = ObjectShapeParameterConversion.WireRadiusOffset(
                        ReadShape("radiusOffset", ObjectShapeParameterConversion.RadiusOffset)),
                };
                if (TryReadNumber(root, "holeShape", out var holeShapeValue))
                {
                    newShape = ObjectShapeParameterConversion.WithHoleShape(
                        newShape,
                        (int)Math.Clamp(Math.Round(holeShapeValue), 0, 3));
                }

                var outcome = await _viewModel.ApplyObjectShapeParametersAsync(shapeObjectId, newShape);
                if (outcome.Success == false)
                {
                    throw new HttpRequestException(409, outcome.Error ?? "The shape update failed.");
                }

                return JsonResponse(200, new
                {
                    ok = true,
                    action = "shapeParams",
                    objectId = shapeObjectId,
                    shape = new
                    {
                        pathCurve = newShape.PathCurve,
                        profileCurve = newShape.ProfileCurve,
                        pathBegin = newShape.PathBegin,
                        pathEnd = newShape.PathEnd,
                        pathScaleX = newShape.PathScaleX,
                        pathScaleY = newShape.PathScaleY,
                        pathShearX = newShape.PathShearX,
                        pathShearY = newShape.PathShearY,
                        pathTwist = newShape.PathTwist,
                        pathTwistBegin = newShape.PathTwistBegin,
                        pathRadiusOffset = newShape.PathRadiusOffset,
                        pathTaperX = newShape.PathTaperX,
                        pathTaperY = newShape.PathTaperY,
                        pathRevolutions = newShape.PathRevolutions,
                        pathSkew = newShape.PathSkew,
                        profileBegin = newShape.ProfileBegin,
                        profileEnd = newShape.ProfileEnd,
                        profileHollow = newShape.ProfileHollow,
                    },
                    display = DescribeShapeDisplay(newShape, observed.Kind),
                });
            }

            if (string.Equals(action, "createObject", StringComparison.Ordinal) == true)
            {
                // Agent fixture setup: rez an owned cube at {x?, y?, z?} (default two metres in front
                // of the avatar) and optionally create an enabled script inside it with {script}.
                // Uses the same Raycast placement as the live lifecycle checks; the region still
                // enforces rez rights. Delete it afterwards through the normal Take/Delete actions.
                var createClient = _viewModel.Client
                    ?? throw new HttpRequestException(503, "Not connected.");
                var avatarPosition = createClient.Avatar.Location?.Position ?? new Vector3(128, 128, 20);
                var target = new Vector3(
                    TryReadNumber(root, "x", out var createX) ? (float)createX : avatarPosition.X + 2,
                    TryReadNumber(root, "y", out var createY) ? (float)createY : avatarPosition.Y,
                    TryReadNumber(root, "z", out var createZ) ? (float)createZ : avatarPosition.Z);
                var createKindText = ReadString(root, "kind", "Cube");
                if (Enum.TryParse<PrimitiveKind>(createKindText, ignoreCase: true, out var createKind) == false
                    || Enum.IsDefined(createKind) == false)
                {
                    throw new HttpRequestException(400, $"Unknown primitive kind '{createKindText}'.");
                }

                var created = await createClient.Objects.CreateAsync(
                    new ObjectCreation(target - new Vector3(0, 0, 10))
                    {
                        Kind = createKind,
                        Placement = ObjectPlacement.Raycast,
                        RayStart = target + new Vector3(0, 0, 2),
                    },
                    token).ConfigureAwait(false);
                Guid? createdScriptId = null;
                if (root.TryGetProperty("script", out _) == true)
                {
                    var scriptName = ReadString(root, "script", "LibFopSLop test script");
                    var script = await createClient.Objects.CreateScriptAsync(
                        created.Id,
                        scriptName,
                        description: "Created by the diagnostics fixture action.",
                        enabled: ReadFlag(root, "scriptEnabled") != false,
                        cancellationToken: token).ConfigureAwait(false);
                    createdScriptId = script.Details.Item.Id;
                }

                return JsonResponse(200, new
                {
                    ok = true,
                    action = "createObject",
                    id = created.Id,
                    kind = createKind.ToString(),
                    scriptId = createdScriptId,
                    target = new[] { target.X, target.Y, target.Z },
                    position = created.Position is { } createdPosition
                        ? new[] { createdPosition.X, createdPosition.Y, createdPosition.Z }
                        : null,
                });
            }

            if (string.Equals(action, "buildPrimitive", StringComparison.Ordinal) == true)
            {
                // Runs the context menu's Build leaf path (not the createObject Raycast fixture):
                // {x,y,z,kind}. ObjectAdd uses SurfacePoint/BypassRaycast like lltoolplacer's land
                // hit, so this verifies exactly what right-click > Build > Cube executes.
                if (TryReadNumber(root, "x", out var buildX) == false
                    || TryReadNumber(root, "y", out var buildY) == false
                    || TryReadNumber(root, "z", out var buildZ) == false)
                {
                    throw new HttpRequestException(400, "buildPrimitive needs x, y and z.");
                }

                var buildKindText = ReadString(root, "kind", "Cube");
                if (Enum.TryParse<PrimitiveKind>(buildKindText, ignoreCase: true, out var buildKind) == false
                    || Enum.IsDefined(buildKind) == false)
                {
                    throw new HttpRequestException(400, $"Unknown primitive kind '{buildKindText}'.");
                }

                var buildPoint = new Vector3((float)buildX, (float)buildY, (float)buildZ);
                var built = await Dispatcher.UIThread.InvokeAsync(
                    () => _viewModel.CreatePrimitiveAsync(buildPoint, buildKind));
                return JsonResponse(built is null ? 409 : 200, new
                {
                    ok = built is not null,
                    action = "buildPrimitive",
                    kind = buildKind.ToString(),
                    id = built?.Id,
                    position = built?.Position is { } builtPosition
                        ? new[] { builtPosition.X, builtPosition.Y, builtPosition.Z }
                        : null,
                });
            }

            if (string.Equals(action, "scripts", StringComparison.Ordinal) == true)
            {
                // Bulk Tools > Scripts action without the UI: {id, op=reset|start|stop}. Applies to
                // every scripted, modifiable part of the clicked linkset, exactly like the context
                // menu leaves, so an agent can verify ScriptReset/SetScriptRunning round trips.
                if (Guid.TryParse(ReadString(root, "id"), out var scriptsObjectId) == false)
                {
                    throw new HttpRequestException(400, "scripts needs an object id GUID.");
                }

                var scriptOp = ReadString(root, "op", "reset").ToLowerInvariant() switch
                {
                    "reset" => ObjectScriptAction.Reset,
                    "start" or "running" => ObjectScriptAction.Start,
                    "stop" or "notrunning" => ObjectScriptAction.Stop,
                    "compilemono" or "mono" => ObjectScriptAction.CompileMono,
                    "compilelsl" or "lsl" or "lsl2" => ObjectScriptAction.CompileLsl,
                    "compilelslluau" or "lsl-luau" => ObjectScriptAction.CompileLslLuau,
                    "compilelua" or "luau" => ObjectScriptAction.CompileLua,
                    _ => throw new HttpRequestException(400, "scripts op must be reset, start, stop, mono, lsl, lsl-luau or luau."),
                };
                var scriptOutcome = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var objectName = _viewModel.ResolveObjectDisplayName(scriptsObjectId);
                    return _viewModel.ApplyObjectScriptActionAsync(scriptsObjectId, objectName, scriptOp);
                });
                return JsonResponse(200, new
                {
                    ok = scriptOutcome.Applied > 0,
                    action = "scripts",
                    id = scriptsObjectId,
                    op = scriptOp.ToString(),
                    parts = scriptOutcome.Parts,
                    scripts = scriptOutcome.Scripts,
                    applied = scriptOutcome.Applied,
                    failed = scriptOutcome.Failed,
                    error = scriptOutcome.Error,
                    queue = _viewModel.LastScriptQueue is { } lastQueue
                        ? new { title = lastQueue.Title, done = lastQueue.Done, messages = lastQueue.Messages.ToArray() }
                        : null,
                });
            }

            if (string.Equals(action, "quality", StringComparison.Ordinal) == true)
            {
                var level = (int)Math.Clamp(ReadNumber(root, "level"), 0, 3);
                await Dispatcher.UIThread.InvokeAsync(() => _viewModel.WorldQualityLevel = level);
                return JsonResponse(200, new { ok = true, action = "quality", level });
            }

            if (string.Equals(action, "uiThreadPriority", StringComparison.Ordinal) == true)
            {
                // Perf A/B: scheduling priority of the UI/render thread (lowest, belowNormal, normal, aboveNormal, highest).
                var requested = root.TryGetProperty("priority", out var priorityElement) == true
                    ? UiThreadPriority.Parse(priorityElement.GetString())
                    : null;
                if (requested is null)
                {
                    return JsonResponse(400, new { ok = false, error = "priority must be lowest, belowNormal, normal, aboveNormal or highest" });
                }

                UiThreadPriority.Apply(requested.Value);
                return JsonResponse(200, new { ok = true, action = "uiThreadPriority", priority = requested.Value.ToString() });
            }

            if (string.Equals(action, "framePriority", StringComparison.Ordinal) == true)
            {
                // Perf A/B: the one-or-two-processor thread priorities (Services/FrameThreadPolicy.cs). `low` true
                // runs the UI and composition threads below normal and background work at the lowest priority.
                if (root.TryGetProperty("low", out _) == true)
                {
                    FrameThreadPolicy.SetFewProcessors(ReadFlag(root, "low"));
                }

                return JsonResponse(200, new
                {
                    ok = true,
                    action = "framePriority",
                    low = FrameThreadPolicy.FewProcessors,
                    processors = Environment.ProcessorCount,
                    uiThread = UiThreadPriority.Current.ToString(),
                    renderThread = FrameThreadPolicy.AppliedRenderThreadPriority?.ToString(),
                    composition = FrameThreadPolicy.Composition,
                });
            }

            if (string.Equals(action, "cpuStress", StringComparison.Ordinal) == true)
            {
                // Weak-processor simulation: busy threads standing in for background work (Services/CpuStress.cs).
                // threads 0-8 (0 stops them), priority lowest / belowNormal / normal / aboveNormal, duty 1-100,
                // yield milliseconds (0 never), paced true (the threads pace themselves like budgeted jobs).
                // Without threads: reports the current state and changes nothing.
                if (root.TryGetProperty("threads", out _) == false)
                {
                    return JsonResponse(200, new { ok = true, action = "cpuStress", stress = CpuStress.Snapshot() });
                }

                var stressThreads = (int)ReadNumber(root, "threads");
                var stressDuty = root.TryGetProperty("duty", out _) == true ? (int)ReadNumber(root, "duty") : 100;
                var stressPriority = CpuStress.ParsePriority(root.TryGetProperty("priority", out var stressPriorityElement) == true ? stressPriorityElement.ToString() : null);
                var stressYield = TryReadNumber(root, "yield", out var stressYieldValue) == true ? stressYieldValue : 0;
                var stressPaced = root.TryGetProperty("paced", out var stressPacedValue) == true && stressPacedValue.ValueKind == JsonValueKind.True;
                return JsonResponse(200, new { ok = true, action = "cpuStress", stress = CpuStress.Set(stressThreads, stressPriority, stressDuty, stressYield, stressPaced) });
            }

            if (string.Equals(action, "workBudget", StringComparison.Ordinal) == true)
            {
                // Perf A/B: background job slots and whether jobs run below normal thread priority.
                if (TryReadNumber(root, "capacity", out var budgetCapacity) == true)
                {
                    LibFopSLop.Avalonia.World.WorldWorkBudget.SetCapacity((int)budgetCapacity);
                }

                if (root.TryGetProperty("lowPriority", out var lowPriority) == true
                    && lowPriority.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    LibFopSLop.Avalonia.World.WorldWorkBudget.LowPriorityWorkers = lowPriority.GetBoolean();
                }

                // pacing off / sleep / frame, burst and rest in milliseconds: how budgeted work is cut into
                // pieces under the one-or-two-processor policy (WorldWorkBudget.Checkpoint).
                if (root.TryGetProperty("pacing", out var pacing) == true
                    && LibFopSLop.Avalonia.World.WorldWorkBudget.TryParsePacingMode(
                        pacing.ValueKind == JsonValueKind.String ? pacing.GetString() : pacing.GetRawText(),
                        out var pacingMode) == true)
                {
                    LibFopSLop.Avalonia.World.WorldWorkBudget.PacingMode = pacingMode;
                }

                if (TryReadNumber(root, "burst", out var paceBurst) == true)
                {
                    LibFopSLop.Avalonia.World.WorldWorkBudget.PaceBurstMilliseconds = paceBurst;
                }

                if (TryReadNumber(root, "rest", out var paceRest) == true)
                {
                    LibFopSLop.Avalonia.World.WorldWorkBudget.PaceRestMilliseconds = paceRest;
                }

                return JsonResponse(200, new { ok = true, action = "workBudget", budget = LibFopSLop.Avalonia.World.WorldWorkBudget.Snapshot() });
            }

            if (string.Equals(action, "whiteMaps", StringComparison.Ordinal) == true)
            {
                // Perf/parity A/B: opaque-white base, specular, emissive and occlusion maps left unbound (sampled as
                // none) or bound like any other texture.
                var whiteUnbound = root.TryGetProperty("enabled", out var whiteElement) == false
                    || whiteElement.ValueKind != JsonValueKind.False;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor() ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                    viewport.SetWhiteMapsUnbound(whiteUnbound);
                    viewport.RequestNextFrameRendering();
                });
                DiagnosticsHub.Record("renderer", "White maps toggled.", new { enabled = whiteUnbound });
                return JsonResponse(200, new { ok = true, action = "whiteMaps", enabled = whiteUnbound });
            }

            if (string.Equals(action, "shaderVariants", StringComparison.Ordinal) == true)
            {
                // Perf A/B: compile-time specialised world shader variants (renderer-todo A1) on or off.
                var variantsEnabled = root.TryGetProperty("enabled", out var enabledElement) == false
                    || enabledElement.ValueKind != JsonValueKind.False;
                bool? sticky = root.TryGetProperty("sticky", out var stickyElement) == true
                    && stickyElement.ValueKind is JsonValueKind.True or JsonValueKind.False
                        ? stickyElement.GetBoolean()
                        : null;
                // AR11 A/B: `valueCompare` false sends every uniform set to the program again.
                bool? valueCompare = root.TryGetProperty("valueCompare", out var valueCompareElement) == true
                    && valueCompareElement.ValueKind is JsonValueKind.True or JsonValueKind.False
                        ? valueCompareElement.GetBoolean()
                        : null;
                var installed = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor();
                    if (viewport is null)
                    {
                        throw new HttpRequestException(503, "The 3D viewport is not available.");
                    }

                    var applied = viewport.SetShaderVariantsEnabled(variantsEnabled, sticky, valueCompare);
                    viewport.RequestNextFrameRendering();
                    return applied;
                });
                DiagnosticsHub.Record("renderer", "Shader variants toggled.", new { enabled = variantsEnabled, sticky, installed });
                return JsonResponse(200, new { ok = installed, action = "shaderVariants", enabled = variantsEnabled, sticky, installed });
            }

            if (string.Equals(action, "renderScale", StringComparison.Ordinal) == true)
            {
                // Perf A/B: 0.5-1.0 scene-target scale. If FPS scales with the pixel count the frame is
                // GPU-bound; if it does not, the cost is CPU/mesh-build/upload side.
                var scale = (double)Math.Clamp(ReadNumber(root, "scale"), 0.5, 1.0);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor();
                    if (viewport is null)
                    {
                        throw new HttpRequestException(503, "The 3D viewport is not available.");
                    }

                    viewport.RenderResolutionScale = scale;
                });
                return JsonResponse(200, new { ok = true, action = "renderScale", scale });
            }

            if (string.Equals(action, "frameCap", StringComparison.Ordinal) == true)
            {
                // Pacing experiments: a cap slightly below the display rate shifts the invalidation
                // phase relative to the compositor and can break a 30 Hz/60 Hz cadence lock.
                var cap = TryReadNumber(root, "value", out var capValue) ? (int)Math.Clamp(capValue, 0, 360) : 0;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor();
                    if (viewport is null)
                    {
                        throw new HttpRequestException(503, "The 3D viewport is not available.");
                    }

                    viewport.MaximumFrameRate = cap;
                });
                return JsonResponse(200, new { ok = true, action = "frameCap", value = cap });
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

            if (string.Equals(action, "touchObject", StringComparison.Ordinal) == true)
            {
                return await HandleTouchObjectAsync(root, token).ConfigureAwait(false);
            }

            if (string.Equals(action, "environmentPosition", StringComparison.Ordinal) == true)
            {
                // Diagnostics: force a day-cycle position (0..1) for environment A/B captures, or null to
                // resume the region clock. The environment document must already be loaded.
                double? position = TryReadNumber(root, "position", out var positionValue)
                    && positionValue >= 0
                    && positionValue <= 1
                    ? positionValue
                    : null;
                await Dispatcher.UIThread.InvokeAsync(
                    () => _viewModel.SetForcedEnvironmentPosition(position));
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "environmentPosition",
                    position,
                });
            }

            if (string.Equals(action, "environmentPush", StringComparison.Ordinal) == true)
            {
                // Diagnostics: drive the experience environment path without a script. pushAction is
                // clear|full|partial; settings is the LLSD notation sky/water map a partial push would
                // carry (typed numbers, e.g. {'sky':{'type':'sky','sun_rotation':[r0,r0,r0,r1]}}),
                // and assetId names the settings asset for a full push. transitionSeconds defaults to 5.
                var pushActionText = ReadString(root, "pushAction", "clear");
                var pushAction = pushActionText switch
                {
                    "clear" => EnvironmentPushAction.ClearEnvironment,
                    "full" => EnvironmentPushAction.PushFullEnvironment,
                    "partial" => EnvironmentPushAction.PushPartialEnvironment,
                    _ => throw new HttpRequestException(400, "pushAction must be clear, full or partial."),
                };
                var transitionSeconds = TryReadNumber(root, "transitionSeconds", out var transitionValue)
                    ? transitionValue
                    : 5;
                LlsdXml.Value? settings = null;
                var settingsText = ReadString(root, "settings", string.Empty);
                if (string.IsNullOrWhiteSpace(settingsText) == false)
                {
                    if (LlsdNotation.TryRead(settingsText, out var parsed) == false)
                    {
                        throw new HttpRequestException(400, "settings must be LLSD notation (for example {'sky':{'type':'sky','sun_rotation':[r0,r0,r0,r1]}}).");
                    }

                    settings = parsed;
                }

                Guid? assetId = null;
                var assetText = ReadString(root, "assetId", string.Empty);
                if (string.IsNullOrWhiteSpace(assetText) == false)
                {
                    if (Guid.TryParse(assetText, out var parsedAsset) == false || parsedAsset == Guid.Empty)
                    {
                        throw new HttpRequestException(400, "assetId must be a non-empty UUID.");
                    }

                    assetId = parsedAsset;
                }

                Guid? experienceId = null;
                var experienceText = ReadString(root, "experienceId", string.Empty);
                if (string.IsNullOrWhiteSpace(experienceText) == false
                    && Guid.TryParse(experienceText, out var parsedExperience)
                    && parsedExperience != Guid.Empty)
                {
                    experienceId = parsedExperience;
                }

                var push = new EnvironmentPushReceivedEvent(
                    experienceId ?? Guid.Empty,
                    "diagnostics",
                    "diagnostics",
                    Array.Empty<string>(),
                    pushAction,
                    transitionSeconds,
                    assetId,
                    settings);
                await Dispatcher.UIThread.InvokeAsync(() => _viewModel.HandleEnvironmentPush(push));
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "environmentPush",
                    pushAction = pushActionText,
                    transitionSeconds,
                    assetId,
                    experienceId,
                    environmentSource = _viewModel.ActiveEnvironmentSource,
                });
            }

            if (string.Equals(action, "experiencePermission", StringComparison.Ordinal) == true)
            {
                // Diagnostics: simulate the local experience permission pump so an active pushed
                // environment can be cleared without the experiences UI. Block clears instantly,
                // Forget over one second (llenvironment.cpp:2612-2621). Does not write the grid.
                var experienceText = ReadString(root, "experience", string.Empty);
                if (Guid.TryParse(experienceText, out var experienceId) == false || experienceId == Guid.Empty)
                {
                    throw new HttpRequestException(400, "experience must be a non-empty UUID.");
                }

                var permission = ReadString(root, "permission", "Block");
                var change = new ExperiencePermissionChangedEvent(experienceId, permission);
                await Dispatcher.UIThread.InvokeAsync(() => _viewModel.HandleExperiencePermissionChanged(change));
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "experiencePermission",
                    experienceId,
                    permission,
                    environmentSource = _viewModel.ActiveEnvironmentSource,
                });
            }

            if (string.Equals(action, "traceProbe", StringComparison.Ordinal) == true)
            {
                // AI-first self-test: emits a Trace warning so an agent can verify that
                // DiagnosticsTraceListener delivers renderer warnings through /events.
                var message = ReadString(root, "message", "Diagnostics trace probe.");
                System.Diagnostics.Trace.TraceWarning(message);
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "traceProbe",
                    message,
                });
            }

            if (string.Equals(action, "atmosphereGradient", StringComparison.Ordinal) == true)
            {
                // Diagnostics: use the EEP atmospheric radiance (tonemapped) as the sky gradient
                // instead of the authored legacy_haze palette; exposure defaults to 0.5.
                var gradientEnabled = ReadFlag(root, "enabled");
                var gradientExposure = TryReadNumber(root, "exposure", out var exposureValue)
                    ? (float)exposureValue
                    : 0.5f;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor()
                        ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                    viewport.SetAtmosphereGradient(gradientEnabled, gradientExposure);
                });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "atmosphereGradient",
                    enabled = gradientEnabled,
                    exposure = gradientExposure,
                });
            }

            if (string.Equals(action, "atmosFog", StringComparison.Ordinal) == true)
            {
                // Diagnostics: A/B the world fog model. Enabled (the default when omitted) uses the
                // EEP atmospheric fog (calcAtmosphericVars); false restores the square-exponential
                // distance fog toward the horizon colour.
                var atmosFogEnabled = root.TryGetProperty("enabled", out var atmosFogProperty) == false
                    || atmosFogProperty.ValueKind == JsonValueKind.True;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor()
                        ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                    viewport.SetAtmosphereFog(atmosFogEnabled);
                });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "atmosFog",
                    enabled = atmosFogEnabled,
                });
            }

            if (string.Equals(action, "waterFog", StringComparison.Ordinal) == true)
            {
                // Diagnostics: A/B the official water fog applied to submerged fragments
                // (waterFogF.glsl getWaterFogViewNoClip). Enabled is the default when omitted.
                var waterFogEnabled = root.TryGetProperty("enabled", out var waterFogProperty) == false
                    || waterFogProperty.ValueKind == JsonValueKind.True;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor()
                        ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                    viewport.SetWaterFogEnabled(waterFogEnabled);
                });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "waterFog",
                    enabled = waterFogEnabled,
                });
            }

            if (string.Equals(action, "waterFresnel", StringComparison.Ordinal) == true)
            {
                // Diagnostics: A/B the official waterF.glsl Fresnel factors (the default when
                // enabled is omitted) against the legacy Schlick curve.
                var officialFresnel = root.TryGetProperty("enabled", out var waterFresnelProperty) == false
                    || waterFresnelProperty.ValueKind == JsonValueKind.True;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor()
                        ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                    viewport.SetWaterFresnelOfficial(officialFresnel);
                });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "waterFresnel",
                    official = officialFresnel,
                });
            }

            if (string.Equals(action, "ssao", StringComparison.Ordinal) == true)
            {
                // Diagnostics: A/B screen-space ambient occlusion (the official aoUtil kernel applied
                // to the scene depth). The pass is active on the scene-target tiers (Balanced and
                // above) when a depth texture exists; `/status.renderer.meshBuilds.ssao` reports it.
                var ssaoEnabled = root.TryGetProperty("enabled", out var ssaoProperty) == false
                    || ssaoProperty.ValueKind == JsonValueKind.True;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor()
                        ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                    viewport.SetSsaoEnabled(ssaoEnabled);
                });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "ssao",
                    enabled = ssaoEnabled,
                });
            }

            if (string.Equals(action, "ssaoDebug", StringComparison.Ordinal) == true)
            {
                // Diagnostics: show the raw ambient-occlusion factor (white = unoccluded) instead of
                // the shaded scene, so the kernel's contact shading can be inspected directly.
                var ssaoDebugEnabled = root.TryGetProperty("enabled", out var ssaoDebugProperty) == false
                    || ssaoDebugProperty.ValueKind == JsonValueKind.True;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor()
                        ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                    viewport.SetSsaoDebug(ssaoDebugEnabled);
                });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "ssaoDebug",
                    enabled = ssaoDebugEnabled,
                });
            }

            if (string.Equals(action, "antiAliasing", StringComparison.Ordinal) == true)
            {
                // Diagnostics: switch the world anti-aliasing filter, matching RenderFSAAType
                // (0 none, 1 FXAA, 2 SMAA). Accepts "mode":"none"/"fxaa"/"smaa" or 0/1/2 and
                // persists the value like the Preferences > World drop-down.
                var mode = 1;
                if (root.TryGetProperty("mode", out var modeProperty))
                {
                    if (modeProperty.ValueKind == JsonValueKind.String)
                    {
                        mode = (modeProperty.GetString() ?? string.Empty).ToLowerInvariant() switch
                        {
                            "none" or "off" => 0,
                            "smaa" => 2,
                            _ => 1,
                        };
                    }
                    else if (modeProperty.ValueKind == JsonValueKind.Number && modeProperty.TryGetInt32(out var numericMode))
                    {
                        mode = Math.Clamp(numericMode, 0, 2);
                    }
                }

                await Dispatcher.UIThread.InvokeAsync(() => _viewModel.WorldAntiAliasing = mode);
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "antiAliasing",
                    mode = ((WorldAntiAliasing)mode).ToString(),
                    value = mode,
                });
            }

            if (string.Equals(action, "antiAliasingDebug", StringComparison.Ordinal) == true)
            {
                // Diagnostics: 0 off, 1 edge-detect buffer, 2 blend-weight buffer (R horizontal,
                // G vertical). Only visible while the SMAA mode is active; restores automatically
                // with mode "off". Uses the same viewport state as meshBuilds.antiAliasing.debugMode.
                var debugMode = 1;
                if (root.TryGetProperty("mode", out var debugModeProperty))
                {
                    if (debugModeProperty.ValueKind == JsonValueKind.String)
                    {
                        debugMode = (debugModeProperty.GetString() ?? string.Empty).ToLowerInvariant() switch
                        {
                            "off" or "none" => 0,
                            "blend" or "weights" => 2,
                            _ => 1,
                        };
                    }
                    else if (debugModeProperty.ValueKind == JsonValueKind.Number && debugModeProperty.TryGetInt32(out var numericMode))
                    {
                        debugMode = Math.Clamp(numericMode, 0, 2);
                    }
                }

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor()
                        ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                    viewport.SetSmaaDebugMode(debugMode);
                });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "antiAliasingDebug",
                    mode = debugMode switch { 1 => "edges", 2 => "blend", _ => "off" },
                    value = debugMode,
                });
            }

            if (string.Equals(action, "cloudModel", StringComparison.Ordinal) == true)
            {
                // Diagnostics: 0 = the default authored-map smoothstep, 1 = the official cloudsF.glsl
                // density model on the sky box's per-face UVs, 2 = the density model on a perspective
                // ground-plane UV. With no mode, "official": true selects 1 (else the default 0).
                var cloudMode = TryReadNumber(root, "mode", out var modeValue)
                    ? (int)modeValue
                    : ReadFlag(root, "official") ? 1 : 0;
                cloudMode = Math.Clamp(cloudMode, 0, 2);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor()
                        ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                    viewport.SetCloudModel(cloudMode);
                });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "cloudModel",
                    mode = cloudMode,
                });
            }

            if (string.Equals(action, "wind", StringComparison.Ordinal) == true)
            {
                // Diagnostics: replace the agent region's wind with a uniform velocity (m/s, region X/Y), so the
                // fixture's flexible prims and particles can be driven offline. A live simulator wind layer
                // overwrites it on its next update.
                var windX = (float)ReadNumber(root, "x");
                var windY = (float)ReadNumber(root, "y");
                _viewModel.RenderScene.SetWind(WorldWindField.Uniform(windX, windY));
                return JsonResponse(200, new { ok = true, action = "wind", x = windX, y = windY });
            }

            if (string.Equals(action, "freezeTime", StringComparison.Ordinal) == true)
            {
                // Diagnostics: freeze shader time (water ripples, cloud drift, texture animation)
                // and the particle step so A/B captures are pixel-stable; the optional "time"
                // value sets the frozen shader seconds.
                var timeFrozen = ReadFlag(root, "enabled");
                float? frozenAt = TryReadNumber(root, "time", out var frozenValue) ? (float)frozenValue : null;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor()
                        ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                    viewport.SetTimeFrozen(timeFrozen, frozenAt);
                });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "freezeTime",
                    enabled = timeFrozen,
                    time = frozenAt,
                });
            }

            if (string.Equals(action, "particles", StringComparison.Ordinal) == true)
            {
                // Diagnostics: stop the particle simulator/draw and clear live particles so a
                // deterministic capture has no burst geometry; re-enabling resumes emission.
                var particlesEnabled = ReadFlag(root, "enabled");
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var viewport = _viewportAccessor()
                        ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                    viewport.SetParticlesEnabled(particlesEnabled);
                });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "particles",
                    enabled = particlesEnabled,
                });
            }

            if (string.Equals(action, "atmosphereOverrides", StringComparison.Ordinal) == true)
            {
                // Diagnostics: force the rainbow/halo optics for A/B captures. Authored regions
                // usually leave moisture and ice at zero, so the layers are otherwise invisible.
                float? moisture = TryReadNumber(root, "moisture", out var moistureValue) ? (float)moistureValue : null;
                float? ice = TryReadNumber(root, "ice", out var iceValue) ? (float)iceValue : null;
                float? droplet = TryReadNumber(root, "droplet", out var dropletValue) ? (float)dropletValue : null;
                await Dispatcher.UIThread.InvokeAsync(
                    () => _viewModel.SetAtmosphereOverrides(moisture, ice, droplet));
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "atmosphereOverrides",
                    moisture,
                    ice,
                    droplet,
                });
            }

            if (string.Equals(action, "look", StringComparison.Ordinal) == true)
            {
                // Resolve an object or avatar to its live position (posed attachment or composed linkset) and
                // centre the orbit focus there, so an agent can frame a specific thing without joining
                // /world and /input focusCamera by hand.
                Guid? targetId = root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("id", out var lookIdElement)
                    && lookIdElement.ValueKind == JsonValueKind.String
                    && Guid.TryParse(lookIdElement.GetString(), out var parsedLookId)
                    && parsedLookId != Guid.Empty
                    ? parsedLookId
                    : null;
                uint? targetLocalId = TryReadNumber(root, "localId", out var lookLocalIdValue) && lookLocalIdValue >= 0
                    ? (uint)lookLocalIdValue
                    : null;
                if (targetId is null && targetLocalId is null)
                {
                    throw new InvalidDataException("Pass id=<uuid> or localId=<uint> to look at an object.");
                }

                var lookScene = _viewModel.RenderScene.Capture();
                var target = targetId is { } objectId
                    ? lookScene.Objects.FirstOrDefault(worldObject => worldObject.Id == objectId)
                    : lookScene.Objects.FirstOrDefault(worldObject => worldObject.LocalId == targetLocalId!.Value);
                if (target is null)
                {
                    return JsonResponse(404, new
                    {
                        error = "No such object is in the scene.",
                        id = targetId,
                        localId = targetLocalId,
                    });
                }

                var lookObjectsByLocalId = new Dictionary<uint, WorldSceneObject>(lookScene.Objects.Count);
                foreach (var worldObject in lookScene.Objects)
                {
                    lookObjectsByLocalId[worldObject.LocalId] = worldObject;
                }

                var lookPosition = lookScene.AvatarAttachmentTransforms.TryGetValue(target.Id, out var posedTransform)
                    && Matrix4x4.Decompose(posedTransform, out _, out _, out var posedTranslation) == true
                    ? posedTranslation
                    : Vector3.Transform(Vector3.Zero, SecondLifeCoordinates.ResolveObjectTransform(target, lookObjectsByLocalId));
                // Avatars are rooted at their feet; aim at the chest/head instead.
                var lookFocus = target.Shape == WorldPrimitiveShape.Avatar
                    ? lookPosition + new Vector3(0, 0, 1.4f)
                    : lookPosition;
                await Dispatcher.UIThread.InvokeAsync(() => _viewportAccessor()?.FocusCameraAt(lookFocus));
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "look",
                    id = target.Id,
                    localId = target.LocalId,
                    shape = target.Shape.ToString(),
                    attachmentPoint = target.AttachmentPoint,
                    position = new[] { lookPosition.X, lookPosition.Y, lookPosition.Z },
                    focus = new[] { lookFocus.X, lookFocus.Y, lookFocus.Z },
                });
            }

            if (string.Equals(action, "touchObject", StringComparison.Ordinal) == true)
            {
                // Diagnostics: send the real touch (the click touch a script receives) to an object by
                // id or localId without picking it on screen, so an agent can drive gift boxes and
                // scripted click handlers to reach content that is not standing in the region.
                Guid? touchId = root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("id", out var touchIdElement)
                    && touchIdElement.ValueKind == JsonValueKind.String
                    && Guid.TryParse(touchIdElement.GetString(), out var parsedTouchId)
                    && parsedTouchId != Guid.Empty
                    ? parsedTouchId
                    : null;
                uint? touchLocalId = TryReadNumber(root, "localId", out var touchLocalValue) && touchLocalValue >= 0
                    ? (uint)touchLocalValue
                    : null;
                if (touchId is null && touchLocalId is null)
                {
                    throw new InvalidDataException("Pass id=<uuid> or localId=<uint> to touch an object.");
                }

                var touchScene = _viewModel.RenderScene.Capture();
                var touchTarget = touchId is { } objectId
                    ? touchScene.Objects.FirstOrDefault(worldObject => worldObject.Id == objectId)
                    : touchScene.Objects.FirstOrDefault(worldObject => worldObject.LocalId == touchLocalId!.Value);
                if (touchTarget is null)
                {
                    return JsonResponse(404, new
                    {
                        error = "No such object is in the scene.",
                        id = touchId,
                        localId = touchLocalId,
                    });
                }

                await Dispatcher.UIThread.InvokeAsync(
                    () => _viewModel.TouchObjectAsync(touchTarget.Id, $"object {touchTarget.LocalId}", announce: false));
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "touchObject",
                    id = touchTarget.Id,
                    localId = touchTarget.LocalId,
                    shape = touchTarget.Shape.ToString(),
                    position = new[] { touchTarget.Position.X, touchTarget.Position.Y, touchTarget.Position.Z },
                });
            }

            if (string.Equals(action, "sunTextureOverride", StringComparison.Ordinal) == true)
            {
                // Diagnostics: force the authored sun texture for A/B captures; omit or send a null
                // id to resume the frame's sun_id (usually null, so the procedural sun returns).
                Guid? textureId = null;
                if (root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("id", out var idElement)
                    && idElement.ValueKind == JsonValueKind.String
                    && Guid.TryParse(idElement.GetString(), out var parsedId)
                    && parsedId != Guid.Empty)
                {
                    textureId = parsedId;
                }

                await Dispatcher.UIThread.InvokeAsync(() => _viewModel.SetSunTextureOverride(textureId));
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "sunTextureOverride",
                    id = textureId,
                });
            }

            if (string.Equals(action, "clearSceneTextures", StringComparison.Ordinal) == true)
            {
                // Diagnostics: drop the scene's decoded textures and collect. The renderer re-requests
                // visible textures on the next frame, so read the heap immediately to attribute the
                // scene texture cache's share of the live heap.
                var cleared = _viewModel.RenderScene.ForgetAllTextures();
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "clearSceneTextures",
                    cleared,
                    heapBytes = GC.GetTotalMemory(forceFullCollection: false),
                    workingSetBytes = Environment.WorkingSet,
                    gc = CaptureGcInfo(),
                });
            }

            if (string.Equals(action, "clearAssetCaches", StringComparison.Ordinal) == true)
            {
                // Diagnostics: drop every decoded-asset cache and force a collection. The scene keeps
                // its own texture references, so this isolates the service caches from scene retention.
                var textures = _viewModel.WorldTextureAssets.ClearCache();
                var meshes = _viewModel.WorldGeometryAssets.ClearCache();
                var animations = _viewModel.WorldAnimations.ClearCache();
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "clearAssetCaches",
                    textures,
                    meshes,
                    animations,
                    heapBytes = GC.GetTotalMemory(forceFullCollection: false),
                    workingSetBytes = Environment.WorkingSet,
                    gc = CaptureGcInfo(),
                });
            }

            if (string.Equals(action, "clearTextureCache", StringComparison.Ordinal) == true)
            {
                // Diagnostics: drop the decoded-asset cache and force a collection. A heap that stays
                // high afterwards rules the decoded-texture pipeline out as the retention source.
                var cleared = _viewModel.WorldTextureAssets.ClearCache();
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "clearTextureCache",
                    cleared,
                    heapBytes = GC.GetTotalMemory(forceFullCollection: false),
                    workingSetBytes = Environment.WorkingSet,
                    gc = CaptureGcInfo(),
                });
            }

            if (string.Equals(action, "collectGarbage", StringComparison.Ordinal) == true)
            {
                // Agent-first memory debugging: a compacting full collection separates live retention
                // from large-object churn. Compare heapBytesBefore/After and gcAfter.generationSizes
                // ([gen0, gen1, gen2, LOH]) with /status.runtime.heapBytes; a heap that stays high
                // after this points at retained objects (caches, diagnostics, scene state), while a
                // large drop points at transient decode/mesh-build allocations and LOH fragmentation.
                var heapBefore = GC.GetTotalMemory(forceFullCollection: false);
                var workingSetBefore = Environment.WorkingSet;
                var gcBefore = CaptureGcInfo();
                // Drop garbage first, then force the large-object heap to compact. A background gen0
                // GC can consume a single CompactOnce request, so retry the compacting collection a
                // few times; otherwise the reported heap can include LOH free space and look like a
                // leak when it is churn.
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: false);
                GC.WaitForPendingFinalizers();
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                }

                return JsonResponse(200, new
                {
                    ok = true,
                    action = "collectGarbage",
                    heapBytesBefore = heapBefore,
                    heapBytesAfter = GC.GetTotalMemory(forceFullCollection: false),
                    workingSetBytesBefore = workingSetBefore,
                    workingSetBytesAfter = Environment.WorkingSet,
                    gcBefore,
                    gcAfter = CaptureGcInfo(),
                });
            }

            if (string.Equals(action, "resetPerformance", StringComparison.Ordinal) == true)
            {
                // AI-first benchmark window: reset the frame-timing samples, CPU stage averages, GPU
                // stage smoothing and the managed-allocation baseline, run the scenario, then read
                // /status.frameTiming/stagesAverage/runtime.window.
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    _viewportAccessor()?.ResetFrameTiming();
                    _viewModel.ResetObjectUpdateMetrics();
                });
                ResetPerformanceWindow();
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "resetPerformance",
                });
            }

            if (string.Equals(action, "benchmark", StringComparison.Ordinal) == true)
            {
                // AI-first benchmark: reset the measurement window, optionally orbit the camera for
                // the duration so the scene is exercised, and return the frame percentiles, CPU stage
                // averages, GPU stage timings and managed-allocation window in one request.
                var seconds = TryReadNumber(root, "seconds", out var secondsValue)
                    ? Math.Clamp(secondsValue, 1, 60)
                    : 5;
                var orbit = root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("orbit", out var orbitElement)
                    && orbitElement.ValueKind == JsonValueKind.True;
                WorldViewport? viewport = null;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    viewport = _viewportAccessor();
                    viewport?.ResetFrameTiming();
                });
                ResetPerformanceWindow();
                if (viewport is null)
                {
                    throw new HttpRequestException(503, "The 3D viewport is not available.");
                }

                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var steps = Math.Max(1, (int)Math.Round(seconds * 10));
                if (orbit)
                {
                    var stepRadians = (float)(Math.Tau / steps);
                    for (var step = 0; step < steps; step++)
                    {
                        await Task.Delay(100, cancellation.Token).ConfigureAwait(false);
                        await Dispatcher.UIThread.InvokeAsync(() => viewport.Camera?.Orbit(stepRadians, 0f));
                    }
                }
                else
                {
                    await Task.Delay(TimeSpan.FromSeconds(seconds), cancellation.Token).ConfigureAwait(false);
                }

                var sample = await Dispatcher.UIThread.InvokeAsync(() => new
                {
                    frameTiming = viewport.FrameTiming,
                    stagesAverage = viewport.StageAverages,
                    gpuStages = viewport.GpuStageTimings,
                    gpuStagesAverage = viewport.GpuStageAverages,
                });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "benchmark",
                    seconds,
                    orbit,
                    sample.frameTiming,
                    sample.stagesAverage,
                    sample.gpuStages,
                    sample.gpuStagesAverage,
                    allocationWindow = CapturePerformanceWindow(),
                });
            }

            if (string.Equals(action, "textureEntry", StringComparison.Ordinal) == true)
            {
                var objectId = Guid.Parse(ReadString(root, "objectId"));
                var client = _viewModel.Client ?? throw new HttpRequestException(503, "The viewer is not connected.");
                var snapshot = client.Objects.FindObserved(objectId);
                if (snapshot?.TextureEntry is not { Length: > 0 } textureEntry)
                {
                    return JsonResponse(404, new { error = "No texture entry observed for that object.", objectId });
                }

                var declaredFaces = snapshot.Properties?.TextureIds.Count ?? 0;
                var requestedFaces = TryReadNumber(root, "faces", out var facesValue) ? (int)facesValue : 0;
                var decodedFaceCount = requestedFaces > 0
                    ? requestedFaces
                    : declaredFaces > 0
                        ? declaredFaces
                        : 6;
                IReadOnlyList<ObjectSurfaceFace> decoded;
                try
                {
                    decoded = ObjectSurfaceCodec.DecodeTextureEntry(textureEntry, decodedFaceCount);
                }
                catch (Exception exception) when (exception is ObjectException or ArgumentException or InvalidOperationException)
                {
                    return JsonResponse(409, new
                    {
                        error = exception.Message,
                        objectId,
                        teLength = textureEntry.Length,
                        declaredFaces,
                        decodedFaceCount,
                    });
                }

                return JsonResponse(200, new
                {
                    ok = true,
                    objectId,
                    snapshot?.LocalId,
                    teLength = textureEntry.Length,
                    declaredFaces,
                    decodedFaceCount,
                    kind = snapshot?.Kind?.ToString(),
                    snapshot?.Pcode,
                    scale = snapshot?.Scale is { } scale ? new[] { scale.X, scale.Y, scale.Z } : null,
                    faces = decoded.Select((face, index) => new
                    {
                        index,
                        textureId = face.TextureId,
                        red = face.Red,
                        green = face.Green,
                        blue = face.Blue,
                        alpha = face.Alpha,
                        scaleS = face.ScaleS,
                        scaleT = face.ScaleT,
                        offsetS = face.OffsetS,
                        offsetT = face.OffsetT,
                        rotation = face.Rotation,
                        bump = face.Bumpmap,
                        shiny = face.Shiny,
                        fullbright = face.Fullbright,
                        glow = face.Glow,
                        materialId = face.MaterialId,
                        texGen = face.TexGen,
                    }).ToArray(),
                });
            }
            if (string.Equals(action, "objectFlags", StringComparison.Ordinal) == true)
            {
                var objectId = Guid.Parse(ReadString(root, "objectId"));
                var client = _viewModel.Client ?? throw new HttpRequestException(503, "The viewer is not connected.");
                var snapshot = client.Objects.FindObserved(objectId);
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

            if (string.Equals(action, "objectTransform", StringComparison.Ordinal) == true)
            {
                // Agent utility: sets a root's stored transform exactly through SetTransformsAsync. A worn
                // attachment root takes its attachment-relative offset/rotation (MAX_ATTACHMENT_DIST 3.5 m),
                // so a manipulator check can restore the original values after a drag. `position` [x,y,z],
                // `rotation` [x,y,z,w]; the response carries the confirmed snapshot.
                var transformClient = _viewModel.Client ?? throw new HttpRequestException(503, "The viewer is not connected.");
                if (Guid.TryParse(ReadString(root, "id", string.Empty), out var transformId) == false || transformId == Guid.Empty)
                {
                    throw new HttpRequestException(400, "objectTransform needs id.");
                }

                static float[]? ReadFloats(JsonElement element, string name, int count)
                {
                    if (element.TryGetProperty(name, out var array) == false || array.ValueKind != JsonValueKind.Array || array.GetArrayLength() != count)
                    {
                        return null;
                    }

                    var values = new float[count];
                    var index = 0;
                    foreach (var item in array.EnumerateArray())
                    {
                        values[index++] = item.GetSingle();
                    }

                    return values;
                }

                var transformPosition = ReadFloats(root, "position", 3) is { } p ? new Vector3(p[0], p[1], p[2]) : (Vector3?)null;
                var transformRotation = ReadFloats(root, "rotation", 4) is { } q ? Quaternion.Normalize(new Quaternion(q[0], q[1], q[2], q[3])) : (Quaternion?)null;
                if (transformPosition is null && transformRotation is null)
                {
                    throw new HttpRequestException(400, "objectTransform needs position [x,y,z] and/or rotation [x,y,z,w].");
                }

                var confirmedTransform = await transformClient.Objects.SetTransformsAsync(
                    [new ObjectBatchTransform(transformId, new ObjectTransform(transformPosition, transformRotation, null))],
                    token).ConfigureAwait(false);
                var transformed = confirmedTransform.Count > 0 ? confirmedTransform[0] : null;
                DiagnosticsHub.Record("object-transform", "Object transform set.", new
                {
                    id = transformId,
                    position = transformed?.Position is { } tp ? new[] { tp.X, tp.Y, tp.Z } : null,
                    rotation = transformed?.Rotation is { } tr ? new[] { tr.X, tr.Y, tr.Z, tr.W } : null,
                });
                return JsonResponse(200, new
                {
                    ok = transformed is not null,
                    action = "objectTransform",
                    id = transformId,
                    position = transformed?.Position is { } rp ? new[] { rp.X, rp.Y, rp.Z } : null,
                    rotation = transformed?.Rotation is { } rr ? new[] { rr.X, rr.Y, rr.Z, rr.W } : null,
                });
            }

            if (string.Equals(action, "objectLifecycle", StringComparison.Ordinal) == true)
            {
                // Agent utility for sandbox object checks: `op` attach (`point` AttachmentPoint name, default
                // Chest; wears a rezzed owned object), drop (worn root back to the ground), delete (to Trash,
                // without the menu's confirmation), take (into Objects; reports itemId) or wear (`id` is an inventory
                // item: attaches it from inventory, which starts its scripts as a login attachment would; scripts in an
                // object worn from no-script ground stay suspended). Pair with createObject to rez and clean up test objects.
                var lifecycleClient = _viewModel.Client ?? throw new HttpRequestException(503, "The viewer is not connected.");
                if (Guid.TryParse(ReadString(root, "id", string.Empty), out var lifecycleId) == false || lifecycleId == Guid.Empty)
                {
                    throw new HttpRequestException(400, "objectLifecycle needs id.");
                }

                var lifecycleOp = ReadString(root, "op", string.Empty);
                WorldObjectSnapshot? lifecycleResult = null;
                Guid? lifecycleItemId = null;
                switch (lifecycleOp)
                {
                    case "take":
                    {
                        // Takes the object into Objects and reports the new inventory item (the id absent before the take).
                        var objectsFolder = lifecycleClient.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.PreferredType == 6)
                            ?? throw new HttpRequestException(409, "No Objects folder.");
                        var before = (await lifecycleClient.Inventory.FetchFolderAsync(objectsFolder.Id, InventorySource.Personal, token).ConfigureAwait(false))
                            .Items.Select(item => item.Id).ToHashSet();
                        await lifecycleClient.Objects.DeRezAsync([lifecycleId], ObjectDeRezDestination.TakeIntoAgentInventory, cancellationToken: token).ConfigureAwait(false);
                        for (var attempt = 0; attempt < 30 && lifecycleItemId is null; attempt++)
                        {
                            await Task.Delay(500, token).ConfigureAwait(false);
                            var after = await lifecycleClient.Inventory.FetchFolderAsync(objectsFolder.Id, InventorySource.Personal, token).ConfigureAwait(false);
                            lifecycleItemId = after.Items.FirstOrDefault(item => before.Contains(item.Id) == false)?.Id;
                        }

                        break;
                    }

                    case "attach":
                        if (Enum.TryParse<AttachmentPoint>(ReadString(root, "point", nameof(AttachmentPoint.Chest)), ignoreCase: true, out var lifecyclePoint) == false)
                        {
                            throw new HttpRequestException(400, "Unknown attachment point.");
                        }

                        lifecycleResult = await lifecycleClient.Objects.AttachAsync(lifecycleId, lifecyclePoint, cancellationToken: token).ConfigureAwait(false);
                        break;
                    case "drop":
                        lifecycleResult = await lifecycleClient.Objects.DropAttachmentAsync(lifecycleId, token).ConfigureAwait(false);
                        break;
                    case "wear":
                        if (Enum.TryParse<AttachmentPoint>(ReadString(root, "point", nameof(AttachmentPoint.Chest)), ignoreCase: true, out var wearPoint) == false)
                        {
                            throw new HttpRequestException(400, "Unknown attachment point.");
                        }

                        await lifecycleClient.Appearance.AttachItemAsync(lifecycleId, wearPoint, add: true, token).ConfigureAwait(false);
                        lifecycleItemId = lifecycleId;
                        break;
                    case "delete":
                        await lifecycleClient.Objects.DeleteAsync(lifecycleId, token).ConfigureAwait(false);
                        break;
                    default:
                        throw new HttpRequestException(400, "objectLifecycle op must be attach, wear, drop, delete or take.");
                }

                DiagnosticsHub.Record("object-lifecycle", "Object lifecycle action.", new { id = lifecycleId, op = lifecycleOp, resultId = lifecycleResult?.Id, itemId = lifecycleItemId });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "objectLifecycle",
                    op = lifecycleOp,
                    id = lifecycleId,
                    resultId = lifecycleResult?.Id,
                    itemId = lifecycleItemId,
                    localId = lifecycleResult?.LocalId,
                    parentLocalId = lifecycleResult?.ParentLocalId,
                    position = lifecycleResult?.Position is { } lp ? new[] { lp.X, lp.Y, lp.Z } : null,
                });
            }

            if (string.Equals(action, "away", StringComparison.Ordinal) == true)
            {
                // Drives LLAgent::setAFK/clearAFK without waiting for the 300 s window-idle timer:
                // the AgentUpdate AWAY control plus the ANIM_AGENT_AWAY start/stop that makes other
                // viewers show the "(Away)" tag and slump pose. GET /animations shows the signaled set.
                var awayEnabled = ReadFlag(root, "enabled");
                await Dispatcher.UIThread.InvokeAsync(() => _viewModel.SetAwayAsync(awayEnabled));
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "away",
                    enabled = awayEnabled,
                });
            }

            // Animation control works without the 3D viewport being attached: it only queues
            // AgentAnimation updates, so an agent can drive content playback from the CLI.
            if (string.Equals(action, "playAnimation", StringComparison.Ordinal) == true)
            {
                var client = _viewModel.Client ?? throw new HttpRequestException(503, "The viewer is not connected.");
                if (Guid.TryParse(ReadString(root, "id", string.Empty), out var animationId) == false || animationId == Guid.Empty)
                {
                    throw new ArgumentException("playAnimation needs id=<animation-uuid>.");
                }

                var state = await client.Animations.StartAsync(animationId, token).ConfigureAwait(false);
                DiagnosticsHub.Record("animation", "Animation requested to play.", new { animationId });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "playAnimation",
                    id = animationId,
                    signaled = state.Animations.Count,
                });
            }

            if (string.Equals(action, "stopAnimation", StringComparison.Ordinal) == true)
            {
                var client = _viewModel.Client ?? throw new HttpRequestException(503, "The viewer is not connected.");
                if (Guid.TryParse(ReadString(root, "id", string.Empty), out var animationId) == false || animationId == Guid.Empty)
                {
                    throw new ArgumentException("stopAnimation needs id=<animation-uuid>.");
                }

                var state = await client.Animations.StopAsync(animationId, token).ConfigureAwait(false);
                DiagnosticsHub.Record("animation", "Animation requested to stop.", new { animationId });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = "stopAnimation",
                    id = animationId,
                    signaled = state.Animations.Count,
                });
            }

            if (string.Equals(action, "stopAllAnimations", StringComparison.Ordinal) == true)
            {
                var client = _viewModel.Client ?? throw new HttpRequestException(503, "The viewer is not connected.");
                await client.Animations.StopAllAsync(revokePermissions: false, token).ConfigureAwait(false);
                DiagnosticsHub.Record("animation", "All animations requested to stop.", new { });
                return JsonResponse(200, new { ok = true, action = "stopAllAnimations" });
            }

            var result = await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var viewport = _viewportAccessor();
                if (action is "selectWorld" or "selectChat")
                {
                    _selectCenterTab(action == "selectWorld" ? "world" : "chat");
                    viewport = _viewportAccessor();
                }
                else if (viewport is null && action is not ("gestureRefresh" or "gesture" or "gestureKey" or "sendChat" or "spawnEffect"))
                {
                    throw new HttpRequestException(503, "The 3D viewport is not available.");
                }

                WorldViewport RequireViewport()
                {
                    return viewport ?? throw new HttpRequestException(503, "The 3D viewport is not available.");
                }

                Guid? avatarPickId = null;
                object? hitTestResult = null;
                object? gestureResult = null;
                object? keyResult = null;
                object? chatResult = null;
                object? effectResult = null;
                object? selectionResult = null;
                object? motionStateResult = null;
                object? beaconResult = null;
                object? beaconCategoryResult = null;
                object? permissionResult = null;
                object? saleResult = null;
                switch (action)
                {
                    case "selectWorld":
                    case "selectChat":
                        break;
                    case "showBeacons":
                        // Opens the official Beacons floater-style window; its category toggles drive
                        // the debug beacon overlay. Pair with beaconCategories for headless control.
                        _viewModel.RequestBeaconsWindow();
                        break;
                    case "showObjectProperties":
                    {
                        // Opens the in-world Object properties window (permissions, sale, flags) for
                        // an observed object without going through the right-click menu.
                        if (Guid.TryParse(ReadString(root, "id"), out var propertiesObjectId) == false
                            || propertiesObjectId == Guid.Empty)
                        {
                            throw new HttpRequestException(400, "showObjectProperties needs an object id.");
                        }

                        _viewModel.RequestObjectProperties(
                            propertiesObjectId,
                            _viewModel.ResolveObjectDisplayName(propertiesObjectId));
                        break;
                    }
                    case "setObjectPermission":
                    {
                        // Agent write path for the object-permission checkboxes: field = owner, group,
                        // everyone or nextOwner; permissions = comma-separated move/copy/modify/transfer;
                        // enabled defaults to true.
                        if (Guid.TryParse(ReadString(root, "id"), out var permissionObjectId) == false
                            || permissionObjectId == Guid.Empty)
                        {
                            throw new HttpRequestException(400, "setObjectPermission needs an object id.");
                        }

                        if (Enum.TryParse<ObjectPermissionField>(
                                ReadString(root, "field"),
                                ignoreCase: true,
                                out var permissionField) == false)
                        {
                            throw new HttpRequestException(400, "field must be owner, group, everyone or nextOwner.");
                        }

                        var permissionMask = ObjectPermissionBits.None;
                        foreach (var token in ReadString(root, "permissions").Split(
                            ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            if (Enum.TryParse<ObjectPermissionBits>(token, ignoreCase: true, out var permission) == false
                                || permission == ObjectPermissionBits.None)
                            {
                                throw new HttpRequestException(400, $"Unknown permission '{token}'.");
                            }

                            permissionMask |= permission;
                        }

                        if (permissionMask == ObjectPermissionBits.None)
                        {
                            throw new HttpRequestException(400, "permissions must name move, copy, modify or transfer.");
                        }

                        var permissionEnabled = root.TryGetProperty("enabled", out _) ? ReadFlag(root, "enabled") : true;
                        var permissionOutcome = await _viewModel.ApplyObjectPermissionAsync(
                            permissionObjectId,
                            permissionField,
                            permissionMask,
                            permissionEnabled);
                        permissionResult = new
                        {
                            updated = permissionOutcome.Success,
                            field = permissionField.ToString(),
                            permissions = permissionMask.ToString(),
                            enabled = permissionEnabled,
                            error = permissionOutcome.Error,
                        };
                        break;
                    }
                    case "setObjectSale":
                    {
                        // ObjectSaleInfo write: type = notForSale/original/copy/contents, price >= 0.
                        // The library requires self-ownership, modify and a root object.
                        if (Guid.TryParse(ReadString(root, "id"), out var saleObjectId) == false
                            || saleObjectId == Guid.Empty)
                        {
                            throw new HttpRequestException(400, "setObjectSale needs an object id.");
                        }

                        if (Enum.TryParse<ObjectSaleType>(
                                ReadString(root, "type"),
                                ignoreCase: true,
                                out var saleType) == false)
                        {
                            throw new HttpRequestException(400, "type must be notForSale, original, copy or contents.");
                        }

                        var salePrice = TryReadNumber(root, "price", out var salePriceValue)
                            ? (int)Math.Clamp(salePriceValue, 0, int.MaxValue)
                            : 0;
                        var saleOutcome = await _viewModel.ApplyObjectSaleAsync(
                            saleObjectId,
                            new ObjectSale(saleType, salePrice));
                        saleResult = new
                        {
                            updated = saleOutcome.Success,
                            type = saleType.ToString(),
                            price = salePrice,
                            error = saleOutcome.Error,
                        };
                        break;
                    }
                    case "select":
                    {
                        // Object selection without a pointer pick: {id} or {ids:[...]}, add:true extends
                        // the selection like Shift+click, clear:true deselects everything. Agents use this
                        // to build multi-object selections and exercise the combined/separate take menus.
                        var selectViewport = RequireViewport();
                        if (root.TryGetProperty("clear", out var selectClear)
                            && selectClear.ValueKind == JsonValueKind.True)
                        {
                            selectViewport.ClearSelection();
                            selectionResult = new { cleared = true };
                            break;
                        }

                        var selectIds = new List<Guid>();
                        if (root.TryGetProperty("ids", out var selectIdsProperty))
                        {
                            if (selectIdsProperty.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var idElement in selectIdsProperty.EnumerateArray())
                                {
                                    if (idElement.ValueKind == JsonValueKind.String
                                        && Guid.TryParse(idElement.GetString(), out var parsedArrayId))
                                    {
                                        selectIds.Add(parsedArrayId);
                                    }
                                }
                            }
                            else if (selectIdsProperty.ValueKind == JsonValueKind.String
                                && selectIdsProperty.GetString() is { } idText)
                            {
                                foreach (var part in idText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                                {
                                    if (Guid.TryParse(part, out var parsedTextId))
                                    {
                                        selectIds.Add(parsedTextId);
                                    }
                                }
                            }
                        }
                        else if (root.TryGetProperty("id", out _)
                            && Guid.TryParse(ReadString(root, "id"), out var selectId))
                        {
                            selectIds.Add(selectId);
                        }

                        if (selectIds.Count == 0)
                        {
                            throw new HttpRequestException(400, "select needs an id or ids array.");
                        }

                        var extendSelection = root.TryGetProperty("add", out var selectAdd)
                            && selectAdd.ValueKind == JsonValueKind.True;
                        var missing = new List<Guid>();
                        var extendNext = extendSelection;
                        foreach (var id in selectIds.Distinct())
                        {
                            if (selectViewport.SelectObject(id, extendNext))
                            {
                                // After the first successful selection, additional ids extend the set
                                // (add:true toggles each, add:false replaces once then accumulates).
                                extendNext = true;
                            }
                            else
                            {
                                missing.Add(id);
                            }
                        }

                        selectionResult = new
                        {
                            selectedObjectIds = selectViewport.SelectedRootIds,
                            selectionRootCount = selectViewport.SelectedRootCount,
                            focusedObjectId = selectViewport.SelectedObjectId,
                            missing,
                        };
                        break;
                    }
                    case "objectMotion":
                    {
                        // Diagnostics: give a scene object simulator-style motion so the viewer-side
                        // interpolation (LLViewerObject::idleUpdate) is testable offline. Components
                        // vx/vy/vz, ax/ay/az and wx/wy/wz are region-space; omitted groups keep the
                        // object's current values.
                        var motionViewport = RequireViewport();
                        var motionId = Guid.Empty;
                        if (root.TryGetProperty("id", out var motionIdProperty)
                            && motionIdProperty.ValueKind == JsonValueKind.String)
                        {
                            Guid.TryParse(motionIdProperty.GetString(), out motionId);
                        }

                        if (motionId == Guid.Empty)
                        {
                            motionId = motionViewport.SelectedObjectId ?? Guid.Empty;
                        }

                        var velocity = ReadOptionalVector(root, "vx", "vy", "vz");
                        var acceleration = ReadOptionalVector(root, "ax", "ay", "az");
                        var angularVelocity = ReadOptionalVector(root, "wx", "wy", "wz");
                        if (motionViewport.SetObjectMotion(motionId, velocity, acceleration, angularVelocity) == false)
                        {
                            throw new HttpRequestException(409, "objectMotion needs an observed object id (or a current selection).");
                        }

                        break;
                    }
                    case "objectState":
                    {
                        // Read back a render-scene object's live motion state (server fields plus the
                        // viewer-side interpolation bookkeeping), for motion/dead-reckoning debugging.
                        var stateId = Guid.Empty;
                        if (root.TryGetProperty("id", out var stateIdProperty)
                            && stateIdProperty.ValueKind == JsonValueKind.String)
                        {
                            Guid.TryParse(stateIdProperty.GetString(), out stateId);
                        }

                        if (stateId == Guid.Empty)
                        {
                            stateId = RequireViewport().SelectedObjectId ?? Guid.Empty;
                        }

                        var scene = _viewModel.RenderScene;
                        if (stateId == Guid.Empty || scene.TryGetObject(stateId, out var stateObject) == false || stateObject is null)
                        {
                            throw new HttpRequestException(404, "objectState needs an observed object id (or a current selection).");
                        }

                        var motionAge = stateObject.MotionTimestamp == 0
                            ? (double?)null
                            : Stopwatch.GetElapsedTime(stateObject.MotionTimestamp).TotalSeconds;
                        motionStateResult = new
                        {
                            id = stateObject.Id,
                            isMoving = stateObject.IsMoving,
                            position = new[] { stateObject.Position.X, stateObject.Position.Y, stateObject.Position.Z },
                            rotation = new[] { stateObject.Rotation.X, stateObject.Rotation.Y, stateObject.Rotation.Z, stateObject.Rotation.W },
                            velocity = new[] { stateObject.Velocity.X, stateObject.Velocity.Y, stateObject.Velocity.Z },
                            acceleration = new[] { stateObject.Acceleration.X, stateObject.Acceleration.Y, stateObject.Acceleration.Z },
                            angularVelocity = new[] { stateObject.AngularVelocity.X, stateObject.AngularVelocity.Y, stateObject.AngularVelocity.Z },
                            motionAgeSeconds = motionAge,
                            sceneRevision = scene.Revision,
                            movingInterpolatedObjects = RequireViewport().MovingInterpolatedObjects,
                        };
                        break;
                    }
                    case "hitTest":
                        // Which control does Avalonia's hit testing return for a viewport-relative point?
                        // Missing pointer diagnostics while clicks still reach the window usually means the
                        // viewport itself is not hit testable; this answers that directly.
                        var hitTestViewport = RequireViewport();
                        var probe = new Point(ReadNumber(root, "x"), ReadNumber(root, "y"));
                        var topLevel = TopLevel.GetTopLevel(hitTestViewport);
                        var topLevelPoint = topLevel is null ? null : hitTestViewport.TranslatePoint(probe, topLevel);
                        var hit = topLevel is not null && topLevelPoint is { } translatedPoint
                            ? topLevel.InputHitTest(translatedPoint)
                            : null;
                        var selfHit = hitTestViewport.InputHitTest(probe);
                        var viewportOrigin = topLevel is null
                            ? null
                            : hitTestViewport.TranslatePoint(new Point(0, 0), topLevel);
                        hitTestResult = new
                        {
                            viewportIsHitTestVisible = hitTestViewport.IsHitTestVisible,
                            viewportIsEnabled = hitTestViewport.IsEnabled,
                            viewportIsVisible = hitTestViewport.IsVisible,
                            viewportWidth = hitTestViewport.Bounds.Width,
                            viewportHeight = hitTestViewport.Bounds.Height,
                            viewportOrigin = viewportOrigin is { } originPosition
                                ? new { x = originPosition.X, y = originPosition.Y }
                                : null,
                            viewportParent = hitTestViewport.GetVisualParent()?.GetType().Name,
                            viewportTransformToTop = topLevel is null
                                ? null
                                : hitTestViewport.TransformToVisual(topLevel)?.ToString(),
                            selfHitType = selfHit?.GetType().Name,
                            selfHitIsViewport = ReferenceEquals(selfHit, hitTestViewport),
                            translated = topLevelPoint is { } translatedPosition
                                ? new { x = translatedPosition.X, y = translatedPosition.Y }
                                : null,
                            hitType = hit?.GetType().Name,
                            hitName = (hit as Control)?.Name,
                            hitIsViewport = ReferenceEquals(hit, hitTestViewport),
                            ancestors = hit is Visual hitVisual
                                ? hitVisual.GetVisualAncestors().Take(10).Select(ancestor => ancestor.GetType().Name).ToArray()
                                : null,
                            visualsAtPoint = topLevel is not null && topLevelPoint is { } visualsPoint
                                ? topLevel.GetVisualsAt(visualsPoint).Take(12).Select(visual => visual.GetType().Name).ToArray()
                                : null,
                        };
                        break;
                    case "press":
                    {
                        // clickCount 2 replays the second click of a double click, so the walk_to/
                        // teleport_to binding (WorldDoubleClickAction) is testable without the OS.
                        var clickCount = 1;
                        if (root.TryGetProperty("clickCount", out var clickCountProperty)
                            && clickCountProperty.ValueKind == JsonValueKind.Number
                            && clickCountProperty.TryGetInt32(out var parsedClickCount))
                        {
                            clickCount = Math.Clamp(parsedClickCount, 1, 3);
                        }

                        RequireViewport().InjectPointerPressed(
                            ReadNumber(root, "x"),
                            ReadNumber(root, "y"),
                            ReadString(root, "button", "left"),
                            ReadCameraModifiers(root),
                            clickCount);
                        break;
                    }
                    case "key":
                    {
                        // Raises a real Avalonia key event through the window's tunnel handlers, so the
                        // World tab's key bindings (movement, flycam, mouselook, gesture keys, the numpad
                        // divide start_gesture) are testable without OS input. "key" takes an Avalonia Key
                        // name ("W", "F12", "D1", "OemMinus", "PageUp"); "down" defaults to true.
                        var keyText = ReadString(root, "key");
                        if (Enum.TryParse<Key>(keyText, ignoreCase: true, out var injectedKey) == false
                            || injectedKey == Key.None)
                        {
                            throw new ArgumentException($"Unknown Avalonia key '{keyText}'.");
                        }

                        var keyDown = root.TryGetProperty("down", out var downProperty) == false
                            || downProperty.ValueKind != JsonValueKind.False;
                        var keyViewport = RequireViewport();
                        // Use the window accessor: the World viewport is unattached while the Chat tab
                        // is selected, which made TopLevel.GetTopLevel(viewport) return null.
                        var keyWindow = GetUiTopLevel()
                            ?? throw new InvalidOperationException("The window is not available.");
                        // Optional event source: sourceId (automation id/x:Name) or sourceName
                        // (automation name contains) targets a control such as MessageComposer; the
                        // default remains the world viewport. The event is raised on the window, so
                        // window tunnel handlers (composer Enter, world keys) are exercised.
                        Visual keySource = keyViewport;
                        if (root.TryGetProperty("sourceId", out _) || root.TryGetProperty("sourceName", out _))
                        {
                            var sourceId = root.TryGetProperty("sourceId", out _) ? ReadString(root, "sourceId") : null;
                            var sourceName = root.TryGetProperty("sourceName", out _) ? ReadString(root, "sourceName") : null;
                            // Already on the Avalonia UI thread inside this dispatcher callback.
                            var sourceControl = FindUiControl(sourceId, sourceName);
                            keySource = sourceControl
                                ?? throw new HttpRequestException(400, "No control matched sourceId/sourceName.");
                        }
                        var keyEvent = new KeyEventArgs
                        {
                            RoutedEvent = keyDown ? InputElement.KeyDownEvent : InputElement.KeyUpEvent,
                            Key = injectedKey,
                            KeyModifiers = ReadCameraModifiers(root),
                            Source = keySource,
                        };
                        // Raise on the source, not the window: the route then runs the window's tunnel
                        // handlers first and the source control's own KeyDown handlers after, which is
                        // how a real focused control receives a key. Raising on the window alone never
                        // reached e.g. the world chat bar's Enter-to-send handler. A detached source
                        // (World viewport while the Chat tab is selected) falls back to the window.
                        if (keySource is Visual keyVisual
                            && keyVisual is Interactive keyInteractive
                            && TopLevel.GetTopLevel(keyVisual) is not null)
                        {
                            keyInteractive.RaiseEvent(keyEvent);
                        }
                        else
                        {
                            keyWindow.RaiseEvent(keyEvent);
                        }

                        keyResult = new
                        {
                            key = injectedKey.ToString(),
                            down = keyDown,
                            modifiers = keyEvent.KeyModifiers.ToString(),
                            handled = keyEvent.Handled,
                            source = keySource is Control control ? control.GetType().Name : keySource.GetType().Name,
                            sourceId = keySource is Control keyControl
                                ? (object?)(AutomationProperties.GetAutomationId(keyControl) ?? keyControl.Name)
                                : null,
                        };
                        break;
                    }
                    case "doubleClickAction":
                        // 0 none (official default), 1 walk to the clicked point, 2 teleport to it;
                        // mirrors the walk_to/teleport_to bindings in the official Move preferences.
                        _viewModel.WorldDoubleClickAction = (int)ReadNumber(root, "mode");
                        break;
                    case "recaptureProbes":
                        // Forces the reflection-probe cubemaps to recapture in the current (possibly
                        // frozen) frame state; poll frameLoop.probeCapturesPending for completion.
                        RequireViewport().RecaptureReflectionProbes();
                        break;
                    case "navigateMarker":
                        // Shows the walk_to destination dot (LLHUDEffectBlob parameters) at a region-space
                        // point without a double click, or clears it with {"clear":true}. The fade uses
                        // the render clock, so freezeTime pins its phase for deterministic captures.
                        if (root.TryGetProperty("clear", out var navigateClear) == true
                            && navigateClear.ValueKind == JsonValueKind.True)
                        {
                            RequireViewport().ClearNavigateMarker();
                        }
                        else
                        {
                            RequireViewport().ShowNavigateMarkerForDiagnostics(new Vector3(
                                (float)ReadNumber(root, "x"),
                                (float)ReadNumber(root, "y"),
                                (float)ReadNumber(root, "z")));
                        }

                        break;
                    case "move":
                        RequireViewport().InjectPointerMoved(ReadNumber(root, "x"), ReadNumber(root, "y"), ReadCameraModifiers(root));
                        break;
                    case "rectSelect":
                    {
                        // Build-mode rectangle drag without OS input: real mouse motion can overwrite
                        // an injected drag, so both corners and the commit decision are explicit.
                        var rectCommit = root.TryGetProperty("commit", out var rectCommitProperty) == false
                            || rectCommitProperty.ValueKind != JsonValueKind.False;
                        RequireViewport().InjectRectangleSelection(
                            ReadNumber(root, "x1"),
                            ReadNumber(root, "y1"),
                            ReadNumber(root, "x2"),
                            ReadNumber(root, "y2"),
                            ReadCameraModifiers(root),
                            rectCommit);
                        break;
                    }
                    case "release":
                    {
                        // Optional x/y pin the release point for an injected drag; without them the
                        // last pointer position is used.
                        var releaseX = TryReadNumber(root, "x", out var parsedReleaseX) ? parsedReleaseX : double.NaN;
                        var releaseY = TryReadNumber(root, "y", out var parsedReleaseY) ? parsedReleaseY : double.NaN;
                        RequireViewport().InjectPointerReleased(
                            ReadString(root, "button", "left").Equals("right", StringComparison.OrdinalIgnoreCase)
                                ? MouseButton.Right
                                : MouseButton.Left,
                            ReadCameraModifiers(root),
                            double.IsFinite(releaseX) && double.IsFinite(releaseY) ? releaseX : null,
                            double.IsFinite(releaseX) && double.IsFinite(releaseY) ? releaseY : null);
                        break;
                    }
                    case "wheel":
                        RequireViewport().InjectWheel(ReadNumber(root, "deltaY"));
                        break;
                    case "orbit":
                        RequireViewport().Camera?.Orbit((float)ReadNumber(root, "yaw"), (float)ReadNumber(root, "pitch"));
                        break;
                    case "zoom":
                        RequireViewport().Camera?.Zoom((float)ReadNumber(root, "amount"));
                        break;
                    case "fieldOfView":
                    {
                        // View.ZoomIn/ZoomOut/ZoomDefault semantics without going through the keyboard:
                        // degrees sets the main camera angle, flycamDegrees sets the free camera angle,
                        // multiplier scales the main angle, and reset restores 60 degrees.
                        var fovViewport = RequireViewport();
                        if (TryReadNumber(root, "degrees", out var fovDegrees))
                        {
                            fovViewport.SetFieldOfViewDegrees((float)fovDegrees);
                        }
                        else if (TryReadNumber(root, "flycamDegrees", out var flycamFovDegrees))
                        {
                            fovViewport.SetFlycamFieldOfViewDegrees((float)flycamFovDegrees);
                        }
                        else if (TryReadNumber(root, "multiplier", out var fovMultiplier))
                        {
                            fovViewport.ZoomFieldOfView((float)fovMultiplier);
                        }
                        else if (ReadFlag(root, "reset"))
                        {
                            fovViewport.ResetFieldOfView();
                        }
                        else
                        {
                            throw new ArgumentException(
                                "Pass \"degrees\", \"flycamDegrees\", \"multiplier\" or \"reset\":true.");
                        }

                        break;
                    }
                    case "resetCamera":
                        RequireViewport().Camera?.ResetView();
                        break;
                    case "activateWindow":
                    {
                        // The viewer presents at 4 FPS while its window is inactive, so live frame-rate
                        // measurements and UI-focus behaviour need a way to bring it to the foreground.
                        if (global::Avalonia.Controls.TopLevel.GetTopLevel(RequireViewport()) is global::Avalonia.Controls.Window activeWindow)
                        {
                            activeWindow.Activate();
                        }

                        break;
                    }
                    case "focusCamera":
                        // The camera works in region coordinates (the same space as its status eye/focus),
                        // so this frames a peer avatar without driving the UI.
                        RequireViewport().FocusCameraAt(new Vector3(
                            (float)ReadNumber(root, "x"),
                            (float)ReadNumber(root, "y"),
                            (float)ReadNumber(root, "z")));
                        break;
                    case "zoomObject":
                        // final_click_action's Zoom on an object id: frames its bounding box at the
                        // official distance (LLToolPie CLICK_ACTION_ZOOM). The object must be in the scene.
                        RequireViewport().FrameObjectAt(Guid.Parse(ReadString(root, "id")), Vector3.Zero);
                        break;
                    case "cameraPose":
                        // Diagnostics: explicit region-space eye and focus for repeatable captures from
                        // viewpoints the avatar-follow camera cannot reach.
                        RequireViewport().SetCameraPose(
                            new Vector3(
                                (float)ReadNumber(root, "eyeX"),
                                (float)ReadNumber(root, "eyeY"),
                                (float)ReadNumber(root, "eyeZ")),
                            new Vector3(
                                (float)ReadNumber(root, "focusX"),
                                (float)ReadNumber(root, "focusY"),
                                (float)ReadNumber(root, "focusZ")));
                        break;
                    case "pickAvatar":
                        avatarPickId = RequireViewport().TryPickAvatarAt(
                            ReadNumber(root, "x"),
                            ReadNumber(root, "y"),
                            out var pickedAvatarId) == true
                            ? pickedAvatarId
                            : null;
                        break;
                    case "beacon":
                    {
                        // Debug beacon overlay (LLViewerObjectList::addDebugBeacon): a position in
                        // region-local coordinates or an observed object id, an optional label and
                        // colour, and an expiry. clear:true removes every beacon.
                        var beaconViewport = RequireViewport();
                        if (ReadFlag(root, "clear") == true)
                        {
                            beaconViewport.ClearDebugBeacons(WorldDebugBeaconSource.Manual);
                            beaconResult = new { cleared = true, count = 0 };
                            break;
                        }

                        Vector3 beaconPosition;
                        if (Guid.TryParse(ReadString(root, "objectId", string.Empty), out var beaconObjectId)
                            && beaconObjectId != Guid.Empty)
                        {
                            var observed = _viewModel.Client?.Objects.GetObserved()
                                .FirstOrDefault(candidate => candidate.Id == beaconObjectId)
                                ?? throw new HttpRequestException(400, "The object is not observed.");
                            if (observed.AttachmentState is > 0 || observed.Position is not { } observedPosition)
                            {
                                throw new HttpRequestException(400, "The object has no region position (attachments are avatar-local).");
                            }

                            beaconPosition = observedPosition;
                        }
                        else
                        {
                            if (TryReadNumber(root, "x", out var beaconX) == false
                                || TryReadNumber(root, "y", out var beaconY) == false
                                || TryReadNumber(root, "z", out var beaconZ) == false)
                            {
                                throw new HttpRequestException(400, "beacon needs x, y and z, or objectId.");
                            }

                            beaconPosition = new Vector3((float)beaconX, (float)beaconY, (float)beaconZ);
                        }

                        var beaconLabel = ReadString(root, "label", string.Empty);
                        var beaconColor = new Vector4(1f, 0.2f, 0.2f, 1f);
                        if (root.TryGetProperty("color", out _))
                        {
                            if (TryParseBeaconColor(ReadString(root, "color", string.Empty), out var parsedColor) == false)
                            {
                                throw new HttpRequestException(400, "color must be RRGGBB or RRGGBBAA hex.");
                            }

                            beaconColor = parsedColor;
                        }

                        var beaconTextColor = new Vector4(1f, 1f, 1f, 1f);
                        if (root.TryGetProperty("textColor", out _))
                        {
                            if (TryParseBeaconColor(ReadString(root, "textColor", string.Empty), out var parsedTextColor) == false)
                            {
                                throw new HttpRequestException(400, "textColor must be RRGGBB or RRGGBBAA hex.");
                            }

                            beaconTextColor = parsedTextColor;
                        }

                        var beaconWidth = TryReadNumber(root, "width", out var beaconWidthValue)
                            ? (float)Math.Clamp(beaconWidthValue, 1, 32)
                            : 6f;
                        var beaconSeconds = TryReadNumber(root, "seconds", out var beaconSecondsValue)
                            ? (float)beaconSecondsValue
                            : 30f;
                        beaconViewport.AddDebugBeacon(
                            new WorldDebugBeacon
                            {
                                Position = beaconPosition,
                                Label = beaconLabel,
                                Color = beaconColor,
                                TextColor = beaconTextColor,
                                WidthPixels = beaconWidth,
                            },
                            beaconSeconds);
                        beaconResult = new
                        {
                            count = beaconViewport.DebugBeaconCount,
                            x = beaconPosition.X,
                            y = beaconPosition.Y,
                            z = beaconPosition.Z,
                            label = beaconLabel,
                            width = beaconWidth,
                            seconds = beaconSeconds,
                        };
                        break;
                    }
                    case "beaconCategories":
                    {
                        // Beacons-window categories without the UI. Omitted fields keep the current
                        // value; clear:true disables the master switch. The world tick rescans the
                        // observed set once per second while a category is enabled.
                        var current = _viewModel.BeaconOptions;
                        var categories = new WorldBeaconOptions(
                            Enabled: ReadFlag(root, "clear") ? false
                                : root.TryGetProperty("enabled", out _) ? ReadFlag(root, "enabled") : current.Enabled,
                            Physical: root.TryGetProperty("physical", out _) ? ReadFlag(root, "physical") : current.Physical,
                            Scripted: root.TryGetProperty("scripted", out _) ? ReadFlag(root, "scripted") : current.Scripted,
                            ScriptedTouch: root.TryGetProperty("touch", out _) ? ReadFlag(root, "touch") : current.ScriptedTouch,
                            Sound: root.TryGetProperty("sound", out _) ? ReadFlag(root, "sound") : current.Sound,
                            Particles: root.TryGetProperty("particles", out _) ? ReadFlag(root, "particles") : current.Particles,
                            Media: root.TryGetProperty("media", out _) ? ReadFlag(root, "media") : current.Media,
                            WidthPixels: TryReadNumber(root, "width", out var beaconCategoryWidth)
                                ? (float)beaconCategoryWidth
                                : current.WidthPixels,
                            Highlights: root.TryGetProperty("highlights", out _) ? ReadFlag(root, "highlights") : current.Highlights);
                        _viewModel.SetBeaconOptions(categories);
                        var categoryBeacons = _viewModel.CategoryBeacons;
                        beaconCategoryResult = new
                        {
                            enabled = _viewModel.BeaconOptions.Enabled,
                            physical = _viewModel.BeaconOptions.Physical,
                            scripted = _viewModel.BeaconOptions.Scripted,
                            touch = _viewModel.BeaconOptions.ScriptedTouch,
                            sound = _viewModel.BeaconOptions.Sound,
                            particles = _viewModel.BeaconOptions.Particles,
                            media = _viewModel.BeaconOptions.Media,
                            width = _viewModel.BeaconOptions.WidthPixels,
                            highlights = _viewModel.BeaconOptions.Highlights,
                            highlightObjects = RequireViewport().CategoryHighlightObjectCount,
                            highlightIndices = RequireViewport().CategoryHighlightIndexCount,
                            count = categoryBeacons.Count,
                            viewportBeaconCount = RequireViewport().DebugBeaconCount,
                            beacons = categoryBeacons.Take(32).Select(beacon => new
                            {
                                x = beacon.Position.X,
                                y = beacon.Position.Y,
                                z = beacon.Position.Z,
                                color = new[] { beacon.Color.X, beacon.Color.Y, beacon.Color.Z, beacon.Color.W },
                            }).ToArray(),
                        };
                        break;
                    }
                    case "pointShadows":
                        var pointShadowsEnabled = root.TryGetProperty("enabled", out var enabledProperty) == true
                            && enabledProperty.ValueKind == JsonValueKind.True;
                        RequireViewport().SetPointShadowsEnabled(pointShadowsEnabled);
                        break;
                    case "spotShadows":
                        var spotShadowsEnabled = root.TryGetProperty("enabled", out var spotEnabledProperty) == true
                            && spotEnabledProperty.ValueKind == JsonValueKind.True;
                        RequireViewport().SetSpotShadowsEnabled(spotShadowsEnabled);
                        break;
                    case "directionalShadows":
                        var directionalShadowsEnabled = root.TryGetProperty("enabled", out var directionalProperty) == true
                            && directionalProperty.ValueKind == JsonValueKind.True;
                        RequireViewport().SetDirectionalShadowsEnabled(directionalShadowsEnabled);
                        break;
                    case "shadowDebug":
                        // White = lit by the sun, black = shadowed by the directional cascades.
                        RequireViewport().SetShadowDebugEnabled(ReadFlag(root, "enabled"));
                        break;
                    case "avatarLod":
                        // System avatar mesh LOD (SecondLifeAvatarLod); off pins every avatar to full detail for an A/B.
                        _viewModel.SetAvatarLodEnabled(ReadFlag(root, "enabled"));
                        DiagnosticsHub.Record("avatarLod", "Avatar mesh LOD toggled.", new { enabled = ReadFlag(root, "enabled") });
                        break;
                    case "idleMotions":
                        // LLBodyNoiseMotion/LLBreatheMotionRot (SecondLifeIdleMotions); off for an A/B. "stand" toggles
                        // LLKeyframeStandMotion foot planting (SecondLifeStandMotion) on its own.
                        if (root.TryGetProperty("enabled", out _) == true)
                        {
                            _viewModel.SetIdleMotionsEnabled(ReadFlag(root, "enabled"));
                        }

                        if (root.TryGetProperty("stand", out _) == true)
                        {
                            _viewModel.SetStandMotionEnabled(ReadFlag(root, "stand"));
                        }

                        DiagnosticsHub.Record("idleMotions", "Idle body noise/breathe/stand toggled.", new
                        {
                            enabled = _viewModel.IdleMotionsEnabled,
                            stand = _viewModel.StandMotionEnabled,
                        });
                        break;
                    case "terrainDebug":
                        var terrainDebugEnabled = root.TryGetProperty("enabled", out var terrainDebugProperty) == true
                            && terrainDebugProperty.ValueKind == JsonValueKind.True;
                        RequireViewport().SetTerrainDebugEnabled(terrainDebugEnabled);
                        break;
                    case "debugView":
                        // Render override for the main shader: 1 = world-space normals, 2 = unlit base
                        // texture colour, 3 = early-out after the base sample (shading-cost A/B), 0 = normal
                        // shading. Useful for winding/normal-map/tint audits.
                        RequireViewport().DebugView = (int)ReadNumber(root, "mode");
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
                    case "hud":
                        // Hide the worn HUD overlay for world captures (the fixture's checker HUD covers
                        // the screen centre, which blocks distant foliage/geometry checks).
                        // Through the view model so the menu check and the Alt+Shift+H toggle agree.
                        _viewModel.WorldShowHudAttachments = root.TryGetProperty("enabled", out var hudProperty) == true
                            && hudProperty.ValueKind == JsonValueKind.True;
                        break;
                    case "hudOnly":
                    {
                        // The saved HUD-only World view (Preferences > World): enabled=true/false switches it through
                        // the view model, the same path as the menu and Preferences. Records the mode and how many
                        // objects had their assets skipped.
                        if (root.TryGetProperty("enabled", out var hudOnlyProperty) == true)
                        {
                            _viewModel.WorldHudOnly = hudOnlyProperty.ValueKind == JsonValueKind.True;
                        }

                        DiagnosticsHub.Record("hud-only", "HUD-only World view state.", _viewModel.HudOnlyDiagnostics);
                        break;
                    }
                    case "hoverText":
                        // A/B the llSetText hover-text pass (enabled=false hides it for captures).
                        RequireViewport().ShowHoverText = root.TryGetProperty("enabled", out var hoverTextProperty) == true
                            && hoverTextProperty.ValueKind == JsonValueKind.True;
                        break;
                    case "voice":
                    {
                        // V7: spatial voice. `enabled` sets EnableVoiceChat (saved), `volume` 0-100 sets AudioLevelVoice,
                        // `mute` sets MuteVoice, `earLocation` 0-2 sets VoiceEarLocation, `muteUser`/`unmuteUser` (agent id)
                        // or `userVolume` {id, volume 0-100, 50 = normal} send per-speaker maps. Records session, device and playback state.
                        // V9 talking: `ptt` sets the speak state, `pushToTalk` PTTCurrentlyEnabled, `pttToggle` PushToTalkToggle,
                        // `micMuted` the mic mute override, `micGain` 0-200 AudioLevelMic, `noiseSuppression` 0-4, `agc`; `talk`
                        // {seconds, frequency, amplitude, wav} talks a test tone or WAV file through the talk path instead of the
                        // capture device (machines without a microphone).
                        var voiceSettings = _viewModel.Settings;
                        var voiceSettingsChanged = false;
                        if (root.TryGetProperty("pushToTalk", out var pushToTalk) && pushToTalk.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            voiceSettings.PttCurrentlyEnabled = pushToTalk.ValueKind == JsonValueKind.True;
                            voiceSettingsChanged = true;
                        }

                        if (root.TryGetProperty("pttToggle", out var pttToggle) && pttToggle.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            voiceSettings.PushToTalkToggle = pttToggle.ValueKind == JsonValueKind.True;
                            voiceSettingsChanged = true;
                        }

                        if (TryReadNumber(root, "micGain", out var micGain))
                        {
                            voiceSettings.AudioLevelMic = Math.Clamp(micGain / 100d, 0d, 2d);
                            voiceSettingsChanged = true;
                        }

                        if (TryReadNumber(root, "noiseSuppression", out var noiseSuppression))
                        {
                            voiceSettings.VoiceNoiseSuppressionLevel = Math.Clamp((int)noiseSuppression, 0, 4);
                            voiceSettingsChanged = true;
                        }

                        if (root.TryGetProperty("agc", out var agc) && agc.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            voiceSettings.VoiceAutomaticGainControl = agc.ValueKind == JsonValueKind.True;
                            voiceSettingsChanged = true;
                        }

                        if (root.TryGetProperty("echoCancellation", out var echoCancellation) && echoCancellation.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            voiceSettings.VoiceEchoCancellation = echoCancellation.ValueKind == JsonValueKind.True;
                            voiceSettingsChanged = true;
                        }

                        if (root.TryGetProperty("micMuted", out var micMuted) && micMuted.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            _viewModel.VoiceMicMuted = micMuted.ValueKind == JsonValueKind.True;
                        }

                        if (root.TryGetProperty("ptt", out var ptt) && ptt.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            _viewModel.SetVoicePttState(ptt.ValueKind == JsonValueKind.True);
                        }

                        if (root.TryGetProperty("speakButton", out var speakButton) && speakButton.ValueKind == JsonValueKind.String)
                        {
                            // The Speak button's press/release (Agent.PressMicrophone / ReleaseMicrophone).
                            switch (speakButton.GetString())
                            {
                                case "press": _viewModel.VoiceInputUserControlState(true); break;
                                case "release": _viewModel.VoiceInputUserControlState(false); break;
                                case "click": _viewModel.VoiceInputUserControlState(true); _viewModel.VoiceInputUserControlState(false); break;
                            }
                        }

                        if (root.TryGetProperty("visualizer", out var visualizer) && visualizer.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            voiceSettings.VoiceVisualizerEnabled = visualizer.ValueKind == JsonValueKind.True;
                            voiceSettingsChanged = true;
                        }

                        if (root.TryGetProperty("lipSync", out var lipSync) && lipSync.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            voiceSettings.LipSyncEnabled = lipSync.ValueKind == JsonValueKind.True;
                            voiceSettingsChanged = true;
                        }

                        if (root.TryGetProperty("talk", out var talk) && talk.ValueKind == JsonValueKind.Object)
                        {
                            _viewModel.StartVoiceTestTalk(
                                TryReadNumber(talk, "seconds", out var talkSeconds) ? talkSeconds : 5,
                                TryReadNumber(talk, "frequency", out var talkFrequency) ? talkFrequency : 440,
                                TryReadNumber(talk, "amplitude", out var talkAmplitude) ? talkAmplitude : 0.3,
                                talk.TryGetProperty("wav", out var talkWav) && talkWav.ValueKind == JsonValueKind.String ? talkWav.GetString() : null);
                        }
                        if (root.TryGetProperty("enabled", out var voiceEnabled) && voiceEnabled.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            voiceSettings.EnableVoiceChat = voiceEnabled.ValueKind == JsonValueKind.True;
                            voiceSettingsChanged = true;
                        }

                        if (TryReadNumber(root, "volume", out var voiceVolume))
                        {
                            voiceSettings.AudioLevelVoice = Math.Clamp(voiceVolume / 100d, 0d, 1d);
                            voiceSettingsChanged = true;
                        }

                        if (root.TryGetProperty("mute", out var voiceMute) && voiceMute.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            voiceSettings.MuteVoice = voiceMute.ValueKind == JsonValueKind.True;
                            voiceSettingsChanged = true;
                        }

                        if (TryReadNumber(root, "earLocation", out var earLocation))
                        {
                            voiceSettings.VoiceEarLocation = Math.Clamp((int)earLocation, 0, 2);
                            voiceSettingsChanged = true;
                        }

                        if (voiceSettingsChanged)
                        {
                            _viewModel.ApplyPreferences();
                        }

                        var voiceSession = _viewModel.Voice;
                        if (voiceSession is not null)
                        {
                            if (root.TryGetProperty("muteUser", out _))
                            {
                                voiceSession.SetUserMute(Guid.Parse(ReadString(root, "muteUser")), true);
                            }

                            if (root.TryGetProperty("unmuteUser", out _))
                            {
                                voiceSession.SetUserMute(Guid.Parse(ReadString(root, "unmuteUser")), false);
                            }

                            if (root.TryGetProperty("toggleVoiceMute", out var toggleVoiceMute) && toggleVoiceMute.ValueKind == JsonValueKind.Object)
                            {
                                // The Nearby menu / voice volume window's Mute voice: the mute list's voice flag.
                                await _viewModel.ToggleVoiceSpeakerMuteAsync(
                                    Guid.Parse(ReadString(toggleVoiceMute, "id")),
                                    toggleVoiceMute.TryGetProperty("name", out var muteName) && muteName.ValueKind == JsonValueKind.String ? muteName.GetString() ?? string.Empty : string.Empty).ConfigureAwait(true);
                            }

                            if (ReadFlag(root, "renegotiate"))
                            {
                                // Exercises the ICE-failure recovery: every live connection is dropped and provisioned again.
                                voiceSession?.Renegotiate("diagnostics");
                            }

                            if (root.TryGetProperty("userVolume", out var userVolume) && userVolume.ValueKind == JsonValueKind.Object)
                            {
                                _viewModel.SetVoiceSpeakerVolume(Guid.Parse(ReadString(userVolume, "id")), TryReadNumber(userVolume, "volume", out var percent) ? percent / 100d : 0.5d);
                            }
                        }

                        var voicePlayback = voiceSession?.Playback.Stats;
                        var voiceDevice = _viewModel.VoiceDevice;
                        DiagnosticsHub.Record("voice", "Voice state.", new
                        {
                            enabled = voiceSettings.EnableVoiceChat,
                            volume = voiceSettings.AudioLevelVoice,
                            muted = voiceSettings.MuteVoice,
                            earLocation = voiceSettings.VoiceEarLocation,
                            state = voiceSession?.State.ToString() ?? "Off",
                            channel = voiceSession?.ChannelKind,
                            serverVersion = voiceSession?.ServerVersion,
                            connects = voiceSession?.Connects,
                            failures = voiceSession?.Failures,
                            lastError = voiceSession?.LastError,
                            positionUpdates = voiceSession?.PositionUpdatesSent,
                            primaryFlips = voiceSession?.PrimaryFlips,
                            connectionLog = voiceSession?.ConnectionLog,
                            connections = voiceSession?.Connections.Select(connection => new
                            {
                                region = $"{connection.RegionHandle >> 32}/{connection.RegionHandle & 0xFFFFFFFF}",
                                connection.ParcelLocalId,
                                connection.Primary,
                                connection.Up,
                                connection.RtpReceived,
                                connection.DataMessages,
                                connection.LastError,
                                connection.RtpGapsOver60Ms,
                                maxRtpGapMs = Math.Round(connection.MaxRtpGapMs, 1),
                                connection.DedicatedReceiveThread,
                            }).ToArray(),
                            listener = voiceSession?.Listener is { } ear ? new[] { Math.Round(ear.X, 2), Math.Round(ear.Y, 2), Math.Round(ear.Z, 2) } : null,
                            device = voiceDevice is null ? null : new
                            {
                                output = voiceDevice.OutputName,
                                playing = voiceDevice.IsPlaying,
                                input = voiceDevice.InputName,
                                capturing = voiceDevice.IsCapturing,
                                error = voiceDevice.LastError,
                                renderStarvations = voiceDevice.RenderStarvations,
                                renderLateWakes = voiceDevice.RenderLateWakes,
                                maxRenderFillMs = Math.Round(voiceDevice.TakeMaxRenderFillMs(), 2),
                                renderQueueMs = voiceDevice.RenderQueueMs,
                            },
                            microphone = voiceSession?.Microphone is not { } microphone ? null : new
                            {
                                ptt = _viewModel.VoicePttState,
                                pushToTalk = voiceSettings.PttCurrentlyEnabled,
                                pttToggle = voiceSettings.PushToTalkToggle,
                                micMuted = _viewModel.VoiceMicMuted,
                                open = !microphone.Muted,
                                gain = voiceSettings.AudioLevelMic,
                                noiseSuppression = voiceSettings.VoiceNoiseSuppressionLevel,
                                agc = voiceSettings.VoiceAutomaticGainControl,
                                echoCancellation = new
                                {
                                    enabled = microphone.Processor.EchoCanceller.Enabled,
                                    farEndActive = microphone.Processor.EchoCanceller.FarEndActive,
                                    adapted = microphone.Processor.EchoCanceller.Adapted,
                                    erleDb = Math.Round(microphone.Processor.EchoCanceller.ErleDb, 1),
                                    leakage = Math.Round(microphone.Processor.EchoCanceller.Leakage, 4),
                                    blocks = microphone.Processor.EchoCanceller.BlocksProcessed,
                                    farActiveBlocks = microphone.Processor.EchoCanceller.FarActiveBlocks,
                                    resyncs = microphone.Processor.EchoCanceller.Resyncs,
                                    divergences = microphone.Processor.EchoCanceller.Divergences,
                                    bypassed = microphone.Processor.EchoCanceller.Bypassed,
                                },
                                transientsSuppressed = microphone.Processor.TransientsSuppressed,
                                processMsAverage = Math.Round(microphone.ProcessMsAverage, 3),
                                level = Math.Round(microphone.Level, 3),
                                energy = Math.Round(microphone.Processor.MicrophoneEnergy, 1),
                                adaptiveGainDb = Math.Round(microphone.Processor.AdaptiveGainDb, 1),
                                samplesCaptured = microphone.SamplesCaptured,
                                framesEncoded = microphone.FramesEncoded,
                                bytesEncoded = microphone.BytesEncoded,
                                encodeMs = Math.Round(microphone.EncodeMsAverage, 3),
                                packetsSent = voiceSession.MicrophonePacketsSent,
                            },
                            playback = voicePlayback,
                            participants = voiceSession?.Participants.Select(participant => new
                            {
                                participant.AgentId,
                                participant.IsSelf,
                                participant.IsSpeaking,
                                level = Math.Round(participant.Level, 3),
                                participant.IsModeratorMuted,
                                mutedByUs = participant.IsSelf ? (bool?)null : voiceSession.IsUserMuted(participant.AgentId),
                                volume = participant.IsSelf ? (double?)null : Math.Round(voiceSession.GetUserVolume(participant.AgentId), 3),
                            }),
                            ui = _viewModel.VoiceStatusDiagnostics(),
                        });
                        break;
                    }
                    case "audio":
                    {
                        // AU1: in-world audio state. `play` {soundId, optional position [x,y,z] (scene) or ui} triggers a
                        // sound through the engine; records sources, channels, clip cache and the output peak since
                        // the previous call (a non-zero peak proves samples reached the device buffer).
                        var engine = _viewModel.Audio;
                        if (root.TryGetProperty("ignoreParcel", out var ignoreParcel))
                        {
                            _viewModel.AudioIgnoreParcelHearing = ignoreParcel.ValueKind == JsonValueKind.True;
                        }

                        // AU8: the status bar controls (master volume, mute all, streaming music level).
                        if (TryReadNumber(root, "master", out var masterPercent))
                        {
                            _viewModel.MasterVolumePercent = masterPercent;
                        }

                        if (root.TryGetProperty("mute", out var muteAll) && muteAll.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            _viewModel.MuteAllAudio = muteAll.ValueKind == JsonValueKind.True;
                        }

                        if (TryReadNumber(root, "music", out var musicPercent))
                        {
                            _viewModel.MusicVolumePercent = musicPercent;
                        }

                        if (root.TryGetProperty("play", out _))
                        {
                            var playId = Guid.Parse(ReadString(root, "play"));
                            if (ReadFlag(root, "ui"))
                            {
                                _viewModel.PlayUiSound(playId);
                            }
                            else
                            {
                                var playAt = root.TryGetProperty("position", out var playPosition)
                                    && playPosition.ValueKind == JsonValueKind.Array
                                    && playPosition.GetArrayLength() == 3
                                    ? new Vector3(playPosition[0].GetSingle(), playPosition[1].GetSingle(), playPosition[2].GetSingle())
                                    : engine.Listener.Position + engine.Listener.At * 3f;
                                _viewModel.PlayWorldSoundForDiagnostics(playId, playAt);
                            }
                        }

                        var clips = engine.ClipStats();
                        object? audioParcel = null;
                        if (_viewModel.Client is { } audioClient)
                        {
                            try
                            {
                                var current = audioClient.Parcels.Current;
                                var here = audioClient.Avatar.Location;
                                audioParcel = new
                                {
                                    name = current?.Name,
                                    soundLocal = current?.SoundLocal,
                                    containsAgent = here is not null && current?.ContainsPosition(here.Position) == true,
                                    agent = here is null ? null : new[] { here.Position.X, here.Position.Y, here.Position.Z },
                                    overlaySoundLocalAtAgent = here is null ? (bool?)null : audioClient.Parcels.GetOverlay(here.RegionHandle)?.IsSoundLocal(here.Position),
                                };
                            }
                            catch (InvalidOperationException)
                            {
                            }
                        }

                        DiagnosticsHub.Record("audio", "Audio engine state.", new
                        {
                            parcel = audioParcel,
                            footsteps = _viewModel.FootstepsPlayed,
                            typingSounds = _viewModel.TypingSoundsPlayed,
                            uiSounds = _viewModel.UiSoundsPlayed,
                            levels = new
                            {
                                master = _viewModel.MasterVolumePercent,
                                muteAll = _viewModel.MuteAllAudio,
                                music = _viewModel.MusicVolumePercent,
                                musicGain = _viewModel.ParcelMusicGain,
                                mixerMaster = engine.Mixer.MasterGain,
                                settling = _viewModel.IsWorldSettling,
                            },
                            wind = new
                            {
                                maxGain = _viewModel.MaxWindGain,
                                targetGain = engine.Mixer.Wind.TargetGain,
                                currentGain = engine.Mixer.Wind.CurrentGain,
                                frequency = engine.Mixer.Wind.TargetFrequency,
                                pan = engine.Mixer.Wind.TargetPanRight,
                            },
                            outputOpen = engine.OutputOpen,
                            outputName = engine.OutputName,
                            outputError = engine.OutputError,
                            triggered = engine.TriggeredCount,
                            dropped = engine.DroppedCount,
                            peak = Math.Round(engine.Mixer.TakePeak(), 4),
                            framesMixed = engine.Mixer.FramesMixed,
                            voices = engine.Mixer.VoiceCount,
                            master = engine.Mixer.MasterGain,
                            listener = new[] { engine.Listener.Position.X, engine.Listener.Position.Y, engine.Listener.Position.Z },
                            clips = new { count = clips.Clips, bytes = clips.Bytes, loading = clips.Loading },
                            updateMicroseconds = _viewModel.TakeAudioUpdateMicroseconds() is var audioTick
                                ? new { last = audioTick.Last, max = audioTick.Max }
                                : null,
                            sources = engine.SnapshotSources().Select(source => new
                            {
                                soundId = source.SoundId,
                                category = source.Category.ToString(),
                                source.Gain,
                                distance = Math.Round(source.Distance, 2),
                                priority = Math.Round(source.Priority, 4),
                                channel = source.HasChannel,
                                muted = source.Muted,
                                muteReason = source.MuteReason,
                                radius = source.CutoffRadius,
                                key = source.Key,
                                position = new[] { MathF.Round(source.Position.X, 1), MathF.Round(source.Position.Y, 1), MathF.Round(source.Position.Z, 1) },
                                source.Playing,
                                source.Loop,
                                failed = source.ClipFailed,
                                clip = source.Voice.Clip is { } sourceClip
                                    ? new
                                    {
                                        seconds = Math.Round(sourceClip.DurationSeconds, 3),
                                        sourceClip.Channels,
                                        sourceClip.SampleRate,
                                        sourceClip.Frames,
                                        peak = sourceClip.Samples.Length == 0 ? 0 : sourceClip.Samples.Max(sample => Math.Abs((int)sample)) / 32768.0,
                                    }
                                    : null,
                            }).ToArray(),
                        });
                        break;
                    }
                    case "typeText":
                    {
                        // Types `text` into a control (sourceId/sourceName, default MessageComposer) as one real
                        // TextInput event per character, so the TextBox inserts it and bubble handlers such as
                        // auto-replace run exactly as for keyboard typing. Records the resulting text and caret.
                        var typedText = ReadString(root, "text");
                        var typeSourceId = root.TryGetProperty("sourceId", out _) ? ReadString(root, "sourceId") : "MessageComposer";
                        var typeSourceName = root.TryGetProperty("sourceName", out _) ? ReadString(root, "sourceName") : null;
                        if (FindUiControl(typeSourceId, typeSourceName) is not TextBox typeBox)
                        {
                            throw new HttpRequestException(400, "No TextBox matched sourceId/sourceName.");
                        }

                        if (ReadFlag(root, "clear"))
                        {
                            typeBox.Text = string.Empty;
                        }

                        typeBox.Focus();
                        typeBox.CaretIndex = typeBox.Text?.Length ?? 0;
                        var typeElements = System.Globalization.StringInfo.GetTextElementEnumerator(typedText);
                        while (typeElements.MoveNext())
                        {
                            typeBox.RaiseEvent(new TextInputEventArgs
                            {
                                RoutedEvent = InputElement.TextInputEvent,
                                Text = typeElements.GetTextElement(),
                                Source = typeBox,
                            });
                        }

                        DiagnosticsHub.Record("type-text", "Text typed into a control.", new
                        {
                            sourceId = AutomationProperties.GetAutomationId(typeBox) ?? typeBox.Name,
                            typed = typedText,
                            text = typeBox.Text,
                            caret = typeBox.CaretIndex,
                        });
                        break;
                    }
                    case "autoReplace":
                    {
                        // AR1: `enabled` sets the preference; `open` shows the settings window; `add` {list, keyword,
                        // replacement} edits the open window's copy and `save` commits it; records lists and enabled.
                        if (root.TryGetProperty("enabled", out var autoReplaceEnabled))
                        {
                            _viewModel.AutoReplaceEnabled = autoReplaceEnabled.ValueKind == JsonValueKind.True;
                        }

                        if (ReadFlag(root, "open"))
                        {
                            _viewModel.ShowAutoReplaceCommand.Execute(null);
                        }

                        var autoReplaceWindow = (GetUiTopLevel() as MainWindow)?.OpenAutoReplaceWindow;
                        if (root.TryGetProperty("keyword", out _))
                        {
                            var working = autoReplaceWindow?.Working
                                ?? throw new InvalidOperationException("Open the auto-replace window first.");
                            var listName = root.TryGetProperty("list", out _) ? ReadString(root, "list") : "Diagnostics";
                            var list = working.Lists.FirstOrDefault(candidate => candidate.Name == listName);
                            if (list is null)
                            {
                                list = new AutoReplaceList(listName);
                                working.Lists.Insert(0, list);
                            }

                            if (root.TryGetProperty("replacement", out _))
                            {
                                list.Replacements[ReadString(root, "keyword")] = ReadString(root, "replacement");
                            }
                            else
                            {
                                list.Replacements.Remove(ReadString(root, "keyword"));
                            }
                        }

                        if (root.TryGetProperty("removeList", out _) && autoReplaceWindow is not null)
                        {
                            var removeName = ReadString(root, "removeList");
                            autoReplaceWindow.Working.Lists.RemoveAll(candidate => candidate.Name == removeName);
                        }

                        if (ReadFlag(root, "save") && autoReplaceWindow is not null)
                        {
                            autoReplaceWindow.Commit();
                            autoReplaceWindow.Close();
                        }

                        DiagnosticsHub.Record("auto-replace", "Auto-replace state.", new
                        {
                            enabled = _viewModel.AutoReplaceEnabled,
                            windowOpen = (GetUiTopLevel() as MainWindow)?.OpenAutoReplaceWindow is not null,
                            lists = _viewModel.AutoReplace.Lists.Select(list => new { list.Name, entries = list.Replacements.Count }).ToArray(),
                        });
                        break;
                    }
                    case "lagMeter":
                    {
                        // LG1: `open` shows the lag meter; always records the current reading with the raw inputs.
                        if (ReadFlag(root, "open"))
                        {
                            _viewModel.ShowLagMeterCommand.Execute(null);
                        }

                        var lagFrameMs = viewport?.AverageFrameIntervalMilliseconds(60);
                        var lagReading = _viewModel.ReadLagMeter(true, lagFrameMs);
                        object? lagHealth = null;
                        if (_viewModel.Client is { } lagClient)
                        {
                            try
                            {
                                lagHealth = lagClient.Diagnostics.GetCircuitHealth();
                            }
                            catch (InvalidOperationException)
                            {
                            }
                        }

                        DiagnosticsHub.Record("lag-meter", "Lag meter reading.", new
                        {
                            frameMs = lagFrameMs is { } lagMs ? Math.Round(lagMs, 2) : (double?)null,
                            health = lagHealth,
                            client = new { level = lagReading.Client.Level.ToString(), lagReading.Client.Text, lagReading.Client.Cause },
                            network = new { level = lagReading.Network.Level.ToString(), lagReading.Network.Text, lagReading.Network.Cause },
                            server = new { level = lagReading.Server.Level.ToString(), lagReading.Server.Text, lagReading.Server.Cause },
                        });
                        break;
                    }
                    case "experiences":
                    {
                        // XP1: `open` shows the window, `tab` selects a tab, `search` runs a name search (page `page`),
                        // `profile` opens an experience profile and `preference` (Allow/Block/Forget) applies to it;
                        // records the lists, search results, open profiles and the event log size.
                        var xpMain = GetUiTopLevel() as MainWindow;
                        if (ReadFlag(root, "open"))
                        {
                            _viewModel.ShowExperiencesCommand.Execute(null);
                        }

                        var xpWindow = xpMain?.OpenExperiencesWindow;
                        if (root.TryGetProperty("tab", out var xpTab) && xpTab.GetString() is { } xpTabName)
                        {
                            xpWindow?.SelectTab(xpTabName);
                        }

                        if (ReadFlag(root, "refresh") && xpWindow?.ViewModel is { } xpRefresh)
                        {
                            await xpRefresh.RefreshAsync();
                        }

                        if (root.TryGetProperty("search", out var xpSearch) && xpSearch.GetString() is { Length: > 0 } xpQuery && xpWindow?.ViewModel is { } xpModel)
                        {
                            xpModel.SearchText = xpQuery;
                            await xpModel.SearchAsync(root.TryGetProperty("page", out var xpPage) && xpPage.TryGetInt32(out var xpPageNumber) ? xpPageNumber : 0);
                        }

                        Guid xpProfileId = Guid.Empty;
                        if (root.TryGetProperty("profile", out var xpProfile) && Guid.TryParse(xpProfile.GetString(), out xpProfileId))
                        {
                            _viewModel.RequestExperienceProfile(xpProfileId);
                            if (xpMain?.OpenExperienceProfileWindows.TryGetValue(xpProfileId, out var xpProfileWindow) == true && xpProfileWindow.ViewModel is { } xpProfileModel)
                            {
                                await xpProfileModel.LoadAsync();
                                if (root.TryGetProperty("preference", out var xpPreference) && xpPreference.GetString() is { } xpPreferenceName)
                                {
                                    var xpCommand = xpPreferenceName.ToLowerInvariant() switch
                                    {
                                        "allow" => xpProfileModel.AllowCommand,
                                        "block" => xpProfileModel.BlockCommand,
                                        "forget" => xpProfileModel.ForgetCommand,
                                        _ => null,
                                    };
                                    if (xpCommand?.CanExecute(null) == true)
                                    {
                                        xpCommand.Execute(null);
                                        for (var xpWait = 0; xpWait < 100 && xpCommand.IsRunning; xpWait++)
                                        {
                                            await Task.Delay(100);
                                        }
                                    }
                                }
                            }
                        }

                        var xpLists = xpWindow?.ViewModel;
                        DiagnosticsHub.Record("experiences", "Experiences state.", new
                        {
                            open = xpWindow is not null,
                            status = xpLists?.Status,
                            canPurchase = xpLists?.CanPurchase,
                            allowed = xpLists?.Allowed.Select(item => new { item.Id, item.Name }).ToArray(),
                            blocked = xpLists?.Blocked.Select(item => new { item.Id, item.Name }).ToArray(),
                            admin = xpLists?.Admin.Count,
                            contributor = xpLists?.Contributor.Count,
                            owned = xpLists?.Owned.Count,
                            searchPage = xpLists?.SearchPage,
                            search = xpLists?.SearchResults.Select(item => new { item.Id, item.Name, item.Maturity }).ToArray(),
                            events = _viewModel.ExperienceEvents.Select(entry => entry.Summary).Take(20).ToArray(),
                            profiles = xpMain?.OpenExperienceProfileWindows.Values.Select(window => window.ViewModel).Where(model => model is not null).Select(model => new
                            {
                                model!.ExperienceId,
                                model.Name,
                                model.OwnerName,
                                model.GroupName,
                                model.Maturity,
                                model.Scope,
                                model.Flags,
                                model.Location,
                                model.Marketplace,
                                model.Preference,
                                model.Status,
                                logo = model.LogoId,
                            }).ToArray(),
                        });
                        break;
                    }
                    case "scriptedCamera":
                    {
                        // FC1/SC1: reports the follow and sit cameras (`scripted-camera`). `inject` [[type, value], ...]
                        // replaces the scripted camera parameters as if a source sent those SetFollowCamProperties rows
                        // (wire ids, CameraPropertyType); `clear:true` drops them; `sitCamera` {id, eye:[x,y,z], at:[x,y,z]}
                        // sets the sit camera as an AvatarSitResponse would; `waitSeconds` waits before the report.
                        if (root.TryGetProperty("inject", out var injectRows) && injectRows.ValueKind == JsonValueKind.Array)
                        {
                            var rows = new List<CameraProperty>();
                            foreach (var row in injectRows.EnumerateArray())
                            {
                                if (row.ValueKind == JsonValueKind.Array && row.GetArrayLength() == 2)
                                {
                                    rows.Add(new CameraProperty(row[0].GetInt32(), (float)row[1].GetDouble()));
                                }
                            }

                            _viewModel.InjectScriptedCamera(WorldFollowCamParams.FromProperties(rows));
                        }

                        if (ReadFlag(root, "clear"))
                        {
                            _viewModel.InjectScriptedCamera(null);
                        }

                        if (root.TryGetProperty("sitCamera", out var sitCameraSpec) && sitCameraSpec.ValueKind == JsonValueKind.Object
                            && Guid.TryParse(ReadString(sitCameraSpec, "id", string.Empty), out var sitCameraObject))
                        {
                            static Vector3 ReadVector(JsonElement element, string name) =>
                                element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 3
                                    ? new Vector3((float)value[0].GetDouble(), (float)value[1].GetDouble(), (float)value[2].GetDouble())
                                    : Vector3.Zero;
                            _viewModel.InjectSitCamera(sitCameraObject, ReadVector(sitCameraSpec, "eye"), ReadVector(sitCameraSpec, "at"));
                        }

                        if (TryReadNumber(root, "waitSeconds", out var scriptedWait) && scriptedWait > 0)
                        {
                            await Task.Delay(TimeSpan.FromSeconds(Math.Min(scriptedWait, 30)));
                        }

                        DiagnosticsHub.Record("scripted-camera", "Scripted camera state.", _viewModel.ScriptedCameraDiagnostics());
                        break;
                    }
                    case "releaseKeys":
                    {
                        // RK1: World > Release keys. `send:true` runs the menu command when it is enabled (a script holds a
                        // control); without it only reports. Records `release-keys` with enabled/held before and after.
                        var releaseBefore = _viewModel.AnyScriptControlGrabbed;
                        var releaseEnabled = _viewModel.ReleaseKeysCommand.CanExecute(null);
                        var releaseSent = false;
                        if (ReadFlag(root, "send") && releaseEnabled)
                        {
                            await Dispatcher.UIThread.InvokeAsync(_viewModel.ReleaseKeysAsync);
                            releaseSent = true;
                            if (TryReadNumber(root, "waitSeconds", out var releaseWait) && releaseWait > 0)
                            {
                                await Task.Delay(TimeSpan.FromSeconds(Math.Min(releaseWait, 15)));
                            }
                        }

                        DiagnosticsHub.Record("release-keys", "Release keys state.", new
                        {
                            enabled = releaseEnabled,
                            heldBefore = releaseBefore,
                            sent = releaseSent,
                            heldAfter = _viewModel.AnyScriptControlGrabbed,
                            enabledAfter = _viewModel.ReleaseKeysCommand.CanExecute(null),
                            status = _viewModel.ScriptControlsStatus,
                        });
                        break;
                    }
                    case "primMedia":
                    {
                        // MP1: `read` {id} lists each face's home URL (null = no media); `set` {id, face (-1 = every face), url} gives faces media (LLMediaEntry defaults) and
                        // `remove` {id, face} clears it, both through the whole-array UPDATE with readback; `find` {id}
                        // scans a 16x10 grid of viewport points with the real click pick and returns the first point
                        // (viewport px for `press`) and face on the object; `click` {id, face} focuses directly;
                        // `clear:true` drops the focus. Records `prim-media-state` with the focused face and URL.
                        object? mediaResult = null;
                        if (root.TryGetProperty("set", out var mediaSet) && mediaSet.ValueKind == JsonValueKind.Object
                            && Guid.TryParse(ReadString(mediaSet, "id", string.Empty), out var mediaSetId))
                        {
                            var setFace = TryReadNumber(mediaSet, "face", out var setFaceValue) ? (int)setFaceValue : 0;
                            var outcome = await _viewModel.ApplyObjectMediaFaceAsync(mediaSetId, setFace, MainViewModel.NewMediaEntry(ReadString(mediaSet, "url", "https://secondlife.com/")));
                            mediaResult = new { set = outcome.Success, outcome.Error, version = outcome.Media?.Version, faces = outcome.Media?.Faces.Count(face => face.HasMedia) };
                        }

                        if (root.TryGetProperty("remove", out var mediaRemove) && mediaRemove.ValueKind == JsonValueKind.Object
                            && Guid.TryParse(ReadString(mediaRemove, "id", string.Empty), out var mediaRemoveId))
                        {
                            var removeFace = TryReadNumber(mediaRemove, "face", out var removeFaceValue) ? (int)removeFaceValue : 0;
                            var outcome = await _viewModel.ApplyObjectMediaFaceAsync(mediaRemoveId, removeFace, ObjectMediaEntry.None);
                            mediaResult = new { removed = outcome.Success, outcome.Error, faces = outcome.Media?.Faces.Count(face => face.HasMedia) };
                        }

                        if (root.TryGetProperty("read", out var mediaRead) && mediaRead.ValueKind == JsonValueKind.Object
                            && Guid.TryParse(ReadString(mediaRead, "id", string.Empty), out var mediaReadId))
                        {
                            var media = await _viewModel.LoadObjectMediaAsync(mediaReadId);
                            mediaResult = new
                            {
                                version = media?.Version,
                                faces = media?.Faces.Select(face => face.HasMedia ? face.HomeUrl : null).ToArray(),
                            };
                        }

                        if (root.TryGetProperty("find", out var mediaFind) && mediaFind.ValueKind == JsonValueKind.Object
                            && Guid.TryParse(ReadString(mediaFind, "id", string.Empty), out var mediaFindId)
                            && (GetUiTopLevel() as MainWindow)?.Viewport is { } mediaViewport)
                        {
                            var width = mediaViewport.Bounds.Width;
                            var height = mediaViewport.Bounds.Height;
                            object? found = null;
                            for (var row = 1; row < 10 && found is null; row++)
                            {
                                for (var column = 1; column < 16 && found is null; column++)
                                {
                                    var x = width * column / 16.0;
                                    var y = height * row / 10.0;
                                    var pick = mediaViewport.DescribePickAt(x, y);
                                    if (pick.Hit && pick.ObjectId == mediaFindId)
                                    {
                                        found = new { x = Math.Round(x), y = Math.Round(y), face = pick.FaceIndex };
                                    }
                                }
                            }

                            mediaResult = new { found };
                        }

                        if (root.TryGetProperty("click", out var mediaClick) && mediaClick.ValueKind == JsonValueKind.Object
                            && Guid.TryParse(ReadString(mediaClick, "id", string.Empty), out var mediaClickId))
                        {
                            var clickFace = TryReadNumber(mediaClick, "face", out var clickFaceValue) ? (int)clickFaceValue : 0;
                            mediaResult = new { consumed = _viewModel.HandleMediaFaceClick(mediaClickId, clickFace) };
                        }

                        if (ReadFlag(root, "clear"))
                        {
                            _viewModel.ClearMediaFocus();
                        }

                        if (TryReadNumber(root, "waitSeconds", out var mediaWait) && mediaWait > 0)
                        {
                            await Task.Delay(TimeSpan.FromSeconds(Math.Min(mediaWait, 30)));
                        }

                        var focused = _viewModel.FocusedMedia;
                        DiagnosticsHub.Record("prim-media-state", "Media focus state.", new
                        {
                            result = mediaResult,
                            focused = focused is null ? null : new { focused.ObjectId, focused.Face, focused.Url, focused.Text, hasEntry = focused.Entry is not null },
                            mediaOnAPrimUI = _viewModel.MediaOnAPrimUI,
                        });
                        break;
                    }
                    case "renderInfo":
                    {
                        // AR1: `scan:true` forces the next accountant scan (GETs every region, reports due ones),
                        // `notifyRegion` {reporting, overLimit} and `notifyAgent` {complexity, rezzed, cof} drive the
                        // LLAvatarRenderNotifier rules directly; records `render-info-state` with the notifier state,
                        // the per-region report sizes/errors and the reported-complexity count.
                        if (ReadFlag(root, "scan"))
                        {
                            _viewModel.ForceRenderInfoScan();
                        }

                        if (root.TryGetProperty("notifyRegion", out var notifyRegion) && notifyRegion.ValueKind == JsonValueKind.Object
                            && TryReadNumber(notifyRegion, "reporting", out var reportingCount) && TryReadNumber(notifyRegion, "overLimit", out var overLimitCount))
                        {
                            _viewModel.UpdateComplexityNotificationRegion((int)reportingCount, (int)overLimitCount);
                        }

                        if (root.TryGetProperty("notifyAgent", out var notifyAgent) && notifyAgent.ValueKind == JsonValueKind.Object
                            && TryReadNumber(notifyAgent, "complexity", out var agentComplexity))
                        {
                            int? cof = TryReadNumber(notifyAgent, "cof", out var cofValue) ? (int)cofValue : null;
                            var rezzed = !notifyAgent.TryGetProperty("rezzed", out var rezzedValue) || rezzedValue.ValueKind != JsonValueKind.False;
                            _viewModel.UpdateComplexityNotificationAgent((uint)agentComplexity, rezzed, cof);
                        }

                        if (TryReadNumber(root, "waitSeconds", out var renderInfoWait) && renderInfoWait > 0)
                        {
                            await Task.Delay(TimeSpan.FromSeconds(Math.Min(renderInfoWait, 60)));
                        }

                        DiagnosticsHub.Record("render-info-state", "AvatarRenderInfo state.", _viewModel.RenderInfoDiagnosticsSnapshot());
                        break;
                    }
                    case "tracker":
                    {
                        // TB1: `local` {x, y, z} tracks a point in the agent's region, `map` {regionX, regionY} clicks the
                        // world map coordinates (region units), `friend` (name) tracks a friend sharing their map location,
                        // `stop:true` stops; `beacon:false/true` sets RenderTrackerBeacon. Waits a frame, then records
                        // `tracker-state` with the target, the beacon in render-frame coordinates, and the viewport's
                        // drawn distance and arrow (centre in pixels with y up, angle in degrees).
                        if (root.TryGetProperty("beacon", out var trackerBeacon) && trackerBeacon.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            _viewModel.RenderTrackerBeacon = trackerBeacon.GetBoolean();
                        }

                        if (root.TryGetProperty("local", out var trackerLocal) && trackerLocal.ValueKind == JsonValueKind.Object
                            && _viewModel.Client?.Avatar.Location is { } trackerAgent
                            && TryReadNumber(trackerLocal, "x", out var trackerX) && TryReadNumber(trackerLocal, "y", out var trackerY))
                        {
                            var trackerZ = TryReadNumber(trackerLocal, "z", out var parsedZ) ? parsedZ : trackerAgent.Position.Z;
                            var originX = trackerAgent.GlobalX - trackerAgent.Position.X;
                            var originY = trackerAgent.GlobalY - trackerAgent.Position.Y;
                            _viewModel.TrackLocation(originX + trackerX, originY + trackerY, trackerZ, ReadString(root, "name", "Tracker probe"));
                        }

                        // `ahead` (metres): a point that far along the camera's horizontal view direction, at the eye height.
                        if (TryReadNumber(root, "ahead", out var trackerAhead)
                            && (GetUiTopLevel() as MainWindow)?.Viewport?.Camera?.CapturePose() is { } trackerPose
                            && _viewModel.Client?.Avatar.Location is { } aheadAgent)
                        {
                            var look = trackerPose.Focus - trackerPose.Eye;
                            look.Z = 0;
                            look = look.LengthSquared() > 1e-6f ? System.Numerics.Vector3.Normalize(look) : System.Numerics.Vector3.UnitX;
                            var point = trackerPose.Eye + (look * (float)trackerAhead);
                            _viewModel.TrackLocation(
                                aheadAgent.GlobalX - aheadAgent.Position.X + point.X,
                                aheadAgent.GlobalY - aheadAgent.Position.Y + point.Y,
                                point.Z,
                                ReadString(root, "name", "Tracker probe"));
                        }

                        if (root.TryGetProperty("map", out var trackerMap) && trackerMap.ValueKind == JsonValueKind.Object
                            && TryReadNumber(trackerMap, "regionX", out var mapX) && TryReadNumber(trackerMap, "regionY", out var mapY))
                        {
                            var mapModel = new MapViewModel(_viewModel);
                            try
                            {
                                mapModel.SelectMapPoint(mapX, mapY);
                            }
                            finally
                            {
                                mapModel.Dispose();
                            }
                        }

                        var trackerFriend = ReadString(root, "friend", string.Empty);
                        if (trackerFriend.Length > 0
                            && _viewModel.Friends.FirstOrDefault(friend => friend.Name.Contains(trackerFriend, StringComparison.OrdinalIgnoreCase)) is { } trackedFriend)
                        {
                            await _viewModel.FindResidentOnMapAsync(trackedFriend.AgentId, trackedFriend.Name);
                        }

                        if (ReadFlag(root, "stop"))
                        {
                            _viewModel.StopTracking("diagnostics");
                        }

                        await Task.Delay(250);
                        var trackerViewport = (GetUiTopLevel() as MainWindow)?.Viewport;
                        var trackerSnapshot = trackerViewport?.TrackerBeaconSnapshot;
                        var trackerTarget = _viewModel.TrackedTarget;
                        var trackerBeaconState = _viewModel.WorldTrackerBeacon;
                        DiagnosticsHub.Record("tracker-state", "Tracker state.", new
                        {
                            tracking = trackerTarget is not null,
                            kind = trackerTarget?.Kind.ToString(),
                            name = trackerTarget?.Name,
                            global = trackerTarget is null ? null : FormattableString.Invariant($"{trackerTarget.GlobalX:0.0}, {trackerTarget.GlobalY:0.0}, {trackerTarget.GlobalZ:0.0}"),
                            renderBeacon = _viewModel.RenderTrackerBeacon,
                            beacon = trackerBeaconState is null ? null : FormattableString.Invariant($"{trackerBeaconState.Position.X:0.0}, {trackerBeaconState.Position.Y:0.0}, {trackerBeaconState.Position.Z:0.0}"),
                            drawn = trackerSnapshot?.Drawn,
                            distance = trackerSnapshot is { } drawnSnapshot && float.IsFinite(drawnSnapshot.Distance) ? Math.Round(drawnSnapshot.Distance, 1) : (double?)null,
                            arrowVisible = trackerSnapshot?.ArrowVisible,
                            arrowCenter = trackerSnapshot is { } arrowSnapshot ? FormattableString.Invariant($"{arrowSnapshot.ArrowCenter.X:0}, {arrowSnapshot.ArrowCenter.Y:0}") : null,
                            arrowAngle = trackerSnapshot is { } angleSnapshot ? Math.Round(angleSnapshot.ArrowAngleDegrees, 1) : (double?)null,
                            agent = _viewModel.Client?.Avatar.Location is { } trackerSelf ? FormattableString.Invariant($"{trackerSelf.Position.X:0.0}, {trackerSelf.Position.Y:0.0}, {trackerSelf.Position.Z:0.0}") : null,
                        });
                        break;
                    }
                    case "graphicsPresets":
                    {
                        // GP1: `save`, `load` or `delete` (a preset name), applied in that order; records
                        // `graphics-preset-state` with the names, the active preset and the covered settings' values.
                        var presetModel = _viewModel;
                        if (presetModel is not null)
                        {
                            var presetSave = ReadString(root, "save", string.Empty);
                            if (presetSave.Length > 0)
                            {
                                presetModel.SaveGraphicsPreset(presetSave);
                            }

                            var presetLoad = ReadString(root, "load", string.Empty);
                            if (presetLoad.Length > 0)
                            {
                                presetModel.LoadGraphicsPreset(presetLoad);
                            }

                            var presetDelete = ReadString(root, "delete", string.Empty);
                            if (presetDelete.Length > 0)
                            {
                                presetModel.DeleteGraphicsPreset(presetDelete);
                            }
                        }

                        DiagnosticsHub.Record("graphics-preset-state", "Graphics presets state.", presetModel is null ? null : new
                        {
                            names = presetModel.GraphicsPresets.Names(),
                            active = presetModel.ActiveGraphicsPreset,
                            stored = presetModel.Settings.GraphicsPresetActive,
                            viewportDrawDistance = (GetUiTopLevel() as MainWindow)?.Viewport?.DrawDistance,
                            viewportQuality = (GetUiTopLevel() as MainWindow)?.Viewport?.QualityLevel,
                            values = GraphicsPresetStore.SettingNames.ToDictionary(
                                name => name,
                                name => typeof(ViewerSettings).GetProperty(name)!.GetValue(presetModel.Settings)),
                        });
                        break;
                    }
                    case "debugSettings":
                    {
                        // DS1: opens the Debug settings editor; `filter`, `changedOnly`, `select` (name), then `value`
                        // (text, parsed for the type) or `reset:true` act on the selection; `close:true` closes.
                        // Records `debug-settings-state` with totals, the changed names, the selection and status.
                        var debugMain = GetUiTopLevel() as MainWindow;
                        if (ReadFlag(root, "close"))
                        {
                            debugMain?.OpenDebugSettingsWindow?.Close();
                            DiagnosticsHub.Record("debug-settings-state", "Debug settings closed.", new { open = false });
                            break;
                        }

                        var debugModel = (debugMain?.OpenDebugSettingsWindow ?? debugMain?.ShowDebugSettings())?.Settings;
                        if (debugModel is not null)
                        {
                            if (root.TryGetProperty("filter", out var debugFilter))
                            {
                                debugModel.Filter = debugFilter.GetString() ?? string.Empty;
                            }

                            if (root.TryGetProperty("changedOnly", out var debugChanged) && debugChanged.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            {
                                debugModel.ChangedOnly = debugChanged.GetBoolean();
                            }

                            var debugSelect = ReadString(root, "select", string.Empty);
                            if (debugSelect.Length > 0)
                            {
                                debugModel.SelectByName(debugSelect);
                            }

                            if (root.TryGetProperty("value", out var debugValue))
                            {
                                debugModel.CommitEdit(debugValue.ValueKind == JsonValueKind.String ? debugValue.GetString() : debugValue.GetRawText());
                            }

                            if (ReadFlag(root, "reset"))
                            {
                                debugModel.ResetSelected();
                            }
                        }

                        DiagnosticsHub.Record("debug-settings-state", "Debug settings state.", new
                        {
                            open = debugMain?.OpenDebugSettingsWindow is not null,
                            values = debugModel?.Snapshot(),
                        });
                        break;
                    }
                    case "windowSize":
                    {
                        // WS1: `size` ("1280 x 720") or `width`/`height` sets the main window's client area in device
                        // pixels (clamped to the window minimum); `open:true` shows the Set Window Size dialog; records
                        // `window-size` with the target, the client and 3D viewport sizes after the resize settles.
                        var sizeMain = GetUiTopLevel() as MainWindow;
                        var sizeText = ReadString(root, "size", string.Empty);
                        var sizeWidth = root.TryGetProperty("width", out var sizeWidthElement) && sizeWidthElement.TryGetInt32(out var parsedSizeWidth) ? parsedSizeWidth : 0;
                        var sizeHeight = root.TryGetProperty("height", out var sizeHeightElement) && sizeHeightElement.TryGetInt32(out var parsedSizeHeight) ? parsedSizeHeight : 0;
                        var sizeValid = sizeText.Length > 0
                            ? WindowSizePresets.TryParse(sizeText, out sizeWidth, out sizeHeight)
                            : sizeWidth > 0 && sizeHeight > 0;
                        var sizeBefore = sizeMain?.ClientPixelSize;
                        (int Width, int Height)? sizeTarget = null;
                        if (sizeMain is not null && sizeValid)
                        {
                            sizeTarget = sizeMain.SetClientPixelSize(sizeWidth, sizeHeight);
                            // The OS resizes asynchronously; wait for the client area (and a frame) to settle.
                            var sizeDeadline = DateTime.UtcNow.AddSeconds(3);
                            while (sizeMain.ClientPixelSize != sizeTarget.Value && DateTime.UtcNow < sizeDeadline)
                            {
                                await Task.Delay(50);
                            }

                            await Task.Delay(250);
                        }

                        if (sizeMain is not null && ReadFlag(root, "open"))
                        {
                            new Views.WindowSizeWindow(sizeMain).Show(sizeMain);
                        }

                        var sizeProjection = sizeMain?.Viewport?.ReadProjection();
                        DiagnosticsHub.Record("window-size", "Window size.", new
                        {
                            requested = sizeValid ? new { width = sizeWidth, height = sizeHeight } : null,
                            target = sizeTarget is { } targetSize ? new { targetSize.Width, targetSize.Height } : null,
                            clamped = sizeTarget is { } clampedSize && (clampedSize.Width != sizeWidth || clampedSize.Height != sizeHeight),
                            before = sizeBefore is { } before ? new { before.Width, before.Height } : null,
                            client = sizeMain?.ClientPixelSize is { } client ? new { client.Width, client.Height } : null,
                            scaling = sizeMain?.RenderScaling,
                            state = sizeMain?.WindowState.ToString(),
                            viewport = sizeProjection is { } projection ? new { projection.Width, projection.Height } : null,
                        });
                        break;
                    }
                    case "displayName":
                    {
                        // DN1: opens the Change display name window and waits for the name lookup. `name`/`confirm`
                        // (confirm defaults to name) fill the boxes, `reset:true` presses Reset, `save:true` presses
                        // Save and waits for the grid (records `display-name` from the window), `close:true` closes it.
                        // Records `display-name-window` with the current name, lockout and status.
                        if (GetUiTopLevel() is not MainWindow nameOwner)
                        {
                            throw new InvalidOperationException("The main window is not available.");
                        }

                        var nameWindow = nameOwner.OwnedWindows.OfType<Views.DisplayNameWindow>().FirstOrDefault();
                        if (ReadFlag(root, "close"))
                        {
                            nameWindow?.Close();
                            DiagnosticsHub.Record("display-name-window", "Display name window closed.", new { open = false });
                            break;
                        }

                        nameWindow ??= nameOwner.ShowDisplayNameWindow()
                            ?? throw new InvalidOperationException("Not connected.");
                        await nameWindow.NameLoaded.WaitAsync(TimeSpan.FromSeconds(30));
                        if (root.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String)
                        {
                            var typed = nameElement.GetString() ?? string.Empty;
                            nameWindow.SetNames(typed, ReadString(root, "confirm", typed));
                        }

                        if (ReadFlag(root, "reset"))
                        {
                            nameWindow.ResetToUsername();
                        }

                        LibFopSLop.Client.DisplayNameChangeResult? nameResult = null;
                        if (ReadFlag(root, "save"))
                        {
                            nameResult = await nameWindow.SaveAsync().WaitAsync(TimeSpan.FromSeconds(60));
                        }

                        DiagnosticsHub.Record("display-name-window", "Display name window.", new
                        {
                            open = true,
                            current = nameWindow.Current?.DisplayName,
                            username = nameWindow.Current?.Username,
                            nextUpdate = nameWindow.Current?.NextUpdate,
                            lockedOut = nameWindow.IsLockedOut,
                            outcome = nameResult?.Outcome.ToString(),
                            status = nameWindow.Status,
                        });
                        break;
                    }
                    case "soundPreview":
                    {
                        // V13: plays sound asset `id` through SoundPreviewService (the Sound window's local preview, on
                        // the shared voice device layer) and waits for it to end; records `sound-preview`.
                        var previewClient = _viewModel.Client ?? throw new InvalidOperationException("Not connected.");
                        var previewId = Guid.Parse(ReadString(root, "id"));
                        var previewBytes = await previewClient.Inventory.GetSoundAsync(previewId, CancellationToken.None)
                            ?? throw new InvalidOperationException("Sound not found.");
                        var info = SoundPreviewService.ReadInfo(previewBytes);
                        using var preview = new SoundPreviewService();
                        var ended = new TaskCompletionSource();
                        preview.PlaybackStopped += (_, _) => ended.TrySetResult();
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        preview.Play(previewBytes);
                        var playingAfterStart = preview.IsPlaying;
                        var finished = await Task.WhenAny(ended.Task, Task.Delay(info.Duration + TimeSpan.FromSeconds(3))) == ended.Task;
                        DiagnosticsHub.Record("sound-preview", "Sound preview.", new
                        {
                            id = previewId,
                            durationSeconds = Math.Round(info.Duration.TotalSeconds, 3),
                            info.SampleRate,
                            info.Channels,
                            playingAfterStart,
                            finished,
                            elapsedSeconds = Math.Round(clock.Elapsed.TotalSeconds, 3),
                            playingAfterEnd = preview.IsPlaying,
                        });
                        break;
                    }
                    case "blockByName":
                    {
                        // BN1: `name` adds a by-name object mute through the Mutes view model's rules (`remove:true`
                        // removes it, `check:true` only reports, `open:true` opens the Mutes window); `verify:true` asks for the server mute list when this
                        // session has not yet (one request per session, as upstream) and waits for it. Records
                        // `block-by-name` with the matching entries of the current list.
                        var blockClient = _viewModel.Client;
                        var blockName = ReadString(root, "name", string.Empty);
                        bool? blockResult = null;
                        string? blockError = null;
                        if (blockClient is not null && blockName.Length > 0 && ReadFlag(root, "check") == false)
                        {
                            if (ReadFlag(root, "remove"))
                            {
                                await blockClient.Chat.RemoveServerMuteByNameAsync(blockName);
                                blockResult = true;
                            }
                            else
                            {
                                var mutes = new MutesViewModel(_viewModel);
                                blockResult = await mutes.BlockObjectByNameAsync(blockName);
                                blockError = mutes.ErrorMessage.Length == 0 ? null : mutes.ErrorMessage;
                            }
                        }

                        bool? serverRefreshed = null;
                        if (blockClient is not null && ReadFlag(root, "verify"))
                        {
                            var before = blockClient.Chat.ServerMutes;
                            await blockClient.Chat.RequestServerMuteListAsync(0u);
                            var refreshDeadline = DateTime.UtcNow.AddSeconds(20);
                            while (ReferenceEquals(before, blockClient.Chat.ServerMutes) && DateTime.UtcNow < refreshDeadline)
                            {
                                await Task.Delay(250);
                            }

                            serverRefreshed = ReferenceEquals(before, blockClient.Chat.ServerMutes) == false;
                        }

                        if (ReadFlag(root, "open") && _viewModel.ShowMutesCommand.CanExecute(null))
                        {
                            _viewModel.ShowMutesCommand.Execute(null);
                        }

                        var listed = blockClient?.Chat.ServerMutes
                            .Where(mute => mute.Id == Guid.Empty && string.Equals(mute.Name, blockName, StringComparison.Ordinal))
                            .Select(mute => new { mute.Name, type = mute.Type.ToString(), mute.Flags })
                            .ToArray();
                        DiagnosticsHub.Record("block-by-name", "Block by name.", new
                        {
                            name = blockName,
                            result = blockResult,
                            error = blockError,
                            serverRefreshed,
                            listed,
                            total = blockClient?.Chat.ServerMutes.Count,
                            all = ReadFlag(root, "all")
                                ? blockClient?.Chat.ServerMutes.Select(mute => new { mute.Id, mute.Name, type = mute.Type.ToString(), mute.Flags }).ToArray()
                                : null,
                            applied = ReadFlag(root, "all")
                                ? blockClient?.Chat.AppliedServerMutes.Select(mute => new { mute.Id, mute.Name, type = mute.Type.ToString(), mute.Flags }).ToArray()
                                : null,
                        });
                        break;
                    }
                    case "regionDetails":
                    {
                        // RI1: opens (or refreshes) the read-only Region details window, `tab` selects Region/Debug/
                        // Terrain/Covenant, `close:true` closes; records `region-details-state` with every read-out.
                        var detailsMain = GetUiTopLevel() as MainWindow;
                        if (ReadFlag(root, "close"))
                        {
                            detailsMain?.OpenRegionDetailsWindow?.Close();
                        }
                        else
                        {
                            var detailsWindow = detailsMain?.OpenRegionDetailsWindow ?? detailsMain?.ShowRegionDetails();
                            if (detailsWindow?.Details is { } details)
                            {
                                await details.RefreshAsync();
                            }

                            var detailsTab = ReadString(root, "tab", string.Empty);
                            if (detailsTab.Length > 0)
                            {
                                detailsWindow?.SelectTab(detailsTab);
                            }
                        }

                        DiagnosticsHub.Record("region-details-state", "Region details state.", new
                        {
                            open = detailsMain?.OpenRegionDetailsWindow is not null,
                            values = detailsMain?.OpenRegionDetailsWindow?.Details?.Snapshot(),
                        });
                        break;
                    }
                    case "objectWeights":
                    {
                        // OW1: `ids` (root ids) or `id` opens/points Object Weights at them, `refresh:true` re-reads,
                        // `close:true` closes; records the displayed values plus the raw render info and selection cost.
                        var weightsMain = GetUiTopLevel() as MainWindow;
                        var weightIds = new List<Guid>();
                        if (root.TryGetProperty("ids", out var weightIdArray) && weightIdArray.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var entry in weightIdArray.EnumerateArray())
                            {
                                if (Guid.TryParse(entry.GetString(), out var weightId))
                                {
                                    weightIds.Add(weightId);
                                }
                            }
                        }
                        else if (Guid.TryParse(ReadString(root, "id", string.Empty), out var weightSingle))
                        {
                            weightIds.Add(weightSingle);
                        }

                        if (weightIds.Count > 0)
                        {
                            weightsMain?.ShowObjectWeights(weightIds);
                        }

                        var weightsModel = weightsMain?.OpenObjectWeightsWindow?.Weights;
                        if (weightsModel is not null && (weightIds.Count > 0 || ReadFlag(root, "refresh")))
                        {
                            await weightsModel.RefreshAsync();
                        }

                        if (ReadFlag(root, "close"))
                        {
                            weightsMain?.OpenObjectWeightsWindow?.Close();
                        }

                        DiagnosticsHub.Record("object-weights-state", "Object weights state.", new
                        {
                            open = weightsMain?.OpenObjectWeightsWindow is not null,
                            values = weightsModel?.Snapshot(),
                            render = weightsModel?.RenderInfo,
                            cost = weightsModel?.Cost,
                        });
                        break;
                    }
                    case "myEnvironments":
                    {
                        // EV1: `open`/`close` the My Environments window; `days`/`skies`/`water` booleans and `filter` text set
                        // its filters; `select` (name) picks a row and `apply:true` applies it only to yourself; `item` (inventory
                        // item id, personal or library) applies that item without the window; `useShared:true` clears the local
                        // environment. Records the rows, the selection and the active local environment.
                        var envMain = GetUiTopLevel() as MainWindow;
                        if (ReadFlag(root, "open"))
                        {
                            _viewModel.ShowMyEnvironmentsCommand.Execute(null);
                        }

                        var envModel = envMain?.OpenMyEnvironmentsWindow?.Environments;
                        if (envModel is not null)
                        {
                            if (root.TryGetProperty("days", out var envDays) && envDays.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            {
                                envModel.ShowDays = envDays.GetBoolean();
                            }

                            if (root.TryGetProperty("skies", out var envSkies) && envSkies.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            {
                                envModel.ShowSkies = envSkies.GetBoolean();
                            }

                            if (root.TryGetProperty("water", out var envWater) && envWater.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            {
                                envModel.ShowWater = envWater.GetBoolean();
                            }

                            if (root.TryGetProperty("filter", out var envFilter) && envFilter.GetString() is { } envFilterText)
                            {
                                envModel.FilterText = envFilterText;
                            }

                            if (root.TryGetProperty("select", out var envSelect) && envSelect.GetString() is { } envSelectName)
                            {
                                envModel.SelectByName(envSelectName);
                            }

                            if (ReadFlag(root, "apply"))
                            {
                                await envModel.ApplySelectedAsync();
                            }
                        }

                        bool? envItemApplied = null;
                        if (root.TryGetProperty("item", out var envItem) && Guid.TryParse(envItem.GetString(), out var envItemId))
                        {
                            envItemApplied = false;
                            if (_viewModel.InventoryCache.TryGetItem(InventorySource.Personal, envItemId, out var envPersonal))
                            {
                                envItemApplied = await _viewModel.ApplyLocalEnvironmentAsync(envPersonal, InventorySource.Personal);
                            }
                            else if (_viewModel.InventoryCache.TryGetItem(InventorySource.Library, envItemId, out var envLibrary))
                            {
                                envItemApplied = await _viewModel.ApplyLocalEnvironmentAsync(envLibrary, InventorySource.Library);
                            }
                        }

                        if (ReadFlag(root, "useShared"))
                        {
                            _viewModel.ResetPersonalLighting();
                        }

                        if (ReadFlag(root, "close"))
                        {
                            envMain?.OpenMyEnvironmentsWindow?.Close();
                            envModel = null;
                        }

                        DiagnosticsHub.Record("my-environments", "My Environments state.", new
                        {
                            open = envModel is not null,
                            total = envModel?.TotalCount,
                            shown = envModel?.Items.Count,
                            rows = envModel?.Items.Take(40).Select(row => new { row.Name, row.KindText, row.SourceText, id = row.Item.Id }).ToArray(),
                            selected = envModel?.Selected?.Name,
                            status = envModel?.Status,
                            activeText = envModel?.ActiveText,
                            itemApplied = envItemApplied,
                            localActive = _viewModel.LocalEnvironmentActive,
                            localName = _viewModel.LocalEnvironmentName,
                            source = _viewModel.ActiveEnvironmentSource,
                        });
                        break;
                    }
                    case "statistics":
                    {
                        // SS1: `open` shows the Statistics window, `close` closes it; records the window's current values.
                        var statsMain = GetUiTopLevel() as MainWindow;
                        if (ReadFlag(root, "open"))
                        {
                            _viewModel.ShowStatisticsCommand.Execute(null);
                        }

                        if (ReadFlag(root, "close"))
                        {
                            statsMain?.OpenStatisticsWindow?.Close();
                        }

                        var statsWindow = statsMain?.OpenStatisticsWindow;
                        DiagnosticsHub.Record("statistics", "Statistics window state.", new
                        {
                            open = statsWindow is not null,
                            feeding = viewport?.FrameStatistics is not null,
                            values = statsWindow?.CurrentValues.Select(row => new { section = row.Section, label = row.Label, text = row.Text }).ToArray(),
                        });
                        break;
                    }
                    case "dayCycleEditor":
                    {
                        // EV3: `open:true` opens the day cycle editor on the day item named `item` (personal first, then
                        // library) or on a copy of the shared day, and waits for it to load. Then, in order: `name`,
                        // `track` (0 water, 1 ground, 2-4 skies), `time` (0..1), `clone` (source track), `clear:true`,
                        // `add:true`, `move` {from, to, copy}, `remove:true`, `tab`, `values` (field id -> value on the
                        // keyframe under the time slider), `textures`, `skip` "back"/"forward", `play:true` / `stop:true`,
                        // `apply:true`, `save:true`, `saveAs` (new name, no prompt), `close:true`. Records
                        // `day-cycle-editor-state` with the editor snapshot and the renderer's resolved lighting.
                        var dayMain = GetUiTopLevel() as MainWindow;
                        if (ReadFlag(root, "open") && dayMain is not null)
                        {
                            var dayItemName = ReadString(root, "item", string.Empty);
                            InventoryItem? dayItem = null;
                            var daySource = InventorySource.Personal;
                            if (dayItemName.Length > 0)
                            {
                                foreach (var candidateSource in new[] { InventorySource.Personal, InventorySource.Library })
                                {
                                    dayItem = _viewModel.InventoryCache.FindItems(candidateSource, item => MyEnvironmentsViewModel.IsSettingsItem(item)
                                        && string.Equals(item.Name, dayItemName, StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
                                    if (dayItem is not null)
                                    {
                                        daySource = candidateSource;
                                        break;
                                    }
                                }
                            }

                            dayMain.ShowDayCycleEditor(dayItem, daySource);
                            var dayDeadline = DateTime.UtcNow.AddSeconds(20);
                            while (DateTime.UtcNow < dayDeadline && dayMain.OpenDayCycleEditorWindow?.Editor is { IsActive: false } loading
                                && loading.Status.StartsWith("Could not", StringComparison.Ordinal) == false && loading.Status.Contains("is not a", StringComparison.Ordinal) == false
                                && loading.Status.StartsWith("No environment", StringComparison.Ordinal) == false)
                            {
                                await Task.Delay(100);
                            }
                        }

                        var day = dayMain?.OpenDayCycleEditorWindow?.Editor;
                        double dayEditMs = 0;
                        if (day is not null)
                        {
                            if (root.TryGetProperty("name", out var dayName) && dayName.GetString() is { } dayNameText)
                            {
                                day.Name = dayNameText;
                            }

                            if (TryReadNumber(root, "track", out var dayTrack))
                            {
                                day.SelectTrack((int)dayTrack);
                            }

                            if (TryReadNumber(root, "time", out var dayTime))
                            {
                                day.StopPlay();
                                day.SelectFrame((float)dayTime);
                            }

                            if (TryReadNumber(root, "clone", out var dayClone))
                            {
                                day.CloneTrackFrom((int)dayClone);
                            }

                            if (ReadFlag(root, "clear"))
                            {
                                day.ClearTrack();
                            }

                            if (ReadFlag(root, "add"))
                            {
                                day.AddFrame();
                            }

                            if (root.TryGetProperty("move", out var dayMove) && dayMove.ValueKind == JsonValueKind.Object
                                && TryReadNumber(dayMove, "from", out var dayFrom) && TryReadNumber(dayMove, "to", out var dayTo))
                            {
                                day.MoveKeyframe((float)dayFrom, (float)dayTo, ReadFlag(dayMove, "copy"));
                            }

                            if (ReadFlag(root, "remove"))
                            {
                                day.DeleteFrame();
                            }

                            var dayTab = ReadString(root, "tab", string.Empty);
                            if (dayTab.Length > 0)
                            {
                                dayMain!.OpenDayCycleEditorWindow!.SelectTab(dayTab);
                            }

                            if (root.TryGetProperty("values", out var dayValues) && dayValues.ValueKind == JsonValueKind.Object)
                            {
                                var dayWatch = System.Diagnostics.Stopwatch.StartNew();
                                foreach (var property in dayValues.EnumerateObject())
                                {
                                    if (property.Value.TryGetDouble(out var fieldValue))
                                    {
                                        day.SetValue(property.Name, fieldValue);
                                    }
                                }

                                dayEditMs = dayWatch.Elapsed.TotalMilliseconds;
                            }

                            if (root.TryGetProperty("textures", out var dayTextures) && dayTextures.ValueKind == JsonValueKind.Object)
                            {
                                foreach (var property in dayTextures.EnumerateObject())
                                {
                                    day.SetTexture(property.Name, property.Value.GetString() ?? string.Empty);
                                }
                            }

                            var daySkip = ReadString(root, "skip", string.Empty);
                            if (daySkip.Length > 0)
                            {
                                day.Skip(forward: string.Equals(daySkip, "forward", StringComparison.OrdinalIgnoreCase));
                            }

                            if (ReadFlag(root, "play") && day.IsPlaying == false)
                            {
                                day.TogglePlay();
                            }

                            if (ReadFlag(root, "stop"))
                            {
                                day.StopPlay();
                            }

                            if (ReadFlag(root, "apply"))
                            {
                                day.ApplyLocal();
                            }

                            if (ReadFlag(root, "save"))
                            {
                                await day.SaveAsync(saveAs: false);
                            }

                            var daySaveAs = ReadString(root, "saveAs", string.Empty);
                            if (daySaveAs.Length > 0)
                            {
                                var dayPrompt = day.PromptNameAsync;
                                day.PromptNameAsync = _ => Task.FromResult<string?>(daySaveAs);
                                try
                                {
                                    await day.SaveAsync(saveAs: true);
                                }
                                finally
                                {
                                    day.PromptNameAsync = dayPrompt;
                                }
                            }
                        }

                        var daySnapshot = day?.Snapshot();
                        if (ReadFlag(root, "close"))
                        {
                            dayMain?.OpenDayCycleEditorWindow?.Close();
                        }

                        var dayLighting = _viewModel.RenderEnvironmentLighting;
                        DiagnosticsHub.Record("day-cycle-editor-state", "Day cycle editor state.", new
                        {
                            open = dayMain?.OpenDayCycleEditorWindow is not null,
                            editMs = Math.Round(dayEditMs, 3),
                            editor = daySnapshot,
                            localActive = _viewModel.LocalEnvironmentActive,
                            localName = _viewModel.LocalEnvironmentName,
                            source = _viewModel.ActiveEnvironmentSource,
                            lighting = dayLighting is null ? null : new
                            {
                                sunDirection = FormattableString.Invariant($"{dayLighting.SunDirection.X:0.###}, {dayLighting.SunDirection.Y:0.###}, {dayLighting.SunDirection.Z:0.###}"),
                                cloudShadow = dayLighting.CloudShadow,
                                cloudVariance = dayLighting.CloudVariance,
                                moonBrightness = dayLighting.MoonBrightness,
                                waterFogDensity = dayLighting.WaterFogDensity,
                            },
                        });
                        break;
                    }
                    case "environmentEditor":
                    {
                        // EV2: `open` "sky"/"water" opens the fixed editor, on the settings item named `item` (personal
                        // first, then library) or a copy of what is showing; waits for it to load. `name` renames,
                        // `tab` selects a tab, `values` is a map of field id -> value, `textures` a map of key -> UUID,
                        // then `save:true`, `saveAs` (new item name, no prompt), `apply:true` (Apply only to myself),
                        // `close:true`. Records `environment-editor-state` with the editor snapshot and the renderer's
                        // resolved lighting values for the edited fields.
                        var editorMain = GetUiTopLevel() as MainWindow;
                        var editorOpen = ReadString(root, "open", string.Empty);
                        if (editorOpen.Length > 0 && editorMain is not null)
                        {
                            var editorKind = string.Equals(editorOpen, "water", StringComparison.OrdinalIgnoreCase) ? SettingsEditorKind.Water : SettingsEditorKind.Sky;
                            var editorItemName = ReadString(root, "item", string.Empty);
                            InventoryItem? editorItem = null;
                            var editorSource = InventorySource.Personal;
                            if (editorItemName.Length > 0)
                            {
                                foreach (var candidateSource in new[] { InventorySource.Personal, InventorySource.Library })
                                {
                                    editorItem = _viewModel.InventoryCache.FindItems(candidateSource, item => MyEnvironmentsViewModel.IsSettingsItem(item)
                                        && string.Equals(item.Name, editorItemName, StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
                                    if (editorItem is not null)
                                    {
                                        editorSource = candidateSource;
                                        break;
                                    }
                                }
                            }

                            editorMain.ShowEnvironmentEditor(editorKind, editorItem, editorSource);
                            var editorDeadline = DateTime.UtcNow.AddSeconds(20);
                            while (DateTime.UtcNow < editorDeadline && editorMain.OpenEnvironmentEditorWindow?.Editor is { IsActive: false } loading
                                && loading.Status.StartsWith("Could not", StringComparison.Ordinal) == false && loading.Status.Contains("is not a", StringComparison.Ordinal) == false)
                            {
                                await Task.Delay(100);
                            }
                        }

                        var editor = editorMain?.OpenEnvironmentEditorWindow?.Editor;
                        double editorEditMs = 0;
                        if (editor is not null)
                        {
                            if (root.TryGetProperty("name", out var editorName) && editorName.GetString() is { } editorNameText)
                            {
                                editor.Name = editorNameText;
                            }

                            var editorTab = ReadString(root, "tab", string.Empty);
                            if (editorTab.Length > 0)
                            {
                                editorMain!.OpenEnvironmentEditorWindow!.SelectTab(editorTab);
                            }

                            if (root.TryGetProperty("values", out var editorValues) && editorValues.ValueKind == JsonValueKind.Object)
                            {
                                var editorWatch = System.Diagnostics.Stopwatch.StartNew();
                                foreach (var property in editorValues.EnumerateObject())
                                {
                                    if (property.Value.TryGetDouble(out var fieldValue))
                                    {
                                        editor.SetValue(property.Name, fieldValue);
                                    }
                                }

                                editorEditMs = editorWatch.Elapsed.TotalMilliseconds;
                            }

                            if (root.TryGetProperty("textures", out var editorTextures) && editorTextures.ValueKind == JsonValueKind.Object)
                            {
                                foreach (var property in editorTextures.EnumerateObject())
                                {
                                    editor.SetTexture(property.Name, property.Value.GetString() ?? string.Empty);
                                }
                            }

                            if (ReadFlag(root, "apply"))
                            {
                                editor.ApplyLocal();
                            }

                            if (ReadFlag(root, "save"))
                            {
                                await editor.SaveAsync(saveAs: false);
                            }

                            var editorSaveAs = ReadString(root, "saveAs", string.Empty);
                            if (editorSaveAs.Length > 0)
                            {
                                var editorPrompt = editor.PromptNameAsync;
                                editor.PromptNameAsync = _ => Task.FromResult<string?>(editorSaveAs);
                                try
                                {
                                    await editor.SaveAsync(saveAs: true);
                                }
                                finally
                                {
                                    editor.PromptNameAsync = editorPrompt;
                                }
                            }
                        }

                        var editorSnapshot = editor?.Snapshot();
                        if (ReadFlag(root, "close"))
                        {
                            editorMain?.OpenEnvironmentEditorWindow?.Close();
                        }

                        var editorLighting = _viewModel.RenderEnvironmentLighting;
                        static string V3(System.Numerics.Vector3 value) => FormattableString.Invariant($"{value.X:0.####}, {value.Y:0.####}, {value.Z:0.####}");
                        static string V2(System.Numerics.Vector2 value) => FormattableString.Invariant($"{value.X:0.####}, {value.Y:0.####}");
                        DiagnosticsHub.Record("environment-editor-state", "Environment editor state.", new
                        {
                            open = editorMain?.OpenEnvironmentEditorWindow is not null,
                            editMs = Math.Round(editorEditMs, 3),
                            editor = editorSnapshot,
                            localActive = _viewModel.LocalEnvironmentActive,
                            localName = _viewModel.LocalEnvironmentName,
                            source = _viewModel.ActiveEnvironmentSource,
                            lighting = editorLighting is null ? null : new
                            {
                                cloudShadow = editorLighting.CloudShadow,
                                cloudVariance = editorLighting.CloudVariance,
                                cloudScale = editorLighting.CloudScale,
                                cloudScroll = V2(editorLighting.CloudScrollRate),
                                cloudTexture = editorLighting.CloudTextureId,
                                moonBrightness = editorLighting.MoonBrightness,
                                moonScale = editorLighting.MoonScale,
                                waterColor = V3(editorLighting.WaterColor),
                                waterFogDensity = editorLighting.WaterFogDensity,
                                waterFresnelScale = editorLighting.WaterFresnelScale,
                                wave1 = V2(editorLighting.WaterWave1Direction),
                                waterNormal = editorLighting.WaterNormalTextureId,
                            },
                        });
                        break;
                    }
                    case "personalLighting":
                    {
                        // PL1: `open` shows the window (which captures); `begin` captures without it; `values` is a
                        // map of field id -> value applied in order (timed); `reset` drops the personal sky. Records
                        // the active source and every field value.
                        if (ReadFlag(root, "open"))
                        {
                            _viewModel.ShowPersonalLightingCommand.Execute(null);
                        }

                        var personalBegan = ReadFlag(root, "begin") ? _viewModel.BeginPersonalLighting() : _viewModel.PersonalLightingActive;
                        double personalEditMs = 0;
                        var personalEdits = 0;
                        if (root.TryGetProperty("values", out var personalValues) && personalValues.ValueKind == JsonValueKind.Object)
                        {
                            var personalWatch = System.Diagnostics.Stopwatch.StartNew();
                            foreach (var property in personalValues.EnumerateObject())
                            {
                                if (property.Value.TryGetDouble(out var fieldValue))
                                {
                                    _viewModel.SetPersonalSkyValue(property.Name, (float)fieldValue);
                                    personalEdits++;
                                }
                            }

                            personalEditMs = personalWatch.Elapsed.TotalMilliseconds;
                        }

                        if (ReadFlag(root, "reset"))
                        {
                            _viewModel.ResetPersonalLighting();
                        }

                        DiagnosticsHub.Record("personal-lighting", "Personal lighting state.", new
                        {
                            began = personalBegan,
                            active = _viewModel.PersonalLightingActive,
                            source = _viewModel.ActiveEnvironmentSource,
                            edits = personalEdits,
                            editMs = Math.Round(personalEditMs, 3),
                            values = _viewModel.PersonalLightingActive
                                ? WorldPersonalSky.Fields.ToDictionary(field => field.Id, field => _viewModel.GetPersonalSkyValue(field.Id))
                                : null,
                        });
                        break;
                    }
                    case "renderExceptions":
                    {
                        // AV1: `open` shows Avatar display exceptions; `set` (a resident id) with `mode`
                        // never/always/default changes the override through the same path as the window. Records
                        // the override rows.
                        if (ReadFlag(root, "open"))
                        {
                            _viewModel.ShowAvatarRenderSettingsCommand.Execute(null);
                        }

                        if (ReadString(root, "search", string.Empty) is { Length: > 0 } exceptionQuery)
                        {
                            var exceptionMatches = await _viewModel.SearchResidentsForPickerAsync(exceptionQuery, _viewModel.SessionToken);
                            DiagnosticsHub.Record("render-exceptions", "Resident search.", new
                            {
                                query = exceptionQuery,
                                matches = exceptionMatches.Take(10).Select(match => new { match.Id, match.Name }).ToArray(),
                            });
                        }

                        if (Guid.TryParse(ReadString(root, "set", string.Empty), out var exceptionId))
                        {
                            _viewModel.SetAvatarRenderMode(exceptionId, ReadString(root, "mode", "default") switch
                            {
                                "never" => WorldAvatarRenderMode.NeverRender,
                                "always" => WorldAvatarRenderMode.AlwaysRender,
                                _ => WorldAvatarRenderMode.Normal,
                            });
                        }

                        var exceptionNames = await _viewModel.ResolveResidentNamesAsync(_viewModel.AvatarRenderModes.Keys.ToArray(), _viewModel.SessionToken);
                        DiagnosticsHub.Record("render-exceptions", "Render exception rows.", new
                        {
                            rows = _viewModel.AvatarRenderModes
                                .Select(pair => new { id = pair.Key, name = exceptionNames.GetValueOrDefault(pair.Key), setting = MainViewModel.AvatarRenderExceptionLabel(pair.Value) })
                                .ToArray(),
                        });
                        break;
                    }
                    case "scriptInfo":
                    {
                        // SL1: `open` shows Script info; `load` runs both tab loaders and records their header lines
                        // and first rows (`script-info` events).
                        if (ReadFlag(root, "open"))
                        {
                            _viewModel.ShowScriptInfoCommand.Execute(null);
                        }

                        if (ReadFlag(root, "load"))
                        {
                            object parcelResult;
                            try
                            {
                                var parcelView = await _viewModel.LoadParcelScriptInfoAsync(_viewModel.SessionToken);
                                parcelResult = new { parcelView.ParcelsListed, parcelView.MemoryUsed, parcelView.UrlsUsed, count = parcelView.Rows.Count, rows = parcelView.Rows.Take(8).ToArray() };
                            }
                            catch (Exception error) when (error is not OperationCanceledException)
                            {
                                parcelResult = new { error = error.GetType().Name, error.Message };
                            }

                            object avatarResult;
                            try
                            {
                                var avatarView = await _viewModel.LoadMyScriptInfoAsync(_viewModel.SessionToken);
                                avatarResult = new { avatarView.MemoryUsed, avatarView.UrlsUsed, count = avatarView.Rows.Count, rows = avatarView.Rows.Take(8).ToArray() };
                            }
                            catch (Exception error) when (error is not OperationCanceledException)
                            {
                                avatarResult = new { error = error.GetType().Name, error.Message };
                            }

                            DiagnosticsHub.Record("script-info", "Script info rows.", new { parcel = parcelResult, avatar = avatarResult });
                        }

                        break;
                    }
                    case "bumps":
                    {
                        // BU1: `open` shows Bumps, pushes and hits; `inject` (a resident id, optional `type` 1-5 and
                        // `magnitude`) feeds a synthetic MeanCollisionAlert through the normal path. Records the
                        // listed rows (named entries only, as the window lists them).
                        if (ReadFlag(root, "open"))
                        {
                            _viewModel.ShowBumpsCommand.Execute(null);
                        }

                        if (Guid.TryParse(ReadString(root, "inject", string.Empty), out var bumpPerp))
                        {
                            _viewModel.InjectCollisionForDiagnostics(
                                bumpPerp,
                                TryReadNumber(root, "type", out var bumpType) ? (byte)bumpType : (byte)1,
                                TryReadNumber(root, "magnitude", out var bumpMagnitude) ? (float)bumpMagnitude : 1f);
                        }

                        DiagnosticsHub.Record("bumps", "Bump rows.", new
                        {
                            rows = _viewModel.Collisions.Entries
                                .Select(entry => new { entry.Perpetrator, type = entry.Type.ToString(), entry.Magnitude, entry.Name, text = CollisionHistory.Describe(entry) })
                                .ToArray(),
                        });
                        break;
                    }
                    case "landmark":
                    {
                        // LM1: `create` makes a landmark for the agent's position (records "Landmark created." with the
                        // item id, name and description); `teleport` (an item id) teleports with that landmark: the
                        // request carries the landmark's asset id (LLAgent::teleportViaLandmark), read from the item.
                        if (ReadFlag(root, "create"))
                        {
                            _ = _viewModel.CreateLandmarkHereAsync();
                        }

                        if (root.TryGetProperty("teleport", out var landmarkTeleport)
                            && Guid.TryParse(landmarkTeleport.GetString(), out var landmarkItem)
                            && _viewModel.Client is { } landmarkClient)
                        {
                            _ = AwaitIgnoringErrorsAsync(TeleportWithLandmarkItemAsync(landmarkClient, landmarkItem));
                        }

                        break;
                    }
                    case "teleportHistory":
                    {
                        // TH1: `open` shows the window; `region` + `x`,`y`,`z` teleports to a region point (a history
                        // arrival); `teleport` (row index, newest first) teleports through the history row. Records rows.
                        if (ReadFlag(root, "open"))
                        {
                            _viewModel.ShowTeleportHistoryCommand.Execute(null);
                        }

                        var historyRows = _viewModel.TeleportHistory.Snapshot();
                        if (root.TryGetProperty("region", out var historyRegion) && historyRegion.ValueKind == JsonValueKind.String)
                        {
                            _ = _viewModel.TeleportToRegionPointAsync(
                                historyRegion.GetString() ?? string.Empty,
                                TryReadNumber(root, "x", out var historyX) ? historyX : 128,
                                TryReadNumber(root, "y", out var historyY) ? historyY : 128,
                                TryReadNumber(root, "z", out var historyZ) ? historyZ : 30);
                        }
                        else if (TryReadNumber(root, "teleport", out var historyIndex)
                            && (int)historyIndex >= 0 && (int)historyIndex < historyRows.Count)
                        {
                            _ = _viewModel.TeleportToHistoryEntryAsync(historyRows[(int)historyIndex]);
                        }

                        DiagnosticsHub.Record("teleport-history", "Teleport history rows.", new
                        {
                            rows = historyRows.Select(row => new
                            {
                                row.Title,
                                row.RegionName,
                                row.Date,
                                global = new[] { row.GlobalX, row.GlobalY, row.GlobalZ },
                                slurl = MainViewModel.TeleportHistorySlurl(row),
                            }).ToArray(),
                        });
                        break;
                    }
                    case "objectInspect":
                    {
                        // IN1: opens Object details for `ids` (root object ids; an empty list does nothing). The loaded
                        // rows are recorded as an `object-inspect` event.
                        var inspectIds = new List<Guid>();
                        if (root.TryGetProperty("ids", out var inspectIdArray) && inspectIdArray.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in inspectIdArray.EnumerateArray())
                            {
                                if (item.ValueKind == JsonValueKind.String && Guid.TryParse(item.GetString(), out var parsedId))
                                {
                                    inspectIds.Add(parsedId);
                                }
                            }
                        }

                        _viewModel.RequestObjectInspect(inspectIds);
                        DiagnosticsHub.Record("object-inspect", "Object details requested.", new { ids = inspectIds });
                        break;
                    }
                    case "cameraPreset":
                    {
                        // CP1: `preset` 0 Rear, 1 Front, 2 Side (persisted like the View panel's Camera view).
                        if (TryReadNumber(root, "preset", out var presetValue))
                        {
                            _viewModel.CameraPresetIndex = (int)presetValue;
                        }

                        var presetPose = _viewModel.RenderCamera.CapturePose();
                        var presetView = _viewModel.RenderCamera.CaptureView();
                        DiagnosticsHub.Record("camera", "Camera preset state.", new
                        {
                            preset = _viewModel.RenderCamera.Preset.ToString(),
                            eye = new[] { presetPose.Eye.X, presetPose.Eye.Y, presetPose.Eye.Z },
                            focus = new[] { presetPose.Focus.X, presetPose.Focus.Y, presetPose.Focus.Z },
                            avatar = new[] { presetView.Position.X, presetView.Position.Y, presetView.Position.Z },
                            heading = new[] { presetView.Heading.X, presetView.Heading.Y },
                        });
                        break;
                    }
                    case "regionRestart":
                    {
                        // RR1: `seconds` shows the countdown as a RegionRestartSeconds alert would (shake, sound,
                        // window); `cancel` closes it like "Region restart cancelled.". Records the state.
                        if (ReadFlag(root, "cancel"))
                        {
                            _viewModel.EndRegionRestart("diagnostics");
                        }
                        else if (TryReadNumber(root, "seconds", out var restartSeconds))
                        {
                            _viewModel.ShowRegionRestart(
                                root.TryGetProperty("name", out var restartName) && restartName.ValueKind == JsonValueKind.String
                                    ? restartName.GetString() ?? _viewModel.RegionName
                                    : _viewModel.RegionName,
                                (int)restartSeconds);
                        }

                        var restart = _viewModel.RegionRestart;
                        DiagnosticsHub.Record("region-restart", "Region restart state.", new
                        {
                            active = restart is not null,
                            restart?.RegionName,
                            remaining = restart?.RemainingSeconds(DateTimeOffset.UtcNow),
                            shaking = _viewModel.RenderCamera.IsShaking,
                            transitioning = _viewModel.RenderCamera.IsTransitioning,
                        });
                        break;
                    }
                    case "conversationLog":
                    {
                        // CL2: optional `logging` sets the persisted LogChat preference (and starts or stops the log);
                        // `open` shows the window. Records the rows (newest first) as a conversation-log event.
                        if (root.TryGetProperty("logging", out var loggingProperty)
                            && loggingProperty.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            _viewModel.Settings.LogChat = loggingProperty.ValueKind == JsonValueKind.True;
                            _viewModel.ApplyPreferences();
                        }

                        if (ReadFlag(root, "open"))
                        {
                            _viewModel.ShowConversationLogCommand.Execute(null);
                        }

                        if (ReadFlag(root, "save"))
                        {
                            _viewModel.SaveConversationLogNow();
                        }

                        DiagnosticsHub.Record("conversation-log", "Conversation log rows.", new
                        {
                            enabled = _viewModel.ConversationLogEnabled,
                            rows = _viewModel.ConversationLog.Snapshot()
                                .Select(entry => new { entry.Name, type = entry.Type.ToString(), entry.Time, entry.SessionId, entry.ParticipantId })
                                .ToArray(),
                        });
                        break;
                    }
                    case "avatarDrawInfo":
                        // DV1: the Develop avatar draw info text ({enabled}); /status renderer.avatarDrawInfo.
                        _viewModel.ShowAvatarDrawInfo = root.TryGetProperty("enabled", out var drawInfoProperty) == false
                            || drawInfoProperty.ValueKind != JsonValueKind.False;
                        break;
                    case "chatBubbles":
                        // A/B the nearby-chat bubble pass; "setting" also flips the persisted UseChatBubbles
                        // preference (official default off), which gates the bubble directory itself.
                        RequireViewport().ShowChatBubbles = root.TryGetProperty("enabled", out var chatBubblesProperty) == true
                            && chatBubblesProperty.ValueKind == JsonValueKind.True;
                        if (root.TryGetProperty("setting", out var chatBubbleSetting)
                            && chatBubbleSetting.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            _viewModel.WorldUseChatBubbles = chatBubbleSetting.ValueKind == JsonValueKind.True;
                        }
                        break;
                    case "nameTagDepth":
                        // A/B the official HUD depth test for name tags and hover text
                        // (enabled=false draws them through walls for comparison captures).
                        RequireViewport().NameTagDepthTesting = root.TryGetProperty("enabled", out var nameTagDepthProperty) == true
                            && nameTagDepthProperty.ValueKind == JsonValueKind.True;
                        break;
                    case "lookAt":
                        // Inject a LOOK_AT row locally (no simulator round trip) so the head motion is
                        // checkable offline and on live avatars: {avatar: guid, targetId?: guid,
                        // x,y,z?, type?, clear?}. Coordinates are an object-local offset when targetId
                        // is set and region metres otherwise. clear=true drops the target.
                        if (Guid.TryParse(ReadString(root, "avatar"), out var lookAtAvatarId) == false
                            || lookAtAvatarId == Guid.Empty)
                        {
                            throw new HttpRequestException(400, "lookAt needs an avatar GUID.");
                        }

                        var lookAtClear = root.TryGetProperty("clear", out var lookAtClearProperty) == true
                            && lookAtClearProperty.ValueKind == JsonValueKind.True;
                        var lookAtTargetId = root.TryGetProperty("targetId", out var lookAtTargetProperty) == true
                            && lookAtTargetProperty.ValueKind == JsonValueKind.String
                            && Guid.TryParse(lookAtTargetProperty.GetString(), out var parsedLookAtTarget)
                                ? parsedLookAtTarget
                                : Guid.Empty;
                        var lookAtType = lookAtClear
                            ? SimMessages.LookAtTargetNone
                            : (byte)(TryReadNumber(root, "type", out var lookAtTypeNumber) ? (int)lookAtTypeNumber : SimMessages.LookAtTargetFocus);
                        _viewModel.InjectLookAt(
                            lookAtAvatarId,
                            lookAtTargetId,
                            new Vector3(
                                TryReadNumber(root, "x", out var lookAtX) ? (float)lookAtX : 0f,
                                TryReadNumber(root, "y", out var lookAtY) ? (float)lookAtY : 0f,
                                TryReadNumber(root, "z", out var lookAtZ) ? (float)lookAtZ : 0f),
                            lookAtType);
                        break;
                    case "avatarCloud":
                        // Force the loading-cloud state for one avatar (enabled=true) or a loaded body
                        // (enabled=false), so the cloud/tag path is testable offline and live.
                        if (Guid.TryParse(ReadString(root, "avatar"), out var cloudAvatarId) == false
                            || cloudAvatarId == Guid.Empty)
                        {
                            throw new HttpRequestException(400, "avatarCloud needs an avatar GUID.");
                        }

                        _viewModel.SetAvatarCloudOverride(
                            cloudAvatarId,
                            root.TryGetProperty("enabled", out var cloudProperty) == true
                                && cloudProperty.ValueKind == JsonValueKind.True);
                        break;
                    case "debugChat":
                        // One debug-channel (chat type 6) utterance through the nearby-chat path (SD1-SD3):
                        // {object: guid, text, name?, owner?: guid (default the agent / fixture self avatar)}.
                        if (Guid.TryParse(ReadString(root, "object"), out var debugChatObject) == false
                            || ReadString(root, "text") is not { Length: > 0 } debugChatText)
                        {
                            throw new HttpRequestException(400, "debugChat needs an object GUID and text.");
                        }

                        Guid? debugChatOwner = Guid.TryParse(ReadString(root, "owner", string.Empty), out var parsedDebugOwner) ? parsedDebugOwner : null;
                        _viewModel.InjectDebugChatForDiagnostics(
                            debugChatObject,
                            debugChatOwner,
                            ReadString(root, "name", "Debug fixture") ?? "Debug fixture",
                            debugChatText);
                        break;
                    case "setHoverText":
                    {
                        // Replaces one scene object's llSetText for captures: {object: guid, text ("" clears)}.
                        // The next simulator update of that object overwrites it again.
                        if (Guid.TryParse(ReadString(root, "object"), out var hoverObjectId) == false
                            || _viewModel.RenderScene.TryGetObject(hoverObjectId, out var hoverObject) == false
                            || hoverObject is null)
                        {
                            throw new HttpRequestException(404, "setHoverText needs the GUID of an object in the scene.");
                        }

                        var hoverText = ReadString(root, "text", string.Empty);
                        _viewModel.RenderScene.AddOrUpdate(hoverObject with
                        {
                            HoverText = string.IsNullOrEmpty(hoverText) ? null : hoverText,
                            HoverTextColor = hoverObject.HoverTextColor == default ? Vector4.One : hoverObject.HoverTextColor,
                        });
                        break;
                    }
                    case "chatBubble":
                        // Inject one nearby-chat utterance for a live capture: {avatar: guid, text: string}.
                        if (Guid.TryParse(ReadString(root, "avatar"), out var bubbleAvatarId)
                            && ReadString(root, "text") is { Length: > 0 } bubbleText)
                        {
                            _viewModel.AddChatBubble(bubbleAvatarId, bubbleText);
                        }
                        else
                        {
                            throw new HttpRequestException(400, "chatBubble needs an avatar GUID and text.");
                        }
                        break;
                    case "gpuStress":
                        // Weak-GPU simulation: draw the sky and the main scene pass `repeat` times a frame (1 = off),
                        // and/or `ballast` GPU-only draws before the frame (0 = off). A field left out is reset.
                        RequireViewport().GpuStressRepeat = TryReadNumber(root, "repeat", out var stressRepeat) == true
                            ? (int)stressRepeat
                            : 1;
                        RequireViewport().GpuBallastDraws = TryReadNumber(root, "ballast", out var ballastDraws) == true
                            ? (int)ballastDraws
                            : 0;
                        break;
                    case "gpuTiming":
                        var gpuTimingEnabled = root.TryGetProperty("enabled", out var gpuTimingProperty) == true
                            && gpuTimingProperty.ValueKind == JsonValueKind.True;
                        RequireViewport().SetGpuTiming(gpuTimingEnabled);
                        break;
                    case "gpuSceneSplit":
                        // GPU time of the main scene pass by draw class (renderer.gpuSceneSplit): `enabled`, and
                        // `every` = sample one frame in that many (default 4). resetPerformance starts a new window.
                        RequireViewport().SetGpuSceneSplit(
                            ReadFlag(root, "enabled"),
                            TryReadNumber(root, "every", out var gpuSplitEvery) ? (int)gpuSplitEvery : 0);
                        break;
                    case "crashReport":
                    {
                        // Writes a `manual` crash report (no failure) and records its path; GET /crash returns the text.
                        var manualReport = CrashReporter.Report("manual", exception: null, terminating: false, note: "Requested through the diagnostics port.");
                        DiagnosticsHub.Record("crash-report", manualReport is null ? "The report could not be written." : "Manual report written.", new { path = manualReport });
                        break;
                    }
                    case "crashTest":
                    {
                        // Raises a test exception to exercise the reporter. kind: "ui" (posted to the dispatcher),
                        // "frame" (thrown once from the viewport's frame callback, the path a per-frame update takes),
                        // "task" (a faulted task nobody observes) or "fatal" (a plain thread: ends the process).
                        var crashKind = ReadString(root, "kind", "ui");
                        DiagnosticsHub.Record("crash-report", "Crash test requested.", new { kind = crashKind });
                        switch (crashKind)
                        {
                            case "ui":
                                Dispatcher.UIThread.Post(static () => throw new InvalidOperationException("Crash test: thrown on the UI thread."));
                                break;
                            case "frame":
                            {
                                var crashViewport = RequireViewport();
                                EventHandler? once = null;
                                once = (_, _) =>
                                {
                                    crashViewport.FrameUpdating -= once;
                                    throw new InvalidOperationException("Crash test: thrown from the frame callback.");
                                };
                                crashViewport.FrameUpdating += once;
                                break;
                            }
                            case "task":
                                _ = Task.Run(static () => throw new InvalidOperationException("Crash test: unobserved task."));
                                _ = Task.Run(static async () =>
                                {
                                    await Task.Delay(500).ConfigureAwait(false);
                                    GC.Collect();
                                    GC.WaitForPendingFinalizers();
                                });
                                break;
                            case "fatal":
                                new Thread(static () => throw new InvalidOperationException("Crash test: unhandled on a plain thread.")) { Name = "Crash test" }.Start();
                                break;
                            default:
                                throw new ArgumentException("crashTest kind must be ui, frame, task or fatal.");
                        }

                        break;
                    }
                    case "lateSky":
                        // `enabled` false draws the sky first over the whole target (the old order).
                        RequireViewport().SetLateSky(ReadFlag(root, "enabled"));
                        break;
                    case "dynamicResolution":
                        // Session-only dynamic-resolution override (does not touch saved settings):
                        // {enabled: bool} or {clear: true} to return to the setting; optional
                        // source "cpu" pins the CPU heuristic, targetFps overrides the frame budget.
                        RequireViewport().SetDynamicResolutionOverride(
                            ReadFlag(root, "clear") == true ? null : ReadFlag(root, "enabled"),
                            string.Equals(ReadString(root, "source"), "cpu", StringComparison.OrdinalIgnoreCase) == true,
                            TryReadNumber(root, "targetFps", out var dynamicTargetFps) == true ? dynamicTargetFps : 0);
                        break;
                    case "renderPump":
                        // A/B switch for display-rate invalidation vs callback-only re-arming. The
                        // optional milliseconds interval probes whether sub-16 ms invalidation catches
                        // the 16.67 ms vsync more reliably.
                        RequireViewport().SetRenderPump(
                            ReadFlag(root, "enabled"),
                            TryReadNumber(root, "milliseconds", out var pumpMilliseconds) ? (int)pumpMilliseconds : 16);
                        break;
                    case "impostors":
                        // Billboard-impostor tier: the farthest remote avatars beyond the minimum
                        // distance switch from full skinned geometry to a baked camera-facing card.
                        RequireViewport().SetImpostors(
                            ReadFlag(root, "enabled"),
                            TryReadNumber(root, "limit", out var impostorLimit) ? (int)impostorLimit : WorldViewport.DefaultImpostorLimit,
                            TryReadNumber(root, "minimumDistance", out var impostorDistance) ? (float)impostorDistance : WorldViewport.DefaultImpostorMinimumDistance);
                        break;
                    case "avatarComplexity":
                        // Jelly-doll complexity limit (RenderAvatarMaxComplexity); 0 = unlimited. Avatars
                        // above the limit render as flat-coloured bodies with their attachments hidden.
                        _viewModel.WorldAvatarMaxComplexity = TryReadNumber(root, "limit", out var jellyLimit)
                            ? (int)jellyLimit
                            : 0;
                        break;
                    case "avatarComplexityMode":
                        // Official RenderAvatarComplexityMode: 0 = limits apply to everyone, 1 = always
                        // show friends, 2 = only show friends (everyone else is a jelly doll).
                        var complexityModeValue = TryReadNumber(root, "mode", out var modeNumber)
                            ? (int)modeNumber
                            : 0;
                        if (complexityModeValue is < 0 or > 2)
                        {
                            throw new ArgumentException("Pass \"mode\" as 0 (everyone), 1 (always show friends) or 2 (only show friends).");
                        }

                        _viewModel.WorldAvatarComplexityMode = (WorldAvatarComplexityMode)complexityModeValue;
                        break;
                    case "avatarSurfaceArea":
                        // Official RenderAutoMuteSurfaceAreaLimit A/B: with a non-zero complexity limit,
                        // worn linksets above this summed area become jelly dolls; 0 disables the rule.
                        _viewModel.WorldAvatarMaxAttachmentArea = TryReadNumber(root, "limit", out var areaLimit)
                            ? areaLimit
                            : 0;
                        break;
                    case "avatarRenderMode":
                        // Per-avatar visual-mute override (LLRenderMuteList): normal, always or never.
                        // Never always jelly-dolls the resident; always exempts them from the complexity
                        // limit; blocking still hides them either way.
                        if (Guid.TryParse(ReadString(root, "agent", string.Empty), out var muteAgentId) == false)
                        {
                            throw new ArgumentException("Pass the resident's agent UUID as \"agent\".");
                        }

                        var renderMode = ReadString(root, "mode", "normal").ToLowerInvariant() switch
                        {
                            "normal" => WorldAvatarRenderMode.Normal,
                            "always" or "alwaysrender" or "always_render" => WorldAvatarRenderMode.AlwaysRender,
                            "never" or "neverrender" or "never_render" or "jelly" => WorldAvatarRenderMode.NeverRender,
                            _ => throw new ArgumentException("Pass \"mode\" as normal, always or never."),
                        };
                        _viewModel.SetAvatarRenderMode(muteAgentId, renderMode);
                        break;
                    case "jellyColorize":
                        // Official COLORIZE_JELLYDOLLS compile option A/B: UUID spectrum vs grey4.
                        _viewModel.ColorizeJellyDolls = ReadFlag(root, "enabled");
                        break;
                    case "blockAvatar":
                        // Live test for the official AOA_INVISIBLE path: blocks (or with block=false,
                        // unblocks) a resident through the grid mute list so their body, attachments,
                        // name tag and impostor card disappear immediately.
                        if (Guid.TryParse(ReadString(root, "agent", string.Empty), out var blockAgentId) == false)
                        {
                            throw new ArgumentException("Pass the resident's agent UUID as \"agent\".");
                        }

                        var blockEnabled = root.TryGetProperty("block", out var blockProperty) == false
                            || blockProperty.ValueKind == JsonValueKind.True;
                        if (_viewModel.Client?.Chat is { } blockChat)
                        {
                            var blockName = ReadString(root, "name", string.Empty);
                            if (blockName.Length == 0)
                            {
                                blockName = blockChat.ServerMutes.FirstOrDefault(entry => entry.Id == blockAgentId)?.Name
                                    ?? blockAgentId.ToString();
                            }

                            _ = blockEnabled
                                ? _viewModel.BlockResidentAsync(blockAgentId, blockName, confirm: false)
                                : AwaitIgnoringErrorsAsync(blockChat.RemoveServerMuteAsync(blockAgentId, blockName, CancellationToken.None));
                        }

                        break;
                    case "materialChannels":
                        // Each flag disables one material texture channel for channel-isolation captures;
                        // an absent flag means the channel stays enabled.
                        RequireViewport().SetMaterialChannelDebug(
                            ReadFlag(root, "normal"),
                            ReadFlag(root, "specular"),
                            ReadFlag(root, "emissive"),
                            ReadFlag(root, "occlusion"));
                        break;
                    case "environmentMaps":
                        // A/B for the reflection-probe cubemaps: off samples the analytic sky gradient on
                        // every env-mapped surface (including the water's non-planar reflection). The
                        // camera-following default probe is disabled by this flag too; use
                        // `defaultProbe` to A/B it independently.
                        RequireViewport().SetEnvironmentMapsEnabled(ReadFlag(root, "enabled"));
                        break;
                    case "defaultProbe":
                        // A/B for the camera-following default reflection probe (official mDefaultProbe):
                        // it is the environment/ambient fallback only where no region probe cube is
                        // bound. `frameLoop.defaultProbe` reports enabled/ready/mipReady/captures.
                        RequireViewport().SetDefaultProbeEnabled(ReadFlag(root, "enabled"));
                        break;
                    case "probeIrradiance":
                        // A/B for the diffuse-irradiance convolution: on (default) the captured probe
                        // cubes' top mips are cosine-convolved so ambient is direction-aware; off keeps
                        // the plain mip chain. `frameLoop.probeIrradiance` reports the state/updates.
                        RequireViewport().SetProbeIrradianceEnabled(ReadFlag(root, "enabled"));
                        break;
                    case "flexiblePatch":
                        // FX2 A/B: off leaves flexies at the dynamic build's cadence (no per-flexie refresh).
                        // Optional uploadMode: range, union or orphan (default). Optional ring: buffer sets that
                        // whole-buffer writes rotate through (1-4, default 3; 1 is the single-buffer A/B).
                        RequireViewport().SetFlexiblePatchEnabled(ReadFlag(root, "enabled"));
                        if (TryReadNumber(root, "ring", out var flexibleRing) == true)
                        {
                            RequireViewport().SetFlexibleBufferRing((int)flexibleRing);
                        }

                        var flexibleUploadMode = ReadString(root, "uploadMode", string.Empty);
                        if (flexibleUploadMode.Length > 0 && RequireViewport().SetFlexiblePatchUploadMode(flexibleUploadMode) == false)
                        {
                            throw new InvalidOperationException("uploadMode must be range, union or orphan.");
                        }

                        DiagnosticsHub.Record("flexiblePatch", "Per-flexie refresh toggled.", new { enabled = ReadFlag(root, "enabled"), uploadMode = flexibleUploadMode });
                        break;
                    case "probeLightScale":
                        // A/B for RenderReflectionProbeMaxLocalLightAmbiance: irradiance passes of probes with
                        // ambiance above 4 darken local lights by 4 / ambiance. Takes effect on the next recapture.
                        RequireViewport().SetProbeLocalLightScaleEnabled(ReadFlag(root, "enabled"));
                        DiagnosticsHub.Record("probeLightScale", "Probe local-light scale toggled.", new { enabled = ReadFlag(root, "enabled") });
                        break;
                    case "liteMode":
                        // Lite mode: enabled switches the whole persisted mode (graphics bundle + lite render path);
                        // renderPath switches only the viewport's lite render path until the setting next changes
                        // (A/B at unchanged graphics settings). The pieces can then be set one by one: avatarPixels
                        // (clustering cell in rendered pixels, 0 off), avatarTriangles and avatarDraws (per-frame
                        // budgets for full-detail remote avatars, 0 no limit), pixelCull (smallest drawn batch radius
                        // in pixels, 0 the tier's own), depthCards (A/B: cards with depth and transmittance, default
                        // on). resetStats zeroes the simplifier counters.
                        if (root.TryGetProperty("enabled", out _))
                        {
                            _viewModel.WorldLiteMode = ReadFlag(root, "enabled");
                        }

                        if (root.TryGetProperty("renderPath", out _))
                        {
                            RequireViewport().SetCurrentValue(WorldViewport.LiteModeProperty, ReadFlag(root, "renderPath"));
                        }

                        if (root.TryGetProperty("visibleUploads", out _))
                        {
                            RequireViewport().LiteVisibleUploads = ReadFlag(root, "visibleUploads");
                        }

                        if (root.TryGetProperty("layerSeasoning", out var layerSeasoning) == true)
                        {
                            // true / false force it; anything else ("lite") follows lite mode again.
                            RequireViewport().LayerSeasoning = layerSeasoning.ValueKind switch
                            {
                                JsonValueKind.True => true,
                                JsonValueKind.False => false,
                                _ => null,
                            };
                        }

                        if (TryReadNumber(root, "mipTail", out var liteMipTail) == true)
                        {
                            RequireViewport().LiteMipTailSide = Math.Max(0, (int)liteMipTail);
                        }

                        if (root.TryGetProperty("cardPoseThrottle", out _))
                        {
                            RequireViewport().LiteCardPoseThrottle = ReadFlag(root, "cardPoseThrottle");
                        }

                        if (root.TryGetProperty("avatarMorphs", out _))
                        {
                            _viewModel.LiteAvatarMorphs = ReadFlag(root, "avatarMorphs");
                        }

                        if (root.TryGetProperty("deferTextures", out _))
                        {
                            _viewModel.LiteDeferTextures = ReadFlag(root, "deferTextures");
                        }

                        if (root.TryGetProperty("deferGeometry", out _))
                        {
                            _viewModel.LiteDeferGeometry = ReadFlag(root, "deferGeometry");
                        }

                        if (root.TryGetProperty("demandDecode", out _))
                        {
                            _viewModel.LiteDemandDecode = ReadFlag(root, "demandDecode");
                        }

                        if (TryReadNumber(root, "textureScale", out var liteTextureScale))
                        {
                            _viewModel.LiteTextureDemandScale = (float)liteTextureScale;
                        }

                        if (root.TryGetProperty("demandUploads", out _))
                        {
                            RequireViewport().LiteDemandUploads = ReadFlag(root, "demandUploads");
                        }

                        if (TryReadNumber(root, "cadence", out var liteCadence))
                        {
                            RequireViewport().LiteCadenceScale = liteCadence;
                        }

                        if (TryReadNumber(root, "pixelCull", out var litePixelCull))
                        {
                            RequireViewport().LitePixelCull = (float)litePixelCull;
                        }

                        if (TryReadNumber(root, "leafThinning", out var liteLeafThinning))
                        {
                            RequireViewport().LiteLeafThinning = (int)liteLeafThinning;
                        }

                        if (TryReadNumber(root, "shading", out var liteShading))
                        {
                            RequireViewport().LiteShading = (int)liteShading;
                        }

                        if (TryReadNumber(root, "pointLights", out var litePointLights))
                        {
                            RequireViewport().LitePointLights = (int)litePointLights;
                        }

                        if (TryReadNumber(root, "flatFaces", out var liteFlatFaces))
                        {
                            RequireViewport().LiteFlatFaces = (int)liteFlatFaces;
                        }

                        if (TryReadNumber(root, "flatFaceSize", out var liteFlatFaceSize))
                        {
                            RequireViewport().LiteFlatFaceMaximumSize = (float)liteFlatFaceSize;
                        }

                        if (TryReadNumber(root, "detail", out var liteDetail))
                        {
                            // 0-1 pins the lite scene detail; a negative value returns it to the controller.
                            RequireViewport().LiteDetailOverride = (float)liteDetail;
                        }

                        if (TryReadNumber(root, "avatarPixels", out var liteAvatarPixels))
                        {
                            RequireViewport().LiteAvatarPixels = (float)liteAvatarPixels;
                        }

                        if (TryReadNumber(root, "avatarTriangles", out var liteAvatarTriangles))
                        {
                            RequireViewport().LiteAvatarTriangleBudget = (int)liteAvatarTriangles;
                        }

                        if (TryReadNumber(root, "avatarDraws", out var liteAvatarDraws))
                        {
                            RequireViewport().LiteAvatarDrawBudget = (int)liteAvatarDraws;
                        }

                        if (root.TryGetProperty("depthCards", out _))
                        {
                            RequireViewport().LiteDepthCards = ReadFlag(root, "depthCards");
                        }

                        if (ReadFlag(root, "resetStats") == true)
                        {
                            WorldMeshClusterSimplifier.ResetTotals();
                        }

                        break;
                    case "shadowTaps":
                        // Shadow PCF A/B: taps 0 = default (the official five hardware-compared taps),
                        // 1 = single hardware-compared tap; 2 and 3 select the default as well. The
                        // effective mode is reported as meshBuilds.shadowDrawStats.tapCount.
                        var shadowTapMode = TryReadNumber(root, "taps", out var shadowTapValue) ? (int)shadowTapValue : 0;
                        RequireViewport().SetShadowTapCountOverride(shadowTapMode);
                        break;
                    case "shadowCadence":
                        // Directional cascade capture cadence A/B: `frames` 1 refreshes dirty tiles every frame,
                        // default 3 (one capture frame in three).
                        RequireViewport().SetShadowCaptureCadence(TryReadNumber(root, "frames", out var shadowCadenceValue) ? (int)shadowCadenceValue : 3);
                        break;
                    case "shadowMultiDraw":
                        // E3 A/B: `enabled:false` draws opaque static shadow casters as per-cell runs instead of
                        // coalesced arena multi-draws.
                        RequireViewport().SetShadowArenaMultiDraw(ReadFlag(root, "enabled"));
                        break;
                    case "glStateTrace":
                        // Flicker hunting: `enabled` starts (and clears) or stops the main-pass GL state trace; results
                        // under /status renderer.glStateTrace.
                        RequireViewport().SetGlStateTrace(ReadFlag(root, "enabled"));
                        break;
                    case "shadowAvatarSmallCull":
                        // E3 A/B: `enabled:false` draws every remote-avatar shadow caster, even sub-texel ones
                        // (shadowDrawStats.skippedSmallAvatar counts the culled ones).
                        RequireViewport().SetShadowAvatarSmallCull(ReadFlag(root, "enabled"));
                        break;
                    case "shadowFinerCascade":
                        // AR6 A/B: `enabled:false` draws avatar casters into coarser cascades even when a finer
                        // captured cascade covers them (shadowCascades.skippedFinerCascade counts the skips).
                        RequireViewport().SetShadowFinerCascadeSkip(ReadFlag(root, "enabled"));
                        break;
                    case "shadowAvatarRuns":
                        // E3 A/B: `enabled:false` draws every opaque remote-avatar caster separately
                        // (shadowDrawStats.avatarRunMerges counts the batches folded into a previous draw).
                        RequireViewport().SetShadowAvatarRuns(ReadFlag(root, "enabled"));
                        break;
                    case "shadowStaticRefill":
                        // E3 A/B: `ms` is the minimum time between applying bounded static caster changes to the
                        // cached tile depth (default 2000; 0 refills on every capture frame).
                        RequireViewport().SetShadowStaticRefillInterval(TryReadNumber(root, "ms", out var shadowRefillValue) ? (int)shadowRefillValue : 2000);
                        break;
                    case "shadowNearFlexible":
                        // G6 A/B: `enabled:false` stops refreshing the near cascade on flexible swaps between
                        // cadence captures (a waving flag then self-shadows from its stale pose).
                        RequireViewport().SetShadowNearFlexibleRefresh(ReadFlag(root, "enabled"));
                        break;
                    case "shadowCascades":
                        // Directional cascade A/B: cascades 0 = quality default (4 on High/Ultra, 2 on
                        // Balanced/Low), 2 or 4 force the layout. frameLoop.shadowCascades reports it.
                        var shadowCascadeMode = TryReadNumber(root, "cascades", out var shadowCascadeValue) ? (int)shadowCascadeValue : 0;
                        RequireViewport().SetShadowCascadeCountOverride(shadowCascadeMode);
                        break;
                    case "staticAssemblyPool":
                        // Static cell assembly buffer pool A/B: `enabled:false` leaves replaced cell
                        // arrays to the GC. Stats under meshBuilds.staticAssembly (pendingBytes, rents...).
                        RequireViewport().SetStaticAssemblyPoolEnabled(ReadFlag(root, "enabled"));
                        break;
                    case "dof":
                        // Official RenderDepthOfField A/B and lens setup. `enabled` switches the effect;
                        // optional `focus` (metres), `fnumber`, `focalLength` (mm), `maxCof` (px) and
                        // `resScale` override the camera/lens defaults; `debug` shows the CoC map.
                        // `frameLoop.dof` reports the effective focus and lens parameters.
                        var dofEnabled = ReadFlag(root, "enabled");
                        var dofFocus = TryReadNumber(root, "focus", out var dofFocusValue) ? (float)dofFocusValue : 0f;
                        var dofFNumber = TryReadNumber(root, "fnumber", out var dofFNumberValue) ? (int)dofFNumberValue : 0;
                        var dofFocalLength = TryReadNumber(root, "focalLength", out var dofFocalValue) ? (int)dofFocalValue : 0;
                        var dofMaxCof = TryReadNumber(root, "maxCof", out var dofCofValue) ? (float)dofCofValue : 0f;
                        var dofResScale = TryReadNumber(root, "resScale", out var dofScaleValue) ? (float)dofScaleValue : 0f;
                        var dofDebug = ReadFlag(root, "debug");
                        RequireViewport().SetDepthOfFieldEnabled(dofEnabled);
                        if (root.TryGetProperty("autoFocus", out var dofAutoFocusProperty) == true)
                        {
                            RequireViewport().SetDepthOfFieldAutoFocus(dofAutoFocusProperty.ValueKind != JsonValueKind.False);
                        }
                        if (dofFocus > 0f)
                        {
                            RequireViewport().SetDepthOfFieldFocus(dofFocus);
                        }
                        RequireViewport().SetDepthOfFieldLens(dofFNumber, dofFocalLength, dofMaxCof, dofResScale);
                        RequireViewport().SetDepthOfFieldDebug(dofDebug);
                        break;
                    case "materialDebug":
                        // Tint PBR faces magenta so live PBR content is findable in a capture.
                        RequireViewport().SetDebugTintPbr(ReadFlag(root, "pbr"));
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
                    case "waterRefraction":
                        // A/B switch for the screen-space refraction copy and shaded water sampling.
                        RequireViewport().SetWaterRefractionEnabled(ReadFlag(root, "enabled"));
                        break;
                    case "waterShoreline":
                        // A/B switch for the depth-based shoreline fade while refraction stays on.
                        RequireViewport().SetWaterShorelineEnabled(ReadFlag(root, "enabled"));
                        break;
                    case "waterRefractionBlur":
                        // A/B switch for the 4-tap refraction-copy filter (raw sample when off).
                        RequireViewport().SetWaterRefractionBlurEnabled(ReadFlag(root, "enabled"));
                        break;
                    case "waterReflection":
                        // A/B switch for the whole-scene planar water reflection (mirrored camera).
                        RequireViewport().SetWaterReflectionEnabled(ReadFlag(root, "enabled"));
                        break;
                    case "waterReflectionDebug":
                        // Shows the raw planar reflection texture on the water surface.
                        RequireViewport().SetWaterReflectionDebugEnabled(ReadFlag(root, "enabled"));
                        break;
                    case "waterExclusion":
                        // A/B switch for the invisiprim/water-exclusion mask; refraction stays on.
                        RequireViewport().SetWaterExclusionEnabled(ReadFlag(root, "enabled"));
                        break;
                    case "waterExclusionDebug":
                        // Tints the sampled mask over the water (magenta masked / cyan surface).
                        RequireViewport().SetWaterExclusionDebugEnabled(ReadFlag(root, "enabled"));
                        break;
                    case "waterDepthDebug":
                        // Paints the shoreline inputs on the water: red = depth-copy sample,
                        // green = shoreline fade, blue = distortion strength.
                        RequireViewport().SetWaterDepthDebugEnabled(ReadFlag(root, "enabled"));
                        break;
                    case "legacyBump":
                        // Forces the legacy TextureEntry emboss bump on every classic material
                        // (mode 0 = off/material default, 1 = brightness, 2 = darkness, 3 = both)
                        // for an A/B capture; drawStats.legacyBumpOverride echoes the mode.
                        RequireViewport().SetLegacyBumpOverride(
                            TryReadNumber(root, "mode", out var legacyBumpMode) ? (int)legacyBumpMode : 0);
                        break;
                    case "tonemap":
                        // HDR scene target + tonemap A/B. `enabled` switches to the RGBA16F linear
                        // path (quality > Low); `mode` 1 = ACES Hill, 2 = Khronos Neutral; `exposure`
                        // and `mix` (0.7 default) tune the operator. frameLoop reports the effective
                        // hdrSceneActive/tonemap fields, including the LDR fallback.
                        RequireViewport().SetTonemap(
                            ReadFlag(root, "enabled"),
                            TryReadNumber(root, "mode", out var tonemapModeValue) ? (int)tonemapModeValue : 1,
                            TryReadNumber(root, "exposure", out var tonemapExposureValue) ? (float)tonemapExposureValue : 1f,
                            TryReadNumber(root, "mix", out var tonemapMixValue) ? (float)tonemapMixValue : 0.7f);
                        break;
                    case "invalidateStaticCells":
                        // Repeatable upload workload: every static cell is rebuilt and re-uploaded.
                        _viewModel.RenderScene.InvalidateAllStaticCells();
                        break;
                    case "staticArenaUploads":
                        // Upload A/B: `enabled:false` gives newly uploaded static cells their own buffers
                        // instead of writing into the shared arena (frameLoop.staticCellUpload times both).
                        RequireViewport().SetStaticArenaUploads(ReadFlag(root, "enabled"));
                        break;
                    case "avatarBlendMerge":
                        // AR2 A/B: false keeps hidden rigged alpha sections in place and one batch per rigged alpha
                        // group; applies from the next avatar overlay build (forced by an avatar geometry bump).
                        WorldAvatarOverlayBuilder.MergeAdjacentRiggedBlend = ReadFlag(root, "enabled");
                        RequireViewport().RequestAvatarOverlayRebuild();
                        break;
                    case "remoteAvatarArena":
                        // Upload A/B: `enabled:false` re-uploads the whole remote overlay into one exact-size
                        // buffer pair; optional `repackFraction` (0-1) sets when a mostly-changed overlay is
                        // repacked instead of written per avatar (meshBuilds.remoteAvatarArena,
                        // frameLoop.remoteAvatarUploadDetail); optional `gpuCopy` (bool) turns the GPU-side
                        // copy of resident avatars during a repack on or off; optional `contentReuse` (bool, AR9)
                        // keeps a rebuilt avatar's resident ranges when its bytes and triangles did not change.
                        RequireViewport().SetRemoteAvatarArena(
                            ReadFlag(root, "enabled"),
                            TryReadNumber(root, "repackFraction", out var remoteRepackFraction) ? remoteRepackFraction : null,
                            root.TryGetProperty("gpuCopy", out var remoteGpuCopy) && remoteGpuCopy.ValueKind is JsonValueKind.True or JsonValueKind.False
                                ? remoteGpuCopy.ValueKind == JsonValueKind.True
                                : null,
                            root.TryGetProperty("contentReuse", out var remoteContentReuse) && remoteContentReuse.ValueKind is JsonValueKind.True or JsonValueKind.False
                                ? remoteContentReuse.ValueKind == JsonValueKind.True
                                : null);
                        break;
                    case "ssr":
                        // Official RenderScreenSpaceReflections A/B (renderer.draw.screenSpaceReflections).
                        RequireViewport().SetScreenSpaceReflectionsEnabled(ReadFlag(root, "enabled"));
                        if (root.TryGetProperty("occlusionGuard", out var ssrGuard) && ssrGuard.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            // Skips rays for fragments hidden in the previous frame (forward-pass overdraw).
                            RequireViewport().SetScreenSpaceReflectionOcclusionGuard(ssrGuard.ValueKind == JsonValueKind.True);
                        }
                        break;
                    case "samplerBenchmark":
                        // Driver micro-benchmark: per-draw CPU cost after a texture change versus the number
                        // of active samplers (status renderer.samplerBenchmark after the next frame).
                        RequireViewport().RequestSamplerBenchmark();
                        break;
                    case "transparentOrder":
                        // Alpha-pass ordering A/B. `faceSort:false` draws static blend batches whole
                        // (the 8 m material buckets) instead of the per-face sorted runs;
                        // `particleInterleave:false` draws particles after all world alpha;
                        // `glowSuppression:false` skips the glow attenuation by blended faces;
                        // `resortDistance` (m) / `resortAngle` (deg) set the face re-sort thresholds;
                        // `sceneGlowAfterWaterMask:false` makes water-mask frames use the separate glow pass again.
                        // Stats: meshBuilds.drawStats.transparentOrder.
                        RequireViewport().SetTransparentOrderOptions(
                            ReadOptionalFlag(root, "faceSort"),
                            ReadOptionalFlag(root, "particleInterleave"),
                            ReadOptionalFlag(root, "glowSuppression"),
                            TryReadNumber(root, "resortDistance", out var resortDistance) ? (float)resortDistance : null,
                            TryReadNumber(root, "resortAngle", out var resortAngle) ? (float)resortAngle : null,
                            ReadOptionalFlag(root, "glowScreenCull"),
                            ReadOptionalFlag(root, "sceneGlow"),
                            ReadOptionalFlag(root, "sceneGlowAfterWaterMask"));
                        break;
                    case "textureStorage":
                        // Upload A/B: `enabled:false` uploads compressed textures level by level with
                        // glCompressedTexImage2D instead of glTexStorage2D + glCompressedTexSubImage2D
                        // (textureCache.compressedTextureStorage). Applies to later uploads.
                        RequireViewport().SetCompressedTextureStorage(ReadFlag(root, "enabled"));
                        break;
                    case "shadowStaticCache":
                        // Shadow A/B: `enabled:false` redraws every static caster on each directional cascade capture.
                        RequireViewport().SetShadowStaticCache(ReadFlag(root, "enabled"));
                        break;
                    case "dynamicOpaqueSort":
                        // Submission A/B: `enabled:false` draws avatar/dynamic opaque batches in mesh order
                        // instead of grouped by optional-map class and texture.
                        RequireViewport().SetDynamicOpaqueSort(ReadFlag(root, "enabled"));
                        break;
                    case "opaqueOrder":
                        // Overdraw A/B: `mode` 0 = state-sorted opaque submission (default), 1 = strict
                        // front-to-back (static arena and dynamic opaque lists). Compare gpuStagesAverage.
                        RequireViewport().SetOpaqueOrder((int)ReadNumber(root, "mode"));
                        break;
                    case "depthPrepass":
                        // Overdraw A/B: `enabled:false` skips the static opaque depth pre-pass, `masked:false` only its
                        // alpha-masked part (meshBuilds.staticArena).
                        if (root.TryGetProperty("enabled", out _))
                        {
                            RequireViewport().SetDepthPrepass(ReadFlag(root, "enabled"));
                        }

                        if (root.TryGetProperty("masked", out _))
                        {
                            RequireViewport().SetMaskedDepthPrepass(ReadFlag(root, "masked"));
                        }
                        break;
                    case "opaqueStaticExperiment":
                        // Overdraw bound, main view: `mode` 1 redraws the static opaque list (LEQUAL), 2 redraws it
                        // depth-rejected with colour writes off, 3 skips it, 0 normal. Compare gpuStagesAverage.
                        RequireViewport().SetOpaqueStaticExperiment((int)ReadNumber(root, "mode"));
                        break;
                    case "staticMultiDraw":
                        // Submission A/B: `enabled:false` issues one glDrawElements per sorted arena batch
                        // instead of one multi-draw per same-material run (meshBuilds.staticArena).
                        RequireViewport().SetStaticMultiDraw(ReadFlag(root, "enabled"));
                        break;
                    case "staticLayerMerge":
                        // Submission A/B: `enabled:false` draws layer-merge groups batch by batch again
                        // (meshBuilds.staticArena layerMerge, lastLayerMergedDraws/Members).
                        RequireViewport().SetStaticLayerMerge(ReadFlag(root, "enabled"));
                        break;
                    case "textureWriteBench":
                        // Times synthetic BC1 writes (array layers vs plain 2D, first write vs rewrite, level 0 vs
                        // tail, glFinish after each) on the next frame; result in textureCache.textureArrays.writeBench.
                        RequireViewport().RequestTextureWriteBench();
                        break;
                    case "verifyStaticArena":
                        // Reads every arena cell back on the next frame and compares vertices and indices with the
                        // CPU copy (forces a GPU sync); result in meshBuilds.staticArena.verify and the event log.
                        RequireViewport().RequestStaticArenaVerify();
                        break;
                    case "staticCellPatch":
                        // Upload A/B: `enabled:false` re-uploads every rebuilt cell whole instead of writing only
                        // the vertex blocks that differ from its GPU copy (meshBuilds.staticArena cellPatch*).
                        RequireViewport().SetStaticCellPatch(ReadFlag(root, "enabled"));
                        break;
                    case "staticDrawSort":
                        // Submission A/B: `enabled:false` draws arena cells cell by cell instead of
                        // the cross-cell texture-sorted opaque pass (meshBuilds.staticArena).
                        RequireViewport().SetStaticDrawSort(ReadFlag(root, "enabled"));
                        break;
                    case "cas":
                        // AMD FidelityFX contrast-adaptive sharpening A/B (RenderCASSharpness). Only
                        // active with the HDR tonemap path; `sharpness` 0..1, default 0.4 when the
                        // action omits it, `enabled:false` or sharpness 0 turns the pass off.
                        RequireViewport().SetCasSharpness(ReadFlag(root, "enabled")
                            ? TryReadNumber(root, "sharpness", out var casSharpnessValue) ? (float)casSharpnessValue : WorldViewport.OfficialCasSharpness
                            : 0f);
                        break;
                    case "jpeg2000Decoder":
                        // `threads` caps the threads one large texture decode may use (1 = decode worker only).
                        // Already-decoded textures stay cached; flush or relog to re-decode.
                        if (TryReadNumber(root, "threads", out var decodeThreads))
                        {
                            TextureImageService.DecodeThreads = Math.Clamp((int)decodeThreads, 1, 64);
                        }
                        break;
                    case "avatarAnimation":
                        // A/B switch for frame-pacing work: stop or resume the 30 Hz pose tick while
                        // leaving the 3D view rendering.
                        _viewModel.PauseAvatarAnimation = ReadFlag(root, "enabled") == false;
                        break;
                    case "avatarParallel":
                        // A/B switch for the per-avatar parallel pose prepass; off keeps the worker's
                        // serial sampling/pose path for comparison.
                        _viewModel.AvatarParallelPosingEnabled = ReadFlag(root, "enabled");
                        break;
                    case "constraintsEnabled":
                        // A/B switch for the joint-constraint solver: off leaves constrained .anm
                        // content on its keyframe curves for a numeric before/after via /skeleton.
                        _viewModel.ConstraintSolvingEnabled = ReadFlag(root, "enabled");
                        break;
                    case "banLines":
                    {
                        // Synthetic parcel-collision state for offline/live inspection. mode is
                        // blocked (yellow), banned (5000 m wall) or pass (green); cellX/cellY and
                        // cellWidth/cellHeight choose the blocked rectangle (4 m cells), defaulting
                        // to a 16 m block around the avatar. clear=true removes it. displayMode
                        // (0 hide, 1 on collision, 2 on proximity) sets ShowBanLines and returns.
                        if (TryReadNumber(root, "displayMode", out var displayMode))
                        {
                            _viewModel.SetWorldBanLinesMode((int)displayMode);
                            break;
                        }

                        if (ReadFlag(root, "clear") == true)
                        {
                            _viewModel.InjectBanLines(null);
                            break;
                        }

                        var mode = ReadString(root, "mode", "blocked");
                        var position = _viewModel.Client?.Avatar.Location?.Position ?? new Vector3(128, 128, 0);
                        var cellX = TryReadNumber(root, "cellX", out var requestedX)
                            ? (int)requestedX
                            : (int)MathF.Floor(position.X / WorldParcelBanLines.GridStepMeters) - 2;
                        var cellY = TryReadNumber(root, "cellY", out var requestedY)
                            ? (int)requestedY
                            : (int)MathF.Floor(position.Y / WorldParcelBanLines.GridStepMeters) - 2;
                        var cellWidth = TryReadNumber(root, "cellWidth", out var requestedWidth) ? (int)requestedWidth : 4;
                        var cellHeight = TryReadNumber(root, "cellHeight", out var requestedHeight) ? (int)requestedHeight : 4;
                        var banned = string.Equals(mode, "banned", StringComparison.OrdinalIgnoreCase);
                        var pass = string.Equals(mode, "pass", StringComparison.OrdinalIgnoreCase);
                        _viewModel.InjectBanLines(
                            WorldParcelBanLines.CreateBitmap(cellX, cellY, cellWidth, cellHeight),
                            banned,
                            pass);
                        break;
                    }
                    case "takeOff":
                        // Avatar > Take off > Clothes: clothing is a wearable type name (shirt, pants, ...) or
                        // "all"; the result lands in the take-off event category.
                        {
                            var clothing = ReadString(root, "clothing", "all");
                            await Dispatcher.UIThread.InvokeAsync(() => _viewModel.TakeOffClothingAsync(clothing));
                        }
                        break;
                    case "inventoryLink":
                        // Creates item links in a folder. folder "cof" adds them to the Current Outfit Folder in one
                        // rewrite instead (AddItemsAsync); objects that are already attached are only re-linked, so
                        // this restores COF links for worn objects without re-rezzing them.
                        {
                            var linkClient = _viewModel.Client ?? throw new InvalidOperationException("Not connected.");
                            var linkTargets = root.TryGetProperty("items", out var linkItems) && linkItems.ValueKind == JsonValueKind.Array
                                ? linkItems.EnumerateArray().Select(value => Guid.Parse(value.GetString()!)).ToArray()
                                : [];
                            var linkFolderText = ReadString(root, "folder", "cof");
                            if (linkFolderText == "cof")
                            {
                                // One rewrite per item: the batch add takes clothing and body parts only.
                                OutfitChangeResult? added = null;
                                foreach (var target in linkTargets)
                                {
                                    added = await linkClient.Appearance.AddItemAsync(target, replace: false, token).ConfigureAwait(true);
                                }

                                DiagnosticsHub.Record("inventory", "Outfit links added.", new
                                {
                                    count = linkTargets.Length,
                                    outfitVersion = added?.CurrentOutfit.Folder.Version,
                                    links = added?.CurrentOutfit.Links.Count,
                                });
                                break;
                            }

                            var linkFolder = Guid.Parse(linkFolderText);
                            var linked = new List<Guid>();
                            foreach (var target in linkTargets)
                            {
                                var link = await linkClient.Inventory.CreateItemLinkAsync(linkFolder, target, token).ConfigureAwait(true);
                                linked.Add(link.Id);
                            }

                            DiagnosticsHub.Record("inventory", "Item links created.", new { folder = linkFolder, count = linked.Count, links = linked });
                        }
                        break;
                    case "detachAll":
                        // Avatar > Take off > Detach all: every worn object link leaves the outfit in one rewrite.
                        await Dispatcher.UIThread.InvokeAsync(_viewModel.DetachAllAttachmentsAsync);
                        break;
                    case "selectNextPart":
                    {
                        // SN1: Build > Select Elements. `mode` next | previous | includeNext | includePrevious; needs a
                        // selection with linkedParts or faceMode on. The reply carries the resulting selection.
                        var stepViewport = RequireViewport();
                        if (Enum.TryParse<WorldSelectNextPartMode>(ReadString(root, "mode", "next"), ignoreCase: true, out var stepMode) == false)
                        {
                            throw new ArgumentException("mode must be next, previous, includeNext or includePrevious.");
                        }

                        var stepped = stepViewport.SelectNextPart(stepMode);
                        selectionResult = new
                        {
                            stepped,
                            selectedObjectIds = stepViewport.SelectedRootIds,
                            focusedObjectId = stepViewport.SelectedObjectId,
                            selectedFaces = stepViewport.SelectedFaces,
                        };
                        break;
                    }
                    case "uiControls":
                        // UI1: Avatar > Hide all controls. `visible` true|false sets it directly (no confirmation);
                        // `ui-controls` events report the collapsed tab strip and the floaters hidden with it.
                        _viewModel.UiControlsVisible = ReadFlag(root, "visible");
                        break;
                    case "doNotDisturb":
                    {
                        // DD1: Avatar > Do Not Disturb. `enabled` sets it (omitted toggles); `offer:true` raises a sample
                        // offer toast, which is held while Do Not Disturb is on and shown again when it ends.
                        await Dispatcher.UIThread.InvokeAsync(async () =>
                        {
                            if (root.TryGetProperty("enabled", out var dndEnabled))
                            {
                                await _viewModel.SetDoNotDisturbAsync(dndEnabled.ValueKind == JsonValueKind.True);
                            }
                            else if (root.TryGetProperty("offer", out _) == false)
                            {
                                await _viewModel.ToggleDoNotDisturbAsync();
                            }

                            var dndMain = GetUiTopLevel() as MainWindow;
                            if (ReadFlag(root, "offer") && dndMain is not null)
                            {
                                var sample = new PendingOffer("UserGiveItem", "Inventory offer", "Diagnostics offers you an item",
                                    "A sample offer for the Do Not Disturb check.", string.Empty, _ => Task.CompletedTask);
                                dndMain.ShowOfferToast(sample);
                            }

                            bool? libraryState = null;
                            try
                            {
                                libraryState = _viewModel.Client?.Agent.IsDoNotDisturb;
                            }
                            catch (InvalidOperationException)
                            {
                            }

                            DiagnosticsHub.Record("do-not-disturb", "Do Not Disturb state.", new
                            {
                                enabled = _viewModel.IsDoNotDisturb,
                                library = libraryState,
                                response = _viewModel.DoNotDisturbResponse,
                                heldToasts = dndMain?.HeldOfferToastCount ?? -1,
                                openToasts = dndMain?.OfferToasts.Count ?? -1,
                                systemRows = _viewModel.Notifications.System.Count,
                            });
                        });
                        break;
                    }
                    case "propertyLines":
                        // ShowPropertyLines: draw the ownership-coloured parcel boundary ribbons
                        // decoded from the simulator's ParcelOverlay chunks. Goes through the view
                        // model so the persisted preference and the UI toggle stay in sync.
                        _viewModel.WorldShowPropertyLines = ReadFlag(root, "enabled");
                        break;
                    case "parcelOwners":
                        // ShowParcelOwners: tint terrain with the ParcelOverlay ownership texture.
                        _viewModel.WorldShowParcelOwners = ReadFlag(root, "enabled");
                        break;
                    case "bulkUpload":
                        // File > Upload > Multiple files / Folder without the pickers: `files` (paths) or `folder`
                        // opens the confirmation; `scale1024` toggles the 1024 px checkbox; `prepare:true` encodes every
                        // texture without uploading and decodes it back; `close:true` closes. `upload:true` presses
                        // Upload and spends the shown L$.
                        {
                            var bulkMain = GetUiTopLevel() as MainWindow
                                ?? throw new InvalidOperationException("The main window is not available.");
                            if (root.TryGetProperty("files", out var bulkFiles) && bulkFiles.ValueKind == JsonValueKind.Array)
                            {
                                bulkMain.ShowBulkUploadWindow(bulkFiles.EnumerateArray().Select(file => file.GetString() ?? string.Empty).ToArray(), null);
                            }
                            else if (root.TryGetProperty("folder", out var bulkFolder) && bulkFolder.GetString() is { Length: > 0 } folderPath)
                            {
                                var collected = await Task.Run(() => BulkUploadPlanner.CollectFilesRecursive(folderPath)).ConfigureAwait(true);
                                bulkMain.ShowBulkUploadWindow(collected, folderPath);
                            }

                            var bulk = bulkMain.BulkUploadWindowInstance?.ViewModel;
                            if (bulk is not null && ReadOptionalFlag(root, "scale1024") is { } scale1024)
                            {
                                bulk.ScaleTo1024 = scale1024;
                            }

                            object? prepared = null;
                            if (bulk is not null && ReadOptionalFlag(root, "prepare") == true)
                            {
                                var plan = bulk.Plan;
                                prepared = await Task.Run(() => plan.Entries.Where(entry => entry.Kind == AssetUploadKind.Texture).Select(entry =>
                                {
                                    var started = Stopwatch.GetTimestamp();
                                    var codestream = BulkUploadPlanner.PrepareTexture(File.ReadAllBytes(entry.Path), entry.TargetWidth, entry.TargetHeight);
                                    var encodeMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                                    var decoded = LocalImageDecoder.DecodeOriginal(codestream);
                                    return new
                                    {
                                        entry.AssetName,
                                        bytes = codestream.Length,
                                        encodeMs = Math.Round(encodeMs, 1),
                                        decodedWidth = decoded?.Width,
                                        decodedHeight = decoded?.Height,
                                    };
                                }).ToArray()).ConfigureAwait(true);
                            }

                            if (bulk is not null && ReadOptionalFlag(root, "upload") == true)
                            {
                                // Runs in the background; read `status`/`uploaded` with later calls.
                                bulk.UploadCommand.Execute(null);
                            }

                            if (ReadOptionalFlag(root, "close") == true)
                            {
                                bulkMain.BulkUploadWindowInstance?.Close();
                            }

                            DiagnosticsHub.Record("bulk-upload", "Bulk upload state.", new
                            {
                                open = bulkMain.BulkUploadWindowInstance is not null,
                                count = bulk?.CountText,
                                cost = bulk?.CostText,
                                largeOptions = bulk?.ShowLargeTextureOptions,
                                scale1024 = bulk?.ScaleTo1024,
                                notice = bulk?.Notice,
                                folder = bulk?.FolderText,
                                status = bulk?.Status,
                                uploaded = bulk?.Uploaded,
                                failed = bulk?.Failed,
                                charged = bulk?.Charged,
                                entries = bulk?.Plan.Entries.Select(entry => new
                                {
                                    file = Path.GetFileName(entry.Path),
                                    kind = entry.Kind.ToString(),
                                    entry.AssetName,
                                    source = new[] { entry.SourceWidth, entry.SourceHeight },
                                    target = new[] { entry.TargetWidth, entry.TargetHeight },
                                    entry.Cost,
                                    entry.Large,
                                }).ToArray(),
                                prepared,
                            });
                        }

                        break;
                    case "selectionFilters":
                        // Build > Options: SelectOwnedOnly, SelectMovableOnly, SelectInvisibleObjects,
                        // SelectReflectionProbes, RectangleSelectInclusive. Omitted fields keep their value.
                        {
                            if (ReadOptionalFlag(root, "ownedOnly") is { } ownedOnly) _viewModel.WorldSelectOwnedOnly = ownedOnly;
                            if (ReadOptionalFlag(root, "movableOnly") is { } movableOnly) _viewModel.WorldSelectMovableOnly = movableOnly;
                            if (ReadOptionalFlag(root, "invisible") is { } invisible) _viewModel.WorldSelectInvisibleObjects = invisible;
                            if (ReadOptionalFlag(root, "reflectionProbes") is { } probes) _viewModel.WorldSelectReflectionProbes = probes;
                            if (ReadOptionalFlag(root, "surround") is { } surround) _viewModel.WorldRectangleSelectInclusive = surround;
                            var filterViewport = _viewportAccessor();
                            DiagnosticsHub.Record("selection-filters", "Selection filters.", new
                            {
                                ownedOnly = filterViewport?.SelectOwnedOnly,
                                movableOnly = filterViewport?.SelectMovableOnly,
                                invisible = filterViewport?.SelectInvisibleObjects,
                                reflectionProbes = filterViewport?.SelectReflectionProbes,
                                surround = filterViewport?.RectangleSelectInclusive,
                            });
                        }

                        break;
                    case "hiddenSelection":
                        // RenderHiddenSelections: additive GEQUAL silhouette pass behind occluders.
                        _viewModel.WorldShowHiddenSelection = ReadFlag(root, "enabled");
                        break;
                    case "highlightTransparent":
                        // View.HighlightTransparent (Ctrl+Alt+T): red alpha, green invisiprims.
                        _viewModel.WorldHighlightTransparent = ReadFlag(root, "enabled");
                        break;
                    case "physicsShapes":
                        // Develop > Render Metadata > Physics Shapes (RENDER_DEBUG_PHYSICS_SHAPES).
                        _viewModel.WorldShowPhysicsShapes = ReadFlag(root, "enabled");
                        break;
                    case "nameTags":
                        // AvatarNameTagMode: mode 0 Off, 1 On, 2 Show briefly (fade 10 s after coming into view).
                        {
                            var mode = (int)ReadNumber(root, "mode");
                            _viewModel.WorldShowNameTags = mode != 0;
                            _viewModel.WorldBriefNameTags = mode == 2;
                        }

                        break;
                    case "perfTune":
                        // World > Performance: every field is optional. enabled (AutoTuneFPS), targetFps, strategy
                        // (0 avatars, 1 both, 2 scene), lock, minDrawDistance/targetDrawDistance, impostorByDistance,
                        // impostorDistance, maxRenderTimeMs (RenderAvatarMaxART, 0 unlimited), profiling, drawDistance,
                        // open (shows the Performance window).
                        {
                            if (TryReadNumber(root, "targetFps", out var tuneTargetFps)) { _viewModel.WorldTargetFps = (int)tuneTargetFps; }
                            if (TryReadNumber(root, "strategy", out var tuneStrategy)) { _viewModel.WorldTuningStrategy = (int)tuneStrategy; }
                            if (TryReadNumber(root, "minDrawDistance", out var tuneMinDraw)) { _viewModel.WorldAutoTuneMinimumDrawDistance = (int)tuneMinDraw; }
                            if (TryReadNumber(root, "targetDrawDistance", out var tuneTargetDraw)) { _viewModel.WorldAutoTuneTargetDrawDistance = (int)tuneTargetDraw; }
                            if (TryReadNumber(root, "impostorDistance", out var tuneImpostorDistance)) { _viewModel.WorldAutoTuneImpostorDistance = (int)tuneImpostorDistance; }
                            if (TryReadNumber(root, "maxRenderTimeMs", out var tuneMaxRenderTime)) { _viewModel.WorldAvatarMaximumRenderTime = tuneMaxRenderTime; }
                            if (TryReadNumber(root, "drawDistance", out var tuneDrawDistance)) { _viewModel.WorldDrawDistance = (int)tuneDrawDistance; }
                            if (root.TryGetProperty("lock", out _)) { _viewModel.WorldAutoTuneLock = ReadFlag(root, "lock"); }
                            if (root.TryGetProperty("impostorByDistance", out _)) { _viewModel.WorldAutoTuneImpostorByDistance = ReadFlag(root, "impostorByDistance"); }
                            if (root.TryGetProperty("profiling", out _)) { _viewModel.WorldPerformanceProfiling = ReadFlag(root, "profiling"); }
                            if (root.TryGetProperty("enabled", out _)) { _viewModel.WorldAutoTuneFps = ReadFlag(root, "enabled"); }
                            if (root.TryGetProperty("open", out _) && ReadFlag(root, "open")) { _viewModel.ShowPerformanceCommand.Execute(null); }
                        }

                        break;
                    case "attachedLights":
                        // RenderAttachedLights: lights whose source prim is an attachment take part in light selection.
                        _viewModel.WorldRenderAttachedLights = ReadFlag(root, "enabled");
                        break;
                    case "attachedParticles":
                        // RenderAttachedParticles: particle sources on attachments emit (off lets live particles expire).
                        _viewModel.WorldRenderAttachedParticles = ReadFlag(root, "enabled");
                        break;
                    case "wireframe":
                        // Develop.Wireframe (Ctrl+Shift+R): scene batches drawn as triangle edges over grey.
                        _viewModel.WorldWireframe = ReadFlag(root, "enabled");
                        break;
                    case "lightRadius":
                        // RenderLightRadius: selected prims with a local light draw its influence sphere
                        // while the build manipulator is active.
                        _viewModel.WorldShowLightRadius = ReadFlag(root, "enabled");
                        break;
                    case "probeVolumes":
                        // RenderReflectionProbeVolumes: outline active reflection probe volumes.
                        _viewModel.WorldShowReflectionProbeVolumes = ReadFlag(root, "enabled");
                        break;
                    case "selectionOutlines":
                        // RenderHighlightSelections: show/hide selection silhouettes.
                        _viewModel.WorldShowSelectionOutlines = ReadFlag(root, "enabled");
                        break;
                    case "selectionBeam":
                        // ShowSelectionBeam: the grab beam particle trail.
                        _viewModel.WorldShowSelectionBeam = ReadFlag(root, "enabled");
                        break;
                    case "skyBeacons":
                        // Beacons floater "Show direction to: Sun/Moon" (official sunbeacon and
                        // moonbeacon settings); omitted fields keep their state.
                        if (root.TryGetProperty("sun", out _))
                        {
                            _viewModel.WorldSunBeacon = ReadFlag(root, "sun");
                        }

                        if (root.TryGetProperty("moon", out _))
                        {
                            _viewModel.WorldMoonBeacon = ReadFlag(root, "moon");
                        }

                        break;
                    case "parcelOverlay":
                    {
                        // Offline/fixture seed for the property-line pass: writes self, group and
                        // for-sale 4x4-cell blocks (west/south flags on their edges and the matching
                        // flags on the outside neighbours) and hands it to the viewport. clear:true
                        // restores the simulator-provided overlay.
                        if (ReadFlag(root, "clear") == true)
                        {
                            // Restore the simulator-provided overlay rather than clearing to null.
                            RequireViewport().SetParcelOverlay(_viewModel.RenderParcelOverlay);
                            break;
                        }

                        var avatarPosition = _viewModel.Client?.Avatar.Location?.Position ?? new Vector3(128, 128, 0);
                        var seedX = TryReadNumber(root, "cellX", out var requestedCellX)
                            ? Math.Clamp((int)requestedCellX, 0, 63)
                            : Math.Clamp((int)(avatarPosition.X / 4f) - 2, 0, 63);
                        var seedY = TryReadNumber(root, "cellY", out var requestedCellY)
                            ? Math.Clamp((int)requestedCellY, 0, 63)
                            : Math.Clamp((int)(avatarPosition.Y / 4f) - 2, 0, 63);
                        var cells = new byte[ParcelOverlaySnapshot.CellsPerEdge * ParcelOverlaySnapshot.CellsPerEdge];
                        SeedParcelBlock(cells, seedX, seedY, 4, 4, ParcelOwnershipCell.Self);
                        SeedParcelBlock(cells, seedX + 6, seedY, 3, 3, ParcelOwnershipCell.Group);
                        SeedParcelBlock(cells, seedX, seedY + 6, 3, 3, ParcelOwnershipCell.ForSale);
                        RequireViewport().SetParcelOverlay(
                            ParcelOverlaySnapshot.FromCells(
                                regionHandle: 0,
                                cells,
                                revision: Environment.TickCount64));
                        _viewModel.WorldShowPropertyLines = true;
                        break;
                    }
                    case "hoverTips":
                        // A/B switch for the hover tooltip (ShowHoverTips): off resolves no text, so
                        // the next pointer move closes the shell tooltip. `land` toggles land tips,
                        // which default off like ShowLandHoverTip.
                        _viewModel.HoverTipsEnabled = ReadFlag(root, "enabled");
                        if (root.TryGetProperty("land", out _) == true)
                        {
                            _viewModel.LandHoverTipsEnabled = ReadFlag(root, "land");
                        }

                        if (_viewModel.HoverTipsEnabled == false)
                        {
                            _viewModel.UpdateHoverTip(Guid.Empty, false, Vector3.Zero, false);
                        }

                        break;
                    case "avatarDebug":
                        WorldAvatarOverlayBuilder.DebugHideClassicBody = ReadFlag(root, "hideClassic");
                        WorldAvatarOverlayBuilder.DebugHideWornAttachments = ReadFlag(root, "hideWorn");
                        WorldAvatarOverlayBuilder.DebugHideAttachmentPoint = TryReadNumber(root, "hidePoint", out var hidePoint)
                            ? (int)hidePoint
                            : -1;
                        WorldAvatarOverlayBuilder.DebugHideLocalId = TryReadNumber(root, "hideLocalId", out var hideLocalId)
                            ? (long)hideLocalId
                            : -1;
                        WorldAvatarOverlayBuilder.DebugSoloLocalId = TryReadNumber(root, "soloLocalId", out var soloLocalId)
                            ? (long)soloLocalId
                            : -1;
                        WorldAvatarOverlayBuilder.DebugIgnoreAnimationPositions = ReadFlag(root, "ignorePosePositions");
                        WorldAvatarOverlayBuilder.DebugHideTextureId =
                            Guid.TryParse(ReadString(root, "hideTexture", string.Empty), out var hideTextureId)
                                ? hideTextureId
                                : Guid.Empty;
                        WorldAvatarOverlayBuilder.DebugFlipWornTextureV = ReadFlag(root, "flipWornV");
                        WorldAvatarOverlayBuilder.DebugHideOpaqueWhiteCards = ReadFlag(root, "hideWhiteCards");
                        WorldAvatarOverlayBuilder.DebugShowOnlyAttachmentPoint = TryReadNumber(root, "showPoint", out var showPoint)
                            ? (int)showPoint
                            : -1;
                        WorldAvatarOverlayBuilder.DebugResetWornTextureTransform = ReadFlag(root, "resetWornTransform");
                        WorldAvatarOverlayBuilder.DebugSculptDetail = TryReadNumber(root, "sculptDetail", out var sculptDetail)
                            ? (float)sculptDetail
                            : 0f;
                        WorldAvatarOverlayBuilder.DebugDoubleSidedWornMode = TryReadNumber(root, "doubleSidedMode", out var doubleSidedMode)
                            ? (int)doubleSidedMode
                            : ReadFlag(root, "doubleSidedWorn") ? 5 : 0;
                        RequireViewport().DebugUvChecker = ReadFlag(root, "uvChecker");
                        // AR10 A/B: keep the never-drawn (alpha-0 / transparent-texture) faces in the remote overlay.
                        WorldAvatarOverlayBuilder.ExcludeNeverDrawnRemoteFaces = ReadFlag(root, "keepHiddenFaces") == false;
                        // Debug filters do not touch an avatar's own revision, so explicitly invalidate
                        // the cached avatar fragments and the paced remote rebuild before requesting the
                        // rebuild; otherwise a filtered capture can silently show the previous state.
                        WorldAvatarOverlayBuilder.BumpDebugFilters();
                        RequireViewport().RequestImmediateAvatarOverlayRebuild();
                        _viewModel.RenderScene.DebugBumpAvatarGeometry();
                        break;
                    case "scriptDialog":
                        // Answer a pending script dialog by UUID. Pick one of: button label,
                        // buttonIndex (0-based, counting the hidden text-box marker), text (text-box
                        // dialogs), dismiss or mute. GET /scriptprompts lists the open prompts.
                        if (Guid.TryParse(ReadString(root, "id", string.Empty), out var dialogRequestId) == false)
                        {
                            throw new ArgumentException("Pass the script dialog UUID as \"id\".");
                        }

                        if (_viewModel.TryGetPendingScriptDialog(dialogRequestId, out var pendingDialog) == false)
                        {
                            throw new ArgumentException("No pending script dialog with that id. GET /scriptprompts lists the open prompts.");
                        }

                        if (ReadFlag(root, "dismiss") == true)
                        {
                            _ = _viewModel.DismissScriptDialogAsync(pendingDialog);
                        }
                        else if (ReadFlag(root, "mute") == true)
                        {
                            _ = _viewModel.MuteScriptDialogAsync(pendingDialog);
                        }
                        else if (root.TryGetProperty("text", out var dialogText) == true)
                        {
                            _ = _viewModel.SubmitScriptDialogTextAsync(pendingDialog, dialogText.GetString() ?? string.Empty);
                        }
                        else if (TryReadNumber(root, "buttonIndex", out var dialogButtonIndex))
                        {
                            if (ScriptPromptParsing.TryResolveDialogButtonIndex(
                                    pendingDialog.Buttons,
                                    (int)dialogButtonIndex,
                                    out var resolvedButtonIndex) == false)
                            {
                                throw new ArgumentException("buttonIndex does not name a reply button (0-based, excluding the text-box marker).");
                            }

                            _ = _viewModel.ReplyScriptDialogAsync(pendingDialog, resolvedButtonIndex);
                        }
                        else
                        {
                            var dialogButtonLabel = ReadString(root, "button", string.Empty);
                            if (ScriptPromptParsing.TryResolveDialogButton(
                                    pendingDialog.Buttons,
                                    dialogButtonLabel,
                                    out var labeledButtonIndex) == false)
                            {
                                throw new ArgumentException($"No reply button '{dialogButtonLabel}'. GET /scriptprompts lists the buttons.");
                            }

                            _ = _viewModel.ReplyScriptDialogAsync(pendingDialog, labeledButtonIndex);
                        }

                        break;
                    case "scriptPermission":
                        // Answer a pending script permission prompt. "granted" is an array (or single
                        // string) of permission names/aliases; deny:true answers none. The answer is
                        // clamped to what the script actually requested.
                        if (Guid.TryParse(ReadString(root, "id", string.Empty), out var permissionRequestId) == false)
                        {
                            throw new ArgumentException("Pass the permission prompt UUID as \"id\".");
                        }

                        if (_viewModel.TryGetPendingScriptPermission(permissionRequestId, out var pendingPermission) == false)
                        {
                            throw new ArgumentException("No pending script permission prompt with that id. GET /scriptprompts lists the open prompts.");
                        }

                        var grantedPermissions = ScriptPermissions.None;
                        if (ReadFlag(root, "deny") == false)
                        {
                            var permissionNames = new List<string>();
                            if (root.TryGetProperty("granted", out var grantedProperty))
                            {
                                if (grantedProperty.ValueKind == JsonValueKind.Array)
                                {
                                    foreach (var entry in grantedProperty.EnumerateArray())
                                    {
                                        if (entry.ValueKind == JsonValueKind.String)
                                        {
                                            permissionNames.Add(entry.GetString() ?? string.Empty);
                                        }
                                    }
                                }
                                else if (grantedProperty.ValueKind == JsonValueKind.String)
                                {
                                    permissionNames.Add(grantedProperty.GetString() ?? string.Empty);
                                }
                            }

                            if (permissionNames.Count == 0
                                || ScriptPromptParsing.TryParseScriptPermissions(permissionNames, out grantedPermissions) == false)
                            {
                                throw new ArgumentException("Pass \"granted\" as permission names (e.g. [\"animation\",\"attach\"]) or deny:true.");
                            }

                            grantedPermissions &= pendingPermission.Requested;
                        }

                        _ = _viewModel.AnswerScriptPermissionsAsync(
                            pendingPermission,
                            grantedPermissions,
                            muteObject: ReadFlag(root, "mute"));
                        break;
                    case "friendOffer":
                        // Send a friendship offer by agent UUID (GET /offers lists incoming ones).
                        if (Guid.TryParse(ReadString(root, "agent", string.Empty), out var offerAgentId) == false)
                        {
                            throw new ArgumentException("Pass the resident's agent UUID as \"agent\".");
                        }

                        var offerName = ReadString(root, "name", string.Empty);
                        if (offerName.Length == 0)
                        {
                            offerName = _viewModel.DisplayNameFor(offerAgentId, "Resident");
                        }

                        _ = _viewModel.OfferFriendshipAsync(offerAgentId, offerName, ReadString(root, "message", string.Empty));
                        break;
                    case "callingCardOffer":
                    {
                        // Sends OfferCallingCard to a resident (the official viewer has no UI for it; peers and tests do).
                        if (Guid.TryParse(ReadString(root, "agent", string.Empty), out var cardAgentId) == false)
                        {
                            throw new ArgumentException("Pass the resident's agent UUID as \"agent\".");
                        }

                        var cardClient = _viewModel.Client ?? throw new InvalidOperationException("Not connected.");
                        var cardTransaction = await cardClient.CallingCards.OfferAsync(cardAgentId, cancellationToken: token);
                        DiagnosticsHub.Record("calling-card", "Calling card offered.", new { agent = cardAgentId, transactionId = cardTransaction });
                        break;
                    }
                    case "friendRespond":
                        // Accept or decline a pending friendship offer from that resident.
                        if (Guid.TryParse(ReadString(root, "agent", string.Empty), out var friendAgentId) == false)
                        {
                            throw new ArgumentException("Pass the resident's agent UUID as \"agent\".");
                        }

                        if (_viewModel.TryGetPendingFriendshipOffer(friendAgentId, out var pendingFriendOffer) == false)
                        {
                            throw new ArgumentException("No pending friendship offer from that resident. GET /offers lists them.");
                        }

                        if (root.TryGetProperty("accept", out var acceptProperty) == false
                            || acceptProperty.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        {
                            throw new ArgumentException("Pass \"accept\" as true or false.");
                        }

                        _ = _viewModel.RespondToFriendshipOfferAsync(
                            pendingFriendOffer,
                            acceptProperty.ValueKind == JsonValueKind.True);
                        break;
                    case "friendRemove":
                        // Terminate an existing friendship (cleanup after a live relationship test).
                        if (Guid.TryParse(ReadString(root, "agent", string.Empty), out var removeFriendId) == false)
                        {
                            throw new ArgumentException("Pass the resident's agent UUID as \"agent\".");
                        }

                        var removeFriendName = ReadString(root, "name", string.Empty);
                        if (removeFriendName.Length == 0)
                        {
                            removeFriendName = _viewModel.DisplayNameFor(removeFriendId, "Resident");
                        }

                        _ = _viewModel.RemoveFriendAsync(removeFriendId, removeFriendName, confirm: false);
                        break;
                    case "sitOn":
                    {
                        // Sit on an object through the menu's path ({id}, optional offset x/y/z in the prim frame), then
                        // report placement after settleMs (default 3000): the self avatar's seat-local position and
                        // rotation, its parent, the parent's world transform, and the resolved world root the renderer uses.
                        if (Guid.TryParse(ReadString(root, "id", string.Empty), out var sitObjectId) == false)
                        {
                            throw new ArgumentException("Pass the seat's object UUID as \"id\".");
                        }

                        var sitOffset = new Vector3(
                            TryReadNumber(root, "x", out var sitX) ? (float)sitX : 0f,
                            TryReadNumber(root, "y", out var sitY) ? (float)sitY : 0f,
                            TryReadNumber(root, "z", out var sitZ) ? (float)sitZ : 0f);
                        await _viewModel.SitOnObjectAsync(sitObjectId, "object", sitOffset).ConfigureAwait(true);
                        await Task.Delay(TimeSpan.FromMilliseconds(TryReadNumber(root, "settleMs", out var settle) ? Math.Clamp(settle, 0, 20000) : 3000)).ConfigureAwait(true);
                        // The render scene is what the renderer places, so read the self avatar and its seat from it.
                        var sitScene = _viewModel.RenderScene.Capture(includeAttachmentState: false);
                        var sitById = new Dictionary<uint, WorldSceneObject>(sitScene.Objects.Count);
                        WorldSceneObject? selfObject = null;
                        foreach (var sceneObject in sitScene.Objects)
                        {
                            sitById[sceneObject.LocalId] = sceneObject;
                            if (sceneObject.Id == _viewModel.SelfId)
                            {
                                selfObject = sceneObject;
                            }
                        }

                        object? placement = null;
                        if (selfObject is not null)
                        {
                            sitById.TryGetValue(selfObject.ParentLocalId, out var parentObject);
                            var rootPose = WorldAvatarRoot.FromObject(selfObject, sitById);
                            var parentTransform = parentObject is null ? (Matrix4x4?)null : SecondLifeCoordinates.ResolveObjectTransform(parentObject, sitById);
                            placement = new
                            {
                                parentLocalId = selfObject.ParentLocalId,
                                parentId = parentObject?.Id,
                                parentIsSeat = parentObject?.Id == sitObjectId,
                                parentParentLocalId = parentObject?.ParentLocalId,
                                localPosition = new[] { selfObject.Position.X, selfObject.Position.Y, selfObject.Position.Z },
                                localRotation = new[] { selfObject.Rotation.X, selfObject.Rotation.Y, selfObject.Rotation.Z, selfObject.Rotation.W },
                                hover = selfObject.AvatarHoverHeight,
                                parentWorld = parentTransform is { } transform ? new[] { transform.M41, transform.M42, transform.M43 } : null,
                                renderedRoot = new[] { rootPose.Position.X, rootPose.Position.Y, rootPose.Position.Z },
                                renderedRotation = new[] { rootPose.Rotation.X, rootPose.Rotation.Y, rootPose.Rotation.Z, rootPose.Rotation.W },
                            };
                        }

                        effectResult = new
                        {
                            kind = "sitOn",
                            seat = sitObjectId,
                            seated = _viewModel.IsSeated,
                            placement,
                            lastSitResponse = _viewModel.LastSitResponse,
                        };
                        break;
                    }
                    case "walkTo":
                        // Client autopilot to a region point ({x, y, z}), the same path as the world menu's Walk to.
                        _ = _viewModel.WalkToWorldPointAsync(new Vector3((float)ReadNumber(root, "x"), (float)ReadNumber(root, "y"), (float)ReadNumber(root, "z")));
                        break;
                    case "sitGround":
                        // Sit the local avatar on the ground (tests the sit/stand pose, hover
                        // suppression and velocity-zeroing paths without a UI click). "stand" is
                        // handled earlier because it predates this switch.
                        _viewModel.SitGroundCommand.Execute(null);
                        break;
                    case "inventoryMenu":
                    {
                        // Inventory context menu (round 18): id selects that personal item (folder:true for a folder) and
                        // items:[ids] selects a set; the inventory-menu event lists every header ("Parent/Child" for submenus,
                        // " (disabled)" when greyed). invoke:"Header" runs that entry as a click would, autoConfirm answers its
                        // confirmation with yes, promptText answers its text prompt, and the action waits up to 90 s for an
                        // async command to finish. savePath replaces the file picker (a file for Save as…, a folder for
                        // Save selected as…). fromFolderWindow builds the menu a separate folder window shows.
                        var menuFromFolderWindow = ReadFlag(root, "fromFolderWindow");
                        var menuMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                        if (menuMain.InventoryWindowInstance is null)
                        {
                            menuMain.OpenInventoryWindow();
                        }

                        var menuWindow = menuMain.InventoryWindowInstance ?? throw new InvalidOperationException("The inventory window did not open.");
                        var menuInventory = menuWindow.ViewModel ?? throw new InvalidOperationException("The inventory is not loaded.");
                        if (Guid.TryParse(ReadString(root, "id", string.Empty), out var menuTargetId))
                        {
                            if (await menuInventory.RevealForDiagnosticsAsync(menuTargetId, ReadFlag(root, "folder")).ConfigureAwait(true) == false)
                            {
                                throw new InvalidOperationException($"Inventory row {menuTargetId:D} was not found.");
                            }

                            var revealed = menuInventory.SelectedNode;
                            menuInventory.SelectedNodes.Clear();
                            if (revealed is not null)
                            {
                                menuInventory.SelectedNodes.Add(revealed);
                                menuInventory.SelectedNode = revealed;
                            }
                        }
                        else if (root.TryGetProperty("items", out var menuItems) && menuItems.ValueKind == JsonValueKind.Array)
                        {
                            menuInventory.SelectForDiagnostics(menuItems.EnumerateArray().Select(value => Guid.Parse(value.GetString()!)).ToArray());
                        }

                        string? menuInvoked = null;
                        if (ReadString(root, "invoke", string.Empty) is { Length: > 0 } menuPath)
                        {
                            var menuEntry = Views.InventoryWindow.FindMenuItem(menuWindow.BuildMenuForDiagnostics(menuFromFolderWindow), menuPath)
                                ?? throw new InvalidOperationException($"The inventory menu has no '{menuPath}' entry for this selection.");
                            if (menuEntry.IsEnabled == false)
                            {
                                throw new InvalidOperationException($"The inventory menu entry '{menuPath}' is disabled.");
                            }

                            var savedMenuConfirm = _viewModel.ConfirmAsync;
                            if (ReadFlag(root, "autoConfirm"))
                            {
                                _viewModel.ConfirmAsync = (_, _) => Task.FromResult(true);
                            }

                            var savedMenuPrompt = menuInventory.PromptTextAsync;
                            if (root.TryGetProperty("promptText", out var menuPromptText) && menuPromptText.ValueKind == JsonValueKind.String)
                            {
                                var answer = menuPromptText.GetString();
                                menuInventory.PromptTextAsync = (_, _, _) => Task.FromResult(answer);
                                menuWindow.DiagnosticPromptText = answer;
                            }

                            menuWindow.DiagnosticSavePath = ReadString(root, "savePath", string.Empty) is { Length: > 0 } menuSavePath ? menuSavePath : null;
                            try
                            {
                                Views.InventoryWindow.InvokeMenuItem(menuEntry);
                                await Task.Delay(50).ConfigureAwait(true);
                                var menuDeadline = DateTime.UtcNow.AddSeconds(90);
                                while (menuEntry.Command is AsyncRelayCommand { IsRunning: true } && DateTime.UtcNow < menuDeadline)
                                {
                                    await Task.Delay(100).ConfigureAwait(true);
                                }
                            }
                            finally
                            {
                                _viewModel.ConfirmAsync = savedMenuConfirm;
                                menuInventory.PromptTextAsync = savedMenuPrompt;
                                menuWindow.DiagnosticSavePath = null;
                                menuWindow.DiagnosticPromptText = null;
                            }

                            menuInvoked = menuPath;
                        }

                        var menuSelected = menuInventory.SelectedNode;
                        DiagnosticsHub.Record("inventory-menu", "Inventory context menu.", new
                        {
                            invoked = menuInvoked,
                            status = menuInventory.Status,
                            selected = menuSelected?.Name,
                            selectedId = menuSelected?.TargetId,
                            selectedParentId = menuSelected?.ParentId,
                            selectedCount = menuInventory.SelectedSet.Count,
                            outfitList = menuInventory.LastOutfitListText,
                            worn = menuInventory.CurrentOutfit.Select(entry => entry.Name).ToArray(),
                            wornAttachment = menuSelected is null ? null : menuInventory.FindWornAttachment(menuSelected) is { } menuAttachment
                                ? new { id = menuAttachment.Id, flags = menuAttachment.Flags.ToString() }
                                : null,
                            headers = Views.InventoryWindow.MenuHeaders(menuWindow.BuildMenuForDiagnostics(menuFromFolderWindow)),
                        });
                        break;
                    }

                    case "openIm":
                    {
                        // Opens (or shows) a direct conversation the way the profile/list IM buttons do, so the RLV
                        // @startim gate can be observed; "opened" says whether a conversation exists afterwards.
                        if (Guid.TryParse(ReadString(root, "agent", string.Empty), out var openImAgent) == false)
                        {
                            throw new ArgumentException("Pass the resident's agent UUID as \"agent\".");
                        }

                        var openImResult = await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            _viewModel.OpenDirectMessage(openImAgent, ReadString(root, "name", "Resident"));
                            return _viewModel.Conversations.Any(conversation =>
                                conversation.Kind == ConversationKind.Direct && conversation.TargetId == openImAgent);
                        });
                        DiagnosticsHub.Record("chat", "Direct conversation requested.", new { agent = openImAgent, opened = openImResult });
                        chatResult = new { agent = openImAgent, opened = openImResult };
                        break;
                    }
                    case "inventoryOffer":
                        // Offer one inventory item by UUID (GET /inventory finds item ids).
                        if (Guid.TryParse(ReadString(root, "agent", string.Empty), out var inventoryOfferAgent) == false)
                        {
                            throw new ArgumentException("Pass the recipient's agent UUID as \"agent\".");
                        }

                        if (Guid.TryParse(ReadString(root, "item", string.Empty), out var inventoryOfferItem) == false)
                        {
                            throw new ArgumentException("Pass the inventory item UUID as \"item\".");
                        }

                        if (_viewModel.Client is not { } inventoryOfferClient)
                        {
                            throw new InvalidOperationException("Not connected.");
                        }

                        _ = AwaitIgnoringErrorsAsync(
                            inventoryOfferClient.Inventory.OfferItemAsync(inventoryOfferAgent, inventoryOfferItem));
                        break;
                    case "inventoryTrash":
                        // Move one inventory item to Trash; purge:true deletes it immediately. Used to
                        // clean up test items received by inventoryRespond.
                        if (Guid.TryParse(ReadString(root, "item", string.Empty), out var trashItemId) == false)
                        {
                            throw new ArgumentException("Pass the inventory item UUID as \"item\".");
                        }

                        if (_viewModel.Client is not { } trashClient)
                        {
                            throw new InvalidOperationException("Not connected.");
                        }

                        _ = TrashInventoryItemAsync(trashClient, trashItemId, ReadFlag(root, "purge"));
                        break;
                    case "gamepad":
                    {
                        // Gamepad (JS1): injects a controller sample for durationMs (default 1000) through the real
                        // translation path. lx/ly/rx/ry in [-1, 1] with +y = stick pushed up; lt/rt in [0, 1]; buttons is a
                        // comma list of south,east,west,north,select,start,leftStick,rightStick,leftShoulder,rightShoulder,
                        // dpadUp,dpadDown,dpadLeft,dpadRight. release:true ends an injection. Records a gamepad event.
                        if (GetUiTopLevel() is not MainWindow padWindow)
                        {
                            throw new InvalidOperationException("The main window is not available.");
                        }

                        static short Stick(JsonElement element, string name, bool flip) =>
                            TryReadNumber(element, name, out var value)
                                ? (short)Math.Clamp(Math.Round((flip ? -value : value) * 32767), -32767, 32767)
                                : (short)0;
                        static short Trigger(JsonElement element, string name) =>
                            TryReadNumber(element, name, out var value) ? (short)Math.Clamp(Math.Round(value * 32767), 0, 32767) : (short)0;
                        var padButtons = GamepadButtons.None;
                        foreach (var name in ReadString(root, "buttons", string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            padButtons |= Enum.TryParse<GamepadButtons>(name, ignoreCase: true, out var parsed)
                                ? parsed
                                : throw new ArgumentException($"Unknown gamepad button '{name}'.");
                        }

                        var padDuration = TryReadNumber(root, "durationMs", out var padMs) ? padMs : 1000;
                        padWindow.InjectGamepad(
                            new GamepadSample(Stick(root, "lx", false), Stick(root, "ly", true), Stick(root, "rx", false), Stick(root, "ry", true), Trigger(root, "lt"), Trigger(root, "rt"), padButtons),
                            TimeSpan.FromMilliseconds(ReadFlag(root, "release") ? 0 : Math.Clamp(padDuration, 0, 60000)));
                        DiagnosticsHub.Record("gamepad", "Gamepad state.", padWindow.GamepadDiagnostics);
                        break;
                    }

                    case "gameControlBindings":
                    {
                        // JS4 preferences: {settings:{...GameControlSettings JSON...}} replaces the saved Game Control
                        // preferences (camelCase, official action labels and AXIS_*/BUTTON_* names), {reset:true} restores
                        // the defaults, save:true also writes settings.json. Records gamepad-bindings with the compiled
                        // per-mode tables the next poll uses.
                        if (GetUiTopLevel() is not MainWindow bindingsWindow)
                        {
                            throw new InvalidOperationException("The main window is not available.");
                        }

                        if (ReadFlag(root, "reset"))
                        {
                            _viewModel.Settings.GameControl = new GameControlSettings();
                        }
                        else if (root.TryGetProperty("settings", out var bindingSettings) && bindingSettings.ValueKind == JsonValueKind.Object)
                        {
                            _viewModel.Settings.GameControl = bindingSettings.Deserialize<GameControlSettings>(ViewerSettings.SerializerOptions)
                                ?? throw new HttpRequestException(400, "gameControlBindings settings did not parse.");
                        }

                        if (ReadFlag(root, "save"))
                        {
                            _viewModel.Settings.Save();
                        }

                        DiagnosticsHub.Record("gamepad-bindings", "Game Control bindings.", bindingsWindow.GamepadDiagnostics);
                        break;
                    }

                    case "appearanceEditor":
                    {
                        // AP1 appearance editor. open:true opens it ({type} selects the first worn wearable of that
                        // wearable type, {item} a worn item id); {param, value} sets one slider's weight on the selected
                        // wearable (live preview); save:true / saveAs:true (with {name}) / revert:true run the buttons;
                        // close:true closes it. Records appearance-editor with the worn list, the selection, its sections,
                        // pending edits, the last preview pass timings and {param}'s current weight.
                        if (GetUiTopLevel() is not MainWindow appearanceOwner)
                        {
                            throw new InvalidOperationException("The main window is not available.");
                        }

                        if (ReadFlag(root, "close"))
                        {
                            appearanceOwner.AppearanceEditor?.Close();
                            DiagnosticsHub.Record("appearance-editor", "Appearance editor closed.", new { open = false });
                            break;
                        }

                        var editorWindow = appearanceOwner.AppearanceEditor;
                        if (ReadFlag(root, "open") || editorWindow is null)
                        {
                            int? openType = TryReadNumber(root, "type", out var typeNumber) ? (int)typeNumber : null;
                            editorWindow = appearanceOwner.OpenAppearanceEditor(openType);
                        }

                        var editor = editorWindow?.ViewModel ?? throw new InvalidOperationException("The appearance editor is not available.");
                        if (ReadFlag(root, "open") == false && TryReadNumber(root, "type", out var selectType))
                        {
                            editor.SelectType((int)selectType);
                        }

                        if (root.TryGetProperty("item", out var itemElement) && Guid.TryParse(itemElement.GetString(), out var editItem))
                        {
                            editor.SelectItem(editItem);
                        }

                        var paramSet = (bool?)null;
                        var paramId = TryReadNumber(root, "param", out var paramNumber) ? (int)paramNumber : (int?)null;
                        if (paramId is { } setId && TryReadNumber(root, "value", out var paramValue))
                        {
                            paramSet = editor.SetParam(setId, (float)paramValue);
                        }

                        if (root.TryGetProperty("name", out var nameElement) && nameElement.GetString() is { } editName)
                        {
                            editor.Name = editName;
                        }

                        // color: "#RRGGBB" goes through the colour section's swatch hex box; male: true|false the shape sex.
                        if (root.TryGetProperty("color", out var colorElement) && colorElement.GetString() is { } colorHex
                            && editor.Sections.FirstOrDefault(section => section.IsColor) is { } colorSection)
                        {
                            colorSection.Hex = colorHex;
                        }

                        // slot + texture (UUID, "default", "none") sets a texture picker; slot + invisible toggles an alpha slot.
                        var textureSet = (bool?)null;
                        if (TryReadNumber(root, "slot", out var slotNumber))
                        {
                            var slot = (int)slotNumber;
                            if (root.TryGetProperty("texture", out var textureElement) && textureElement.GetString() is { } textureText)
                            {
                                var row = editor.Textures.FirstOrDefault(entry => entry.Slot == slot);
                                textureSet = textureText switch
                                {
                                    "default" => row is not null && editor.SetTexture(slot, row.Picker.DefaultTexture),
                                    "none" => editor.SetTexture(slot, Guid.Empty),
                                    _ => Guid.TryParse(textureText, out var textureId) && editor.SetTexture(slot, textureId),
                                };
                            }

                            if (root.TryGetProperty("invisible", out var invisibleElement)
                                && invisibleElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            {
                                textureSet = editor.SetAlphaInvisible(slot, invisibleElement.GetBoolean());
                            }
                        }

                        if (root.TryGetProperty("male", out var maleElement)
                            && maleElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            editor.IsMale = maleElement.GetBoolean();
                        }

                        // create: a wearable type number; creates, wears and selects a new default wearable (async: read
                        // Status on a later call).
                        if (TryReadNumber(root, "create", out var createType))
                        {
                            _ = editor.CreateAsync((int)createType);
                        }

                        if (ReadFlag(root, "takeOff"))
                        {
                            _ = editor.TakeOffAsync();
                        }

                        // pickColor: an edit group whose colour section opens the colour picker; pickerHex / pickerHsl [h,s,l in 0..1] /
                        // pickerPalette (index) / pickerApplyNow drive it; pickerOk / pickerCancel close it.
                        if (root.TryGetProperty("pickColor", out var pickColorElement) && pickColorElement.GetString() is { Length: > 0 } pickGroup
                            && editor.Sections.FirstOrDefault(section => section.EditGroup == pickGroup && section.IsColor) is { } pickSection)
                        {
                            _ = editorWindow.OpenColorPickerAsync(pickSection);
                        }

                        if (editorWindow.ActiveColorPicker is { } activePicker)
                        {
                            var pickerModel = activePicker.ViewModel;
                            if (root.TryGetProperty("pickerApplyNow", out var applyNowElement) && applyNowElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            {
                                pickerModel.ApplyImmediately = applyNowElement.GetBoolean();
                            }

                            if (root.TryGetProperty("pickerHex", out var pickerHexElement) && pickerHexElement.GetString() is { } pickerHex)
                            {
                                pickerModel.Hex = pickerHex;
                            }

                            if (root.TryGetProperty("pickerHsl", out var hslElement) && hslElement.ValueKind == JsonValueKind.Array && hslElement.GetArrayLength() == 3)
                            {
                                pickerModel.SetHsl(hslElement[0].GetSingle(), hslElement[1].GetSingle(), hslElement[2].GetSingle());
                            }

                            if (TryReadNumber(root, "pickerPalette", out var paletteIndex))
                            {
                                pickerModel.SelectPalette((int)paletteIndex);
                            }

                            if (root.TryGetProperty("pickerPipette", out var pipetteElement) && pipetteElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            {
                                pickerModel.IsPipetteActive = pipetteElement.GetBoolean();
                            }

                            if (ReadFlag(root, "pickerOk"))
                            {
                                activePicker.Close(true);
                            }
                            else if (ReadFlag(root, "pickerCancel"))
                            {
                                activePicker.Close(false);
                            }
                        }

                        // texturePipette: a picker slot whose texture the next world click replaces (the row's "From world").
                        if (TryReadNumber(root, "texturePipette", out var pipetteSlot)
                            && editor.Textures.FirstOrDefault(row => row.Slot == (int)pipetteSlot) is { } pipetteRow)
                        {
                            _viewModel.BeginPipette(material =>
                            {
                                if (material is not null && material.TextureId != Guid.Empty)
                                {
                                    pipetteRow.Set(material.TextureId);
                                }
                            });
                        }

                        // section: an edit group (shape_nose, skin_bodydetail, ...) to expand, which moves the customize camera.
                        if (root.TryGetProperty("section", out var sectionElement) && sectionElement.GetString() is { Length: > 0 } sectionGroup)
                        {
                            if (editor.Sections.FirstOrDefault(section => section.EditGroup == sectionGroup) is { } expand)
                            {
                                expand.IsExpanded = true;
                            }
                        }

                        if (ReadFlag(root, "revert"))
                        {
                            editor.RevertCommand.Execute(null);
                        }
                        else if (ReadFlag(root, "saveAs"))
                        {
                            editor.SaveAsCommand.Execute(null);
                        }
                        else if (ReadFlag(root, "save"))
                        {
                            editor.SaveCommand.Execute(null);
                        }

                        // hint: {param, weight, file} renders one slider thumbnail for the selected wearable now and
                        // writes it as PNG; hintStep: {param, max} clicks that row's less/more hint (a tenth of the range).
                        object? hintResult = null;
                        if (TryReadNumber(root, "hint", out var hintNumber) && editor.SelectedWearable?.Worn is { } hintWorn)
                        {
                            var hintId = (int)hintNumber;
                            var hintSection = editor.Sections.FirstOrDefault(section => section.Params.Any(row => row.Id == hintId));
                            var hintWeight = TryReadNumber(root, "weight", out var hintWeightValue) ? (float)hintWeightValue : 0f;
                            var hintStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                            var hintImage = await _viewModel.RenderParamHintImageAsync(
                                hintWorn.Type,
                                hintWorn.ItemId,
                                hintSection?.EditGroup,
                                hintId,
                                hintWeight,
                                CancellationToken.None,
                                root.TryGetProperty("hintJoint", out var hintJoint) ? hintJoint.GetString() : null);
                            string? hintPath = null;
                            if (hintImage is not null && root.TryGetProperty("file", out var hintFile) && hintFile.GetString() is { Length: > 0 } hintFileName)
                            {
                                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(hintFileName))!);
                                File.WriteAllBytes(hintFileName, PngEncoder.EncodeRgbaTopDown(hintImage.Width, hintImage.Height, hintImage.Rgba));
                                hintPath = hintFileName;
                                if (ReadFlag(root, "hintTextures") && _viewModel.LastAppearanceHintTextures is { } hintTextures)
                                {
                                    // The texture hint's recomposed regions beside the thumbnail: <file>.region<N>.png.
                                    for (var regionIndex = 0; regionIndex < hintTextures.Count; regionIndex++)
                                    {
                                        var region = hintTextures[regionIndex];
                                        File.WriteAllBytes(
                                            Path.ChangeExtension(hintFileName, $".region{regionIndex}.png"),
                                            PngEncoder.EncodeRgbaTopDown(region.Width, region.Height, region.Rgba));
                                    }
                                }
                            }

                            hintResult = new
                            {
                                param = hintId,
                                weight = hintWeight,
                                section = hintSection?.EditGroup,
                                rendered = hintImage is not null,
                                file = hintPath,
                                milliseconds = Math.Round(System.Diagnostics.Stopwatch.GetElapsedTime(hintStarted).TotalMilliseconds, 1),
                            };
                        }

                        if (TryReadNumber(root, "hintStep", out var hintStepNumber))
                        {
                            editor.Sections.SelectMany(section => section.Params).FirstOrDefault(row => row.Id == (int)hintStepNumber)
                                ?.StepTowardHint(ReadFlag(root, "max"));
                        }

                        // dump: a directory; writes each region the last preview composed as <region>.png (top-down RGBA).
                        string[]? dumped = null;
                        if (root.TryGetProperty("dump", out var dumpElement) && dumpElement.GetString() is { Length: > 0 } dumpDirectory)
                        {
                            Directory.CreateDirectory(dumpDirectory);
                            dumped = _viewModel.LastAppearanceComposition.Select(region =>
                            {
                                var path = Path.Combine(dumpDirectory, region.BodyRegion + ".png");
                                File.WriteAllBytes(path, PngEncoder.EncodeRgbaTopDown(region.Width, region.Height, region.Rgba));
                                return path;
                            }).ToArray();
                        }

                        var selectedWorn = editor.SelectedWearable?.Worn;
                        var edited = selectedWorn is null ? null : editor.EditedWearable(selectedWorn.ItemId);
                        var customizeViewport = _viewportAccessor();
                        var customize = customizeViewport?.LastCustomizeCamera;
                        var cameraPose = customizeViewport?.Camera?.CapturePose();
                        DiagnosticsHub.Record("appearance-editor", "Appearance editor state.", new
                        {
                            open = true,
                            wearables = editor.Wearables.Select(entry => new
                            {
                                itemId = entry.Worn.ItemId,
                                linkId = entry.Worn.LinkId,
                                type = entry.Worn.Type,
                                name = entry.Worn.Item.Name,
                                assetId = entry.Worn.Item.AssetId,
                                entry.Worn.CanModify,
                                entry.Worn.CanCopy,
                                parameters = entry.Worn.Wearable.Parameters.Count,
                            }).ToArray(),
                            selected = selectedWorn?.ItemId,
                            editor.Name,
                            sections = editor.Sections.Select(section => new { section.EditGroup, section.Title, section.IsExpanded, section.IsColor, count = section.Params.Count, hex = section.IsColor ? section.Hex : null }).ToArray(),
                            colorPicker = editorWindow.ActiveColorPicker?.ViewModel is { } pickerState
                                ? new { hex = pickerState.Hex, hue = pickerState.HueValue, saturation = pickerState.SaturationValue, luminance = pickerState.LuminanceValue, applyNow = pickerState.ApplyImmediately, changed = pickerState.IsChanged, pipette = pickerState.IsPipetteActive }
                                : null,
                            pipetteArmed = customizeViewport?.IsPipetteArmed,
                            customizeCamera = customize is { } customizeShot ? new { eye = Vector3Array(customizeShot.Eye), focus = Vector3Array(customizeShot.Focus) } : null,
                            cameraEye = cameraPose is { } customizeEyePose ? Vector3Array(customizeEyePose.Eye) : null,
                            cameraFocus = cameraPose is { } customizeFocusPose ? Vector3Array(customizeFocusPose.Focus) : null,
                            editor.IsShape,
                            editor.IsMale,
                            textures = editor.Textures.Select(row => new { row.Slot, row.Label, id = row.TextureId, row.Description, row.IsLocal, thumbnail = row.Thumbnail is { } swatch ? $"{swatch.PixelSize.Width}x{swatch.PixelSize.Height}" : null }).ToArray(),
                            textureSet,
                            editor.HasLocalTexture,
                            dumped,
                            editor.IsDirty,
                            editor.CanSave,
                            editor.CanSaveAs,
                            editor.PendingEditCount,
                            editor.IsBusy,
                            editor.Status,
                            paramSet,
                            param = paramId,
                            paramWeight = paramId is { } readId && edited is not null && edited.Parameters.TryGetValue(readId, out var weight) ? weight : (float?)null,
                            preview = _viewModel.LastAppearancePreview,
                            hint = hintResult,
                            hintPasses = editor.HintPasses,
                            hintsPosed = _viewModel.AppearanceHintsPosed,
                            hintTickVisits = _viewModel.AppearanceHintTickVisits,
                            hintQueue = new { waiting = _viewModel.RenderScene.AppearanceHints.WaitingCount, posed = _viewModel.RenderScene.AppearanceHints.HasPosed },
                            hintsRendered = customizeViewport?.AppearanceHintStats.Rendered,
                            lastHintMs = customizeViewport is { } hintViewport ? Math.Round(hintViewport.AppearanceHintStats.LastMilliseconds, 2) : (double?)null,
                            lastHintMapMs = customizeViewport is { } mapViewport ? Math.Round(mapViewport.AppearanceHintStats.LastMapMilliseconds, 3) : (double?)null,
                            lastHintReadbackFrames = customizeViewport?.LastAppearanceHintReadbackFrames,
                            hintMorphsApplied = customizeViewport?.AppearanceHintMorphsApplied,
                            hintBufferCopies = customizeViewport?.AppearanceHintBufferCopies,
                            hintTexturesUploaded = customizeViewport?.AppearanceHintTexturesUploaded,
                            hintTextureBinds = customizeViewport?.AppearanceHintTextureBinds,
                            hintOverrideBatches = customizeViewport?.LastAppearanceHintOverrideBatches,
                            hintBody = customizeViewport is { } bodyViewport
                                ? new
                                {
                                    vertices = bodyViewport.LastAppearanceHintBody.Vertices,
                                    slots = Enumerable.Range(0, 64).Where(slot => (bodyViewport.LastAppearanceHintBody.Slots & (1UL << slot)) != 0).ToArray(),
                                }
                                : null,
                            hintMaps = customizeViewport is { } mapStatsViewport
                                ? new { mapStatsViewport.AppearanceHintMapStats.Maps, mapStatsViewport.AppearanceHintMapStats.Slow, max = Math.Round(mapStatsViewport.AppearanceHintMapStats.MaxMilliseconds, 2) }
                                : null,
                            hintRows = editor.Sections.Where(section => section.IsExpanded).SelectMany(section => section.Params)
                                .Where(row => row.HasHints)
                                .Select(row => new { row.Id, row.Label, min = row.HintMin is not null, max = row.HintMax is not null })
                                .ToArray(),
                            composeCache = new { hits = _viewModel.AppearanceComposeCacheCounters.Hits, seeds = _viewModel.AppearanceComposeCacheCounters.Seeds, full = _viewModel.AppearanceComposeCacheCounters.Full },
                        });
                        break;
                    }

                    case "preferences":
                    {
                        // Opens Preferences (non-modal, owned by the main window) on {tab} (header text, default the first
                        // tab); {mode} picks the Game control page's mode; close:true closes it; save:true applies it
                        // like Save. Records a preferences event with the open state.
                        if (GetUiTopLevel() is not MainWindow prefsOwner)
                        {
                            throw new InvalidOperationException("The main window is not available.");
                        }

                        var existing = prefsOwner.OwnedWindows.OfType<LibFopSLop.Avalonia.Views.PreferencesWindow>().FirstOrDefault();
                        if (ReadFlag(root, "close"))
                        {
                            existing?.Close(false);
                            DiagnosticsHub.Record("preferences", "Preferences closed.", new { open = false });
                            break;
                        }

                        if (ReadFlag(root, "save"))
                        {
                            var saved = existing?.SaveForDiagnostics() == true;
                            existing?.Close(true);
                            DiagnosticsHub.Record("preferences", "Preferences saved.", new { open = false, saved });
                            break;
                        }

                        if (existing is null)
                        {
                            existing = new LibFopSLop.Avalonia.Views.PreferencesWindow(_viewModel);
                            existing.Show(prefsOwner);
                        }

                        var tabName = ReadString(root, "tab", string.Empty);
                        var tabSelected = tabName.Length == 0 || existing.SelectTab(tabName);
                        if (TryReadNumber(root, "mode", out var prefsMode) && existing.ViewModel is { } prefsModel)
                        {
                            prefsModel.GameControl.SelectedModeIndex = (int)prefsMode;
                        }

                        if (ReadFlag(root, "dataOutput"))
                        {
                            existing.ShowDataOutput();
                        }

                        // PR1: {hideOnline, showInSearch} edit the Privacy page before a later save:true.
                        // TA1/LS4: {alertTexts} (one per line) and {confirmLinks} edit the Chat and Privacy pages.
                        var privacyModel = existing.ViewModel;
                        if (privacyModel is not null)
                        {
                            if (root.TryGetProperty("alertTexts", out _) == true)
                            {
                                privacyModel.ChatAlertText = ReadString(root, "alertTexts", string.Empty);
                            }

                            privacyModel.ConfirmWebLinks = ReadOptionalFlag(root, "confirmLinks") ?? privacyModel.ConfirmWebLinks;
                            if (root.TryGetProperty("hideOnline", out var hideOnlineElement) && hideOnlineElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            {
                                privacyModel.HideOnlineStatus = hideOnlineElement.GetBoolean();
                            }

                            if (root.TryGetProperty("showInSearch", out var showInSearchElement) && showInSearchElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            {
                                privacyModel.ShowInSearch = showInSearchElement.GetBoolean();
                            }
                        }

                        // V10: {voice:{visualizer, noiseSuppression, micVolume, voiceVolume, pttToggle, pttEnabled, agc, earLocation, input, output}}
                        // edits the Voice page before a later save:true.
                        if (privacyModel is not null && root.TryGetProperty("voice", out var voicePrefs) && voicePrefs.ValueKind == JsonValueKind.Object)
                        {
                            if (voicePrefs.TryGetProperty("visualizer", out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False) privacyModel.VoiceVisualizerEnabled = v.GetBoolean();
                            if (voicePrefs.TryGetProperty("pttToggle", out v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False) privacyModel.PushToTalkToggle = v.GetBoolean();
                            if (voicePrefs.TryGetProperty("pttEnabled", out v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False) privacyModel.PttEnabled = v.GetBoolean();
                            if (voicePrefs.TryGetProperty("agc", out v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False) privacyModel.VoiceAutomaticGainControl = v.GetBoolean();
                            if (voicePrefs.TryGetProperty("echoCancellation", out v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False) privacyModel.VoiceEchoCancellation = v.GetBoolean();
                            if (TryReadNumber(voicePrefs, "noiseSuppression", out var ns)) privacyModel.NoiseSuppressionIndex = (int)ns;
                            if (TryReadNumber(voicePrefs, "micVolume", out var mv)) privacyModel.MicVolume = mv;
                            if (TryReadNumber(voicePrefs, "voiceVolume", out var vv)) privacyModel.VoiceVolume = vv;
                            if (TryReadNumber(voicePrefs, "earLocation", out var el)) privacyModel.VoiceEarLocationIndex = (int)el;
                            if (TryReadNumber(voicePrefs, "output", out var outIndex)) privacyModel.VoiceOutputIndex = (int)outIndex;
                            if (TryReadNumber(voicePrefs, "input", out var inIndex)) privacyModel.VoiceInputIndex = (int)inIndex;
                        }

                        existing.Activate();
                        DiagnosticsHub.Record("preferences", "Preferences open.", new
                        {
                            open = true,
                            tab = tabName,
                            tabSelected,
                            voice = privacyModel is null ? null : new
                            {
                                enabled = privacyModel.EnableVoiceChat,
                                volume = privacyModel.VoiceVolume,
                                micVolume = privacyModel.MicVolume,
                                noiseSuppression = privacyModel.NoiseSuppressionIndex,
                                pttEnabled = privacyModel.PttEnabled,
                                pttToggle = privacyModel.PushToTalkToggle,
                                agc = privacyModel.VoiceAutomaticGainControl,
                                echoCancellation = privacyModel.VoiceEchoCancellation,
                                visualizer = privacyModel.VoiceVisualizerEnabled,
                                earLocation = privacyModel.VoiceEarLocationIndex,
                                inputDevices = privacyModel.VoiceInputDevices,
                                outputDevices = privacyModel.VoiceOutputDevices,
                                input = privacyModel.VoiceInputIndex,
                                output = privacyModel.VoiceOutputIndex,
                            },
                            privacy = privacyModel is null ? null : new
                            {
                                hideOnline = privacyModel.HideOnlineStatus,
                                canEditOnline = privacyModel.CanEditOnlineStatus,
                                showInSearch = privacyModel.ShowInSearch,
                                canEditSearch = privacyModel.CanEditShowInSearch,
                                status = privacyModel.PrivacyStatus,
                                lookAt = privacyModel.LookAtHints,
                                limitLookAt = privacyModel.LimitLookAtTarget,
                                selectionHints = privacyModel.SelectionHints,
                            },
                        });
                        break;
                    }

                    case "gameControl":
                    {
                        // JS4: read-only GameControlData snapshot (region gate, send count, last state, resend period);
                        // send:true|false sets the GameControlToServer preference. Records a game-control event.
                        if (GetUiTopLevel() is not MainWindow gameControlWindow || _viewModel.Client is not { } gameControlClient)
                        {
                            throw new InvalidOperationException("Not connected.");
                        }

                        if (root.TryGetProperty("send", out var sendElement)
                            && (sendElement.ValueKind == JsonValueKind.True || sendElement.ValueKind == JsonValueKind.False))
                        {
                            gameControlClient.GameControl.SendEnabled = sendElement.GetBoolean();
                        }

                        DiagnosticsHub.Record("game-control", "GameControlData state.", gameControlWindow.GameControlDiagnostics());
                        break;
                    }

                    case "sculpt":
                    {
                        // BT1/LT2b: {id, make:true} turns the prim into a sculpt (Object tab Sculpted base type);
                        // {id, texture, type} sends a sculpt entry (type = stitching | 64 inside out | 128 mirror);
                        // {id, kind} picks a preset base type (clears the sculpt). Records a sculpt event with the
                        // readback and the scene's built sculpt map size.
                        if (Guid.TryParse(ReadString(root, "id", string.Empty), out var sculptObjectId) == false
                            || sculptObjectId == Guid.Empty)
                        {
                            throw new HttpRequestException(400, "sculpt needs an object id.");
                        }

                        MainViewModel.ObjectEditOutcome? sculptOutcome = null;
                        if (ReadFlag(root, "make"))
                        {
                            sculptOutcome = await _viewModel.MakeObjectSculptedAsync(sculptObjectId).ConfigureAwait(true);
                        }
                        else if (Guid.TryParse(ReadString(root, "texture", string.Empty), out var sculptTexture))
                        {
                            var sculptType = TryReadNumber(root, "type", out var sculptTypeValue) ? (byte)sculptTypeValue : (byte)1;
                            sculptOutcome = await _viewModel.ApplyObjectSculptAsync(sculptObjectId, new ObjectSculpt(sculptTexture, sculptType)).ConfigureAwait(true);
                        }
                        else if (Enum.TryParse<PrimitiveKind>(ReadString(root, "kind", string.Empty), ignoreCase: true, out var sculptKind))
                        {
                            sculptOutcome = await _viewModel.ApplyObjectKindAsync(sculptObjectId, sculptKind).ConfigureAwait(true);
                        }

                        var sculptState = _viewModel.Client?.Objects.TryGetObservedById(sculptObjectId, out var sculptObserved) == true ? sculptObserved : null;
                        _viewModel.RenderScene.TryGetObject(sculptObjectId, out var sculptScene);
                        DiagnosticsHub.Record("sculpt", "Sculpt state.", new
                        {
                            id = sculptObjectId,
                            success = sculptOutcome?.Success,
                            error = sculptOutcome?.Error,
                            texture = sculptState?.ExtraParams?.Sculpt?.TextureId,
                            type = sculptState?.ExtraParams?.Sculpt?.SculptType,
                            kind = sculptState?.Kind?.ToString(),
                            pathScaleY = sculptState?.Shape?.PathScaleY,
                            geometryAssetId = sculptScene?.GeometryAssetId,
                            sculptMapWidth = sculptScene?.Geometry?.SculptMap?.Width,
                            sculptMapHeight = sculptScene?.Geometry?.SculptMap?.Height,
                        });
                        break;
                    }

                    case "localTexture":
                    {
                        // Local textures (LT1): add a file path, remove by world or tracking id, check runs one heartbeat
                        // now, probe:true runs the self-cleaning live check. Records the list as a local-texture event.
                        if (ReadFlag(root, "probe"))
                        {
                            _ = RunLocalTextureProbeAsync();
                            break;
                        }

                        string? localError = null;
                        if (ReadString(root, "add", string.Empty) is { Length: > 0 } localPath)
                        {
                            localError = (await _viewModel.AddLocalTextureAsync(localPath).ConfigureAwait(true)).Error;
                        }

                        if (Guid.TryParse(ReadString(root, "remove", string.Empty), out var localRemove))
                        {
                            var match = LocalTextureRegistry.Shared.Snapshot().FirstOrDefault(unit => unit.TrackingId == localRemove || unit.WorldId == localRemove);
                            localError ??= match is not null && _viewModel.RemoveLocalTexture(match.TrackingId) ? null : "No local texture has that id.";
                        }

                        var localUpdated = ReadFlag(root, "check") ? await _viewModel.CheckLocalTexturesAsync().ConfigureAwait(true) : 0;
                        DiagnosticsHub.Record("local-texture", "Local texture state.", new
                        {
                            error = localError,
                            updated = localUpdated,
                            lastSwap = _viewModel.LastLocalTextureSwap,
                            units = LocalTextureRegistry.Shared.Snapshot().Select(unit => new
                            {
                                unit.TrackingId,
                                unit.WorldId,
                                unit.Path,
                                unit.Width,
                                unit.Height,
                                unit.Broken,
                                unit.RetriesLeft,
                            }).ToArray(),
                        });
                        break;
                    }

                    case "emojiComplete":
                    {
                        // Emoji autocomplete (EP2): target chat|world; text replaces the box text with the caret at the
                        // end (typing a ':code' opens the list); key down|up|left|right|home|end|pageup|pagedown|enter|escape
                        // drives the open list. Records the list state as an emoji-complete event.
                        if (GetUiTopLevel() is not MainWindow completeWindow)
                        {
                            throw new InvalidOperationException("The main window is not available.");
                        }

                        var world = ReadString(root, "target", "chat") == "world";
                        if (world)
                        {
                            _viewModel.WorldChatOpen = true;
                        }

                        var completion = world ? completeWindow.WorldChatEmojiCompletion : completeWindow.ComposerEmojiCompletion;
                        var completeBox = completeWindow.FindControl<TextBox>(world ? "WorldChatComposer" : "Composer")
                            ?? throw new InvalidOperationException("The chat box is not available.");
                        if (root.TryGetProperty("text", out _))
                        {
                            completeBox.Focus();
                            var completeText = ReadString(root, "text", string.Empty);
                            completeBox.Text = completeText;
                            completeBox.CaretIndex = completeText.Length;
                            completion.Refresh();
                        }

                        var completeKey = ReadString(root, "key", string.Empty);
                        var keyHandled = completeKey.Length > 0 && Enum.TryParse<Key>(completeKey, ignoreCase: true, out var parsedKey)
                            && completion.HandleKey(parsedKey == Key.Return ? Key.Enter : parsedKey);
                        DiagnosticsHub.Record("emoji-complete", "Emoji completion state.", new
                        {
                            target = completion.Name,
                            open = completion.IsOpen,
                            count = completion.Count,
                            selected = completion.Selected,
                            first = completion.Peek(5),
                            key = completeKey,
                            keyHandled,
                            text = completeBox.Text,
                            caret = completeBox.CaretIndex,
                        });
                        break;
                    }

                    case "worldDrop":
                    {
                        // IN5: drops inventory rows on the world view as a real drag would. items (ids) or folder (id) pick
                        // the rows; x/y (viewport point) picks the target, or objectId (+face) / land [x,y,z] name it
                        // directly; ctrl/shift/alt are the drag modifiers; planOnly reports without dropping.
                        var dropMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                        var dropInventory = dropMain.InventoryWindowInstance?.ViewModel ?? throw new InvalidOperationException("The inventory is not loaded.");
                        var dropViewport = _viewportAccessor() ?? throw new InvalidOperationException("The world view is not available.");
                        if (root.TryGetProperty("items", out var dropItems) && dropItems.ValueKind == JsonValueKind.Array)
                        {
                            var ids = dropItems.EnumerateArray().Select(value => Guid.Parse(value.GetString()!)).ToArray();
                            foreach (var id in ids)
                            {
                                await dropInventory.RevealForDiagnosticsAsync(id, isFolder: false).ConfigureAwait(true);
                            }

                            dropInventory.SelectForDiagnostics(ids);
                        }
                        else if (ReadString(root, "folder", string.Empty) is { Length: > 0 } dropFolder)
                        {
                            await dropInventory.SelectFolderForDiagnosticsAsync(Guid.Parse(dropFolder)).ConfigureAwait(true);
                        }

                        var dropRows = dropInventory.SelectionTargets();
                        var dropModifiers = new WorldDropModifiers(ReadFlag(root, "ctrl"), ReadFlag(root, "shift"), ReadFlag(root, "alt"));
                        WorldViewport.WorldInventoryDragPick? dropPick;
                        var dropEye = dropViewport.Camera?.CapturePose().Eye ?? Vector3.Zero;
                        if (ReadString(root, "objectId", string.Empty) is { Length: > 0 } dropObjectText)
                        {
                            var dropObjectId = Guid.Parse(dropObjectText);
                            var dropAt = _viewModel.RenderScene.TryGetRenderTransform(dropObjectId, out var dropTransform) ? dropTransform.Translation : Vector3.Zero;
                            dropPick = new WorldViewport.WorldInventoryDragPick(dropObjectId, root.TryGetProperty("face", out var dropFace) && dropFace.ValueKind == JsonValueKind.Number ? dropFace.GetInt32() : 0, false, false, dropAt, dropEye, KeyModifiers.None);
                        }
                        else if (root.TryGetProperty("land", out var dropLand) && dropLand.ValueKind == JsonValueKind.Array)
                        {
                            var values = dropLand.EnumerateArray().Select(value => value.GetSingle()).ToArray();
                            dropPick = new WorldViewport.WorldInventoryDragPick(Guid.Empty, -1, false, true, new Vector3(values[0], values[1], values[2]), dropEye, KeyModifiers.None);
                        }
                        else
                        {
                            dropPick = dropViewport.PickForInventoryDrop(new Point(ReadNumber(root, "x"), ReadNumber(root, "y")), KeyModifiers.None);
                        }

                        var dropTarget = dropPick is { } pickValue
                            ? dropInventory.ResolveWorldDropTarget(pickValue.ObjectId, pickValue.Face, pickValue.IsHud, pickValue.IsLand)
                            : WorldDropTarget.None;
                        var dropPlan = InventoryViewModel.PlanWorldDrop(dropRows, dropTarget, dropModifiers);
                        if (ReadFlag(root, "planOnly") == false && dropPlan.CanDrop && dropPick is { } performed)
                        {
                            await dropInventory.DropOnWorldAsync(dropRows, dropTarget, performed.Hit, performed.Camera, dropModifiers).ConfigureAwait(true);
                        }

                        DiagnosticsHub.Record("world-drop", "Inventory drop on the world view.", new
                        {
                            pick = dropPick is { } shown ? new { objectId = shown.ObjectId, face = shown.Face, hud = shown.IsHud, land = shown.IsLand, hit = new[] { shown.Hit.X, shown.Hit.Y, shown.Hit.Z }, camera = new[] { shown.Camera.X, shown.Camera.Y, shown.Camera.Z } } : null,
                            target = new { kind = dropTarget.Kind.ToString(), avatarId = dropTarget.AvatarId, hitId = dropTarget.Object?.HitId, rootId = dropTarget.Object?.RootId, face = dropTarget.Object?.Face, canModify = dropTarget.Object?.CanModify, youOwn = dropTarget.Object?.YouOwn, attachment = dropTarget.Object?.IsAttachment },
                            acceptance = dropPlan.Acceptance.ToString(),
                            canDrop = dropPlan.CanDrop,
                            steps = dropPlan.Steps.Select(step => new { id = step.Row.Id, name = step.Row.Name, action = step.Action.ToString(), acceptance = step.Acceptance.ToString() }).ToArray(),
                            status = dropInventory.Status,
                            error = dropInventory.ErrorMessage,
                        });
                        break;
                    }

                    case "inventoryMulti":
                    {
                        // Inventory multi-selection (IN2): createProbes n makes n throwaway notecards in Notecards; select:true
                        // puts every probe in the tree's selection set; favorite true|false runs Add to / Remove from Favorites on
                        // the set; thumbnailFile (local image) opens the change-thumbnail model on the set's thumbnail targets and
                        // uploads once; readBack:true fetches each probe's thumbnail and favourite flag; purge:true purges them.
                        var multiMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                        if (multiMain.InventoryWindowInstance is null)
                        {
                            multiMain.OpenInventoryWindow();
                        }

                        var multiInventory = multiMain.InventoryWindowInstance?.ViewModel ?? throw new InvalidOperationException("The inventory is not loaded.");
                        var multiClient = _viewModel.Client ?? throw new InvalidOperationException("Not connected.");
                        if (root.TryGetProperty("createProbes", out var probeCount) && probeCount.ValueKind == JsonValueKind.Number)
                        {
                            for (var index = 0; index < Math.Clamp(probeCount.GetInt32(), 1, 10); index++)
                            {
                                var created = await multiInventory.CreateFavoriteProbeAsync().ConfigureAwait(true)
                                    ?? throw new InvalidOperationException("Could not create a probe notecard.");
                                _multiProbeIds.Add(created.TargetId);
                                await Task.Delay(1100).ConfigureAwait(true);
                            }
                        }

                        if (ReadFlag(root, "createProbeFolder"))
                        {
                            _multiProbeFolderId = await multiInventory.CreateDropProbeFolderAsync().ConfigureAwait(true)
                                ?? throw new InvalidOperationException("Could not create a drop probe folder.");
                        }

                        if (root.TryGetProperty("filter", out var multiFilter) && multiFilter.ValueKind == JsonValueKind.String)
                        {
                            multiInventory.FilterText = multiFilter.GetString() ?? string.Empty;
                            await Task.Delay(300).ConfigureAwait(true);
                        }

                        if (ReadFlag(root, "selectProbeFolder") && _multiProbeFolderId is { } selectFolderId)
                        {
                            await multiInventory.SelectFolderForDiagnosticsAsync(selectFolderId).ConfigureAwait(true);
                        }

                        var candidates = new List<object>();
                        if (root.TryGetProperty("findClothing", out var clothingCount) && clothingCount.ValueKind == JsonValueKind.Number)
                        {
                            // Unworn personal clothing from the Clothing folder tree, for set Wear/Add/Take off checks.
                            var clothingFolder = multiClient.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.PreferredType == 5)
                                ?? throw new InvalidOperationException("No Clothing folder.");
                            var contents = await multiClient.Inventory.FetchFolderAsync(clothingFolder.Id, InventorySource.Personal, 4, _viewModel.SessionToken).ConfigureAwait(true);
                            var worn = multiInventory.CurrentOutfit.Select(entry => entry.ItemId).ToHashSet();
                            foreach (var item in contents.Items.Where(item => item.AssetType == 5 && worn.Contains(item.Id) == false).Take(Math.Clamp(clothingCount.GetInt32(), 1, 6)))
                            {
                                candidates.Add(new { id = item.Id, name = item.Name, layer = item.Flags & 0xff });
                            }
                        }

                        if (root.TryGetProperty("selectItems", out var selectItems) && selectItems.ValueKind == JsonValueKind.Array)
                        {
                            var ids = selectItems.EnumerateArray().Select(value => Guid.Parse(value.GetString()!)).ToArray();
                            foreach (var id in ids)
                            {
                                await multiInventory.RevealForDiagnosticsAsync(id, isFolder: false).ConfigureAwait(true);
                            }

                            multiInventory.SelectForDiagnostics(ids);
                        }

                        if (ReadFlag(root, "select"))
                        {
                            multiInventory.SelectForDiagnostics(_multiProbeIds);
                        }

                        if (ReadString(root, "pasteFolder", string.Empty) is { Length: > 0 } pasteFolder)
                        {
                            // Selects a folder by id ("probe" = the drop probe folder) so command:"paste" in the same call lands there.
                            await multiInventory.SelectFolderForDiagnosticsAsync(pasteFolder == "probe"
                                ? _multiProbeFolderId ?? throw new InvalidOperationException("No probe folder.")
                                : Guid.Parse(pasteFolder)).ConfigureAwait(true);
                        }

                        var multiCommandName = ReadString(root, "command", string.Empty);
                        var multiCommand = multiCommandName switch
                        {
                            "wear" => multiInventory.WearSelectedCommand,
                            "add" => multiInventory.AddSelectedCommand,
                            "takeOff" => multiInventory.TakeOffSelectedCommand,
                            "copy" or "cut" => null,
                            "trash" => multiInventory.TrashSelectedCommand,
                            "purgeSelected" => multiInventory.PurgeSelectedCommand,
                            "paste" => multiInventory.PasteCommand,
                            "" => null,
                            var other => throw new InvalidOperationException($"Unknown inventoryMulti command '{other}'."),
                        };
                        if (multiCommandName == "copy")
                        {
                            multiInventory.CopyClipboardCommand.Execute(null);
                        }
                        else if (multiCommandName == "cut")
                        {
                            multiInventory.CutClipboardCommand.Execute(null);
                        }

                        if (multiCommand is not null)
                        {
                            if (multiCommand.CanExecute(null) == false)
                            {
                                throw new InvalidOperationException($"inventoryMulti command '{multiCommandName}' is not available for this selection.");
                            }

                            // autoConfirm answers the command's confirmation dialog (Move to Trash, Purge) with yes.
                            var savedConfirm = _viewModel.ConfirmAsync;
                            if (ReadFlag(root, "autoConfirm"))
                            {
                                _viewModel.ConfirmAsync = (_, _) => Task.FromResult(true);
                            }

                            try
                            {
                                multiCommand.Execute(null);
                                var commandDeadline = DateTime.UtcNow.AddSeconds(90);
                                while (multiCommand.IsRunning && DateTime.UtcNow < commandDeadline)
                                {
                                    await Task.Delay(100).ConfigureAwait(true);
                                }
                            }
                            finally
                            {
                                _viewModel.ConfirmAsync = savedConfirm;
                            }
                        }


                        bool? multiDropEffect = null;
                        var multiDropTried = false;
                        if (ReadString(root, "dropInto", string.Empty) is { Length: > 0 } dropInto)
                        {
                            // IN5: drop the selection set on a folder id, or "cof" for the Current Outfit folder (wears).
                            multiDropTried = true;
                            multiDropEffect = await multiInventory.DropSelectionForDiagnosticsAsync(
                                dropInto == "cof" ? null : Guid.Parse(dropInto)).ConfigureAwait(true);
                            await Task.Delay(3000).ConfigureAwait(true);
                        }

                        if (root.TryGetProperty("favorite", out var multiFavorite) && multiFavorite.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            (multiFavorite.ValueKind == JsonValueKind.True ? multiInventory.AddFavoriteCommand : multiInventory.RemoveFavoriteCommand).Execute(null);

                            await Task.Delay(4000).ConfigureAwait(true);
                        }

                        bool? multiThumbnailResult = null;
                        int multiThumbnailTargets = 0;
                        if (root.TryGetProperty("thumbnailFile", out _))
                        {
                            var thumbnailNodes = multiInventory.ThumbnailTargets();
                            multiThumbnailTargets = thumbnailNodes.Count;
                            var multiModel = new ItemThumbnailViewModel(_viewModel, thumbnailNodes
                                .Select(node => new ThumbnailTarget(node.Id, node.IsFolder, node.Name, node.Item?.ThumbnailId))
                                .ToArray());
                            multiThumbnailResult = await multiModel.UploadFileAsync(ReadString(root, "thumbnailFile")).ConfigureAwait(true);
                        }

                        var readBacks = new List<object>();
                        if (ReadFlag(root, "readBack"))
                        {
                            foreach (var probeId in _multiProbeIds)
                            {
                                var details = await multiClient.Inventory.FetchItemDetailsAsync(probeId).ConfigureAwait(true);
                                readBacks.Add(new { id = probeId, thumbnail = details.ThumbnailId, favorite = details.Item.Favorite });
                            }
                        }

                        var rowBounds = new List<object>();
                        if (ReadFlag(root, "rowBounds") && multiMain.InventoryWindowInstance is { } boundsWindow)
                        {
                            // Screen points (physical pixels) of the probe rows and the probe folder row headers, for real-mouse drags.
                            var tree = boundsWindow.FindControl<TreeView>("InventoryTree");
                            foreach (var item in tree?.GetVisualDescendants().OfType<TreeViewItem>() ?? [])
                            {
                                if (item.DataContext is not InventoryTreeNodeViewModel node || item.IsEffectivelyVisible == false
                                    || (_multiProbeIds.Contains(node.TargetId) == false && node.Id != _multiProbeFolderId))
                                {
                                    continue;
                                }

                                var header = item.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Name == "PART_Header") ?? (Control)item;
                                var point = header.PointToScreen(new Point(Math.Min(120, header.Bounds.Width / 2), header.Bounds.Height / 2));
                                rowBounds.Add(new { id = node.IsFolder ? node.Id : node.TargetId, folder = node.IsFolder, node.Name, x = point.X, y = point.Y });
                            }
                        }

                        var parentReadBacks = new List<object>();
                        if (ReadFlag(root, "parentReadBack"))
                        {
                            foreach (var probeId in _multiProbeIds)
                            {
                                var details = await multiClient.Inventory.FetchItemDetailsAsync(probeId).ConfigureAwait(true);
                                parentReadBacks.Add(new { id = probeId, parent = details.Item.ParentId });
                            }

                            if (_multiProbeFolderId is { } readFolderId)
                            {
                                var folderContents = await multiClient.Inventory.FetchFolderAsync(readFolderId, InventorySource.Personal, _viewModel.SessionToken).ConfigureAwait(true);
                                parentReadBacks.Add(new { id = readFolderId, parent = folderContents.Folder.ParentId, items = folderContents.Items.Count });
                            }
                        }

                        var multiSet = multiInventory.SelectedSet;
                        DiagnosticsHub.Record("inventory-multi", "Inventory multi-selection state.", new
                        {
                            dropTried = multiDropTried,
                            dropEffect = multiDropEffect,
                            probes = _multiProbeIds.ToArray(),
                            selected = multiSet.Count,
                            summary = multiInventory.SelectedSummary,
                            multiple = multiInventory.HasMultipleSelection,
                            favorites = multiSet.Count(node => node.IsFavorite),
                            canAdd = multiInventory.AddFavoriteCommand.CanExecute(null),
                            canRemove = multiInventory.RemoveFavoriteCommand.CanExecute(null),
                            trashTargets = multiInventory.TrashTargets().Count,
                            takeOffTargets = multiInventory.TakeOffTargets().Count,
                            canWear = multiInventory.WearSelectedCommand.CanExecute(null),
                            clipboard = multiInventory.ClipboardText,
                            status = multiInventory.Status,
                            worn = multiInventory.CurrentOutfit.Select(entry => entry.ItemId).ToArray(),
                            candidates,
                            probeFolder = _multiProbeFolderId,
                            trashId = multiClient.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.PreferredType == 14)?.Id,
                            rowBounds,
                            parentReadBacks,
                            canPurge = multiInventory.PurgeSelectedCommand.CanExecute(null),
                            thumbnailTargets = multiThumbnailTargets,
                            multiThumbnailResult,
                            readBacks,
                        });
                        if (ReadFlag(root, "purge"))
                        {
                            multiInventory.SelectedNodes.Clear();
                            foreach (var probeId in _multiProbeIds)
                            {
                                await TrashInventoryItemAsync(multiClient, probeId, purge: true).ConfigureAwait(true);
                            }

                            _multiProbeIds.Clear();
                        }

                        if (ReadFlag(root, "purgeNamedProbes"))
                        {
                            // Pasted copies of probes get new ids: purge every Notecards item carrying the probe name.
                            var notecards = multiClient.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.PreferredType == 7)
                                ?? throw new InvalidOperationException("No Notecards folder.");
                            var contents = await multiClient.Inventory.FetchFolderAsync(notecards.Id, InventorySource.Personal, _viewModel.SessionToken).ConfigureAwait(true);
                            var purged = 0;
                            foreach (var item in contents.Items.Where(item => item.Name.StartsWith("LibFopSLop favorite probe", StringComparison.Ordinal)))
                            {
                                await TrashInventoryItemAsync(multiClient, item.Id, purge: true).ConfigureAwait(true);
                                purged++;
                            }

                            // Drop-probe folders (IN4) left by an interrupted run: Trash, then purge with their contents.
                            var trashFolderId = multiClient.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.PreferredType == 14)?.Id
                                ?? throw new InvalidOperationException("No Trash folder.");
                            var purgedFolders = 0;
                            foreach (var probeFolder in contents.Folders.Where(folder => folder.Name.StartsWith("LibFopSLop drop probe", StringComparison.Ordinal)))
                            {
                                await multiClient.Inventory.MoveFolderAsync(probeFolder.Id, trashFolderId, stamp: true, _viewModel.SessionToken).ConfigureAwait(true);
                                for (var attempt = 0; ; attempt++)
                                {
                                    try
                                    {
                                        await multiClient.Inventory.DeleteTrashedFolderAsync(probeFolder.Id, _viewModel.SessionToken).ConfigureAwait(true);
                                        break;
                                    }
                                    catch (InvalidOperationException) when (attempt < 10)
                                    {
                                        // The UDP move lands a moment after it is sent.
                                        await Task.Delay(500).ConfigureAwait(true);
                                    }
                                }

                                purgedFolders++;
                            }

                            if (_multiProbeFolderId is { } goneId)
                            {
                                try
                                {
                                    await multiClient.Inventory.FetchFolderAsync(goneId, InventorySource.Personal, _viewModel.SessionToken).ConfigureAwait(true);
                                }
                                catch (Exception)
                                {
                                    _multiProbeFolderId = null;
                                }
                            }

                            DiagnosticsHub.Record("inventory-multi-purge", "Purged named inventory probes.", new { purged, purgedFolders, probeFolderGone = _multiProbeFolderId is null });
                        }

                        break;
                    }

                    case "groups":
                    {
                        // Group membership (live invite checks): lists the agent's groups; leave:"<group id>" leaves that
                        // group through the same path as Groups > Leave, with its confirmation answered yes.
                        var leaveText = ReadString(root, "leave", string.Empty);
                        object? left = null;
                        if (leaveText.Length > 0)
                        {
                            var leaveId = Guid.Parse(leaveText);
                            var leaveName = _viewModel.Groups.FirstOrDefault(group => group.GroupId == leaveId)?.Name
                                ?? throw new InvalidOperationException("The agent is not a member of that group.");
                            var savedLeaveConfirm = _viewModel.ConfirmAsync;
                            _viewModel.ConfirmAsync = (_, _) => Task.FromResult(true);
                            try
                            {
                                await _viewModel.LeaveGroupByIdAsync(leaveId, leaveName).ConfigureAwait(true);
                            }
                            finally
                            {
                                _viewModel.ConfirmAsync = savedLeaveConfirm;
                            }

                            left = new { id = leaveId, name = leaveName };
                        }

                        DiagnosticsHub.Record("groups", "Group membership.", new
                        {
                            left,
                            groups = _viewModel.Groups.Select(group => new { id = group.GroupId, group.Name }).ToArray(),
                        });
                        break;
                    }

                    case "notifications":
                    {
                        // Notification well (NH1): open/close the window; tab 0-3 selects System, Transactions,
                        // Invitations or Group; inject "system"|"payment"|"invitation"|"notice" adds a sample row through
                        // the same list (payment uses the official wording with amount/type/received); expand/remove take
                        // a row index on the current tab; deleteAll / collapseAll act on the current tab.
                        var history = _viewModel.Notifications;
                        var notificationsMain = GetUiTopLevel() as MainWindow;
                        if (ReadFlag(root, "open"))
                        {
                            notificationsMain?.OpenNotifications();
                        }

                        if (ReadFlag(root, "startupToast"))
                        {
                            _ = _viewModel.ShowStartupToastNowAsync();
                        }

                        if (root.TryGetProperty("tab", out var tabValue) && tabValue.ValueKind == JsonValueKind.Number)
                        {
                            history.SelectedTabIndex = tabValue.GetInt32();
                        }

                        if (root.TryGetProperty("inject", out var injectValue) && injectValue.ValueKind == JsonValueKind.String)
                        {
                            var now = DateTimeOffset.UtcNow;
                            var sampleGroup = Guid.Parse("6f9b2c1e-0d7a-4e8b-9a51-2c3d4e5f6a7b");
                            switch (injectValue.GetString())
                            {
                                case "system":
                                    history.Add(new NotificationHistoryEntry(NotificationHistoryTab.System, "SystemMessageTip", "Second Life",
                                        root.TryGetProperty("message", out var systemText) ? systemText.GetString() ?? string.Empty : "Diagnostics system notification.",
                                        string.Empty, now, isCaution: ReadFlag(root, "caution")));
                                    break;
                                case "payment":
                                {
                                    var received = ReadFlag(root, "received");
                                    var party = Guid.Parse("11111111-2222-3333-4444-555555555555");
                                    var amount = root.TryGetProperty("amount", out var amountValue) && amountValue.ValueKind == JsonValueKind.Number ? amountValue.GetInt32() : 10;
                                    var type = root.TryGetProperty("type", out var typeValue) && typeValue.ValueKind == JsonValueKind.Number ? typeValue.GetInt32() : 5001;
                                    var transaction = new MoneyTransaction(type, received ? party : _viewModel.SelfId, false, received ? _viewModel.SelfId : party, false, amount,
                                        root.TryGetProperty("description", out var descriptionValue) ? descriptionValue.GetString() ?? string.Empty : "Payment");
                                    var payment = NotificationHistoryViewModel.DescribePayment(transaction, ReadFlag(root, "failed") == false, _viewModel.SelfId, "Diagnostics Resident", false)
                                        ?? throw new InvalidOperationException("Not a payment.");
                                    history.Add(new NotificationHistoryEntry(NotificationHistoryTab.Transactions, payment.NotificationName,
                                        received ? "Payment received" : "Payment sent", payment.Message, "Diagnostics Resident", now)
                                    {
                                        PartyId = payment.PartyId,
                                    });
                                    break;
                                }
                                case "invitation":
                                    history.Add(new NotificationHistoryEntry(NotificationHistoryTab.GroupInvitations, "JoinGroup", "Diagnostics group",
                                        "Come and join the diagnostics group.", "Diagnostics Resident", now)
                                    {
                                        Invitation = new GroupInvitationEvent(sampleGroup, Guid.NewGuid(), Guid.Empty, "Diagnostics Resident", "Come and join the diagnostics group.",
                                            root.TryGetProperty("fee", out var feeValue) && feeValue.ValueKind == JsonValueKind.Number ? feeValue.GetInt32() : 0),
                                        GroupId = sampleGroup,
                                        GroupName = "Diagnostics group",
                                    });
                                    break;
                                case "notice":
                                    history.Add(new NotificationHistoryEntry(NotificationHistoryTab.GroupNotices, "GroupNotice", "Diagnostics notice",
                                        "A group notice body that is long enough to wrap onto a second line when the row is collapsed, so expanding it shows the rest of the text.",
                                        "Diagnostics Resident, Diagnostics group", now)
                                    {
                                        Notice = new GroupNoticeEvent(sampleGroup, "Diagnostics Resident", "Diagnostics notice", "Body", ReadFlag(root, "attachment"))
                                        {
                                            AttachmentTransactionId = ReadFlag(root, "attachment") ? Guid.NewGuid() : Guid.Empty,
                                            AttachmentName = "Sample notecard",
                                        },
                                        GroupId = sampleGroup,
                                        GroupName = "Diagnostics group",
                                    });
                                    break;
                                case "offer":
                                {
                                    // A sample offer toast (NH2): the choice made later lands in lastOfferChoice.
                                    var sampleOffer = new PendingOffer("UserGiveItem", "Inventory offer", "Diagnostics Resident offers you an item",
                                        ReadString(root, "message", "Diagnostics sample offer."), "Asset type 7.", choice =>
                                        {
                                            _lastOfferChoice = choice.ToString();
                                            return Task.CompletedTask;
                                        })
                                    {
                                        AcceptLabel = "Accept into inventory",
                                        ShowBlock = ReadFlag(root, "block"),
                                    };
                                    _lastOfferChoice = null;
                                    notificationsMain?.ShowOfferToast(sampleOffer);
                                    break;
                                }
                                default:
                                    throw new InvalidOperationException("inject must be system, payment, invitation, notice or offer.");
                            }
                        }

                        var currentList = history.ListFor((NotificationHistoryTab)history.SelectedTabIndex);
                        if (root.TryGetProperty("expand", out var expandValue) && expandValue.ValueKind == JsonValueKind.Number
                            && expandValue.GetInt32() is var expandIndex && expandIndex >= 0 && expandIndex < currentList.Count)
                        {
                            history.ToggleCommand.Execute(currentList[expandIndex]);
                        }

                        if (root.TryGetProperty("remove", out var removeValue) && removeValue.ValueKind == JsonValueKind.Number
                            && removeValue.GetInt32() is var removeIndex && removeIndex >= 0 && removeIndex < currentList.Count)
                        {
                            history.Remove(currentList[removeIndex]);
                        }

                        if (ReadFlag(root, "collapseAll"))
                        {
                            history.CollapseAllOnCurrentTab();
                        }

                        // toastClose: index of an open offer toast to close unanswered; toastAnswer + choice answers one;
                        // offerAnswer + choice answers a stored offer row on the current tab.
                        static OfferChoice ReadChoice(JsonElement element) => Enum.Parse<OfferChoice>(ReadString(element, "choice", "Accept"), ignoreCase: true);
                        var toasts = notificationsMain?.OfferToasts ?? [];
                        if (root.TryGetProperty("toastClose", out var toastCloseValue) && toastCloseValue.ValueKind == JsonValueKind.Number
                            && toastCloseValue.GetInt32() is var toastCloseIndex && toastCloseIndex >= 0 && toastCloseIndex < toasts.Count)
                        {
                            toasts[toastCloseIndex].Close();
                        }

                        if (root.TryGetProperty("toastAnswer", out var toastAnswerValue) && toastAnswerValue.ValueKind == JsonValueKind.Number
                            && toastAnswerValue.GetInt32() is var toastAnswerIndex && toastAnswerIndex >= 0 && toastAnswerIndex < toasts.Count
                            && toasts[toastAnswerIndex].Offer is { } toastOffer)
                        {
                            await toastOffer.RespondAsync(ReadChoice(root)).ConfigureAwait(true);
                        }

                        if (root.TryGetProperty("offerAnswer", out var offerAnswerValue) && offerAnswerValue.ValueKind == JsonValueKind.Number
                            && offerAnswerValue.GetInt32() is var offerAnswerIndex && offerAnswerIndex >= 0 && offerAnswerIndex < currentList.Count
                            && currentList[offerAnswerIndex].Offer is { } rowOffer)
                        {
                            await rowOffer.RespondAsync(ReadChoice(root)).ConfigureAwait(true);
                        }

                        await Task.Delay(100).ConfigureAwait(true);

                        if (ReadFlag(root, "deleteAll"))
                        {
                            history.DeleteAllOnCurrentTab();
                        }

                        if (ReadFlag(root, "close"))
                        {
                            notificationsMain?.NotificationsWindowInstance?.Close();
                        }

                        static object Rows(IEnumerable<NotificationHistoryEntry> entries) => entries
                            .Select(entry => new { entry.NotificationName, entry.Title, entry.Message, entry.Sender, entry.IsExpanded, entry.IsCaution, entry.CanJoin, entry.HasAttachment, entry.IsOffer })
                            .ToArray();
                        DiagnosticsHub.Record("notifications", "Notification well state.", new
                        {
                            history.SelectedTabIndex,
                            titles = new[] { history.SystemTitle, history.TransactionsTitle, history.GroupInvitationsTitle, history.GroupNoticesTitle },
                            history.MenuTitle,
                            open = notificationsMain?.NotificationsWindowInstance is not null,
                            system = Rows(history.System),
                            transactions = Rows(history.Transactions),
                            invitations = Rows(history.GroupInvitations),
                            notices = Rows(history.GroupNotices),
                            toasts = (notificationsMain?.OfferToasts ?? []).Select(toast => new { toast.Title, heading = toast.Offer?.Heading, answered = toast.Offer?.IsAnswered }).ToArray(),
                            lastOfferChoice = _lastOfferChoice,
                            startupToast = _viewModel.IsStartupToastVisible,
                        });
                        break;
                    }

                    case "inventoryFolderView":
                    {
                        // Single-folder inventory (IS2). See docs/viewer.md for the fields.
                        var folderMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                        if (ReadFlag(root, "open") || folderMain.InventoryWindowInstance is null)
                        {
                            folderMain.OpenInventoryWindow();
                        }

                        var folderWindow = folderMain.InventoryWindowInstance ?? throw new InvalidOperationException("The inventory window did not open.");
                        var folderInventory = folderWindow.ViewModel ?? throw new InvalidOperationException("The inventory is not loaded.");
                        var folderSettings = new InventorySettingsViewModel(_viewModel, folderInventory);
                        if (root.TryGetProperty("multi", out var multiValue) && multiValue.ValueKind == JsonValueKind.Number)
                        {
                            folderSettings.MultiFolderDoubleClickIndex = multiValue.GetInt32();
                        }

                        if (root.TryGetProperty("single", out var singleValue) && singleValue.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            folderSettings.SingleFolderDoubleClickIndex = singleValue.ValueKind == JsonValueKind.True ? 1 : 0;
                        }

                        if (root.TryGetProperty("findOriginalWindow", out var findValue) && findValue.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            folderSettings.FindOriginalIndex = findValue.ValueKind == JsonValueKind.True ? 1 : 0;
                        }

                        if (root.TryGetProperty("item", out _))
                        {
                            await folderInventory.RevealForDiagnosticsAsync(Guid.Parse(ReadString(root, "item")), ReadFlag(root, "folder")).ConfigureAwait(true);
                        }

                        var wantMode = ReadString(root, "mode", string.Empty);
                        if (ReadFlag(root, "toggle")
                            || (wantMode == "single" && folderInventory.IsSingleFolderMode == false)
                            || (wantMode == "multi" && folderInventory.IsSingleFolderMode))
                        {
                            folderWindow.ToggleViewMode();
                        }

                        // window: index into the open folder windows; otherwise the main window's single-folder view.
                        var windowIndex = root.TryGetProperty("window", out var windowValue) && windowValue.ValueKind == JsonValueKind.Number ? windowValue.GetInt32() : -1;
                        var targetPanel = windowIndex >= 0 && windowIndex < folderWindow.FolderWindows.Count
                            ? folderWindow.FolderWindows[windowIndex].FolderPanel
                            : folderWindow.MainFolderView;
                        var targetView = targetPanel.DataContext as InventoryFolderViewModel;
                        var folderSettle = System.Diagnostics.Stopwatch.StartNew();
                        // viewMode: list | gallery | combination (IS3).
                        if (targetView is not null && ReadString(root, "viewMode", string.Empty) is { Length: > 0 } viewModeName
                            && Enum.TryParse<InventoryFolderViewMode>(viewModeName, ignoreCase: true, out var viewMode))
                        {
                            targetView.ViewMode = viewMode;
                        }

                        if (root.TryGetProperty("navigate", out _) && targetView is not null
                            && folderInventory.FindFolderById(Guid.Parse(ReadString(root, "navigate"))) is { } navigateFolder)
                        {
                            targetView.Navigate(navigateFolder);
                        }

                        if (targetView is not null)
                        {
                            if (ReadFlag(root, "back"))
                            {
                                targetView.GoBack();
                            }

                            if (ReadFlag(root, "forward"))
                            {
                                targetView.GoForward();
                            }

                            if (ReadFlag(root, "up"))
                            {
                                targetView.GoUp();
                            }
                        }

                        if (root.TryGetProperty("selectRow", out _) && targetView?.Folder is { } selectFolder
                            && await folderInventory.FindRowAsync(selectFolder, Guid.Parse(ReadString(root, "selectRow"))).ConfigureAwait(true) is { } selectRow)
                        {
                            targetPanel.SelectRow(selectRow);
                        }

                        // selectName: the first row of the shown folder with this name (the gallery scrolls a tile into view).
                        if (ReadString(root, "selectName", string.Empty) is { Length: > 0 } selectName && targetView is not null)
                        {
                            targetView.FlushRowChanges();
                            if (targetView.Rows.FirstOrDefault(row => string.Equals(row.Name, selectName, StringComparison.Ordinal)) is { } namedRow)
                            {
                                targetPanel.SelectRow(namedRow);
                                // openName-style activation: a folder opens in this view (or as the double-click setting says).
                                if (ReadFlag(root, "activate"))
                                {
                                    await folderWindow.ActivateFolderRowAsync(targetView, namedRow).ConfigureAwait(true);
                                }
                            }
                        }

                        if (root.TryGetProperty("doubleClick", out _))
                        {
                            var clickId = Guid.Parse(ReadString(root, "doubleClick"));
                            if (folderInventory.IsSingleFolderMode || windowIndex >= 0)
                            {
                                if (targetView?.Folder is { } clickFolder
                                    && await folderInventory.FindRowAsync(clickFolder, clickId).ConfigureAwait(true) is { } clickRow)
                                {
                                    targetPanel.SelectRow(clickRow);
                                    await folderWindow.ActivateFolderRowAsync(targetView, clickRow).ConfigureAwait(true);
                                }
                            }
                            else if (folderInventory.FindFolderById(clickId) is { } treeFolder
                                     && folderInventory.HandleFolderDoubleClick(treeFolder, view: null) == false)
                            {
                                treeFolder.IsExpanded = !treeFolder.IsExpanded;
                            }
                        }

                        if (root.TryGetProperty("openWindow", out _)
                            && folderInventory.FindFolderById(Guid.Parse(ReadString(root, "openWindow"))) is { } windowFolder)
                        {
                            folderInventory.RequestFolderWindow(windowFolder, Guid.Empty);
                        }

                        if (ReadFlag(root, "findOriginal") && folderInventory.SelectedNode is { IsLink: true } linkRow)
                        {
                            await folderInventory.FindOriginalAsync(linkRow).ConfigureAwait(true);
                        }

                        if (ReadFlag(root, "closeWindows"))
                        {
                            foreach (var openFolderWindow in folderWindow.FolderWindows.ToArray())
                            {
                                openFolderWindow.Close();
                            }
                        }

                        // uiSettleMs: the requested change through layout and the next render pass (container realization cost).
                        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                        var folderSettleMs = folderSettle.Elapsed.TotalMilliseconds;

                        // Let a folder load and a requested window open before reporting.
                        await Task.Delay(ReadFlag(root, "noWait") ? 0 : 400).ConfigureAwait(true);
                        static object? DescribeFolderView(InventoryFolderViewModel? view, LibFopSLop.Avalonia.Views.InventoryFolderPanel panel) => view is null ? null : new
                        {
                            viewMode = view.ViewMode.ToString(),
                            view.ShowsList,
                            view.ShowsGallery,
                            listRows = view.ListRows.Count,
                            tiles = view.GalleryTiles.Count,
                            tileNames = view.GalleryTiles.Take(40).Select(tile => tile.Node.Name).ToArray(),
                            tilesOnScreen = view.GalleryTiles.Count(tile => tile.IsOnScreen),
                            thumbnailsShown = view.GalleryTiles.Count(tile => tile.Thumbnail is not null),
                            thumbnailLoads = view.GalleryTiles.Sum(tile => tile.Loads),
                            galleryColumns = view.GalleryColumns,
                            galleryRows = view.GalleryRows.Count,
                            selectedTiles = panel.SelectedTiles.Select(tile => tile.Node.Name).ToArray(),
                            folderId = view.FolderId,
                            title = view.Title,
                            path = view.PathText,
                            loaded = view.Folder?.IsLoaded,
                            rows = view.Rows.Count,
                            visibleRows = view.Rows.Count(row => row.IsVisible),
                            names = view.Rows.Take(40).Select(row => row.Name).ToArray(),
                            selected = panel.SelectedRow?.Name,
                            view.CanGoBack,
                            view.CanGoForward,
                            view.CanGoUp,
                            backward = view.Navigation.Backward,
                            forward = view.Navigation.Forward,
                        };

                        var folderSelected = folderInventory.SelectedNode;
                        DiagnosticsHub.Record("inventory-folder-view", "Inventory folder view.", new
                        {
                            singleFolderMode = folderInventory.IsSingleFolderMode,
                            uiSettleMs = Math.Round(folderSettleMs, 2),
                            main = DescribeFolderView(folderWindow.MainFolderView.DataContext as InventoryFolderViewModel, folderWindow.MainFolderView),
                            windows = folderWindow.FolderWindows.Select(window => DescribeFolderView(window.View, window.FolderPanel)).ToArray(),
                            selected = folderSelected is null ? null : new { folderSelected.Name, id = folderSelected.IsFolder ? folderSelected.Id : folderSelected.TargetId, folderSelected.IsFolder, expanded = folderSelected.IsExpanded },
                            selectedCount = folderInventory.SelectedSet.Count,
                            settings = new { folderSettings.MultiFolderDoubleClickIndex, folderSettings.SingleFolderDoubleClickIndex, folderSettings.FindOriginalIndex },
                            status = folderInventory.Status,
                        });
                        break;
                    }

                    case "inventoryFavorite":
                    {
                        // Inventory favourites (IS1): open:true opens the inventory; createProbe:true makes a throwaway
                        // notecard in the Notecards folder and selects it; item (id, folder:true for a folder) selects a
                        // row; favorite true|false runs Add to / Remove from Favorites on the selected row; collapse:true
                        // collapses its folder (for the hollow star); useStar/hollowStar/colorText booleans and
                        // attachBehavior 0|1 set Inventory settings; openSettings:true opens that window; purge:true
                        // trashes and purges the probe notecard.
                        var favoriteMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                        if (ReadFlag(root, "open") || favoriteMain.InventoryWindowInstance is null)
                        {
                            favoriteMain.OpenInventoryWindow();
                        }

                        var favoriteWindow = favoriteMain.InventoryWindowInstance ?? throw new InvalidOperationException("The inventory window did not open.");
                        var favoriteInventory = favoriteWindow.ViewModel ?? throw new InvalidOperationException("The inventory is not loaded.");
                        if (ReadFlag(root, "createProbe"))
                        {
                            var favoriteProbe = await favoriteInventory.CreateFavoriteProbeAsync().ConfigureAwait(true)
                                ?? throw new InvalidOperationException("Could not create the probe notecard.");
                            _favoriteProbeId = favoriteProbe.TargetId;
                        }

                        if (root.TryGetProperty("item", out _))
                        {
                            await favoriteInventory.RevealForDiagnosticsAsync(Guid.Parse(ReadString(root, "item")), ReadFlag(root, "folder")).ConfigureAwait(true);
                        }

                        var settingsModel = new InventorySettingsViewModel(_viewModel, favoriteInventory);
                        if (root.TryGetProperty("useStar", out var useStar) && useStar.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            settingsModel.FavoritesUseStar = useStar.ValueKind == JsonValueKind.True;
                        }

                        if (root.TryGetProperty("hollowStar", out var hollowStar) && hollowStar.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            settingsModel.FavoritesUseHollowStar = hollowStar.ValueKind == JsonValueKind.True;
                        }

                        if (root.TryGetProperty("colorText", out var colorText) && colorText.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            settingsModel.FavoritesColorText = colorText.ValueKind == JsonValueKind.True;
                        }

                        if (root.TryGetProperty("attachBehavior", out var attachBehavior) && attachBehavior.ValueKind == JsonValueKind.Number)
                        {
                            settingsModel.AttachmentBehaviorIndex = attachBehavior.GetInt32();
                        }

                        if (ReadFlag(root, "openSettings"))
                        {
                            favoriteWindow.OpenSettingsWindow();
                        }

                        bool? favoriteResult = null;
                        if (root.TryGetProperty("favorite", out var favoriteValue)
                            && favoriteValue.ValueKind is JsonValueKind.True or JsonValueKind.False
                            && favoriteInventory.SelectedNode is { } favoriteTarget)
                        {
                            favoriteResult = await favoriteInventory.SetFavoriteAsync(favoriteTarget, favoriteValue.ValueKind == JsonValueKind.True).ConfigureAwait(true);
                        }

                        var selected = favoriteInventory.SelectedNode;
                        if (ReadFlag(root, "collapse") && selected?.ParentFolder is { } collapseFolder)
                        {
                            collapseFolder.IsExpanded = false;
                        }

                        var parentFolder = selected?.ParentFolder;
                        var purgeProbe = ReadFlag(root, "purge") ? _favoriteProbeId : null;
                        DiagnosticsHub.Record("inventory-favorite-state", "Inventory favourite state.", new
                        {
                            favoriteResult,
                            selected = selected is null ? null : new
                            {
                                id = selected.IsFolder ? selected.Id : selected.TargetId,
                                name = selected.Name,
                                isFavorite = selected.IsFavorite,
                                mark = selected.FavoriteMark,
                                highlighted = selected.IsFavoriteHighlighted,
                                canAdd = InventoryViewModel.CanSetFavorite(selected, true),
                                canRemove = InventoryViewModel.CanSetFavorite(selected, false),
                            },
                            parent = parentFolder is null ? null : new
                            {
                                id = parentFolder.Id,
                                name = parentFolder.Name,
                                hasFavorites = parentFolder.HasFavorites,
                                expanded = parentFolder.IsExpanded,
                                mark = parentFolder.FavoriteMark,
                            },
                            settings = new
                            {
                                settingsModel.FavoritesUseStar,
                                settingsModel.FavoritesUseHollowStar,
                                settingsModel.FavoritesColorText,
                                settingsModel.AttachmentBehaviorIndex,
                            },
                            settingsOpen = favoriteWindow.SettingsWindow is not null,
                            purged = purgeProbe,
                        });
                        if (purgeProbe is { } favoritePurgeId)
                        {
                            _favoriteProbeId = null;
                            var favoriteClient = _viewModel.Client ?? throw new InvalidOperationException("Not connected.");
                            await TrashInventoryItemAsync(favoriteClient, favoritePurgeId, purge: true).ConfigureAwait(true);
                        }

                        break;
                    }

                    case "buildGrid":
                    {
                        // Build grid (BG1): resolution, drawSize, opacity (numbers), subUnit (bool) and mode
                        // (world|local|reference) set the saved grid options; useSelection:true runs Use selection for
                        // grid (Shift+G); openOptions/closeOptions show or close Grid Options. Drive a drag with
                        // `manipulator` + `press`/`move`/`release` and read the frame, snap regime and guides here.
                        var gridWindow = GetUiTopLevel() as MainWindow;
                        if (root.TryGetProperty("resolution", out var gridResolution) && gridResolution.ValueKind == JsonValueKind.Number)
                        {
                            _viewModel.GridResolution = gridResolution.GetSingle();
                        }

                        if (root.TryGetProperty("drawSize", out var gridDrawSize) && gridDrawSize.ValueKind == JsonValueKind.Number)
                        {
                            _viewModel.GridDrawSize = gridDrawSize.GetSingle();
                        }

                        if (root.TryGetProperty("opacity", out var gridOpacity) && gridOpacity.ValueKind == JsonValueKind.Number)
                        {
                            _viewModel.GridOpacity = gridOpacity.GetSingle();
                        }

                        if (root.TryGetProperty("subUnit", out var gridSubUnit) && gridSubUnit.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            _viewModel.GridSubUnit = gridSubUnit.ValueKind == JsonValueKind.True;
                        }

                        if (root.TryGetProperty("mode", out _))
                        {
                            _viewModel.GridModeIndex = ReadString(root, "mode").ToLowerInvariant() switch
                            {
                                "local" => 1,
                                "reference" or "ref" => 2,
                                _ => 0,
                            };
                        }

                        bool? usedSelection = null;
                        if (ReadFlag(root, "useSelection"))
                        {
                            usedSelection = gridWindow?.UseSelectionForGrid() ?? false;
                        }

                        if (ReadFlag(root, "openOptions"))
                        {
                            gridWindow?.OpenGridOptions();
                        }

                        if (ReadFlag(root, "closeOptions"))
                        {
                            gridWindow?.GridOptions?.Close();
                        }

                        var gridViewport = _viewportAccessor() ?? throw new InvalidOperationException("The 3D viewport is not available.");
                        DiagnosticsHub.Record("build-grid", "Build grid state.", new
                        {
                            usedSelection,
                            optionsOpen = gridWindow?.GridOptions is not null,
                            grid = gridViewport.DescribeBuildGrid(),
                        });
                        break;
                    }

                    case "scriptEditor":
                    {
                        // Script editor (SE1). See docs/viewer.md for the fields.
                        var scriptClient = _viewModel.Client ?? throw new InvalidOperationException("Not connected.");
                        var scriptMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                        if (ReadFlag(root, "purgeStaleProbes"))
                        {
                            // Probe scripts a failed run left in the inventory root (named "LibFopSLop script probe HHmmss").
                            var staleRoot = scriptClient.Inventory.GetSkeleton()?.RootId ?? throw new InvalidOperationException("No inventory skeleton.");
                            var staleContents = await scriptClient.Inventory.FetchFolderAsync(staleRoot).ConfigureAwait(true);
                            var stale = staleContents.Items.Where(entry => entry.Name.StartsWith("LibFopSLop script probe ", StringComparison.Ordinal) && entry.Id != _scriptProbeId).ToArray();
                            foreach (var staleItem in stale)
                            {
                                await TrashInventoryItemAsync(scriptClient, staleItem.Id, purge: true).ConfigureAwait(true);
                            }

                            DiagnosticsHub.Record("script-editor-probes", "Stale script probes purged.", new { purged = stale.Select(entry => new { entry.Id, entry.Name }).ToArray() });
                        }

                        if (ReadFlag(root, "createProbe"))
                        {
                            var skeleton = scriptClient.Inventory.GetSkeleton() ?? throw new InvalidOperationException("No inventory skeleton.");
                            var stamp = DateTimeOffset.UtcNow.ToString("HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                            var scriptProbe = await scriptClient.Inventory.CreateScriptAsync(skeleton.RootId, $"LibFopSLop script probe {stamp}").ConfigureAwait(true);
                            _scriptProbeId = scriptProbe.Id;
                            _scriptEditorWindow?.CloseWithoutAsking(discardDraft: true);
                            _scriptEditorWindow = new LibFopSLop.Avalonia.Views.EditorWindow(_viewModel, scriptProbe.Id, scriptProbe.Name, EditorKind.Script, InventorySource.Personal);
                            _scriptEditorWindow.Show(scriptMain);
                            await Task.Delay(2500).ConfigureAwait(true);
                        }

                        if (root.TryGetProperty("item", out _))
                        {
                            _scriptEditorWindow?.CloseWithoutAsking(discardDraft: true);
                            var scriptItem = Guid.Parse(ReadString(root, "item"));
                            _scriptEditorWindow = new LibFopSLop.Avalonia.Views.EditorWindow(_viewModel, scriptItem, ReadString(root, "name", scriptItem.ToString()), EditorKind.Script, InventorySource.Personal);
                            _scriptEditorWindow.Show(scriptMain);
                            await Task.Delay(2500).ConfigureAwait(true);
                        }

                        // object (id): in-object editing (SE2). createObjectScript:true adds a running script to it first; the
                        // script row is then opened through the real contents window (objectItem picks a row by item id).
                        if (root.TryGetProperty("object", out _))
                        {
                            var liveObjectId = Guid.Parse(ReadString(root, "object"));
                            if (ReadFlag(root, "createObjectScript"))
                            {
                                await scriptClient.Objects.CreateScriptAsync(liveObjectId, "LibFopSLop live script", enabled: true).ConfigureAwait(true);
                                await Task.Delay(1000).ConfigureAwait(true);
                            }

                            var contents = new LibFopSLop.Avalonia.Views.ObjectContentsWindow(_viewModel, liveObjectId, ReadString(root, "objectName", "Object"));
                            contents.Show(scriptMain);
                            var contentsModel = (ObjectContentsViewModel)contents.DataContext!;
                            await contentsModel.LoadAsync().ConfigureAwait(true);
                            var wantItem = root.TryGetProperty("objectItem", out _) ? Guid.Parse(ReadString(root, "objectItem")) : Guid.Empty;
                            var row = contentsModel.Items.FirstOrDefault(entry => entry.IsScript && (wantItem == Guid.Empty || entry.ItemId == wantItem))
                                ?? throw new InvalidOperationException("The object has no script row.");
                            contentsModel.SelectedItem = row;
                            _scriptEditorWindow?.CloseWithoutAsking(discardDraft: true);
                            _scriptEditorWindow = contents.OpenScript(row);
                            contents.Close();
                            await Task.Delay(3000).ConfigureAwait(true);
                        }

                        var editorWindow = _scriptEditorWindow ?? throw new InvalidOperationException("Open a script first (item or createProbe).");
                        var editorView = editorWindow.ViewModel ?? throw new InvalidOperationException("The editor has no model.");
                        if (root.TryGetProperty("text", out var scriptText) && scriptText.ValueKind == JsonValueKind.String)
                        {
                            editorView.Text = scriptText.GetString() ?? string.Empty;
                        }

                        if (root.TryGetProperty("target", out var targetValue) && targetValue.ValueKind == JsonValueKind.String
                            && editorView.CompileTargets.FirstOrDefault(entry => entry.Value == targetValue.GetString()) is { } compileTarget)
                        {
                            editorView.CompileTarget = compileTarget;
                        }

                        if (root.TryGetProperty("running", out var runningValue) && runningValue.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            editorView.IsRunning = runningValue.ValueKind == JsonValueKind.True;
                            await Task.Delay(2000).ConfigureAwait(true);
                        }

                        if (ReadFlag(root, "reset") && editorView.ResetCommand.CanExecute(null))
                        {
                            editorView.ResetCommand.Execute(null);
                            await Task.Delay(1000).ConfigureAwait(true);
                        }

                        if (root.TryGetProperty("caseInsensitive", out var caseValue) && caseValue.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            editorView.CaseInsensitive = caseValue.ValueKind == JsonValueKind.True;
                        }

                        if (root.TryGetProperty("search", out var searchValue) && searchValue.ValueKind == JsonValueKind.String)
                        {
                            editorWindow.OpenSearch();
                            editorView.SearchText = searchValue.GetString() ?? string.Empty;
                        }

                        if (root.TryGetProperty("replace", out var replaceValue) && replaceValue.ValueKind == JsonValueKind.String)
                        {
                            editorView.ReplaceText = replaceValue.GetString() ?? string.Empty;
                        }

                        bool? searchFound = null;
                        bool? replacedOne = null;
                        int? replacedCount = null;
                        var findCount = root.TryGetProperty("find", out var findValue) && findValue.ValueKind == JsonValueKind.Number ? findValue.GetInt32() : 0;
                        for (var findIndex = 0; findIndex < findCount; findIndex++)
                        {
                            searchFound = editorWindow.SearchNext();
                        }

                        if (ReadFlag(root, "replaceNext"))
                        {
                            replacedOne = editorWindow.ReplaceNext();
                        }

                        if (ReadFlag(root, "replaceAll"))
                        {
                            replacedCount = editorWindow.ReplaceAll();
                        }

                        if (root.TryGetProperty("gotoLine", out var gotoValue) && gotoValue.ValueKind == JsonValueKind.Number)
                        {
                            editorView.GotoLineText = gotoValue.GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture);
                            editorWindow.GoToLine(closeWhenMoved: true);
                        }

                        if (root.TryGetProperty("selectError", out var errorIndex) && errorIndex.ValueKind == JsonValueKind.Number)
                        {
                            editorWindow.SelectErrorForDiagnostics(errorIndex.GetInt32());
                        }

                        if (root.TryGetProperty("caret", out var caretValue) && caretValue.ValueKind == JsonValueKind.Number)
                        {
                            editorWindow.TextEditor.Focus();
                            editorWindow.TextEditor.ClearSelection();
                            editorWindow.TextEditor.CaretIndex = caretValue.GetInt32();
                        }

                        if (root.TryGetProperty("insert", out var insertValue) && insertValue.ValueKind == JsonValueKind.String)
                        {
                            editorWindow.InsertAtCursor(insertValue.GetString() ?? string.Empty);
                        }

                        // keys: input steps played on the text box like a keyboard ("type:abc", "Enter", "Ctrl+D", "Shift+Tab").
                        if (root.TryGetProperty("keys", out var keysValue) && keysValue.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var step in keysValue.EnumerateArray())
                            {
                                editorWindow.SimulateInput(step.GetString() ?? string.Empty);
                                await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
                            }
                        }

                        if (root.TryGetProperty("command", out var commandValue) && commandValue.ValueKind == JsonValueKind.String)
                        {
                            editorWindow.RunCodeCommand(commandValue.GetString() ?? string.Empty);
                        }

                        if (root.TryGetProperty("paste", out var pasteValue) && pasteValue.ValueKind == JsonValueKind.String)
                        {
                            editorWindow.TextEditor.Focus();
                            editorWindow.PasteText(pasteValue.GetString() ?? string.Empty);
                        }

                        bool? renamed = null;
                        if (root.TryGetProperty("renameTo", out var renameValue) && renameValue.ValueKind == JsonValueKind.String)
                        {
                            var renameOffset = TryReadNumber(root, "renameAt", out var renameAtValue) ? (int)renameAtValue : editorWindow.TextEditor.CaretIndex;
                            renamed = editorWindow.RenameAt(renameOffset, renameValue.GetString() ?? string.Empty);
                        }

                        var previousCount = root.TryGetProperty("findPrevious", out var previousValue) && previousValue.ValueKind == JsonValueKind.Number ? previousValue.GetInt32() : 0;
                        for (var previousIndex = 0; previousIndex < previousCount; previousIndex++)
                        {
                            searchFound = editorWindow.SearchPrevious();
                        }

                        // template (title): File > New from template; restoreDraft / discardDraft: the kept-changes bar;
                        // writeDraft: writes the draft now instead of after the two-second pause.
                        bool? templateApplied = null;
                        if (root.TryGetProperty("template", out var templateValue) && templateValue.ValueKind == JsonValueKind.String)
                        {
                            var templateName = templateValue.GetString();
                            templateApplied = LibFopSLop.Avalonia.Scripting.ScriptSnippets.Templates
                                .FirstOrDefault(entry => entry.Title == templateName && entry.Luau == editorView.IsLuauLanguage) is { } template
                                && editorWindow.ApplyTemplate(template);
                        }

                        if (ReadFlag(root, "restoreDraft"))
                        {
                            editorWindow.RestoreDraftForDiagnostics();
                        }

                        if (ReadFlag(root, "discardDraft"))
                        {
                            editorView.DiscardDraft();
                        }

                        if (ReadFlag(root, "writeDraft"))
                        {
                            editorWindow.WriteDraftForDiagnostics();
                        }

                        bool? hoverShown = null;
                        if (root.TryGetProperty("problemHoverAt", out var problemHoverValue) && problemHoverValue.ValueKind == JsonValueKind.Number)
                        {
                            hoverShown = editorWindow.ShowProblemHover(problemHoverValue.GetInt32());
                        }

                        if (root.TryGetProperty("hoverAt", out var editorHoverValue) && editorHoverValue.ValueKind == JsonValueKind.Number)
                        {
                            hoverShown = editorWindow.HoverAt(editorHoverValue.GetInt32());
                        }

                        if (ReadFlag(root, "save") && editorView.SaveCommand.CanExecute(null))
                        {
                            editorView.SaveCommand.Execute(null);
                            var saveDeadline = DateTime.UtcNow.AddSeconds(30);
                            await Task.Delay(50).ConfigureAwait(true);
                            while (editorView.SaveCommand.IsRunning && DateTime.UtcNow < saveDeadline)
                            {
                                await Task.Delay(100).ConfigureAwait(true);
                            }

                            await Task.Delay(300).ConfigureAwait(true);
                        }

                        // tryClose: the window's own close (Save changes? prompt when unsaved), answered with Cancel.
                        object? closeAttempt = null;
                        if (ReadFlag(root, "tryClose"))
                        {
                            closeAttempt = await editorWindow.TryCloseForDiagnosticsAsync().ConfigureAwait(true);
                        }

                        await Task.Delay(150).ConfigureAwait(true);
                        editorWindow.FlushLiveChecks();
                        var editorBox = editorWindow.TextEditor;
                        var caretLine = ScriptEditorText.LineColumnOf(editorBox.Text ?? string.Empty, editorBox.CaretIndex);
                        var probeToDelete = ReadFlag(root, "purge") ? _scriptProbeId : null;
                        DiagnosticsHub.Record("script-editor", "Script editor state.", new
                        {
                            itemId = editorView.ItemId,
                            objectId = editorView.Live?.ObjectId,
                            title = editorView.WindowTitle,
                            live = editorView.IsLive,
                            running = editorView.IsRunning,
                            compileTarget = editorView.CompileTarget.Value,
                            compileTargets = editorView.CompileTargets.Select(entry => entry.Value).ToArray(),
                            status = editorView.Status,
                            error = editorView.ErrorMessage,
                            compileStatus = editorView.CompileStatus,
                            errors = editorView.Errors.Select(row => new { row.Text, row.Line, row.Column, row.Help }).ToArray(),
                            dirty = editorView.IsDirty,
                            pendingDraft = editorView.HasPendingDraft,
                            pendingDraftNote = editorView.PendingDraftNote,
                            helpUrl = editorWindow.HelpUrlForCaret(),
                            templateApplied,
                            closeAttempt,
                            selectedError = editorWindow.SelectedErrorIndex,
                            cursorText = editorView.CursorText,
                            caret = editorBox.CaretIndex,
                            caretLine = caretLine.Line,
                            caretColumn = caretLine.Column,
                            selectionStart = Math.Min(editorBox.SelectionStart, editorBox.SelectionEnd),
                            selectionLength = Math.Abs(editorBox.SelectionEnd - editorBox.SelectionStart),
                            searchFound,
                            replacedOne,
                            replacedCount,
                            searchOpen = editorView.IsSearchOpen,
                            gotoOpen = editorView.IsGotoOpen,
                            caseInsensitive = editorView.CaseInsensitive,
                            textLength = editorView.Text.Length,
                            text = editorView.Text.Length <= 2000 ? editorView.Text : null,
                            keywords = editorView.Keywords is { } editorKeywords
                                ? new { luau = editorKeywords.IsLuau, origin = editorView.KeywordOrigin.ToString(), count = editorKeywords.Count, insertCount = editorKeywords.InsertList.Count }
                                : null,
                            keywordHelp = editorView.KeywordHelp,
                            highlightSpans = editorWindow.SyntaxPresenter?.Spans
                                .Where(span => span.Start + span.Length <= editorView.Text.Length)
                                .Take(40)
                                .Select(span => new { span.Start, span.Length, color = span.Color.ToString(), text = editorView.Text.Substring(span.Start, Math.Min(span.Length, 40)) })
                                .ToArray(),
                            highlightSpanCount = editorWindow.SyntaxPresenter?.Spans.Count,
                            hoverShown,
                            renamed,
                            assist = editorWindow.CodeAssistState(),
                            purged = probeToDelete,
                        });
                        if (ReadFlag(root, "closeKeepDraft"))
                        {
                            // As if the viewer shut down with the text unsaved: the draft stays for the next open.
                            editorWindow.CloseWithoutAsking();
                            _scriptEditorWindow = null;
                        }
                        else if (ReadFlag(root, "close") || probeToDelete is not null)
                        {
                            editorWindow.CloseWithoutAsking(discardDraft: true);
                            _scriptEditorWindow = null;
                        }

                        if (probeToDelete is { } scriptPurgeId)
                        {
                            _scriptProbeId = null;
                            await TrashInventoryItemAsync(scriptClient, scriptPurgeId, purge: true).ConfigureAwait(true);
                        }

                        break;
                    }

                    case "remoteParcel":
                    {
                        // RemoteParcelRequest for any region: `region` (name) + `x`,`y`,`z`, optional `regionId`; then
                        // ParcelInfoRequest. Records "remote-parcel" with the handle, parcel id and name, or the error.
                        var remoteClient = _viewModel.Client ?? throw new InvalidOperationException("Not connected.");
                        var remoteRegion = await remoteClient.Map.GetRegionAsync(ReadString(root, "region")).ConfigureAwait(true);
                        var remotePosition = new System.Numerics.Vector3(
                            TryReadNumber(root, "x", out var remoteX) ? (float)remoteX : 128f,
                            TryReadNumber(root, "y", out var remoteY) ? (float)remoteY : 128f,
                            TryReadNumber(root, "z", out var remoteZ) ? (float)remoteZ : 30f);
                        var remoteRegionId = root.TryGetProperty("regionId", out _) ? Guid.Parse(ReadString(root, "regionId")) : Guid.Empty;
                        try
                        {
                            var remoteParcelId = await remoteClient.Parcels.GetRemoteParcelIdAsync(remoteRegionId, remoteRegion.RegionHandle, remotePosition).ConfigureAwait(true);
                            var remoteInfo = await remoteClient.Parcels.RequestParcelInfoAsync(remoteParcelId).ConfigureAwait(true);
                            DiagnosticsHub.Record("remote-parcel", "Remote parcel resolved.", new { remoteRegion.Name, remoteRegion.RegionHandle, remoteParcelId, parcel = remoteInfo.Name, remoteInfo.SimName });
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                            DiagnosticsHub.Record("remote-parcel", "Remote parcel failed.", new { remoteRegion.Name, remoteRegion.RegionHandle, remoteRegion.Access, error = ErrorText.Describe(exception) });
                        }

                        break;
                    }

                    case "notecardEmbedded":
                    {
                        // Embedded notecard items (NE1). See docs/viewer.md for the fields.
                        var embedClient = _viewModel.Client ?? throw new InvalidOperationException("Not connected.");
                        var embedMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                        Guid? openItem = root.TryGetProperty("item", out _) ? Guid.Parse(ReadString(root, "item")) : null;
                        var openName = ReadString(root, "name", "Notecard");
                        if (ReadFlag(root, "createProbe"))
                        {
                            // A folder with a landmark (here), a small notecard and a carrier notecard embedding both.
                            var skeleton = embedClient.Inventory.GetSkeleton() ?? throw new InvalidOperationException("No inventory skeleton.");
                            var stamp = DateTimeOffset.UtcNow.ToString("HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                            var folder = await embedClient.Inventory.CreateFolderAsync(skeleton.RootId, $"LibFopSLop embed probe {stamp}").ConfigureAwait(true);
                            _notecardEmbedProbeFolder = folder.Id;
                            var agent = embedClient.Avatar.Id;
                            var landmark = await embedClient.Inventory.CreateItemAsync(folder.Id, "LibFopSLop embedded landmark", "NE1 probe", 3, 3).ConfigureAwait(true);
                            var inner = await embedClient.Inventory.CreateNotecardAsync(folder.Id, "LibFopSLop embedded notecard", "NE1 probe").ConfigureAwait(true);
                            await embedClient.Inventory.SaveNotecardAsync(inner.Id, "Embedded notecard body.\n").ConfigureAwait(true);
                            var landmarkAsset = (await embedClient.Inventory.FetchItemDetailsAsync(landmark.Id).ConfigureAwait(true)).AssetId ?? Guid.Empty;
                            var innerAsset = (await embedClient.Inventory.FetchItemDetailsAsync(inner.Id).ConfigureAwait(true)).AssetId ?? Guid.Empty;
                            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                            var embeddedLandmark = LibFopSLop.Protocol.NotecardCodec.CreateEmbeddedItem(0, landmark.Id, folder.Id, landmarkAsset, "landmark", "landmark",
                                landmark.Name, landmark.Description ?? string.Empty, agent, agent, 0x7FFFFFFF, 0x7FFFFFFF, 0x7FFFFFFF, creationDate: now);
                            var embeddedNotecard = LibFopSLop.Protocol.NotecardCodec.CreateEmbeddedItem(1, inner.Id, folder.Id, innerAsset, "notecard", "notecard",
                                inner.Name, inner.Description ?? string.Empty, agent, agent, 0x7FFFFFFF, 0x7FFFFFFF, 0x7FFFFFFF, creationDate: now);
                            var carrier = await embedClient.Inventory.CreateNotecardAsync(folder.Id, $"LibFopSLop embed carrier {stamp}", "NE1 probe").ConfigureAwait(true);
                            var carrierText = $"Landing point: {embeddedLandmark.Character}\nRules: {embeddedNotecard.Character}\n";
                            await embedClient.Inventory.SaveNotecardAssetAsync(carrier.Id,
                                LibFopSLop.Protocol.NotecardCodec.Encode(carrierText, [embeddedLandmark, embeddedNotecard])).ConfigureAwait(true);
                            openItem = carrier.Id;
                            openName = carrier.Name;
                        }

                        if (openItem is { } notecardId)
                        {
                            _notecardEmbedWindow?.Close();
                            _notecardEmbedWindow = new LibFopSLop.Avalonia.Views.EditorWindow(_viewModel, notecardId, openName, EditorKind.Notecard, InventorySource.Personal);
                            _notecardEmbedWindow.Show(embedMain);
                            var loadDeadline = DateTime.UtcNow.AddSeconds(30);
                            await Task.Delay(300).ConfigureAwait(true);
                            while ((_notecardEmbedWindow.ViewModel?.IsBusy ?? false) && DateTime.UtcNow < loadDeadline)
                            {
                                await Task.Delay(100).ConfigureAwait(true);
                            }
                        }

                        var embedWindow = _notecardEmbedWindow ?? throw new InvalidOperationException("Open a notecard first (item or createProbe).");
                        var embedView = embedWindow.ViewModel ?? throw new InvalidOperationException("The editor has no model.");
                        if (root.TryGetProperty("appendText", out var appendValue) && appendValue.ValueKind == JsonValueKind.String)
                        {
                            embedView.Text += appendValue.GetString();
                        }

                        Guid? copiedItem = null;
                        if (root.TryGetProperty("copy", out var copyIndex) && copyIndex.ValueKind == JsonValueKind.Number)
                        {
                            copiedItem = await embedView.CopyEmbeddedItemAsync(embedView.EmbeddedItems[copyIndex.GetInt32()]).ConfigureAwait(true);
                        }

                        if (root.TryGetProperty("open", out var openIndex) && openIndex.ValueKind == JsonValueKind.Number)
                        {
                            // The copy dialog answers Copy; the copy's result is read from the notecard-embedded events.
                            var savedEmbedConfirm = _viewModel.ConfirmAsync;
                            _viewModel.ConfirmAsync = (_, _) => Task.FromResult(true);
                            try
                            {
                                await embedWindow.OpenEmbeddedAsync(embedView.EmbeddedItems[openIndex.GetInt32()]).ConfigureAwait(true);
                            }
                            finally
                            {
                                _viewModel.ConfirmAsync = savedEmbedConfirm;
                            }

                            await Task.Delay(1500).ConfigureAwait(true);
                        }

                        if (ReadFlag(root, "save") && embedView.SaveCommand.CanExecute(null))
                        {
                            embedView.SaveCommand.Execute(null);
                            var saveDeadline = DateTime.UtcNow.AddSeconds(30);
                            await Task.Delay(50).ConfigureAwait(true);
                            while (embedView.SaveCommand.IsRunning && DateTime.UtcNow < saveDeadline)
                            {
                                await Task.Delay(100).ConfigureAwait(true);
                            }
                        }

                        if (copiedItem is { } copiedId)
                        {
                            _notecardEmbedCopies.Add(copiedId);
                        }

                        if (root.TryGetProperty("trackCopy", out _))
                        {
                            _notecardEmbedCopies.Add(Guid.Parse(ReadString(root, "trackCopy")));
                        }

                        var rows = embedView.EmbeddedItems.Select((row, index) => new
                        {
                            index,
                            row.Name,
                            row.TypeLabel,
                            row.Item.AssetType,
                            row.Item.CharIndex,
                            row.Item.ItemId,
                            row.Item.AssetId,
                            open = row.OpenAction.ToString(),
                        }).ToArray();
                        var stored = NotecardEmbeddedText.ToStored(embedView.Text, embedView.EmbeddedItems);
                        var cleaned = new List<Guid>();
                        if (ReadFlag(root, "cleanup"))
                        {
                            embedWindow.Close();
                            _notecardEmbedWindow = null;
                            foreach (var copy in _notecardEmbedCopies)
                            {
                                await TrashInventoryItemAsync(embedClient, copy, purge: true).ConfigureAwait(true);
                                cleaned.Add(copy);
                            }

                            _notecardEmbedCopies.Clear();
                            if (_notecardEmbedProbeFolder is { } probeFolder
                                && embedClient.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.PreferredType == 14)?.Id is { } trash)
                            {
                                await embedClient.Inventory.MoveFolderAsync(probeFolder, trash, stamp: false).ConfigureAwait(true);
                                cleaned.Add(probeFolder);
                                _notecardEmbedProbeFolder = null;
                            }
                        }

                        DiagnosticsHub.Record("notecard-embedded", "Notecard embedded-item state.", new
                        {
                            action = "state",
                            notecard = embedView.ItemId,
                            status = embedView.Status,
                            error = embedView.ErrorMessage,
                            canSave = embedView.CanSave,
                            rows,
                            text = embedView.Text.Length <= 2000 ? embedView.Text : null,
                            storedEmbeddedChars = stored.EnumerateRunes().Count(rune => rune.Value >= LibFopSLop.Protocol.NotecardCodec.FirstEmbeddedChar),
                            copiedItem,
                            probeFolder = _notecardEmbedProbeFolder,
                            cleaned,
                        });
                        break;
                    }

                    case "itemThumbnail":
                    {
                        // Change item thumbnail (TH1b): createProbe:true makes a root-folder notecard to work on; item (id,
                        // folder:true for a folder) selects the target; file (local image path), texture (asset id), paste
                        // (clipboard text), snapshot:true (256 x 256 view capture, TH1c) and remove:true run the floater's actions
                        // and wait for them; readBack:true fetches
                        // the item's thumbnail from the grid; purge:true trashes and purges the probe notecard.
                        var thumbClient = _viewModel.Client ?? throw new InvalidOperationException("Not connected.");
                        if (ReadFlag(root, "createProbe"))
                        {
                            var skeleton = thumbClient.Inventory.GetSkeleton() ?? throw new InvalidOperationException("No inventory skeleton.");
                            var stamp = DateTimeOffset.UtcNow.ToString("HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                            var probeItem = await thumbClient.Inventory.CreateNotecardAsync(skeleton.RootId, $"LibFopSLop thumbnail probe {stamp}").ConfigureAwait(true);
                            _thumbnailProbeId = probeItem.Id;
                            _thumbnailModel = new ItemThumbnailViewModel(_viewModel, probeItem.Id, isFolder: false, probeItem.Name, null);
                        }

                        if (root.TryGetProperty("item", out _))
                        {
                            var thumbTarget = Guid.Parse(ReadString(root, "item"));
                            var isFolder = ReadFlag(root, "folder");
                            var current = isFolder
                                ? thumbClient.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.Id == thumbTarget)?.ThumbnailId
                                : (await thumbClient.Inventory.FetchItemDetailsAsync(thumbTarget).ConfigureAwait(true)).ThumbnailId;
                            _thumbnailModel = new ItemThumbnailViewModel(_viewModel, thumbTarget, isFolder, thumbTarget.ToString(), current);
                        }

                        var thumbModel = _thumbnailModel ?? throw new InvalidOperationException("Select an item first (item or createProbe).");
                        bool? actionResult = null;
                        if (root.TryGetProperty("file", out _))
                        {
                            actionResult = await thumbModel.UploadFileAsync(ReadString(root, "file")).ConfigureAwait(true);
                        }
                        else if (root.TryGetProperty("texture", out _))
                        {
                            actionResult = await thumbModel.UseTextureAsync(Guid.Parse(ReadString(root, "texture"))).ConfigureAwait(true);
                        }
                        else if (root.TryGetProperty("paste", out _))
                        {
                            actionResult = await thumbModel.PasteAsync(ReadString(root, "paste")).ConfigureAwait(true);
                        }
                        else if (ReadFlag(root, "remove"))
                        {
                            actionResult = await thumbModel.RemoveAsync().ConfigureAwait(true);
                        }
                        else if (ReadFlag(root, "snapshot"))
                        {
                            // LLFloaterSimpleSnapshot through the real window: capture 256 x 256, then Save.
                            var thumbMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                            var snapshotWindow = new LibFopSLop.Avalonia.Views.ThumbnailSnapshotWindow(() => thumbMain.Viewport, thumbModel);
                            snapshotWindow.Show(thumbMain);
                            actionResult = await snapshotWindow.CaptureAsync().ConfigureAwait(true) && await snapshotWindow.SaveAsync().ConfigureAwait(true);
                            if (snapshotWindow.IsVisible)
                            {
                                snapshotWindow.Close();
                            }
                        }

                        Guid? readBack = null;
                        if (ReadFlag(root, "readBack") && thumbModel.IsFolder == false)
                        {
                            readBack = (await thumbClient.Inventory.FetchItemDetailsAsync(thumbModel.ObjectId).ConfigureAwait(true)).ThumbnailId;
                        }

                        int? previewSize = thumbModel.Preview?.PixelSize.Width;
                        var probeToPurge = ReadFlag(root, "purge") ? _thumbnailProbeId : null;
                        DiagnosticsHub.Record("item-thumbnail", "Item thumbnail state.", new
                        {
                            objectId = thumbModel.ObjectId,
                            thumbnail = thumbModel.ThumbnailId,
                            readBack,
                            actionResult,
                            status = thumbModel.Status,
                            previewSize,
                            purged = probeToPurge,
                        });
                        if (probeToPurge is { } purgeId)
                        {
                            _thumbnailProbeId = null;
                            _thumbnailModel = null;
                            await TrashInventoryItemAsync(thumbClient, purgeId, purge: true).ConfigureAwait(true);
                        }

                        break;
                    }

                    case "defaultPermissions":
                    {
                        // Default permissions (DP1): open:true opens the window; set {Category:{nextOwnerCopy,nextOwnerModify,
                        // nextOwnerTransfer,shareWithGroup,everyoneCopy}} edits the open window's rows (or a detached copy);
                        // reset:true restores the official defaults; ok:true applies (saves, sends Objects); probe:true creates,
                        // reads back and purges a notecard made the way the inventory's New Notecard makes it.
                        var permissionsWindow = GetUiTopLevel() as MainWindow;
                        if (ReadFlag(root, "open"))
                        {
                            _viewModel.RequestDefaultPermissions();
                        }

                        var permissionsModel = permissionsWindow?.DefaultPermissions?.ViewModel ?? new DefaultPermissionsViewModel(_viewModel);
                        if (ReadFlag(root, "reset"))
                        {
                            foreach (var row in permissionsModel.Rows)
                            {
                                var official = LibFopSLop.Client.PermissionDefaults.Official(row.Category);
                                row.NextOwnerCopy = row.IsSettings || official.NextOwnerCopy;
                                row.NextOwnerModify = official.NextOwnerModify;
                                row.NextOwnerTransfer = official.NextOwnerTransfer;
                                row.ShareWithGroup = official.ShareWithGroup;
                                row.EveryoneCopy = official.EveryoneCopy;
                            }
                        }

                        if (root.TryGetProperty("set", out var permissionsSet) && permissionsSet.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var entry in permissionsSet.EnumerateObject())
                            {
                                if (Enum.TryParse<LibFopSLop.Client.PermissionDefaultsCategory>(entry.Name, ignoreCase: true, out var category) == false)
                                {
                                    throw new ArgumentException($"Unknown permission category '{entry.Name}'.");
                                }

                                var row = permissionsModel.Row(category);
                                bool? Flag(string name) => entry.Value.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
                                row.NextOwnerCopy = Flag("nextOwnerCopy") ?? row.NextOwnerCopy;
                                row.NextOwnerModify = Flag("nextOwnerModify") ?? row.NextOwnerModify;
                                row.NextOwnerTransfer = Flag("nextOwnerTransfer") ?? row.NextOwnerTransfer;
                                row.ShareWithGroup = Flag("shareWithGroup") ?? row.ShareWithGroup;
                                row.EveryoneCopy = Flag("everyoneCopy") ?? row.EveryoneCopy;
                            }
                        }

                        if (ReadFlag(root, "ok"))
                        {
                            if (permissionsWindow?.DefaultPermissions is { } openPermissions)
                            {
                                openPermissions.Accept();
                            }
                            else
                            {
                                permissionsModel.Apply();
                            }
                        }

                        if (ReadFlag(root, "probe"))
                        {
                            var probeClient = _viewModel.Client ?? throw new InvalidOperationException("Not connected.");
                            _ = DefaultPermissionsProbeAsync(probeClient);
                        }

                        DiagnosticsHub.Record("default-permissions", "Default permissions state.", new
                        {
                            windowOpen = permissionsWindow?.DefaultPermissions is not null,
                            rows = Enum.GetValues<LibFopSLop.Client.PermissionDefaultsCategory>().Select(category =>
                            {
                                var saved = _viewModel.GetPermissionDefaults(category);
                                var edited = permissionsModel.Row(category).ToDefaults();
                                return new
                                {
                                    category = category.ToString(),
                                    nextOwner = saved.NextOwnerMask,
                                    group = saved.GroupMask,
                                    everyone = saved.EveryoneMask,
                                    editedNextOwner = edited.NextOwnerMask,
                                    editedGroup = edited.GroupMask,
                                    editedEveryone = edited.EveryoneMask,
                                };
                            }).ToArray(),
                        });
                        break;
                    }

                    case "gestureComplete":
                    {
                        // Gesture trigger autocomplete: target chat|world; text replaces the box text (a '/prefix' opens the
                        // list); key up|down|tab|enter|escape drives it (enter fills in the trigger but does not send here).
                        if (GetUiTopLevel() is not MainWindow gestureWindow)
                        {
                            throw new InvalidOperationException("The main window is not available.");
                        }

                        var gestureWorld = ReadString(root, "target", "chat") == "world";
                        if (gestureWorld)
                        {
                            _viewModel.WorldChatOpen = true;
                        }

                        var gestureCompletion = gestureWorld ? gestureWindow.WorldChatGestureCompletion : gestureWindow.ComposerGestureCompletion;
                        var gestureBox = gestureWindow.FindControl<TextBox>(gestureWorld ? "WorldChatComposer" : "Composer")
                            ?? throw new InvalidOperationException("The chat box is not available.");
                        if (root.TryGetProperty("text", out _))
                        {
                            gestureBox.Focus();
                            var gestureText = ReadString(root, "text", string.Empty);
                            gestureBox.Text = gestureText;
                            gestureBox.CaretIndex = gestureText.Length;
                            gestureCompletion.Refresh();
                        }

                        var gestureKey = ReadString(root, "key", string.Empty);
                        var wasOpen = gestureCompletion.IsOpen;
                        var gestureKeyHandled = gestureKey.Length > 0 && Enum.TryParse<Key>(gestureKey, ignoreCase: true, out var parsedGestureKey)
                            && gestureCompletion.HandleKey(parsedGestureKey == Key.Return ? Key.Enter : parsedGestureKey);
                        DiagnosticsHub.Record("gesture-complete", "Gesture completion state.", new
                        {
                            target = gestureCompletion.Name,
                            open = gestureCompletion.IsOpen,
                            wasOpen,
                            count = gestureCompletion.Count,
                            total = gestureCompletion.Total,
                            selected = gestureCompletion.Selected,
                            first = gestureCompletion.Peek(5),
                            key = gestureKey,
                            keyHandled = gestureKeyHandled,
                            text = gestureBox.Text,
                            active = _viewModel.ActiveGesturesForCompletion?.Count,
                        });
                        break;
                    }

                    case "emojiPicker":
                        // Emoji picker (EP1): target chat|world opens it for that composer; search sets the filter;
                        // pick:"first" inserts the first result (keepOpen leaves it open, as Shift does); close.
                        if (GetUiTopLevel() is not MainWindow emojiWindow)
                        {
                            throw new InvalidOperationException("The main window is not available.");
                        }

                        if (root.TryGetProperty("target", out _))
                        {
                            _viewModel.RequestEmojiPicker(ReadString(root, "target", "chat"));
                        }

                        if (emojiWindow.EmojiPicker is { } emojiPicker)
                        {
                            if (root.TryGetProperty("search", out _))
                            {
                                emojiPicker.SetSearch(ReadString(root, "search", string.Empty));
                            }

                            var emojiFilter = emojiPicker.FilterPattern;
                            var emojiResults = emojiPicker.ResultCount;
                            var emojiFirst = emojiPicker.FirstResult;
                            if (ReadString(root, "pick", string.Empty) == "first" && emojiFirst is not null)
                            {
                                emojiPicker.Pick(emojiFirst, ReadFlag(root, "keepOpen"));
                            }

                            if (ReadFlag(root, "close"))
                            {
                                emojiWindow.EmojiPicker?.Close();
                            }

                            DiagnosticsHub.Record("emoji-picker", "Emoji picker state.", new
                            {
                                open = emojiWindow.EmojiPicker is not null,
                                filter = emojiFilter,
                                first = emojiFirst?.Name,
                                recent = _viewModel.EmojiUsage.Recent.Count,
                                frequent = _viewModel.EmojiUsage.Frequent.Count,
                                chatText = _viewModel.InputText,
                                worldText = _viewModel.WorldChatText,
                            });
                        }

                        break;
                    case "bulkPermissions":
                        // Adjust content permissions (BP1) on the linkset of "object": optional typeMask (bit per
                        // BulkPermissionTypes entry, -1 all), nextModify/nextCopy/nextTransfer, everyoneCopy,
                        // groupShare (defaults: the saved BulkChange* settings). Results: bulk-permissions events.
                        if (ReadFlag(root, "probe"))
                        {
                            // Self-cleaning live check: copy a Library object whose next owner may modify, wear it on
                            // a HUD point, create a notecard inside, change permissions, read back, detach, trash.
                            _ = RunBulkPermissionsProbeAsync();
                            break;
                        }

                        if (Guid.TryParse(ReadString(root, "object", string.Empty), out var bulkObject) == false)
                        {
                            throw new ArgumentException("Pass the object UUID as \"object\", or probe:true.");
                        }

                        var bulkDefaults = _viewModel.BulkPermissionSettings;
                        var bulkOptions = new BulkPermissionOptions(
                            root.TryGetProperty("typeMask", out var bulkMaskElement) ? bulkMaskElement.GetInt32() : bulkDefaults.TypeMask,
                            root.TryGetProperty("groupShare", out _) ? ReadFlag(root, "groupShare") : bulkDefaults.ShareWithGroup,
                            root.TryGetProperty("everyoneCopy", out _) ? ReadFlag(root, "everyoneCopy") : bulkDefaults.EveryoneCopy,
                            root.TryGetProperty("nextModify", out _) ? ReadFlag(root, "nextModify") : bulkDefaults.NextOwnerModify,
                            root.TryGetProperty("nextCopy", out _) ? ReadFlag(root, "nextCopy") : bulkDefaults.NextOwnerCopy,
                            root.TryGetProperty("nextTransfer", out _) ? ReadFlag(root, "nextTransfer") : bulkDefaults.NextOwnerTransfer);
                        _ = RunBulkPermissionsAsync(bulkObject, bulkOptions);
                        break;
                    case "linkReplace":
                        // Replace Links (LR1): source/target item UUIDs re-point every cached link; scan:true first
                        // loads stale folders. probe:true builds a throwaway folder with two notecards and two links,
                        // replaces them, reads both folders back from the server and trashes the folder.
                        if (_viewModel.Client is not { } linkReplaceClient)
                        {
                            throw new InvalidOperationException("Not connected.");
                        }

                        if (ReadFlag(root, "probe"))
                        {
                            _ = RunLinkReplaceProbeAsync(linkReplaceClient, _viewModel.InventoryCache);
                            break;
                        }

                        if (Guid.TryParse(ReadString(root, "source", string.Empty), out var linkReplaceSource) == false
                            || Guid.TryParse(ReadString(root, "target", string.Empty), out var linkReplaceTarget) == false)
                        {
                            throw new ArgumentException("Pass item UUIDs as \"source\" and \"target\", or probe:true.");
                        }

                        _ = RunLinkReplaceAsync(linkReplaceClient, _viewModel.InventoryCache, linkReplaceSource, linkReplaceTarget, ReadFlag(root, "scan"));
                        break;
                    case "inventoryRespond":
                        // Accept (into the inventory root) or decline a pending inventory offer.
                        if (Guid.TryParse(ReadString(root, "transactionId", string.Empty), out var inventoryTransactionId) == false)
                        {
                            throw new ArgumentException("Pass the offer transaction UUID as \"transactionId\".");
                        }

                        if (_viewModel.TryGetPendingInventoryOffer(inventoryTransactionId, out var pendingInventoryOffer) == false)
                        {
                            throw new ArgumentException("No pending inventory offer with that transaction id. GET /offers lists them.");
                        }

                        if (root.TryGetProperty("accept", out var inventoryAcceptProperty) == false
                            || inventoryAcceptProperty.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        {
                            throw new ArgumentException("Pass \"accept\" as true or false.");
                        }

                        _ = _viewModel.RespondToInventoryOfferAsync(
                            pendingInventoryOffer,
                            inventoryAcceptProperty.ValueKind == JsonValueKind.True);
                        break;
                    case "teleportRespond":
                        // Accept (teleports to the lure) or decline a pending teleport offer.
                        if (Guid.TryParse(ReadString(root, "transactionId", string.Empty), out var teleportTransactionId) == false)
                        {
                            throw new ArgumentException("Pass the offer transaction UUID as \"transactionId\".");
                        }

                        if (_viewModel.TryGetPendingTeleportOffer(teleportTransactionId, out var pendingTeleportOffer) == false)
                        {
                            throw new ArgumentException("No pending teleport offer with that transaction id. GET /offers lists them.");
                        }

                        if (root.TryGetProperty("accept", out var teleportAcceptProperty) == false
                            || teleportAcceptProperty.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        {
                            throw new ArgumentException("Pass \"accept\" as true or false.");
                        }

                        _ = teleportAcceptProperty.ValueKind == JsonValueKind.True
                            ? _viewModel.AcceptTeleportOfferAsync(pendingTeleportOffer)
                            : _viewModel.DeclineTeleportOfferAsync(pendingTeleportOffer);
                        break;
                    case "hoverHeight":
                        // Set the local avatar's hover offset through AgentPreferences (official
                        // AvatarHoverOffsetZ), clamped by the client to -3..3 m. Use /avatars to see
                        // the rendered hoverHeight on every avatar.
                        if (_viewModel.Client is not { } hoverClient)
                        {
                            throw new InvalidOperationException("Not connected.");
                        }

                        var hoverHeight = TryReadNumber(root, "height", out var hoverValue)
                            ? (float)hoverValue
                            : 0f;
                        if (ReadFlag(root, "ui"))
                        {
                            // HH1: drive the View panel slider's property (local preview, then one send once settled).
                            _viewModel.HoverHeight = hoverHeight;
                            DiagnosticsHub.Record("hover-height", "Hover height slider set.", new
                            {
                                height = _viewModel.HoverHeight,
                                enabled = _viewModel.CanEditHoverHeight,
                            });
                            break;
                        }

                        _ = AwaitIgnoringErrorsAsync(hoverClient.Agent.SetHoverHeightAsync(hoverHeight));
                        break;
                    case "teleportOffer":
                        // Offer the current location to a resident (pairs with teleportRespond).
                        if (Guid.TryParse(ReadString(root, "agent", string.Empty), out var lureAgentId) == false)
                        {
                            throw new ArgumentException("Pass the resident's agent UUID as \"agent\".");
                        }

                        if (_viewModel.Client is not { } lureClient)
                        {
                            throw new InvalidOperationException("Not connected.");
                        }

                        var lureText = ReadString(root, "message", "Teleport offer from the viewer diagnostics.");
                        _ = AwaitIgnoringErrorsAsync(lureClient.Teleport.OfferAsync(lureAgentId, lureText));
                        break;
                    case "conversationSend":
                    {
                        // Selects the open conversation whose target is `target` (agent, group or conference id) and
                        // sends `text` through the composer path.
                        if (Guid.TryParse(ReadString(root, "target", string.Empty), out var sendTarget) == false)
                        {
                            throw new ArgumentException("Pass the conversation's target UUID as \"target\".");
                        }

                        var sendText = ReadString(root, "text");
                        var sent = await _viewModel.SendToConversationAsync(sendTarget, sendText);
                        DiagnosticsHub.Record("conversation-send", sent ? "Conversation line sent." : "No such conversation.", new { target = sendTarget, sent });
                        break;
                    }
                    case "sendChat":
                    {
                        // Drives the composer's real send path (selected conversation, gesture trigger and
                        // replacement), unlike "say" which queues the line on the chat client directly.
                        var chatText = ReadString(root, "text");
                        if (string.IsNullOrWhiteSpace(chatText))
                        {
                            throw new ArgumentException("sendChat needs text.");
                        }

                        _ = _viewModel.SendNearbyChatFromComposerAsync(chatText);
                        chatResult = new { queued = chatText, composer = true };
                        break;
                    }
                    case "spawnEffect":
                    {
                        // Injects a ViewerEffect into the renderer without another viewer. kind is
                        // point|beam|sphere|spiral|edit; source/target are UUIDs; position is region-local
                        // scene coordinates; r/g/b/a are 0..255. Poll GET /effects for the live rows.
                        var kindText = ReadString(root, "kind", ReadString(root, "type", "point")).ToLowerInvariant();
                        var effectKind = kindText switch
                        {
                            "beam" => WorldViewerEffectKinds.Beam,
                            "point" => WorldViewerEffectKinds.Point,
                            "sphere" => WorldViewerEffectKinds.Sphere,
                            "spiral" => WorldViewerEffectKinds.Spiral,
                            "edit" => WorldViewerEffectKinds.Edit,
                            _ => throw new ArgumentException("Pass kind=point|beam|sphere|spiral|edit."),
                        };
                        var effectSource = Guid.TryParse(ReadString(root, "source", string.Empty), out var parsedSource) ? parsedSource : Guid.Empty;
                        var effectTarget = Guid.TryParse(ReadString(root, "target", string.Empty), out var parsedTarget) ? parsedTarget : Guid.Empty;
                        var effectDuration = TryReadNumber(root, "duration", out var durationValue) ? (float)durationValue : 3f;
                        var effectColor = new Vector4(
                            TryReadNumber(root, "r", out var redValue) ? (float)Math.Clamp(redValue / 255.0, 0, 1) : 1f,
                            TryReadNumber(root, "g", out var greenValue) ? (float)Math.Clamp(greenValue / 255.0, 0, 1) : 1f,
                            TryReadNumber(root, "b", out var blueValue) ? (float)Math.Clamp(blueValue / 255.0, 0, 1) : 1f,
                            TryReadNumber(root, "a", out var alphaValue) ? (float)Math.Clamp(alphaValue / 255.0, 0, 1) : 1f);
                        var effectPosition = Vector3.Zero;
                        var hasEffectPosition = false;
                        if (root.TryGetProperty("position", out var positionElement)
                            && positionElement.ValueKind == JsonValueKind.Array
                            && positionElement.GetArrayLength() >= 3)
                        {
                            effectPosition = new Vector3(
                                positionElement[0].GetSingle(),
                                positionElement[1].GetSingle(),
                                positionElement[2].GetSingle());
                            hasEffectPosition = true;
                        }

                        if (effectSource == Guid.Empty && hasEffectPosition == false)
                        {
                            throw new ArgumentException("Pass a source UUID or a region-local position [x, y, z].");
                        }

                        var spawnedEffectId = _viewModel.SpawnViewerEffect(
                            effectKind,
                            effectSource,
                            effectTarget,
                            effectPosition,
                            effectColor,
                            effectDuration,
                            hasEffectPosition);
                        effectResult = new
                        {
                            id = spawnedEffectId,
                            kind = kindText,
                            type = effectKind,
                            duration = effectDuration,
                            sourceId = effectSource,
                            targetId = effectTarget,
                            position = hasEffectPosition ? new[] { effectPosition.X, effectPosition.Y, effectPosition.Z } : null,
                            color = new[] { effectColor.X, effectColor.Y, effectColor.Z, effectColor.W },
                        };
                        break;
                    }
                    case "pointAt":
                    {
                        // Broadcasts (or clears) LL_HUD_EFFECT_POINTAT through the simulator, the same
                        // hint selecting an object sends. objectId/target is the scene object; x/y/z are
                        // the object-local offset; grab=true uses the drag variant. Without an objectId
                        // the hint clears. Poll /effects on a peer to observe the relayed row.
                        var pointAtObject = Guid.TryParse(
                            ReadString(root, "objectId", ReadString(root, "target", string.Empty)),
                            out var parsedPointAtObject)
                            ? parsedPointAtObject
                            : Guid.Empty;
                        var pointAtOffset = new Vector3(
                            TryReadNumber(root, "x", out var pointAtX) ? (float)pointAtX : 0f,
                            TryReadNumber(root, "y", out var pointAtY) ? (float)pointAtY : 0f,
                            TryReadNumber(root, "z", out var pointAtZ) ? (float)pointAtZ : 0f);
                        var pointAtGrab = ReadFlag(root, "grab");
                        _viewModel.UpdatePointAt(pointAtObject, pointAtOffset, pointAtGrab);
                        effectResult = new
                        {
                            kind = "pointat",
                            type = SimMessages.ViewerEffectPointAt,
                            cleared = pointAtObject == Guid.Empty,
                            objectId = pointAtObject,
                            offset = new[] { pointAtOffset.X, pointAtOffset.Y, pointAtOffset.Z },
                            grab = pointAtGrab,
                            effectId = _viewModel.Client?.Effects.PointAtEffectId,
                        };
                        break;
                    }
                    case "resetSkeleton":
                    {
                        // Avatar menu parity: LLHUDEffectResetSkeleton. objectId/target selects the
                        // avatar (default: self); animations=true also stops/restarts its motions.
                        var resetObject = Guid.TryParse(
                            ReadString(root, "objectId", ReadString(root, "target", string.Empty)),
                            out var parsedResetObject)
                            ? parsedResetObject
                            : Guid.Empty;
                        if (resetObject == Guid.Empty)
                        {
                            resetObject = _viewModel.SelfId;
                        }

                        var resetAnimations = ReadFlag(root, "animations") || ReadFlag(root, "resetAnimations");
                        _ = _viewModel.ResetAvatarSkeletonAsync(resetObject, resetAnimations);
                        effectResult = new
                        {
                            kind = "resetSkeleton",
                            type = SimMessages.ViewerEffectResetSkeleton,
                            avatarId = resetObject,
                            resetAnimations,
                            self = resetObject == _viewModel.SelfId,
                        };
                        break;
                    }
                    case "reloadAvatar":
                    {
                        // LLVOAvatar::reloadAvatar: drop the resident's baked/attachment textures and
                        // rebuild the body. The avatar must be in the render scene; self is refused.
                        var reloadObject = Guid.TryParse(
                            ReadString(root, "objectId", ReadString(root, "target", string.Empty)),
                            out var parsedReloadObject)
                            ? parsedReloadObject
                            : Guid.Empty;
                        _viewModel.ReloadAvatar(reloadObject);
                        effectResult = new
                        {
                            kind = "reloadAvatar",
                            avatarId = reloadObject,
                            self = reloadObject == _viewModel.SelfId,
                        };
                        break;
                    }
                    case "teleportLocal":
                    {
                        // Within-region TeleportLocal (MovementClient.TeleportWithinRegionAsync) so an
                        // agent can explore a region's content without a remote teleport.
                        var localClient = _viewModel.Client ?? throw new HttpRequestException(503, "The viewer is not connected.");
                        var teleportPosition = new Vector3(
                            (float)ReadNumber(root, "x"),
                            (float)ReadNumber(root, "y"),
                            (float)ReadNumber(root, "z"));
                        _ = RunLocalTeleportAsync(localClient, teleportPosition, _viewModel.SessionToken);
                        effectResult = new
                        {
                            kind = "teleportLocal",
                            position = new[] { teleportPosition.X, teleportPosition.Y, teleportPosition.Z },
                        };
                        break;
                    }
                    case "gestureRefresh":
                        // Reloads the active gesture set (login list + COF gesture links); poll GET /gestures
                        // for loaded=true, then play with the "gesture" action.
                        _ = _viewModel.RefreshGesturesAsync();
                        gestureResult = new { started = true };
                        break;
                    case "gesture":
                    {
                        var gestureClient = _viewModel.Client ?? throw new InvalidOperationException("Not connected.");
                        var gestureSelector = ReadString(root, "selector", ReadString(root, "name", string.Empty));
                        if (gestureSelector.Length == 0)
                        {
                            throw new ArgumentException("Pass a gesture item id, name, trigger or 1-based index as \"selector\".");
                        }

                        var gesture = MainViewModel.ResolveActiveGesture(gestureClient, gestureSelector)
                            ?? throw new InvalidOperationException("No active gesture matches the selector; post gestureRefresh and retry after GET /gestures reports loaded.");
                        var fromKey = ReadFlag(root, "fromKey");
                        _viewModel.StartGesture(gesture, fromKey);
                        gestureResult = new
                        {
                            itemId = gesture.ItemId,
                            gesture.Name,
                            gesture.Trigger,
                            fromKey,
                            steps = gesture.Steps.Count,
                        };
                        break;
                    }
                    case "gestureKey":
                    {
                        var gestureKey = (int)ReadNumber(root, "key");
                        if (gestureKey is < 0 or > 255)
                        {
                            throw new ArgumentException("Pass the stored gesture key code (0-255) as \"key\".");
                        }

                        var gestureMask = TryReadNumber(root, "mask", out var maskValue) ? (uint)Math.Max(0, (int)maskValue) : 0u;
                        if (ReadFlag(root, "release"))
                        {
                            _viewModel.ReleaseGestureKey((byte)gestureKey, gestureMask);
                            gestureResult = new { released = true, key = gestureKey, mask = gestureMask };
                        }
                        else
                        {
                            gestureResult = new
                            {
                                matched = _viewModel.TriggerGestureKey((byte)gestureKey, gestureMask),
                                released = false,
                                key = gestureKey,
                                mask = gestureMask,
                            };
                        }

                        break;
                    }
                    default:
                        throw new ArgumentException($"Unknown input action '{action}'.");
                }

                return new
                {
                    ok = true,
                    action,
                    gesture = gestureResult,
                    key = keyResult,
                    chat = chatResult,
                    effect = effectResult,
                    selection = selectionResult,
                    motionState = motionStateResult,
                    beacon = beaconResult,
                    beaconCategories = beaconCategoryResult,
                    permission = permissionResult,
                    sale = saleResult,
                    selectedObjectText = viewport?.SelectedObjectText,
                    selectedObjectId = viewport?.SelectedObjectId,
                    selectedObjectIds = viewport?.SelectedRootIds,
                    selectionFamilyIds = viewport?.SelectionFamilyIds,
                    selectionRootCount = viewport?.SelectedRootCount,
                    hasSelection = viewport?.HasSelectedObject,
                    selectionContext = viewport?.SelectionIsContext,
                    selectionGeometryIndices = viewport?.SelectionIndexCount,
                    selectionGeometryTriangles = viewport?.SelectionTriangleIndexCount,
                    selectionGeometryLineIndices = viewport?.SelectionLineIndexCount,
                    selectionGeometryLines = viewport?.SelectionUsesLines,
                    selectionClearReason = viewport?.LastSelectionClearReason,
                    editLinkedParts = viewport?.EditLinkedParts,
                    faceSelection = viewport?.FaceSelectionEnabled,
                    selectedFaces = viewport?.SelectedFaces,
                    selectedFaceCount = viewport?.SelectedFaceCount,
                    faceHighlightIndices = viewport?.FaceHighlightIndexCount,
                    faceHighlightStaticExtractions = viewport?.FaceHighlightStaticExtractionCount,
                    showHiddenSelection = viewport?.ShowHiddenSelection,
                    highlightTransparent = viewport?.HighlightTransparent,
                    transparentHighlightBatches = viewport?.TransparentHighlightBatchCount,
                    cloudsPaused = viewport?.CloudsPaused,
                    cloudScrollDelta = viewport is null ? null : new[] { viewport.CloudScrollDelta.X, viewport.CloudScrollDelta.Y },
                    showLightRadius = viewport?.ShowLightRadius,
                    lightRadiusSpheres = viewport?.LightRadiusSphereCount,
                    showReflectionProbeVolumes = viewport?.ShowReflectionProbeVolumes,
                    reflectionProbeVolumeCount = viewport?.ReflectionProbeVolumeCount,
                    showSelectionOutlines = viewport?.ShowSelectionOutlines,
                    showSelectionBeam = viewport?.ShowSelectionBeam,
                    mouselookAltGrab = viewport?.MouselookAltGrab,
                    manipulator = viewport?.DescribeManipulator(),
                    derenderedObjectCount = viewport?.HiddenObjects?.Count ?? 0,
                    showPropertyLines = viewport?.ShowParcelPropertyLines,
                    propertyLineOverlayAvailable = viewport?.PropertyLineOverlayAvailable,
                    propertyLineOverlayRevision = viewport?.PropertyLineOverlayRevision,
                    propertyLineVertices = viewport?.PropertyLineVertexCount,
                    propertyLineIndices = viewport?.PropertyLineIndexCount,
                    showParcelOwners = viewport?.ShowParcelOwners,
                    parcelOwnersTextureReady = viewport?.ParcelOwnersTextureReady,
                    parcelOwnersTerrainBatches = viewport?.ParcelOwnersTerrainBatchCount,
                    // The grab tool's state after press/move/release, so an agent can verify click-touch
                    // and drag wiring without a live session.
                    objectGrabActive = viewport?.ObjectGrabActive,
                    grabRejection = viewport?.LastGrabRejection,
                    grabCursorKind = viewport?.GrabCursorKindName,
                    dragCursorLocked = viewport?.DragCursorLocked,
                    grabFailureCursor = viewport?.GrabFailureCursorShown,
                    // Build-mode rectangle selection state after press/move/release, so an agent can
                    // verify the 5 px slop, the highlight set and the add/subtract commit.
                    rectSelectActive = viewport?.RectangleSelectionActive,
                    rectSelectEngaged = viewport?.RectangleSelectionEngaged,
                    rectSelectSubtract = viewport?.RectangleSelectionSubtract,
                    rectSelectCandidates = viewport?.RectangleSelectionCandidateCount,
                    rectSelectHighlighted = viewport?.RectangleSelectionHighlightCount,
                    rectSelectCandidateIds = viewport?.RectangleSelectionCandidateIds,
                    rectSelectHighlightIds = viewport?.RectangleSelectionHighlightIds,
                    rectSelectBounds = viewport is { } rectBoundsViewport
                        ? FormatRectangleSelectionBounds(rectBoundsViewport.CaptureRectangleSelectionBounds())
                        : null,
                    rectSelectCommit = viewport?.LastRectangleSelectionCommit,
                    lastClickAction = viewport?.LastClickAction,
                    avatarObjectId = avatarPickId,
                    hitTest = hitTestResult,
                    status = viewport?.StatusText,
                    fieldOfViewDegrees = viewport?.FieldOfViewDegrees,
                    effectiveFieldOfViewDegrees = viewport?.EffectiveFieldOfViewDegrees,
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

        /// <summary>
        /// Diagnostics: touches one object by id or local id, without a viewport pick. HUD elements that a worn
        /// script keeps stacked off-screen (before its Build button arranges them) cannot be reached by
        /// <c>touchHud</c>, which only picks visible surface; this action reaches the scripted prim directly
        /// with a caller-supplied SurfaceInfo, exactly like a click that hit it.
        /// </summary>
        private async Task<HttpResponse> HandleTouchObjectAsync(JsonElement root, CancellationToken token)
        {
            var scene = _viewModel.RenderScene.Capture();
            Guid? objectId = null;
            if (root.TryGetProperty("id", out var idProperty) == true
                && idProperty.ValueKind == JsonValueKind.String
                && Guid.TryParse(idProperty.GetString(), out var parsedId) == true)
            {
                objectId = parsedId;
            }

            uint? localId = TryReadNumber(root, "localId", out var localIdValue) ? (uint)localIdValue : null;
            var target = objectId is { } id
                ? scene.Objects.FirstOrDefault(worldObject => worldObject.Id == id)
                : localId is { } local
                    ? scene.Objects.FirstOrDefault(worldObject => worldObject.LocalId == local)
                    : null;
            if (target is null)
            {
                return JsonResponse(404, new
                {
                    error = "Pass ?id=<uuid> or localId=<uint> for a scene object.",
                    id = objectId,
                    localId,
                });
            }

            var unknownSurface = ReadFlag(root, "unknownSurface");
            var st = new Vector2(
                TryReadNumber(root, "stU", out var stU) ? (float)stU : 0.5f,
                TryReadNumber(root, "stV", out var stV) ? (float)stV : 0.5f);
            var uv = new Vector2(
                TryReadNumber(root, "uvU", out var uvU) ? (float)uvU : 0.5f,
                TryReadNumber(root, "uvV", out var uvV) ? (float)uvV : 0.5f);
            var surfaceFace = TryReadNumber(root, "face", out var faceValue) ? (int)faceValue : 0;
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
            var surface = unknownSurface
                ? TouchSurfaceInfo.Unknown
                : new TouchSurfaceInfo(
                    new Vector3(uv.X, uv.Y, 0),
                    new Vector3(st.X, st.Y, 0),
                    surfaceFace,
                    position,
                    normal,
                    binormal);
            await _viewModel.TouchObjectAsync(target.Id, "Object", surface, announce: false).ConfigureAwait(false);
            DiagnosticsHub.Record("touch-object", "Diagnostics object touch sent.", new
            {
                objectId = target.Id,
                localId = target.LocalId,
                attachmentPoint = target.AttachmentPoint,
                unknownSurface,
                face = surfaceFace,
            });
            return JsonResponse(200, new
            {
                ok = true,
                action = "touchObject",
                objectId = target.Id,
                localId = target.LocalId,
                attachmentPoint = target.AttachmentPoint,
                unknownSurface,
                face = surfaceFace,
                st = new[] { st.X, st.Y },
                uv = new[] { uv.X, uv.Y },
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

        /// <summary>
        /// Cross-region teleport for live verification: gridX/gridY are region grid indices (as shown on
        /// the map), positionX/Y/Z are region-local metres, and the optional lookAtX/Y/Z aim the camera.
        /// </summary>
        private async Task<HttpResponse> HandleTeleportRegionAsync(JsonElement root, CancellationToken token)
        {
            var gridX = (uint)ReadNumber(root, "gridX");
            var gridY = (uint)ReadNumber(root, "gridY");
            // Region handles store the south-west corner in global metres in their two 32-bit halves.
            var originX = (ulong)gridX * 256UL;
            var originY = (ulong)gridY * 256UL;
            var regionHandle = (originX << 32) | originY;
            return await TeleportToRegionCoreAsync(regionHandle, "teleportRegion", root, token, new
            {
                gridX,
                gridY,
            }).ConfigureAwait(false);
        }

        /// <summary>
        /// Cross-region teleport by region name for live verification: resolves the name through the
        /// ordinary viewer map lookup (MapNameRequest, the same request the world map uses) and then
        /// runs the teleportRegion path. positionX/Y/Z and lookAtX/Y/Z behave exactly as there.
        /// </summary>
        private async Task<HttpResponse> HandleTeleportRegionByNameAsync(JsonElement root, CancellationToken token)
        {
            var client = _viewModel.Client ?? throw new HttpRequestException(503, "The viewer is not connected.");
            var name = ReadString(root, "name").Trim();
            if (name.Length == 0)
            {
                throw new ArgumentException("A region name is required.");
            }

            MapRegion region;
            using (var lookupTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                lookupTimeout.CancelAfter(TimeSpan.FromSeconds(30));
                try
                {
                    region = await client.Map.GetRegionAsync(name, lookupTimeout.Token).ConfigureAwait(false);
                }
                catch (MapException exception)
                {
                    DiagnosticsHub.Record("input", "Region name lookup failed.", new
                    {
                        name,
                        code = exception.Code,
                    });
                    return JsonResponse(404, new { error = exception.Message, code = exception.Code });
                }
                catch (OperationCanceledException) when (lookupTimeout.IsCancellationRequested == true && token.IsCancellationRequested == false)
                {
                    DiagnosticsHub.Record("input", "Region name lookup timed out.", new { name });
                    return JsonResponse(503, new { error = "The map lookup for the region name did not complete in time." });
                }
            }

            DiagnosticsHub.Record("input", "Region name resolved.", new
            {
                name,
                region = region.Name,
                regionHandle = region.RegionHandle,
            });
            return await TeleportToRegionCoreAsync(region.RegionHandle, "teleportRegionByName", root, token, new
            {
                name,
                region = region.Name,
                regionHandle = region.RegionHandle,
            }).ConfigureAwait(false);
        }

        /// <summary>
        /// Shared cross-region teleport: stand, ask the simulator to move us, and wait for the region
        /// entry. positionX/Y/Z are region-local metres; lookAtX/Y/Z optionally aim the camera.
        /// </summary>
        private async Task<HttpResponse> TeleportToRegionCoreAsync(ulong regionHandle, string actionName, JsonElement root, CancellationToken token, object requestDetails)
        {
            var client = _viewModel.Client ?? throw new HttpRequestException(503, "The viewer is not connected.");
            var position = new Vector3(
                (float)ReadNumber(root, "positionX"),
                (float)ReadNumber(root, "positionY"),
                (float)ReadNumber(root, "positionZ"));
            var lookAt = Vector3.UnitY;
            if (TryReadNumber(root, "lookAtX", out var lookAtX) == true
                && TryReadNumber(root, "lookAtY", out var lookAtY) == true
                && TryReadNumber(root, "lookAtZ", out var lookAtZ) == true)
            {
                lookAt = new Vector3((float)lookAtX, (float)lookAtY, (float)lookAtZ);
            }

            DiagnosticsHub.Record("input", "Cross-region teleport requested.", requestDetails);
            using var teleportTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            teleportTimeout.CancelAfter(TimeSpan.FromSeconds(40));
            try
            {
                await client.Movement.StandAsync(teleportTimeout.Token).ConfigureAwait(false);
                var result = await client.Teleport.ToRegionAsync(regionHandle, position, lookAt, teleportTimeout.Token).ConfigureAwait(false);
                DiagnosticsHub.Record("input", "Cross-region teleport completed.", new
                {
                    result.RegionHandle,
                    region = result.Name,
                });
                return JsonResponse(200, new
                {
                    ok = true,
                    action = actionName,
                    regionHandle = result.RegionHandle,
                    region = result.Name,
                    position = new[] { position.X, position.Y, position.Z },
                });
            }
            catch (OperationCanceledException) when (teleportTimeout.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                DiagnosticsHub.Record("input", "Cross-region teleport timed out.", requestDetails);
                return JsonResponse(503, new { error = "The simulator did not confirm the cross-region teleport in time." });
            }
            catch (Exception exception) when (exception is RemoteTeleportException or TimeoutException or InvalidOperationException or ArgumentException)
            {
                // The simulator's own words say why (region full, access denied, banned, offline): keep them.
                var remoteFailure = exception as RemoteTeleportException;
                DiagnosticsHub.Record("input", "Cross-region teleport failed.", new
                {
                    type = exception.GetType().Name,
                    message = exception.Message,
                    detail = remoteFailure?.Detail,
                    alertId = remoteFailure?.AlertId,
                    regionName = remoteFailure?.RegionName,
                });
                return JsonResponse(409, new { error = exception.Message, detail = remoteFailure?.Detail, alertId = remoteFailure?.AlertId });
            }
        }

        /// <summary>
        /// Seeds a rectangular parcel in a raw overlay: ownership in the low bits, west/south line flags
        /// on the block's left/bottom edges, and the matching flags on the outside right/top neighbours
        /// so the renderer derives the block's east and north edges.
        /// </summary>
        private static void SeedParcelBlock(
            byte[] cells,
            int left,
            int bottom,
            int width,
            int height,
            ParcelOwnershipCell ownership)
        {
            const int Edge = ParcelOverlaySnapshot.CellsPerEdge;
            const byte WestLine = 0x40;
            const byte SouthLine = 0x80;
            for (var row = bottom; row < bottom + height; row++)
            {
                for (var column = left; column < left + width; column++)
                {
                    if (row < 0 || column < 0 || row >= Edge || column >= Edge)
                    {
                        continue;
                    }

                    var flags = (byte)ownership;
                    if (column == left)
                    {
                        flags |= WestLine;
                    }

                    if (row == bottom)
                    {
                        flags |= SouthLine;
                    }

                    cells[(row * Edge) + column] = flags;
                }

                if (left + width < Edge && row >= 0 && row < Edge)
                {
                    cells[(row * Edge) + left + width] |= WestLine;
                }
            }

            for (var column = left; column < left + width; column++)
            {
                if (bottom + height < Edge && column >= 0 && column < Edge)
                {
                    cells[((bottom + height) * Edge) + column] |= SouthLine;
                }
            }
        }

        private static Vector3? ReadOptionalVector(JsonElement root, string xName, string yName, string zName)
        {
            var hasX = TryReadNumber(root, xName, out var x);
            var hasY = TryReadNumber(root, yName, out var y);
            var hasZ = TryReadNumber(root, zName, out var z);
            if (hasX == false && hasY == false && hasZ == false)
            {
                return null;
            }

            return new Vector3(
                hasX ? (float)x : 0f,
                hasY ? (float)y : 0f,
                hasZ ? (float)z : 0f);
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

        private static object FormatRectangleSelectionBounds((double X, double Y, double Width, double Height) bounds)
        {
            return new { x = bounds.X, y = bounds.Y, width = bounds.Width, height = bounds.Height };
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
                transitioning = camera.IsTransitioning,
                flycamOrbitFocus = camera.FlycamOrbitFocus is { } orbitFocus ? new[] { orbitFocus.X, orbitFocus.Y, orbitFocus.Z } : null,
                rollDegrees = camera.RollAngle * (180f / MathF.PI),
                unrolling = camera.IsUnrolling,
                flycamSpeedFactor = camera.FlycamSpeedFactor,
                flycamAllowRoll = camera.FlycamAllowRoll,
                fieldOfView = camera.FieldOfView,
                fieldOfViewDegrees = camera.FieldOfView * (180f / MathF.PI),
                flycamFieldOfView = camera.FlycamFieldOfView,
                flycamFieldOfViewDegrees = camera.FlycamFieldOfView * (180f / MathF.PI),
                activeFieldOfView = camera.CaptureFieldOfView(),
                activeFieldOfViewDegrees = camera.CaptureFieldOfView() * (180f / MathF.PI),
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

        /// <summary>
        /// Starts the managed-allocation/GC half of the benchmark window. resetPerformance and benchmark
        /// reset this together with <see cref="WorldViewport.ResetFrameTiming"/> so one /status read pairs
        /// frame pacing with allocation churn.
        /// </summary>
        private void ResetPerformanceWindow()
        {
            lock (_performanceWindowGate)
            {
                _performanceWindowTimestamp = Stopwatch.GetTimestamp();
                _performanceWindowAllocatedBytes = GC.GetTotalAllocatedBytes(precise: false);
                _performanceWindowGen0 = GC.CollectionCount(0);
                _performanceWindowGen1 = GC.CollectionCount(1);
                _performanceWindowGen2 = GC.CollectionCount(2);
            }
        }

        private object CapturePerformanceWindow()
        {
            lock (_performanceWindowGate)
            {
                var seconds = _performanceWindowTimestamp == 0
                    ? 0
                    : Stopwatch.GetElapsedTime(_performanceWindowTimestamp).TotalSeconds;
                var allocatedBytes = Math.Max(0, GC.GetTotalAllocatedBytes(precise: false) - _performanceWindowAllocatedBytes);
                var divisor = Math.Max(seconds, 0.001);
                return new
                {
                    seconds = Math.Round(seconds, 3),
                    allocatedBytes,
                    allocatedBytesPerSecond = (long)Math.Round(allocatedBytes / divisor),
                    gen0 = GC.CollectionCount(0) - _performanceWindowGen0,
                    gen1 = GC.CollectionCount(1) - _performanceWindowGen1,
                    gen2 = GC.CollectionCount(2) - _performanceWindowGen2,
                };
            }
        }

        private static object CaptureGcInfo()
        {
            var info = GC.GetGCMemoryInfo();
            var generationInfo = info.GenerationInfo;
            var generationSizes = new long[generationInfo.Length];
            var generationFragmentation = new long[generationInfo.Length];
            for (var index = 0; index < generationInfo.Length; index++)
            {
                generationSizes[index] = generationInfo[index].SizeAfterBytes;
                generationFragmentation[index] = generationInfo[index].FragmentationAfterBytes;
            }

            return new
            {
                index = info.Index,
                generation = info.Generation,
                compacted = info.Compacted,
                concurrent = info.Concurrent,
                // [gen0, gen1, gen2, LOH]
                generationSizes,
                generationFragmentation,
                heapSizeBytes = info.HeapSizeBytes,
                fragmentedBytes = info.FragmentedBytes,
                committedBytes = info.TotalCommittedBytes,
                promotedBytes = info.PromotedBytes,
                pinnedObjects = info.PinnedObjectsCount,
                finalizationPending = info.FinalizationPendingCount,
                pauseTimePercent = info.PauseTimePercentage,
                totalAvailableMemoryBytes = info.TotalAvailableMemoryBytes,
                highMemoryLoadThresholdBytes = info.HighMemoryLoadThresholdBytes,
                memoryLoadBytes = info.MemoryLoadBytes,
                // V14: the latest pause of each kind (a pause suspends every managed thread, audio included).
                lastPauses = new[] { GCKind.Ephemeral, GCKind.FullBlocking, GCKind.Background }.Select(kind =>
                {
                    var last = GC.GetGCMemoryInfo(kind);
                    var total = TimeSpan.Zero;
                    foreach (var pause in last.PauseDurations)
                    {
                        total += pause;
                    }

                    return new { kind = kind.ToString(), index = last.Index, generation = last.Generation, pauseMs = Math.Round(total.TotalMilliseconds, 2) };
                }).ToArray(),
            };
        }

        private static bool ReadFlag(JsonElement element, string name)
        {
            return element.TryGetProperty(name, out var property) == true
                && property.ValueKind == JsonValueKind.True;
        }

        private static bool? ReadOptionalFlag(JsonElement element, string name)
        {
            if (element.TryGetProperty(name, out var property) == false)
            {
                return null;
            }

            return property.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => bool.TryParse(property.GetString(), out var parsed) ? parsed : null,
                _ => null,
            };
        }

        /// <summary>Parses RRGGBB or RRGGBBAA (with an optional leading '#') for beacon colours.</summary>
        private static bool TryParseBeaconColor(string text, out Vector4 color)
        {
            color = default;
            var trimmed = text.Trim().TrimStart('#');
            if (trimmed.Length is not (6 or 8)
                || uint.TryParse(
                    trimmed.Length == 6 ? trimmed + "ff" : trimmed,
                    NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture,
                    out var packed) == false)
            {
                return false;
            }

            color = new Vector4(
                ((packed >> 24) & 0xFF) / 255f,
                ((packed >> 16) & 0xFF) / 255f,
                ((packed >> 8) & 0xFF) / 255f,
                (packed & 0xFF) / 255f);
            return true;
        }

        private static async Task RunLocalTeleportAsync(
            SecondLifeClient client,
            Vector3 position,
            CancellationToken cancellationToken)
        {
            try
            {
                await client.Movement.TeleportWithinRegionAsync(position, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentOutOfRangeException or OperationCanceledException)
            {
                // Exploration is best-effort; a closing session or invalid point must not fault the server.
            }
        }

        /// <summary>Moves one item to Trash and optionally deletes it, ignoring failures.</summary>
        private static async Task TeleportWithLandmarkItemAsync(SecondLifeClient client, Guid itemId)
        {
            var details = await client.Inventory.FetchItemDetailsAsync(itemId).ConfigureAwait(false);
            var assetId = details.AssetId ?? throw new InvalidOperationException("The landmark item has no asset id.");
            DiagnosticsHub.Record("landmark", "Landmark teleport requested.", new { itemId, assetId });
            await client.Teleport.ToLandmarkAsync(assetId).ConfigureAwait(false);
        }

        private async Task RunBulkPermissionsAsync(Guid objectId, BulkPermissionOptions options)
        {
            try
            {
                await Dispatcher.UIThread.InvokeAsync(() => _viewModel.ApplyBulkPermissionsAsync([objectId], options, null, CancellationToken.None)).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("bulk-permissions", "Bulk permission change failed.", new { objectId, exception.Message });
            }
        }

        /// <summary>
        /// Shared live-probe fixture: a copy of a Library object whose next owner may modify, worn on HUD top-left so the
        /// agent owns a modifiable object without rezzing on land. <see cref="CleanupAsync"/> detaches and trashes it.
        /// </summary>
        private sealed class LibraryHudProbe(SecondLifeClient client, string label)
        {
            private const uint Modify = 1u << 14;

            public string Step { get; set; } = "library";

            public InventoryItem? Source { get; private set; }

            public InventoryItem? Copy { get; private set; }

            public bool Attached { get; private set; }

            public WorldObjectSnapshot? Worn { get; private set; }

            public async Task<WorldObjectSnapshot> AttachAsync(CancellationToken token)
            {
                var library = client.Inventory.GetSkeleton(InventorySource.Library) ?? throw new InvalidOperationException("No Library skeleton.");
                foreach (var folder in library.Folders.OrderByDescending(folder => folder.Name.Contains("Object", StringComparison.OrdinalIgnoreCase)).Take(40))
                {
                    var contents = await client.Inventory.FetchFolderAsync(folder.Id, InventorySource.Library, token).ConfigureAwait(false);
                    foreach (var item in contents.Items.Where(item => item.AssetType == 6).Take(8))
                    {
                        var details = await client.Inventory.FetchItemDetailsAsync(item.Id, InventorySource.Library, token).ConfigureAwait(false);
                        if (details.NextOwnerMask is { } next && (next & Modify) != 0)
                        {
                            Source = item;
                            break;
                        }
                    }

                    if (Source is not null)
                    {
                        break;
                    }
                }

                if (Source is null)
                {
                    throw new InvalidOperationException("No Library object grants modify to its next owner.");
                }

                Step = "copy";
                var skeleton = client.Inventory.GetSkeleton() ?? throw new InvalidOperationException("No inventory skeleton.");
                var objects = skeleton.Folders.FirstOrDefault(folder => folder.PreferredType == 6)?.Id ?? skeleton.RootId;
                Copy = await client.Inventory.CopyItemAsync(Source.Id, objects, InventorySource.Library, $"LibFopSLop {label} probe {DateTimeOffset.UtcNow:HHmmss}", token).ConfigureAwait(false);

                Step = "attach";
                var before = client.Objects.GetObserved().Select(item => item.Id).ToHashSet();
                await client.Appearance.AttachItemAsync(Copy.Id, AttachmentPoint.HudTopLeft, add: true, token).ConfigureAwait(false);
                Attached = true;
                for (var attempt = 0; attempt < 60 && Worn is null; attempt++)
                {
                    await Task.Delay(500, token).ConfigureAwait(false);
                    var fresh = client.Objects.GetObserved()
                        .Where(item => before.Contains(item.Id) == false && item.AttachmentState is > 0 && item.Flags.HasFlag(ObjectFlags.OwnedByYou))
                        .ToList();
                    Worn = fresh.FirstOrDefault(item => fresh.All(other => other.LocalId != item.ParentLocalId) && item.Flags.HasFlag(ObjectFlags.CanModify));
                }

                return Worn ?? throw new InvalidOperationException("The probe attachment did not appear as a modifiable object.");
            }

            public async Task CleanupAsync()
            {
                if (Copy is null)
                {
                    return;
                }

                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try
                {
                    if (Attached)
                    {
                        await client.Objects.DetachAttachmentIntoInventoryAsync(Copy.Id, cleanup.Token).ConfigureAwait(false);
                        await Task.Delay(3000, cleanup.Token).ConfigureAwait(false);
                    }

                    await client.Inventory.TrashItemAsync(Copy.Id, cleanup.Token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Best effort; the probe item name carries its stamp.
                }
            }
        }

        private async Task RunBulkPermissionsProbeAsync()
        {
            const uint Modify = 1u << 14;
            const uint Copy = 1u << 15;
            var client = _viewModel.Client;
            LibraryHudProbe? probe = null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var token = timeout.Token;
            try
            {
                if (client is null)
                {
                    throw new InvalidOperationException("Not connected.");
                }

                probe = new LibraryHudProbe(client, "bulk");
                var worn = await probe.AttachAsync(token).ConfigureAwait(false);

                probe.Step = "notecard";
                var note = await client.Objects.CreateNotecardAsync(worn.Id, "Bulk permission probe", "probe", token).ConfigureAwait(false);
                var beforeMask = note.Details.NextOwnerMask;

                // Two passes so the notecard's mask must change both ways: Transfer only (Copy/Modify off), then all.
                async Task<(BulkPermissionOutcome Outcome, uint? Mask)> PassAsync(bool full)
                {
                    var options = new BulkPermissionOptions(-1, ShareWithGroup: false, EveryoneCopy: false, NextOwnerModify: full, NextOwnerCopy: full, NextOwnerTransfer: true);
                    var outcome = await Dispatcher.UIThread.InvokeAsync(() => _viewModel.ApplyBulkPermissionsAsync([worn.Id], options, null, token)).ConfigureAwait(false);
                    var inventory = await client.Objects.GetInventoryAsync(worn.Id, token).ConfigureAwait(false);
                    return (outcome, inventory.Items.FirstOrDefault(item => item.Details.Item.Id == note.Details.Item.Id)?.Details.NextOwnerMask);
                }

                probe.Step = "restrict";
                var restricted = await PassAsync(full: false);
                probe.Step = "restore";
                var restored = await PassAsync(full: true);
                DiagnosticsHub.Record("bulk-permissions-probe", "Bulk permission probe finished.", new
                {
                    passed = restricted.Mask is { } low && (low & (Modify | Copy)) == 0
                        && restored.Mask is { } high && (high & (Modify | Copy)) == (Modify | Copy)
                        && restricted.Outcome.Failed == 0 && restored.Outcome.Failed == 0
                        && restricted.Outcome.Confirmed == restricted.Outcome.Sent && restored.Outcome.Confirmed == restored.Outcome.Sent,
                    sourceItem = probe.Source?.Name,
                    nextOwnerBefore = beforeMask,
                    nextOwnerRestricted = restricted.Mask,
                    nextOwnerRestored = restored.Mask,
                    restrict = restricted.Outcome,
                    restore = restored.Outcome,
                });
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("bulk-permissions-probe", "Bulk permission probe failed.", new
                {
                    passed = false,
                    step = probe?.Step ?? "connect",
                    exception.Message,
                    status = (exception as GridException)?.HttpStatus,
                });
            }
            finally
            {
                if (probe is not null)
                {
                    await probe.CleanupAsync().ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// LT1 live probe: wears a Library copy on the HUD, puts a generated local PNG on face 0, waits for the renderer to
        /// upload it, rewrites the file at a new size and checks the id swap reached the simulator and the GPU, then removes
        /// the local texture and checks the face fell back to IMG_DEFAULT. Cleans up the object and the file.
        /// </summary>
        private async Task RunLocalTextureProbeAsync()
        {
            var client = _viewModel.Client;
            LibraryHudProbe? probe = null;
            var file = Path.Combine(Path.GetTempPath(), $"libfopslop-local-probe-{Environment.ProcessId}.png");
            Guid? trackingId = null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
            var token = timeout.Token;
            async Task<ProbeResident?> WaitResidentAsync(Guid id)
            {
                for (var attempt = 0; attempt < 120; attempt++)
                {
                    var resident = await Dispatcher.UIThread.InvokeAsync(() => _viewportAccessor()?.GetResidentTexture(id));
                    if (resident is not null)
                    {
                        return new ProbeResident(resident.AssetWidth, resident.AssetHeight, resident.ByteCount, resident.Compressed);
                    }

                    await Task.Delay(250, token).ConfigureAwait(false);
                }

                return null;
            }

            async Task<Guid> ReadFaceAsync(Guid objectId) =>
                (await client!.Objects.GetSurfaceFaceAsync(objectId, 0, token).ConfigureAwait(false)).TextureId;

            try
            {
                if (client is null)
                {
                    throw new InvalidOperationException("Not connected.");
                }

                WriteProbeImage(file, 256, SKColors.Red);
                probe = new LibraryHudProbe(client, "local texture");
                var worn = await probe.AttachAsync(token).ConfigureAwait(false);

                probe.Step = "add";
                var added = await Dispatcher.UIThread.InvokeAsync(() => _viewModel.AddLocalTextureAsync(file));
                var unit = added.Unit ?? throw new InvalidOperationException(added.Error ?? "The local texture was not added.");
                trackingId = unit.TrackingId;
                var firstId = unit.WorldId;

                probe.Step = "apply";
                var originalFace = await ReadFaceAsync(worn.Id).ConfigureAwait(false);
                await client.Objects.SetSurfaceTextureAsync(worn.Id, 0, firstId, token).ConfigureAwait(false);
                probe.Step = "render-first";
                var firstResident = await WaitResidentAsync(firstId).ConfigureAwait(false);

                probe.Step = "rewrite";
                WriteProbeImage(file, 128, SKColors.Lime);
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(2));
                await _viewModel.CheckLocalTexturesAsync().ConfigureAwait(false);
                var secondId = unit.WorldId;
                LocalTextureSwap? swap = null;
                for (var attempt = 0; attempt < 120 && swap is null; attempt++)
                {
                    await Task.Delay(250, token).ConfigureAwait(false);
                    swap = await Dispatcher.UIThread.InvokeAsync(() => _viewModel.LastLocalTextureSwap is { } last && last.OldId == firstId ? last : null);
                }

                var faceAfterSwap = await ReadFaceAsync(worn.Id).ConfigureAwait(false);
                probe.Step = "render-second";
                var secondResident = await WaitResidentAsync(secondId).ConfigureAwait(false);

                probe.Step = "remove";
                await Dispatcher.UIThread.InvokeAsync(() => _viewModel.RemoveLocalTexture(unit.TrackingId));
                trackingId = null;
                LocalTextureSwap? removal = null;
                for (var attempt = 0; attempt < 120 && removal is null; attempt++)
                {
                    await Task.Delay(250, token).ConfigureAwait(false);
                    removal = await Dispatcher.UIThread.InvokeAsync(() => _viewModel.LastLocalTextureSwap is { } last && last.OldId == secondId ? last : null);
                }

                var faceAfterRemove = await ReadFaceAsync(worn.Id).ConfigureAwait(false);
                DiagnosticsHub.Record("local-texture-probe", "Local texture probe finished.", new
                {
                    passed = firstResident is { Width: 256 }
                        && secondId != firstId
                        && swap is { Faces: >= 1, Failed: 0 }
                        && faceAfterSwap == secondId
                        && secondResident is { Width: 128 }
                        && faceAfterRemove == LocalTextureRegistry.DefaultTexture,
                    sourceItem = probe.Source?.Name,
                    originalFace,
                    firstId,
                    firstResident,
                    secondId,
                    swap,
                    faceAfterSwap,
                    secondResident,
                    removal,
                    faceAfterRemove,
                });
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("local-texture-probe", "Local texture probe failed.", new
                {
                    passed = false,
                    step = probe?.Step ?? "connect",
                    exception.Message,
                    status = (exception as GridException)?.HttpStatus,
                });
            }
            finally
            {
                if (trackingId is { } leftover)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => _viewModel.RemoveLocalTexture(leftover));
                }

                if (probe is not null)
                {
                    await probe.CleanupAsync().ConfigureAwait(false);
                }

                try
                {
                    File.Delete(file);
                }
                catch (IOException)
                {
                }
            }
        }

        private sealed record ProbeResident(int Width, int Height, long Bytes, bool Compressed);

        private static void WriteProbeImage(string path, int size, SKColor color)
        {
            using var bitmap = new SKBitmap(size, size, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            bitmap.Erase(color);
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, data.ToArray());
        }

        private static async Task RunLinkReplaceAsync(SecondLifeClient client, InventoryCacheService cache, Guid source, Guid target, bool scan)
        {
            try
            {
                if (scan)
                {
                    await InventoryLinkReplacer.ScanAsync(client, cache, null, CancellationToken.None).ConfigureAwait(false);
                }

                await InventoryLinkReplacer.ReplaceAsync(client, cache, source, target, null, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("link-replace", "Replace links failed.", new { source, target, exception.Message });
            }
        }

        private static async Task RunLinkReplaceProbeAsync(SecondLifeClient client, InventoryCacheService cache)
        {
            var skeleton = client.Inventory.GetSkeleton();
            if (skeleton is null)
            {
                DiagnosticsHub.Record("link-replace-probe", "No inventory skeleton.", new { passed = false });
                return;
            }

            var trashId = skeleton.Folders.FirstOrDefault(folder => folder.PreferredType == 14 && folder.ParentId == skeleton.RootId)?.Id;
            InventoryFolder? probe = null;
            var step = "folders";
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var token = timeout.Token;
            try
            {
                var stamp = DateTimeOffset.UtcNow.ToString("HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                probe = await client.Inventory.CreateFolderAsync(skeleton.RootId, $"LibFopSLop link replace probe {stamp}", token).ConfigureAwait(false);
                var sub = await client.Inventory.CreateFolderAsync(probe.Id, "links", token).ConfigureAwait(false);
                var oldItem = await client.Inventory.CreateNotecardAsync(probe.Id, "Link replace old", "probe", token).ConfigureAwait(false);
                var newItem = await client.Inventory.CreateNotecardAsync(probe.Id, "Link replace new", "probe", token).ConfigureAwait(false);
                step = "save";
                await client.Inventory.SaveNotecardAsync(oldItem.Id, "LibFopSLop link replace probe (old)", token).ConfigureAwait(false);
                await client.Inventory.SaveNotecardAsync(newItem.Id, "LibFopSLop link replace probe (new)", token).ConfigureAwait(false);

                // The dataserver applies UDP item creation to AIS asynchronously.
                await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
                step = "links";
                await client.Inventory.CreateItemLinkAsync(probe.Id, oldItem.Id, token).ConfigureAwait(false);
                await client.Inventory.CreateItemLinkAsync(sub.Id, oldItem.Id, token).ConfigureAwait(false);
                foreach (var folderId in new[] { probe.Id, sub.Id })
                {
                    cache.Store(await client.Inventory.FetchFolderAsync(folderId, InventorySource.Personal, token).ConfigureAwait(false), InventorySource.Personal);
                }

                step = "replace";
                var stopwatch = System.Diagnostics.Stopwatch.StartNew();
                var result = await InventoryLinkReplacer.ReplaceAsync(client, cache, oldItem.Id, newItem.Id, null, token).ConfigureAwait(false);
                var elapsed = stopwatch.Elapsed.TotalMilliseconds;
                var toOld = 0;
                var toNew = 0;
                foreach (var folderId in new[] { probe.Id, sub.Id })
                {
                    var contents = await client.Inventory.FetchFolderAsync(folderId, InventorySource.Personal, token).ConfigureAwait(false);
                    cache.Store(contents, InventorySource.Personal);
                    toOld += contents.Links.Count(link => link.TargetId == oldItem.Id);
                    toNew += contents.Links.Count(link => link.TargetId == newItem.Id);
                }

                DiagnosticsHub.Record("link-replace-probe", "Replace links probe finished.", new
                {
                    passed = result.Replaced == 2 && toOld == 0 && toNew == 2,
                    result.Found,
                    result.Replaced,
                    result.Failed,
                    readbackLinksToOld = toOld,
                    readbackLinksToNew = toNew,
                    replaceMs = Math.Round(elapsed, 1),
                });
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("link-replace-probe", "Replace links probe failed.", new
                {
                    passed = false,
                    step,
                    exception.Message,
                    status = (exception as GridException)?.HttpStatus,
                    server = (exception as GridException)?.ServerMessage,
                });
            }
            finally
            {
                if (probe is not null && trashId is { } trash)
                {
                    try
                    {
                        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                        await client.Inventory.MoveFolderAsync(probe.Id, trash, stamp: false, cleanup.Token).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        // Probe cleanup is best effort; the folder name carries the probe stamp.
                    }
                }
            }
        }

        private Guid? _favoriteProbeId;
        private string? _lastOfferChoice;
        private readonly List<Guid> _multiProbeIds = [];
        private Guid? _multiProbeFolderId;
        private Guid? _thumbnailProbeId;
        private Guid? _scriptProbeId;
        private Guid? _notecardEmbedProbeFolder;
        private readonly List<Guid> _notecardEmbedCopies = [];
        private LibFopSLop.Avalonia.Views.EditorWindow? _notecardEmbedWindow;
        private LibFopSLop.Avalonia.Views.EditorWindow? _scriptEditorWindow;
        private ItemThumbnailViewModel? _thumbnailModel;

        /// <summary>DP1 live probe: a notecard created as New Notecard creates it, its masks read back, then purged.</summary>
        private async Task DefaultPermissionsProbeAsync(SecondLifeClient client)
        {
            var skeleton = client.Inventory.GetSkeleton();
            if (skeleton is null)
            {
                DiagnosticsHub.Record("default-permissions-probe", "No inventory skeleton.", new { passed = false });
                return;
            }

            var category = LibFopSLop.Client.PermissionDefaultsCategory.Notecards;
            var expected = _viewModel.GetPermissionDefaults(category);
            InventoryItem? item = null;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
                var stamp = DateTimeOffset.UtcNow.ToString("HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                item = await client.Inventory.CreateNotecardAsync(skeleton.RootId, $"LibFopSLop default perms probe {stamp}", cancellationToken: timeout.Token, nextOwnerMask: expected.NextOwnerMask).ConfigureAwait(true);
                await _viewModel.ApplyCreatedItemDefaultsAsync(client, item, category).ConfigureAwait(true);
                var details = await client.Inventory.FetchItemDetailsAsync(item.Id, cancellationToken: timeout.Token).ConfigureAwait(true);
                var passed = details.NextOwnerMask == expected.NextOwnerMask
                    && details.GroupMask == expected.GroupMask
                    && details.EveryoneMask == expected.EveryoneMask;
                DiagnosticsHub.Record("default-permissions-probe", "Default permissions probe finished.", new
                {
                    passed,
                    itemId = item.Id,
                    expected = new { nextOwner = expected.NextOwnerMask, group = expected.GroupMask, everyone = expected.EveryoneMask },
                    actual = new { nextOwner = details.NextOwnerMask, group = details.GroupMask, everyone = details.EveryoneMask, owner = details.OwnerMask, baseMask = details.BaseMask },
                });
            }
            catch (Exception error)
            {
                DiagnosticsHub.Record("default-permissions-probe", "Default permissions probe failed.", new { passed = false, code = error.GetType().Name, error.Message });
            }
            finally
            {
                if (item is not null)
                {
                    await TrashInventoryItemAsync(client, item.Id, purge: true).ConfigureAwait(true);
                }
            }
        }

        private static async Task TrashInventoryItemAsync(SecondLifeClient client, Guid itemId, bool purge)
        {
            try
            {
                await client.Inventory.TrashItemAsync(itemId).ConfigureAwait(false);
                if (purge)
                {
                    await client.Inventory.DeleteTrashedItemAsync(itemId).ConfigureAwait(false);
                }
            }
            catch
            {
                // Diagnostics-only cleanup: a failed trash is visible through GET /inventory.
            }
        }

        /// <summary>Awaits a fire-and-forget request so a failed follow-up does not raise TaskScheduler.UnobservedTaskException.</summary>
        private static async Task AwaitIgnoringErrorsAsync(Task task)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch
            {
                // The mute list state is observable through /status hiddenAvatars; a dropped unblock is
                // not worth crashing the diagnostics response for.
            }
        }

        private static float[] Vector3Array(Vector3 value) => [value.X, value.Y, value.Z];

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

        /// <summary>GET /crash: the newest crash report's text and the names of the reports kept.</summary>
        private static HttpResponse CrashResponse()
        {
            var text = CrashReporter.ReadLatest(out var path);
            string[] reports;
            try
            {
                reports = Directory.Exists(CrashReporter.DirectoryPath)
                    ? [.. Directory.EnumerateFiles(CrashReporter.DirectoryPath, "crash-*.txt").Select(Path.GetFileName).OfType<string>().OrderDescending(StringComparer.Ordinal)]
                    : [];
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                reports = [];
            }

            return JsonResponse(200, new { directory = CrashReporter.DirectoryPath, path, reports, text });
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
