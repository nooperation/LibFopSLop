using System.Diagnostics;
using System.Numerics;
using Avalonia;
using Avalonia.Input;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    internal sealed class WorldGpuTexture(uint handle, long byteCount, long lastAccess)
    {
        public uint Handle { get; } = handle;

        public long ByteCount { get; } = byteCount;

        public long LastAccess { get; set; } = lastAccess;
    }

    public sealed class WorldViewport : OpenGlControlBase
    {
        private const int MaximumGpuTextureCount = 64;
        private const long MaximumGpuTextureBytes = 96L * 1024 * 1024;

        public static readonly StyledProperty<WorldScene?> SceneProperty =
            AvaloniaProperty.Register<WorldViewport, WorldScene?>(nameof(Scene));

        public static readonly StyledProperty<WorldCamera?> CameraProperty =
            AvaloniaProperty.Register<WorldViewport, WorldCamera?>(nameof(Camera));

        public static readonly StyledProperty<int> QualityLevelProperty =
            AvaloniaProperty.Register<WorldViewport, int>(nameof(QualityLevel), 1, coerce: (_, value) => Math.Clamp(value, 0, 2));

        public static readonly DirectProperty<WorldViewport, string?> InitializationErrorProperty =
            AvaloniaProperty.RegisterDirect<WorldViewport, string?>(nameof(InitializationError), control => control.InitializationError);

        public static readonly DirectProperty<WorldViewport, bool> HasInitializationErrorProperty =
            AvaloniaProperty.RegisterDirect<WorldViewport, bool>(nameof(HasInitializationError), control => control.HasInitializationError);

        public static readonly DirectProperty<WorldViewport, string> StatusTextProperty =
            AvaloniaProperty.RegisterDirect<WorldViewport, string>(nameof(StatusText), control => control.StatusText);

        public static readonly DirectProperty<WorldViewport, string?> FailureDetailProperty =
            AvaloniaProperty.RegisterDirect<WorldViewport, string?>(nameof(FailureDetail), control => control.FailureDetail);

        public static readonly DirectProperty<WorldViewport, string> SelectedObjectTextProperty =
            AvaloniaProperty.RegisterDirect<WorldViewport, string>(nameof(SelectedObjectText), control => control.SelectedObjectText);

        public static readonly DirectProperty<WorldViewport, bool> HasSelectedObjectProperty =
            AvaloniaProperty.RegisterDirect<WorldViewport, bool>(nameof(HasSelectedObject), control => control.HasSelectedObject);

        private readonly DispatcherTimer _renderTimer;
        private CancellationTokenSource _meshLifetime = new();
        private Task? _meshBuild;
        private WorldMesh? _pendingMesh;
        private OpenGlApi? _api;
        private uint _vertexArray;
        private uint _vertexBuffer;
        private uint _indexBuffer;
        private uint _program;
        private uint _checkerTexture;
        private readonly Dictionary<Guid, WorldGpuTexture> _gpuTextures = [];
        private readonly Queue<WorldTextureAsset> _textureUploads = new();
        private WorldMesh? _activeMesh;
        private long _textureAccessSequence;
        private long _gpuTextureBytes;
        private int _viewProjectionLocation;
        private int _cameraPositionLocation;
        private int _textureLocation;
        private int _normalTextureLocation;
        private int _specularTextureLocation;
        private int _emissiveTextureLocation;
        private int _occlusionTextureLocation;
        private int _textureScaleLocation;
        private int _textureOffsetLocation;
        private int _textureRotationLocation;
        private int _textureCoordinateSetLocation;
        private int _normalTextureCoordinateSetLocation;
        private int _pbrTextureCoordinateSetLocation;
        private int _emissiveTextureCoordinateSetLocation;
        private int _occlusionTextureCoordinateSetLocation;
        private int _normalTextureTransformLocation;
        private int _normalTextureRotationLocation;
        private int _normalScaleLocation;
        private int _pbrTextureTransformLocation;
        private int _pbrTextureRotationLocation;
        private int _emissiveTextureTransformLocation;
        private int _emissiveTextureRotationLocation;
        private int _occlusionTextureTransformLocation;
        private int _occlusionTextureRotationLocation;
        private int _occlusionTextureEnabledLocation;
        private int _occlusionStrengthLocation;
        private int _pbrFactorsLocation;
        private int _emissiveTextureEnabledLocation;
        private int _materialColorLocation;
        private int _materialFlagsLocation;
        private int _glowLocation;
        private int _specularLocation;
        private int _emissiveLocation;
        private int _alphaCutoffLocation;
        private int _renderModeLocation;
        private int _terrainHeightStartsLocation;
        private int _terrainHeightRangesLocation;
        private readonly int[] _terrainTextureLocations = new int[4];
        private int _indexCount;
        private int _triangleCount;
        private int _visibleBatchCount;
        private long _preparedRevision = -1;
        private long _preparedGeneration = -1;
        private Vector3 _preparedCameraPosition = new(float.NaN);
        private bool _isOrbiting;
        private Point _lastPointerPosition;
        private long _renderedFrames;
        private long _meshUploads;
        private long _lastReportedFrames;
        private long _lastReportedUploads;
        private DateTimeOffset _lastStatusUpdate = DateTimeOffset.UtcNow;
        private string _backendName = "OpenGL initializing";
        private string _statusText = "3D initializing…";
        private string _selectedObjectText = string.Empty;
        private Guid _selectedObjectId;
        private long _meshBuildRevision = -1;
        private long _meshFailureRevision = -1;
        private string? _meshPreparationError;
        private string? _initializationError;
        private string? _failureDetail;

        public WorldViewport()
        {
            _renderTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(1000d / 30d),
            };
            _renderTimer.Tick += OnRenderTick;
        }

        public WorldScene? Scene
        {
            get => GetValue(SceneProperty);
            set => SetValue(SceneProperty, value);
        }

        public WorldCamera? Camera
        {
            get => GetValue(CameraProperty);
            set => SetValue(CameraProperty, value);
        }

        public int QualityLevel
        {
            get => GetValue(QualityLevelProperty);
            set => SetValue(QualityLevelProperty, value);
        }

        public string? InitializationError
        {
            get => _initializationError;
            private set
            {
                if (SetAndRaise(InitializationErrorProperty, ref _initializationError, value) == true)
                {
                    RaisePropertyChanged(HasInitializationErrorProperty, value is null, value is not null);
                }
            }
        }

        public bool HasInitializationError => InitializationError is not null;

        public string StatusText
        {
            get => _statusText;
            private set => SetAndRaise(StatusTextProperty, ref _statusText, value);
        }

        public string? FailureDetail
        {
            get => _failureDetail;
            private set => SetAndRaise(FailureDetailProperty, ref _failureDetail, value);
        }

        public string SelectedObjectText
        {
            get => _selectedObjectText;
            private set => SetAndRaise(SelectedObjectTextProperty, ref _selectedObjectText, value);
        }

        public bool HasSelectedObject => _selectedObjectId != Guid.Empty;

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == QualityLevelProperty)
            {
                _preparedRevision = -1;
                _preparedCameraPosition = new Vector3(float.NaN);
            }
            if (change.Property == SceneProperty || change.Property == CameraProperty || change.Property == QualityLevelProperty)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    QueueMeshBuild();
                    RequestNextFrameRendering();
                });
            }
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _renderTimer.Start();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _renderTimer.Stop();
            CancelMeshBuild();
            base.OnDetachedFromVisualTree(e);
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var point = e.GetCurrentPoint(this);
            if (point.Properties.IsLeftButtonPressed == true)
            {
                SelectObjectAt(point.Position);
                e.Handled = true;
                return;
            }

            if (point.Properties.IsRightButtonPressed == false && point.Properties.IsMiddleButtonPressed == false)
            {
                return;
            }

            _isOrbiting = true;
            _lastPointerPosition = point.Position;
            e.Pointer.Capture(this);
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (_isOrbiting == false)
            {
                return;
            }

            var position = e.GetPosition(this);
            var delta = position - _lastPointerPosition;
            _lastPointerPosition = position;
            Camera?.Orbit((float)-delta.X * 0.008f, (float)delta.Y * 0.006f);
            RequestNextFrameRendering();
            e.Handled = true;
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (_isOrbiting == false)
            {
                return;
            }

            _isOrbiting = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            Camera?.Zoom((float)e.Delta.Y);
            RequestNextFrameRendering();
            e.Handled = true;
        }

        protected override void OnOpenGlInit(GlInterface gl)
        {
            try
            {
                _api = new OpenGlApi(gl);
                InitializeResources(_api, gl);
                PostRendererReady($"OpenGL {GlVersion}");
                QueueMeshBuild();
                RequestNextFrameRendering();
            }
            catch (Exception exception)
            {
                PostRendererFailure("3D unavailable", $"OpenGL initialization failed: {exception.Message}");
                Trace.TraceError($"3D initialization failed: {exception}");
            }
        }

        protected override void OnOpenGlRender(GlInterface gl, int framebuffer)
        {
            var api = _api;
            if (api is null || InitializationError is not null)
            {
                return;
            }

            QueueMeshBuild();
            var renderScaling = global::Avalonia.Controls.TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            var pixelWidth = Math.Max(1, checked((int)Math.Round(Bounds.Width * renderScaling)));
            var pixelHeight = Math.Max(1, checked((int)Math.Round(Bounds.Height * renderScaling)));
            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
            api.Viewport(0, 0, pixelWidth, pixelHeight);
            api.ClearColor(0.42f, 0.62f, 0.82f, 1f);
            api.Clear(OpenGlApi.ColorBufferBit | OpenGlApi.DepthBufferBit);

            var mesh = Interlocked.Exchange(ref _pendingMesh, null);
            if (mesh is not null)
            {
                UploadMesh(api, mesh);
            }
            UploadPendingTextures(api);
            if (_indexCount == 0 || _activeMesh is null)
            {
                _visibleBatchCount = 0;
                return;
            }

            var camera = Camera?.CaptureView()
                ?? (new Vector3(128, 128, 25), Vector3.UnitX, 0, 0.27f, 15f);
            var cameraPose = WorldCamera.CalculateViewPose(camera);
            var renderCameraPosition = SecondLifeCoordinates.ToRenderPosition(cameraPose.Eye);
            var drawDistance = GetDrawDistance();
            var viewProjection = CreateViewProjection(camera, pixelWidth / (float)pixelHeight, drawDistance + 64f);
            var frustum = WorldFrustum.FromViewProjection(viewProjection);

            api.UseProgram(_program);
            api.UniformMatrix4fv(_viewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.Uniform3f(_cameraPositionLocation, renderCameraPosition.X, renderCameraPosition.Y, renderCameraPosition.Z);
            api.BindVertexArray(_vertexArray);
            var visibleBatchCount = 0;
            foreach (var batch in _activeMesh.Batches)
            {
                if (frustum.IntersectsSphere(batch.SortCenter, batch.BoundingRadius) == false)
                {
                    continue;
                }

                DrawBatch(api, batch);
                visibleBatchCount++;
            }
            _visibleBatchCount = visibleBatchCount;

            api.DepthMask(true);
            api.Disable(OpenGlApi.Blend);
            api.Enable(OpenGlApi.CullFaceCapability);
            Interlocked.Increment(ref _renderedFrames);
        }

        protected override void OnOpenGlDeinit(GlInterface gl)
        {
            CancelMeshBuild();
            var api = _api;
            if (api is null)
            {
                ResetOpenGlHandles();
                return;
            }

            foreach (var texture in _gpuTextures.Values)
            {
                var handle = texture.Handle;
                api.DeleteTextures(1, ref handle);
            }
            _gpuTextures.Clear();
            _textureUploads.Clear();
            _gpuTextureBytes = 0;
            if (_checkerTexture != 0)
            {
                api.DeleteTextures(1, ref _checkerTexture);
            }
            if (_program != 0)
            {
                api.DeleteProgram(_program);
                _program = 0;
            }
            if (_indexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _indexBuffer);
            }
            if (_vertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _vertexBuffer);
            }
            if (_vertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _vertexArray);
            }

            _api = null;
            ResetOpenGlHandles();
        }

        protected override void OnOpenGlLost()
        {
            CancelMeshBuild();
            _api = null;
            ResetOpenGlHandles();
            PostRendererFailure("3D unavailable", "The Avalonia OpenGL context was lost.");
            Trace.TraceError("3D rendering stopped because the Avalonia OpenGL context was lost.");
        }

        private void OnRenderTick(object? sender, EventArgs e)
        {
            if (IsEffectivelyVisible == false || InitializationError is not null)
            {
                return;
            }

            UpdateStatusText();
            QueueMeshBuild();
            RequestNextFrameRendering();
        }

        private void QueueMeshBuild()
        {
            var scene = Scene;
            var camera = Camera;
            if (scene is null || camera is null || _meshBuild is { IsCompleted: false })
            {
                return;
            }

            var snapshot = scene.Capture();
            var failedRevision = Interlocked.Read(ref _meshFailureRevision);
            if (failedRevision == snapshot.Revision)
            {
                return;
            }
            if (failedRevision != -1)
            {
                Interlocked.Exchange(ref _meshFailureRevision, -1);
                Volatile.Write(ref _meshPreparationError, null);
            }
            if (_meshBuild is { IsFaulted: true } failedBuild && _meshBuildRevision == snapshot.Revision)
            {
                var exception = failedBuild.Exception?.GetBaseException();
                if (exception is not null)
                {
                    RecordMeshBuildFailure(snapshot.Revision, exception);
                }

                return;
            }

            var cameraPosition = camera.Capture().Position;
            var cameraMoved = float.IsFinite(_preparedCameraPosition.X) == false
                || Vector2.DistanceSquared(
                    new Vector2(cameraPosition.X, cameraPosition.Y),
                    new Vector2(_preparedCameraPosition.X, _preparedCameraPosition.Y)) >= 16f;
            if (snapshot.Revision == _preparedRevision
                && snapshot.Generation == _preparedGeneration
                && cameraMoved == false)
            {
                return;
            }
            var token = _meshLifetime.Token;
            var drawDistance = GetDrawDistance();
            _meshBuildRevision = snapshot.Revision;
            _meshBuild = Task.Run(() => WorldMeshBuilder.Build(snapshot, cameraPosition, drawDistance), token)
                .ContinueWith(task =>
                {
                    if (task.IsCompletedSuccessfully == false || token.IsCancellationRequested == true)
                    {
                        if (task.Exception is not null && scene.IsCurrent(snapshot.Revision, snapshot.Generation) == true)
                        {
                            RecordMeshBuildFailure(snapshot.Revision, task.Exception.GetBaseException());
                        }

                        return;
                    }
                    if (scene.IsCurrent(snapshot.Revision, snapshot.Generation) != true)
                    {
                        return;
                    }

                    Volatile.Write(ref _meshPreparationError, null);
                    Interlocked.Exchange(ref _meshFailureRevision, -1);
                    Interlocked.Exchange(ref _pendingMesh, task.Result);
                    _preparedRevision = snapshot.Revision;
                    _preparedGeneration = snapshot.Generation;
                    _preparedCameraPosition = cameraPosition;
                    Dispatcher.UIThread.Post(RequestNextFrameRendering);
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private float GetDrawDistance()
        {
            return QualityLevel switch
            {
                0 => 64f,
                2 => 160f,
                _ => 96f,
            };
        }

        private void CancelMeshBuild()
        {
            _meshLifetime.Cancel();
            _meshLifetime.Dispose();
            _meshLifetime = new CancellationTokenSource();
            _meshBuild = null;
            Interlocked.Exchange(ref _pendingMesh, null);
            _preparedRevision = -1;
            _preparedGeneration = -1;
            _preparedCameraPosition = new Vector3(float.NaN);
        }

        private void ResetOpenGlHandles()
        {
            _vertexArray = 0;
            _vertexBuffer = 0;
            _indexBuffer = 0;
            _program = 0;
            _checkerTexture = 0;
            _activeMesh = null;
            _textureUploads.Clear();
            _gpuTextures.Clear();
            _gpuTextureBytes = 0;
            _indexCount = 0;
            _triangleCount = 0;
            _visibleBatchCount = 0;
        }

        private void InitializeResources(OpenGlApi api, GlInterface gl)
        {
            api.GenVertexArrays(1, out _vertexArray);
            api.BindVertexArray(_vertexArray);
            api.GenBuffers(1, out _vertexBuffer);
            api.GenBuffers(1, out _indexBuffer);

            var shaderErrors = new List<string>();
            foreach (var shaderSources in GetShaderSources(gl.ContextInfo.Version.Type))
            {
                try
                {
                    _program = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }
            if (_program == 0)
            {
                throw new NotSupportedException($"No compatible GLSL shader dialect compiled. {string.Join(" | ", shaderErrors)}");
            }

            _viewProjectionLocation = api.GetUniformLocation(_program, "uViewProjection");
            _cameraPositionLocation = api.GetUniformLocation(_program, "uCameraPosition");
            _textureLocation = api.GetUniformLocation(_program, "uBaseTexture");
            _normalTextureLocation = api.GetUniformLocation(_program, "uNormalTexture");
            _specularTextureLocation = api.GetUniformLocation(_program, "uSpecularTexture");
            _emissiveTextureLocation = api.GetUniformLocation(_program, "uEmissiveTexture");
            _occlusionTextureLocation = api.GetUniformLocation(_program, "uOcclusionTexture");
            _textureScaleLocation = api.GetUniformLocation(_program, "uTextureScale");
            _textureOffsetLocation = api.GetUniformLocation(_program, "uTextureOffset");
            _textureRotationLocation = api.GetUniformLocation(_program, "uTextureRotation");
            _textureCoordinateSetLocation = api.GetUniformLocation(_program, "uTextureCoordinateSet");
            _normalTextureCoordinateSetLocation = api.GetUniformLocation(_program, "uNormalTextureCoordinateSet");
            _pbrTextureCoordinateSetLocation = api.GetUniformLocation(_program, "uPbrTextureCoordinateSet");
            _emissiveTextureCoordinateSetLocation = api.GetUniformLocation(_program, "uEmissiveTextureCoordinateSet");
            _occlusionTextureCoordinateSetLocation = api.GetUniformLocation(_program, "uOcclusionTextureCoordinateSet");
            _normalTextureTransformLocation = api.GetUniformLocation(_program, "uNormalTextureTransform");
            _normalTextureRotationLocation = api.GetUniformLocation(_program, "uNormalTextureRotation");
            _normalScaleLocation = api.GetUniformLocation(_program, "uNormalScale");
            _pbrTextureTransformLocation = api.GetUniformLocation(_program, "uPbrTextureTransform");
            _pbrTextureRotationLocation = api.GetUniformLocation(_program, "uPbrTextureRotation");
            _emissiveTextureTransformLocation = api.GetUniformLocation(_program, "uEmissiveTextureTransform");
            _emissiveTextureRotationLocation = api.GetUniformLocation(_program, "uEmissiveTextureRotation");
            _occlusionTextureTransformLocation = api.GetUniformLocation(_program, "uOcclusionTextureTransform");
            _occlusionTextureRotationLocation = api.GetUniformLocation(_program, "uOcclusionTextureRotation");
            _occlusionTextureEnabledLocation = api.GetUniformLocation(_program, "uOcclusionTextureEnabled");
            _occlusionStrengthLocation = api.GetUniformLocation(_program, "uOcclusionStrength");
            _pbrFactorsLocation = api.GetUniformLocation(_program, "uPbrFactors");
            _emissiveTextureEnabledLocation = api.GetUniformLocation(_program, "uEmissiveTextureEnabled");
            _materialColorLocation = api.GetUniformLocation(_program, "uMaterialColor");
            _materialFlagsLocation = api.GetUniformLocation(_program, "uMaterialFlags");
            _glowLocation = api.GetUniformLocation(_program, "uGlow");
            _specularLocation = api.GetUniformLocation(_program, "uSpecular");
            _emissiveLocation = api.GetUniformLocation(_program, "uEmissive");
            _alphaCutoffLocation = api.GetUniformLocation(_program, "uAlphaCutoff");
            _renderModeLocation = api.GetUniformLocation(_program, "uRenderMode");
            _terrainHeightStartsLocation = api.GetUniformLocation(_program, "uTerrainHeightStarts");
            _terrainHeightRangesLocation = api.GetUniformLocation(_program, "uTerrainHeightRanges");
            for (var index = 0; index < _terrainTextureLocations.Length; index++)
            {
                _terrainTextureLocations[index] = api.GetUniformLocation(_program, $"uTerrain{index}");
            }
            CreateCheckerTexture(api);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.Enable(OpenGlApi.CullFaceCapability);
            api.SetCullFace(OpenGlApi.Back);
        }

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetShaderSources(GlProfileType profileType)
        {
            var modernVertex = """
                in vec3 aPosition;
                in vec3 aNormal;
                in vec2 aTextureCoordinate;
                in vec2 aTextureCoordinate1;
                in vec2 aTextureCoordinate2;
                in vec2 aTextureCoordinate3;
                in vec4 aColor;
                uniform mat4 uViewProjection;
                out vec3 vNormal;
                out vec3 vPosition;
                out vec2 vTextureCoordinate;
                out vec2 vTextureCoordinate1;
                out vec2 vTextureCoordinate2;
                out vec2 vTextureCoordinate3;
                out vec4 vColor;
                out float vHeight;
                void main()
                {
                    gl_Position = uViewProjection * vec4(aPosition, 1.0);
                    vNormal = aNormal;
                    vPosition = aPosition;
                    vTextureCoordinate = aTextureCoordinate;
                    vTextureCoordinate1 = aTextureCoordinate1;
                    vTextureCoordinate2 = aTextureCoordinate2;
                    vTextureCoordinate3 = aTextureCoordinate3;
                    vColor = aColor;
                    vHeight = aPosition.y;
                }
                """;
            var fragmentBody = """
                uniform vec3 uCameraPosition;
                uniform sampler2D uBaseTexture;
                uniform sampler2D uNormalTexture;
                uniform sampler2D uSpecularTexture;
                uniform sampler2D uEmissiveTexture;
                uniform sampler2D uOcclusionTexture;
                uniform sampler2D uTerrain0;
                uniform sampler2D uTerrain1;
                uniform sampler2D uTerrain2;
                uniform sampler2D uTerrain3;
                uniform vec2 uTextureScale;
                uniform vec2 uTextureOffset;
                uniform float uTextureRotation;
                uniform int uTextureCoordinateSet;
                uniform int uNormalTextureCoordinateSet;
                uniform int uPbrTextureCoordinateSet;
                uniform int uEmissiveTextureCoordinateSet;
                uniform int uOcclusionTextureCoordinateSet;
                uniform vec4 uNormalTextureTransform;
                uniform float uNormalTextureRotation;
                uniform float uNormalScale;
                uniform vec4 uPbrTextureTransform;
                uniform float uPbrTextureRotation;
                uniform vec4 uEmissiveTextureTransform;
                uniform float uEmissiveTextureRotation;
                uniform vec4 uOcclusionTextureTransform;
                uniform float uOcclusionTextureRotation;
                uniform float uOcclusionTextureEnabled;
                uniform float uOcclusionStrength;
                uniform vec3 uPbrFactors;
                uniform float uEmissiveTextureEnabled;
                uniform vec4 uMaterialColor;
                uniform vec4 uMaterialFlags;
                uniform float uGlow;
                uniform vec4 uSpecular;
                uniform vec3 uEmissive;
                uniform float uAlphaCutoff;
                #if __VERSION__ >= 120
                #define WORLD_HAS_DERIVATIVES
                #elif defined(GL_OES_standard_derivatives)
                #define WORLD_HAS_DERIVATIVES
                #endif
                vec2 selectTextureCoordinate(int coordinateSet)
                {
                    if (coordinateSet == 1)
                    {
                        return vTextureCoordinate1;
                    }
                    if (coordinateSet == 2)
                    {
                        return vTextureCoordinate2;
                    }
                    if (coordinateSet == 3)
                    {
                        return vTextureCoordinate3;
                    }

                    return vTextureCoordinate;
                }
                vec2 transformUv(vec2 coordinates, vec4 transformData, float rotation)
                {
                    float sineRotation = sin(rotation);
                    float cosineRotation = cos(rotation);
                    vec2 scaledUv = coordinates * transformData.xy;
                    return vec2(
                        scaledUv.x * cosineRotation - scaledUv.y * sineRotation,
                        scaledUv.x * sineRotation + scaledUv.y * cosineRotation) + transformData.zw;
                }
                #ifdef WORLD_HAS_DERIVATIVES
                mat3 cotangentFrame(vec3 normal, vec3 position, vec2 coordinates)
                {
                    vec3 positionDx = dFdx(position);
                    vec3 positionDy = dFdy(position);
                    vec2 uvDx = dFdx(coordinates);
                    vec2 uvDy = dFdy(coordinates);
                    vec3 perpendicularDy = cross(positionDy, normal);
                    vec3 perpendicularDx = cross(normal, positionDx);
                    vec3 tangent = perpendicularDy * uvDx.x + perpendicularDx * uvDy.x;
                    vec3 bitangent = perpendicularDy * uvDx.y + perpendicularDx * uvDy.y;
                    float inverseLength = inversesqrt(max(max(dot(tangent, tangent), dot(bitangent, bitangent)), 1.0e-8));
                    return mat3(tangent * inverseLength, bitangent * inverseLength, normal);
                }
                #endif
                const float WorldPi = 3.14159265359;
                vec3 fresnelSchlick(float viewHalfAngle, vec3 reflectance)
                {
                    return reflectance + (vec3(1.0) - reflectance) * pow(1.0 - clamp(viewHalfAngle, 0.0, 1.0), 5.0);
                }
                float distributionGGX(vec3 normal, vec3 halfVector, float roughness)
                {
                    float alpha = roughness * roughness;
                    float alphaSquared = alpha * alpha;
                    float normalHalfAngle = max(dot(normal, halfVector), 0.0);
                    float denominator = normalHalfAngle * normalHalfAngle * (alphaSquared - 1.0) + 1.0;
                    return alphaSquared / max(WorldPi * denominator * denominator, 0.000001);
                }
                float geometrySchlickGGX(float normalViewAngle, float roughness)
                {
                    float remappedRoughness = roughness + 1.0;
                    float k = remappedRoughness * remappedRoughness / 8.0;
                    return normalViewAngle / max(normalViewAngle * (1.0 - k) + k, 0.000001);
                }
                float geometrySmith(vec3 normal, vec3 viewDirection, vec3 lightDirection, float roughness)
                {
                    float normalViewAngle = max(dot(normal, viewDirection), 0.0);
                    float normalLightAngle = max(dot(normal, lightDirection), 0.0);
                    return geometrySchlickGGX(normalViewAngle, roughness) * geometrySchlickGGX(normalLightAngle, roughness);
                }
                uniform int uRenderMode;
                uniform vec4 uTerrainHeightStarts;
                uniform vec4 uTerrainHeightRanges;
                VARYING vec3 vNormal;
                VARYING vec3 vPosition;
                VARYING vec2 vTextureCoordinate;
                VARYING vec2 vTextureCoordinate1;
                VARYING vec2 vTextureCoordinate2;
                VARYING vec2 vTextureCoordinate3;
                VARYING vec4 vColor;
                VARYING float vHeight;
                void main()
                {
                    vec2 uv = transformUv(selectTextureCoordinate(uTextureCoordinateSet), vec4(uTextureScale, uTextureOffset), uTextureRotation);
                    vec2 normalUv = transformUv(selectTextureCoordinate(uNormalTextureCoordinateSet), uNormalTextureTransform, uNormalTextureRotation);
                    vec2 pbrUv = transformUv(selectTextureCoordinate(uPbrTextureCoordinateSet), uPbrTextureTransform, uPbrTextureRotation);
                    vec2 emissiveUv = transformUv(selectTextureCoordinate(uEmissiveTextureCoordinateSet), uEmissiveTextureTransform, uEmissiveTextureRotation);
                    vec2 occlusionUv = transformUv(selectTextureCoordinate(uOcclusionTextureCoordinateSet), uOcclusionTextureTransform, uOcclusionTextureRotation);
                    vec4 sampled;
                    if (uRenderMode == 1)
                    {
                        vec2 regionPosition = clamp(vTextureCoordinate / 16.0, 0.0, 1.0);
                        float southStart = mix(uTerrainHeightStarts.x, uTerrainHeightStarts.y, regionPosition.x);
                        float northStart = mix(uTerrainHeightStarts.z, uTerrainHeightStarts.w, regionPosition.x);
                        float southRange = mix(uTerrainHeightRanges.x, uTerrainHeightRanges.y, regionPosition.x);
                        float northRange = mix(uTerrainHeightRanges.z, uTerrainHeightRanges.w, regionPosition.x);
                        float blendStart = mix(southStart, northStart, regionPosition.y);
                        float blendRange = max(mix(southRange, northRange, regionPosition.y), 0.001);
                        float band = clamp((vHeight - blendStart) / blendRange, 0.0, 0.999) * 3.0;
                        vec4 first = band < 1.0 ? TEX(uTerrain0, uv) : (band < 2.0 ? TEX(uTerrain1, uv) : TEX(uTerrain2, uv));
                        vec4 second = band < 1.0 ? TEX(uTerrain1, uv) : (band < 2.0 ? TEX(uTerrain2, uv) : TEX(uTerrain3, uv));
                        sampled = mix(first, second, fract(band));
                    }
                    else
                    {
                        sampled = uMaterialFlags.x > 0.5 ? TEX(uBaseTexture, uv) : vec4(1.0);
                    }
                    vec4 baseColor = sampled * uMaterialColor * vColor;
                    vec3 normal = normalize(vNormal);
                    if (uMaterialFlags.y > 0.5)
                    {
                        vec3 tangentNormal = TEX(uNormalTexture, normalUv).xyz * 2.0 - 1.0;
                        tangentNormal.xy *= uNormalScale;
                        tangentNormal = normalize(tangentNormal);
                        #ifdef WORLD_HAS_DERIVATIVES
                        normal = normalize(cotangentFrame(normal, vPosition, normalUv) * tangentNormal);
                        #else
                        baseColor.rgb *= 0.85 + 0.15 * max(tangentNormal.z, 0.0);
                        #endif
                    }
                    if (baseColor.a < uAlphaCutoff)
                    {
                        discard;
                    }
                    float fullbright = uMaterialFlags.w;
                    float ambientOcclusion = 1.0;
                    if (uOcclusionTextureEnabled > 0.5)
                    {
                        float sampledOcclusion = TEX(uOcclusionTexture, occlusionUv).r;
                        ambientOcclusion = mix(1.0, sampledOcclusion, clamp(uOcclusionStrength, 0.0, 1.0));
                    }
                    float metallic = clamp(uPbrFactors.x, 0.0, 1.0);
                    float roughness = clamp(uPbrFactors.y, 0.045, 1.0);
                    float specularSample = 1.0;
                    if (uPbrFactors.z > 0.5 && uMaterialFlags.z > 0.5)
                    {
                        vec4 metallicRoughness = TEX(uSpecularTexture, pbrUv);
                        metallic = clamp(metallic * metallicRoughness.b, 0.0, 1.0);
                        roughness = clamp(roughness * metallicRoughness.g, 0.045, 1.0);
                    }
                    else if (uMaterialFlags.z > 0.5)
                    {
                        specularSample = TEX(uSpecularTexture, pbrUv).r;
                    }
                    vec3 lightDirection = normalize(vec3(0.4, 0.8, 0.7));
                    vec3 viewDirection = normalize(uCameraPosition - vPosition);
                    vec3 halfVector = normalize(lightDirection + viewDirection);
                    float normalLightAngle = max(dot(normal, lightDirection), 0.0);
                    float normalViewAngle = max(dot(normal, viewDirection), 0.001);
                    vec3 dielectricReflectance = clamp(vec3(0.04) * uSpecular.rgb * specularSample, vec3(0.0), vec3(1.0));
                    vec3 reflectance = mix(dielectricReflectance, baseColor.rgb, metallic);
                    vec3 fresnel = fresnelSchlick(max(dot(halfVector, viewDirection), 0.0), reflectance);
                    float distribution = distributionGGX(normal, halfVector, roughness);
                    float geometry = geometrySmith(normal, viewDirection, lightDirection, roughness);
                    vec3 specular = distribution * geometry * fresnel / max(4.0 * normalViewAngle * max(normalLightAngle, 0.001), 0.001);
                    vec3 diffuse = (vec3(1.0) - fresnel) * (1.0 - metallic) * baseColor.rgb / WorldPi;
                    vec3 directLighting = (diffuse + specular) * vec3(0.9, 0.88, 0.82) * normalLightAngle;
                    vec3 ambientLighting = baseColor.rgb * (1.0 - metallic) * 0.25 * ambientOcclusion;
                    vec3 litColor = mix(ambientLighting + directLighting, baseColor.rgb, fullbright);
                    vec3 emissiveTexture = uEmissiveTextureEnabled > 0.5 ? TEX(uEmissiveTexture, emissiveUv).rgb : vec3(1.0);
                    vec3 rgb = litColor + uEmissive * emissiveTexture + baseColor.rgb * uGlow;
                    OUTPUT = vec4(rgb, baseColor.a);
                }
                """;
            var modernFragment = fragmentBody
                .Replace("VARYING", "in", StringComparison.Ordinal)
                .Replace("TEX", "texture", StringComparison.Ordinal)
                .Replace("OUTPUT", "outputColor", StringComparison.Ordinal);
            modernFragment = modernFragment.Replace("uniform sampler2D uBaseTexture;", "uniform sampler2D uBaseTexture;\nout vec4 outputColor;", StringComparison.Ordinal);
            var compatibilityVertex = modernVertex
                .Replace("in vec3", "attribute vec3", StringComparison.Ordinal)
                .Replace("in vec2", "attribute vec2", StringComparison.Ordinal)
                .Replace("in vec4", "attribute vec4", StringComparison.Ordinal)
                .Replace("out vec3", "varying vec3", StringComparison.Ordinal)
                .Replace("out vec2", "varying vec2", StringComparison.Ordinal)
                .Replace("out vec4", "varying vec4", StringComparison.Ordinal)
                .Replace("out float", "varying float", StringComparison.Ordinal);
            var compatibilityFragment = fragmentBody
                .Replace("VARYING", "varying", StringComparison.Ordinal)
                .Replace("TEX", "texture2D", StringComparison.Ordinal)
                .Replace("OUTPUT", "gl_FragColor", StringComparison.Ordinal);

            var shaderSources = new List<(string Name, string VertexShader, string FragmentShader)>();
            if (profileType == GlProfileType.OpenGLES)
            {
                shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + modernVertex, "#version 300 es\nprecision mediump float;\n" + modernFragment));
                shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + compatibilityVertex, "#version 100\n#extension GL_OES_standard_derivatives : warn\nprecision mediump float;\n" + compatibilityFragment));
                return shaderSources;
            }

            shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + modernVertex, "#version 300 es\nprecision mediump float;\n" + modernFragment));
            shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + compatibilityVertex, "#version 100\n#extension GL_OES_standard_derivatives : warn\nprecision mediump float;\n" + compatibilityFragment));
            shaderSources.Add(("GLSL 1.50", "#version 150\n" + modernVertex, "#version 150\n" + modernFragment));
            shaderSources.Add(("GLSL 1.20", "#version 120\n" + compatibilityVertex, "#version 120\n" + compatibilityFragment));
            return shaderSources;
        }

        private static uint CreateLinkedProgram(OpenGlApi api, string vertexSource, string fragmentSource)
        {
            var vertex = 0u;
            var fragment = 0u;
            var program = 0u;
            try
            {
                vertex = CompileShader(api, OpenGlApi.VertexShader, vertexSource);
                fragment = CompileShader(api, OpenGlApi.FragmentShader, fragmentSource);
                program = api.CreateProgram();
                api.AttachShader(program, vertex);
                api.AttachShader(program, fragment);
                api.BindAttribLocation(program, 0, "aPosition");
                api.BindAttribLocation(program, 1, "aNormal");
                api.BindAttribLocation(program, 2, "aTextureCoordinate");
                api.BindAttribLocation(program, 3, "aColor");
                api.BindAttribLocation(program, 4, "aTextureCoordinate1");
                api.BindAttribLocation(program, 5, "aTextureCoordinate2");
                api.BindAttribLocation(program, 6, "aTextureCoordinate3");
                api.LinkProgram(program);
                api.GetProgramiv(program, OpenGlApi.LinkStatus, out var linked);
                if (linked == 0)
                {
                    var log = new System.Text.StringBuilder(2048);
                    api.GetProgramInfoLog(program, log.Capacity, out _, log);
                    throw new NotSupportedException($"OpenGL shader linking failed: {log}");
                }

                return program;
            }
            catch
            {
                if (program != 0)
                {
                    api.DeleteProgram(program);
                }

                throw;
            }
            finally
            {
                if (vertex != 0)
                {
                    api.DeleteShader(vertex);
                }
                if (fragment != 0)
                {
                    api.DeleteShader(fragment);
                }
            }
        }

        private static uint CompileShader(OpenGlApi api, uint kind, string source)
        {
            var shader = api.CreateShader(kind);
            api.ShaderSource(shader, 1, [source], [source.Length]);
            api.CompileShader(shader);
            api.GetShaderiv(shader, OpenGlApi.CompileStatus, out var compiled);
            if (compiled != 0)
            {
                return shader;
            }

            var log = new System.Text.StringBuilder(2048);
            api.GetShaderInfoLog(shader, log.Capacity, out _, log);
            api.DeleteShader(shader);
            throw new NotSupportedException($"OpenGL shader compilation failed: {log}");
        }

        private void CreateCheckerTexture(OpenGlApi api)
        {
            byte[] pixels =
            [
                232, 232, 232, 255,
                45, 50, 55, 255,
                45, 50, 55, 255,
                232, 232, 232, 255,
            ];
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                api.GenTextures(1, out _checkerTexture);
                api.BindTexture(OpenGlApi.Texture2D, _checkerTexture);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
                api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, 2, 2, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, handle.AddrOfPinnedObject());
            }
            finally
            {
                handle.Free();
            }
        }

        private void UploadMesh(OpenGlApi api, WorldMesh mesh)
        {
            const int floatsPerVertex = 18;
            var vertexData = new float[mesh.Vertices.Length * floatsPerVertex];
            for (var index = 0; index < mesh.Vertices.Length; index++)
            {
                var vertex = mesh.Vertices[index];
                var offset = index * floatsPerVertex;
                vertexData[offset] = vertex.Position.X;
                vertexData[offset + 1] = vertex.Position.Y;
                vertexData[offset + 2] = vertex.Position.Z;
                vertexData[offset + 3] = vertex.Normal.X;
                vertexData[offset + 4] = vertex.Normal.Y;
                vertexData[offset + 5] = vertex.Normal.Z;
                vertexData[offset + 6] = vertex.TextureCoordinate.X;
                vertexData[offset + 7] = vertex.TextureCoordinate.Y;
                vertexData[offset + 8] = vertex.TextureCoordinate1.X;
                vertexData[offset + 9] = vertex.TextureCoordinate1.Y;
                vertexData[offset + 10] = vertex.TextureCoordinate2.X;
                vertexData[offset + 11] = vertex.TextureCoordinate2.Y;
                vertexData[offset + 12] = vertex.TextureCoordinate3.X;
                vertexData[offset + 13] = vertex.TextureCoordinate3.Y;
                vertexData[offset + 14] = vertex.Color.X;
                vertexData[offset + 15] = vertex.Color.Y;
                vertexData[offset + 16] = vertex.Color.Z;
                vertexData[offset + 17] = vertex.Color.W;
            }

            api.BindVertexArray(_vertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _vertexBuffer);
            UploadArray(api, OpenGlApi.ArrayBuffer, vertexData);
            api.BindBuffer(OpenGlApi.ElementArrayBuffer, _indexBuffer);
            UploadArray(api, OpenGlApi.ElementArrayBuffer, mesh.Indices);

            var stride = floatsPerVertex * sizeof(float);
            api.EnableVertexAttribArray(0);
            api.VertexAttribPointer(0, 3, OpenGlApi.Float, false, stride, IntPtr.Zero);
            api.EnableVertexAttribArray(1);
            api.VertexAttribPointer(1, 3, OpenGlApi.Float, false, stride, new IntPtr(3 * sizeof(float)));
            api.EnableVertexAttribArray(2);
            api.VertexAttribPointer(2, 2, OpenGlApi.Float, false, stride, new IntPtr(6 * sizeof(float)));
            api.EnableVertexAttribArray(3);
            api.VertexAttribPointer(3, 4, OpenGlApi.Float, false, stride, new IntPtr(14 * sizeof(float)));
            api.EnableVertexAttribArray(4);
            api.VertexAttribPointer(4, 2, OpenGlApi.Float, false, stride, new IntPtr(8 * sizeof(float)));
            api.EnableVertexAttribArray(5);
            api.VertexAttribPointer(5, 2, OpenGlApi.Float, false, stride, new IntPtr(10 * sizeof(float)));
            api.EnableVertexAttribArray(6);
            api.VertexAttribPointer(6, 2, OpenGlApi.Float, false, stride, new IntPtr(12 * sizeof(float)));
            _activeMesh = mesh;
            if (_selectedObjectId != Guid.Empty && mesh.Vertices.Any(vertex => vertex.ObjectId == _selectedObjectId) == false)
            {
                SetSelectedObject(null);
            }

            _textureUploads.Clear();
            foreach (var texture in mesh.Textures.Values)
            {
                if (_gpuTextures.ContainsKey(texture.Id) == false)
                {
                    _textureUploads.Enqueue(texture);
                }
            }

            _indexCount = mesh.Indices.Length;
            _triangleCount = mesh.Indices.Length / 3;
            Interlocked.Increment(ref _meshUploads);
        }

        private void UploadPendingTextures(OpenGlApi api)
        {
            const int MaximumUploadsPerFrame = 2;
            for (var upload = 0; upload < MaximumUploadsPerFrame && _textureUploads.Count > 0; upload++)
            {
                var texture = _textureUploads.Dequeue();
                if (_activeMesh?.Generation != _preparedGeneration || _activeMesh.Textures.ContainsKey(texture.Id) == false)
                {
                    continue;
                }
                if (_gpuTextures.ContainsKey(texture.Id) == true)
                {
                    continue;
                }

                if (EnsureGpuCapacity(api, texture.ByteCount) == false)
                {
                    continue;
                }

                var pixels = System.Runtime.InteropServices.GCHandle.Alloc(texture.Rgba, System.Runtime.InteropServices.GCHandleType.Pinned);
                try
                {
                    api.GenTextures(1, out var handle);
                    api.BindTexture(OpenGlApi.Texture2D, handle);
                    api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
                    api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
                    api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, texture.Width, texture.Height, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, pixels.AddrOfPinnedObject());
                    _gpuTextures[texture.Id] = new WorldGpuTexture(handle, texture.ByteCount, ++_textureAccessSequence);
                    _gpuTextureBytes += texture.ByteCount;
                }
                finally
                {
                    pixels.Free();
                }
            }

            TrimGpuTextures(api);
        }

        private void DrawBatch(OpenGlApi api, WorldDrawBatch batch)
        {
            var material = batch.Material;
            var baseTexture = BindTexture(api, 0, material.TextureId);
            var normalTexture = BindTexture(api, 1, material.NormalTextureId);
            var specularTextureId = material.SpecularTextureId != Guid.Empty
                ? material.SpecularTextureId
                : material.PbrMetallicRoughnessTextureId;
            var specularTexture = BindTexture(api, 2, specularTextureId);
            var emissiveTexture = BindTexture(api, 3, material.PbrEmissiveTextureId);
            var occlusionTexture = BindTexture(api, 4, material.OcclusionTextureId);
            api.Uniform1i(_textureLocation, 0);
            api.Uniform1i(_normalTextureLocation, 1);
            api.Uniform1i(_specularTextureLocation, 2);
            api.Uniform1i(_emissiveTextureLocation, 3);
            api.Uniform1i(_occlusionTextureLocation, 4);
            if (batch.IsTerrain == true)
            {
                for (var index = 0; index < _terrainTextureLocations.Length; index++)
                {
                    var textureId = index < batch.TerrainTextureIds.Count ? batch.TerrainTextureIds[index] : Guid.Empty;
                    BindTexture(api, index, textureId);
                    api.Uniform1i(_terrainTextureLocations[index], index);
                }
            }

            api.Uniform2f(_textureScaleLocation, material.TextureScale.X, material.TextureScale.Y);
            api.Uniform2f(_textureOffsetLocation, material.TextureOffset.X, material.TextureOffset.Y);
            api.Uniform1f(_textureRotationLocation, material.TextureRotation);
            api.Uniform1i(_textureCoordinateSetLocation, material.TextureCoordinateSet);
            api.Uniform1i(_normalTextureCoordinateSetLocation, material.NormalTextureCoordinateSet);
            api.Uniform1i(_pbrTextureCoordinateSetLocation, material.PbrMetallicRoughnessTextureCoordinateSet);
            api.Uniform1i(_emissiveTextureCoordinateSetLocation, material.PbrEmissiveTextureCoordinateSet);
            api.Uniform1i(_occlusionTextureCoordinateSetLocation, material.OcclusionTextureCoordinateSet);
            var normalTransform = material.NormalTextureTransform
                ?? new WorldTextureTransform(material.TextureScale, material.TextureOffset, material.TextureRotation);
            var pbrTransform = material.PbrMetallicRoughnessTextureTransform
                ?? new WorldTextureTransform(material.TextureScale, material.TextureOffset, material.TextureRotation);
            var emissiveTransform = material.PbrEmissiveTextureTransform
                ?? new WorldTextureTransform(material.TextureScale, material.TextureOffset, material.TextureRotation);
            var occlusionTransform = material.OcclusionTextureTransform
                ?? new WorldTextureTransform(material.TextureScale, material.TextureOffset, material.TextureRotation);
            api.Uniform4f(_normalTextureTransformLocation, normalTransform.Scale.X, normalTransform.Scale.Y, normalTransform.Offset.X, normalTransform.Offset.Y);
            api.Uniform1f(_normalTextureRotationLocation, normalTransform.Rotation);
            api.Uniform1f(_normalScaleLocation, material.NormalScale);
            api.Uniform4f(_pbrTextureTransformLocation, pbrTransform.Scale.X, pbrTransform.Scale.Y, pbrTransform.Offset.X, pbrTransform.Offset.Y);
            api.Uniform1f(_pbrTextureRotationLocation, pbrTransform.Rotation);
            api.Uniform4f(_emissiveTextureTransformLocation, emissiveTransform.Scale.X, emissiveTransform.Scale.Y, emissiveTransform.Offset.X, emissiveTransform.Offset.Y);
            api.Uniform1f(_emissiveTextureRotationLocation, emissiveTransform.Rotation);
            api.Uniform4f(_occlusionTextureTransformLocation, occlusionTransform.Scale.X, occlusionTransform.Scale.Y, occlusionTransform.Offset.X, occlusionTransform.Offset.Y);
            api.Uniform1f(_occlusionTextureRotationLocation, occlusionTransform.Rotation);
            api.Uniform1f(_occlusionTextureEnabledLocation, occlusionTexture ? 1 : 0);
            api.Uniform1f(_occlusionStrengthLocation, material.OcclusionStrength);
            api.Uniform3f(
                _pbrFactorsLocation,
                material.Metallic,
                material.Roughness,
                material.SpecularTextureId == Guid.Empty && material.PbrMetallicRoughnessTextureId != Guid.Empty && specularTexture ? 1 : 0);
            api.Uniform1f(_emissiveTextureEnabledLocation, emissiveTexture ? 1 : 0);
            api.Uniform4f(_materialColorLocation, material.Color.X, material.Color.Y, material.Color.Z, material.Color.W);
            api.Uniform4f(_materialFlagsLocation, baseTexture ? 1 : 0, normalTexture ? 1 : 0, specularTexture ? 1 : 0, material.Fullbright ? 1 : 0);
            api.Uniform1f(_glowLocation, material.Glow);
            var pbrSpecular = material.Metallic * (1 - material.Roughness * 0.75f);
            var placeholderSpecular = Math.Max(Math.Max(material.SpecularStrength, pbrSpecular), material.Shiny / 3f * 0.35f);
            api.Uniform4f(_specularLocation, material.SpecularColor.X, material.SpecularColor.Y, material.SpecularColor.Z, placeholderSpecular);
            api.Uniform3f(_emissiveLocation, material.EmissiveColor.X, material.EmissiveColor.Y, material.EmissiveColor.Z);
            api.Uniform1f(_alphaCutoffLocation, material.AlphaMode == WorldAlphaMode.Mask ? material.AlphaCutoff : 0);
            api.Uniform1i(_renderModeLocation, batch.IsTerrain ? 1 : 0);
            var starts = TerrainValues(batch.TerrainHeightStarts, 0);
            var ranges = TerrainValues(batch.TerrainHeightRanges, 1);
            api.Uniform4f(_terrainHeightStartsLocation, starts.X, starts.Y, starts.Z, starts.W);
            api.Uniform4f(_terrainHeightRangesLocation, ranges.X, ranges.Y, ranges.Z, ranges.W);

            if (material.DoubleSided == true)
            {
                api.Disable(OpenGlApi.CullFaceCapability);
            }
            else
            {
                api.Enable(OpenGlApi.CullFaceCapability);
            }

            if (material.AlphaMode == WorldAlphaMode.Blend)
            {
                api.Enable(OpenGlApi.Blend);
                api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
                api.DepthMask(false);
            }
            else
            {
                api.Disable(OpenGlApi.Blend);
                api.DepthMask(true);
            }

            api.DrawElements(
                OpenGlApi.Triangles,
                batch.IndexCount,
                OpenGlApi.UnsignedInt,
                new IntPtr(batch.StartIndex * sizeof(uint)));
        }

        private static Vector4 TerrainValues(IReadOnlyList<float> values, float fallback)
        {
            return new Vector4(
                values.Count > 0 ? values[0] : fallback,
                values.Count > 1 ? values[1] : fallback,
                values.Count > 2 ? values[2] : fallback,
                values.Count > 3 ? values[3] : fallback);
        }

        private bool BindTexture(OpenGlApi api, int unit, Guid textureId)
        {
            api.ActiveTexture(OpenGlApi.Texture0 + checked((uint)unit));
            if (textureId != Guid.Empty && _gpuTextures.TryGetValue(textureId, out var texture) == true)
            {
                texture.LastAccess = ++_textureAccessSequence;
                api.BindTexture(OpenGlApi.Texture2D, texture.Handle);
                return true;
            }

            api.BindTexture(OpenGlApi.Texture2D, _checkerTexture);
            return false;
        }

        private bool EnsureGpuCapacity(OpenGlApi api, long requiredBytes)
        {
            var activeTextures = ActiveTextureIds();
            while (_gpuTextures.Count >= MaximumGpuTextureCount
                || _gpuTextureBytes + requiredBytes > MaximumGpuTextureBytes)
            {
                if (EvictOldestInactiveTexture(api, activeTextures) == false)
                {
                    return false;
                }
            }

            return true;
        }

        private void TrimGpuTextures(OpenGlApi api)
        {
            var activeTextures = ActiveTextureIds();
            while (_gpuTextures.Count > MaximumGpuTextureCount || _gpuTextureBytes > MaximumGpuTextureBytes)
            {
                if (EvictOldestInactiveTexture(api, activeTextures) == false)
                {
                    return;
                }
            }
        }

        private HashSet<Guid> ActiveTextureIds()
        {
            return _activeMesh?.Batches
                .SelectMany(batch => batch.TerrainTextureIds
                    .Append(batch.Material.TextureId)
                    .Append(batch.Material.NormalTextureId)
                    .Append(batch.Material.SpecularTextureId)
                    .Append(batch.Material.PbrMetallicRoughnessTextureId)
                    .Append(batch.Material.PbrEmissiveTextureId)
                    .Append(batch.Material.OcclusionTextureId))
                .Where(id => id != Guid.Empty)
                .ToHashSet() ?? [];
        }

        private bool EvictOldestInactiveTexture(OpenGlApi api, IReadOnlySet<Guid> activeTextures)
        {
            var oldest = _gpuTextures
                .Where(pair => activeTextures.Contains(pair.Key) == false)
                .OrderBy(pair => pair.Value.LastAccess)
                .FirstOrDefault();
            if (oldest.Equals(default(KeyValuePair<Guid, WorldGpuTexture>)))
            {
                return false;
            }

            var handle = oldest.Value.Handle;
            api.DeleteTextures(1, ref handle);
            _gpuTextures.Remove(oldest.Key);
            _gpuTextureBytes -= oldest.Value.ByteCount;
            return true;
        }

        private void PostRendererReady(string backendName)
        {
            Dispatcher.UIThread.Post(() =>
            {
                _backendName = backendName;
                InitializationError = null;
                FailureDetail = null;
                _lastStatusUpdate = DateTimeOffset.UtcNow;
                StatusText = $"{_backendName} · waiting for scene";
            });
        }

        private void PostRendererFailure(string summary, string detail)
        {
            Dispatcher.UIThread.Post(() =>
            {
                InitializationError = summary;
                FailureDetail = detail;
                StatusText = detail;
            });
        }

        private void RecordMeshBuildFailure(long revision, Exception exception)
        {
            Volatile.Write(ref _meshPreparationError, exception.Message);
            Interlocked.Exchange(ref _meshFailureRevision, revision);
            Trace.TraceError($"3D mesh preparation failed: {exception}");
        }

        private void UpdateStatusText()
        {
            var now = DateTimeOffset.UtcNow;
            var elapsed = now - _lastStatusUpdate;
            if (elapsed < TimeSpan.FromSeconds(1))
            {
                return;
            }

            var frames = Interlocked.Read(ref _renderedFrames);
            var uploads = Interlocked.Read(ref _meshUploads);
            var framesPerSecond = (frames - _lastReportedFrames) / elapsed.TotalSeconds;
            var uploadDelta = uploads - _lastReportedUploads;
            var scene = Scene;
            var camera = Camera;
            var meshStatus = $"{_triangleCount:N0} triangles";
            if (_activeMesh is null)
            {
                var meshError = Volatile.Read(ref _meshPreparationError);
                if (meshError is not null)
                {
                    meshStatus = $"mesh preparation failed: {meshError}";
                }
                else if (scene is null)
                {
                    meshStatus = "waiting for scene";
                }
                else if (camera is null)
                {
                    meshStatus = "waiting for camera";
                }
                else if (Interlocked.CompareExchange(ref _pendingMesh, null, null) is not null)
                {
                    meshStatus = "mesh queued";
                }
                else if (_meshBuild is { IsCompleted: false })
                {
                    meshStatus = "preparing mesh";
                }
                else
                {
                    meshStatus = "waiting for world geometry";
                }
            }

            var batchStatus = _activeMesh is null
                ? string.Empty
                : $" · {_visibleBatchCount}/{_activeMesh.Batches.Count} batches visible";

            _lastReportedFrames = frames;
            _lastReportedUploads = uploads;
            _lastStatusUpdate = now;
            StatusText = $"{_backendName} · {framesPerSecond:0} FPS · {meshStatus}{batchStatus} · {uploadDelta:N0} uploads/s";
        }

        private static void UploadArray<T>(OpenGlApi api, uint target, T[] data) where T : struct
        {
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(data, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                var byteCount = checked(data.Length * System.Runtime.InteropServices.Marshal.SizeOf<T>());
                api.BufferData(target, new IntPtr(byteCount), handle.AddrOfPinnedObject(), OpenGlApi.StaticDraw);
            }
            finally
            {
                handle.Free();
            }
        }

        private void SelectObjectAt(Point pointerPosition)
        {
            var mesh = _activeMesh;
            var camera = Camera?.CaptureView();
            var viewportSize = new Vector2((float)Bounds.Width, (float)Bounds.Height);
            if (mesh is null || camera is null || viewportSize.X <= 0 || viewportSize.Y <= 0)
            {
                SetSelectedObject(null);
                return;
            }

            var viewProjection = CreateViewProjection(camera.Value, viewportSize.X / viewportSize.Y, GetDrawDistance() + 64f);
            var pointer = new Vector2((float)pointerPosition.X, (float)pointerPosition.Y);
            if (WorldMeshPicker.TryCreateRay(pointer, viewportSize, viewProjection, out var ray) == false
                || WorldMeshPicker.TryPick(mesh, ray, out var objectId) == false)
            {
                SetSelectedObject(null);
                return;
            }

            var worldObject = Scene?.Capture().Objects.FirstOrDefault(item => item.Id == objectId);
            SetSelectedObject(worldObject);
        }

        private void SetSelectedObject(WorldSceneObject? worldObject)
        {
            var previousHasSelection = HasSelectedObject;
            _selectedObjectId = worldObject?.Id ?? Guid.Empty;
            SelectedObjectText = worldObject is null
                ? string.Empty
                : $"Selected {worldObject.Shape} (local ID {worldObject.LocalId})";
            RaisePropertyChanged(HasSelectedObjectProperty, previousHasSelection, HasSelectedObject);
        }

        private static Matrix4x4 CreateViewProjection(
            (Vector3 Position, Vector3 Heading, float OrbitYaw, float OrbitPitch, float Distance) camera,
            float aspectRatio,
            float farPlane)
        {
            var cameraPose = WorldCamera.CalculateViewPose(camera);
            var eye = SecondLifeCoordinates.ToRenderPosition(cameraPose.Eye);
            var target = SecondLifeCoordinates.ToRenderPosition(cameraPose.Focus);
            var view = Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, aspectRatio, 0.1f, farPlane);
            return view * projection;
        }

        private static float[] MatrixToOpenGlColumnMajor(Matrix4x4 rowVectorMatrix)
        {
            return
            [
                rowVectorMatrix.M11, rowVectorMatrix.M12, rowVectorMatrix.M13, rowVectorMatrix.M14,
                rowVectorMatrix.M21, rowVectorMatrix.M22, rowVectorMatrix.M23, rowVectorMatrix.M24,
                rowVectorMatrix.M31, rowVectorMatrix.M32, rowVectorMatrix.M33, rowVectorMatrix.M34,
                rowVectorMatrix.M41, rowVectorMatrix.M42, rowVectorMatrix.M43, rowVectorMatrix.M44,
            ];
        }
    }
}
