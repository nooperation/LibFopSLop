using System.Diagnostics;
using System.Numerics;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// The world layer (ultra-lite, not official behaviour): the opaque static world is drawn a slice per frame into a
    /// picture with depth that reaches a little beyond the window, from where the camera is expected to be when it is
    /// done. Every frame then warps the last finished picture to the camera of that frame by its depth and draws what
    /// moves on top. The camera moves at the full frame rate while the static world costs a fraction of itself.
    /// docs/viewer.md, "Ultra-lite mode".
    /// </summary>
    public sealed partial class WorldViewport
    {
        /// <summary>Picture beyond each edge of the window, as a share of its size: what a turning camera uncovers.</summary>
        private const float DefaultWorldLayerMargin = 0.07f;
        private const int DefaultWorldLayerSlices = 4;

        /// <summary>A camera this far from the last picture (metres, cosine) is a cut: the world is drawn whole at once.</summary>
        private const float WorldLayerCutDistance = 3f;
        private const float WorldLayerCutCosine = 0.93f;

        /// <summary>The expected camera is never further ahead than this.</summary>
        private const float WorldLayerMaximumLeadRadians = 0.12f;
        private const float WorldLayerMaximumLeadMetres = 1.5f;

        /// <summary>A moving camera keeps the last picture until it is this far from the picture's own.</summary>
        private const float WorldLayerDriftMetres = 0.06f;
        private const float WorldLayerDriftRadians = 0.04f;
        private const int WorldLayerMostSlices = 12;

        /// <summary>A slice pays for its draw calls as well as for its triangles.</summary>
        private const int WorldLayerDrawWeight = 300;

        private bool? _worldLayerOverride;
        private bool _worldLayerUnavailable;
        private int _worldLayerSlices = DefaultWorldLayerSlices;
        private float _worldLayerMargin = DefaultWorldLayerMargin;
        private uint _worldLayerProgram;
        private WorldLayerLocations _worldLayerLocations;
        private WorldLayerTarget? _worldLayerFront;
        private WorldLayerTarget? _worldLayerBack;
        private int _worldLayerWidth;
        private int _worldLayerHeight;
        private int _worldLayerMarginX;
        private int _worldLayerMarginY;

        // The picture being drawn: its batches, how far it is, and what it was started for
        private readonly List<DeferredStaticDraw> _worldLayerDraws = [];
        private bool _worldLayerInProgress;
        private int _worldLayerNextDraw;
        private int _worldLayerNextSlice;
        private int _worldLayerPictureSlices = DefaultWorldLayerSlices;
        private long _worldLayerWeight;
        private int _worldLayerRestarts;

        // The latest scan: what is drawn live in every frame. Valid while the static cells are the scanned ones
        private int _worldLayerScannedCells;
        private bool _worldLayerScanValid;

        // The camera of this frame, and the one when the layer last went on
        private WorldCameraPose _worldLayerPose;
        private WorldCameraPose _worldLayerLastPose;
        private bool _worldLayerHasLastPose;
        private bool _worldLayerActive;

        private long _worldLayerFrames;
        private long _worldLayerExactFrames;
        private long _worldLayerPictures;
        private long _worldLayerKeptFrames;
        private bool? _worldLayerKeepOverride;
        private long _worldLayerWholePictures;
        private long _worldLayerSlicesDrawn;
        private long _worldLayerDiscarded;
        private string _worldLayerReason = "off";

        private readonly record struct WorldLayerLocations(int Colour, int Depth, int Warp, int Back, int Scale, NearDepthLocations Near);

        /// <summary>One picture and the camera it was drawn from.</summary>
        private sealed class WorldLayerTarget
        {
            public uint Framebuffer;
            public uint Colour;
            public uint Depth;
            public NearDepthMap? Near;
            public bool Valid;
            public WorldCameraPose Pose;
            public float FieldOfView;
            public float Far;
            public int Cells;
            public int Content;
            public int Environment;
            public int State;
            public long Started;
        }

        /// <summary>On in ultra-lite; setting it holds it on or off in lite mode for a comparison.</summary>
        public bool WorldLayerEnabled
        {
            get => _worldLayerOverride ?? _ultraLite;
            set
            {
                _worldLayerOverride = value;
                _worldLayerUnavailable = false;
                ResetWorldLayer();
                RequestNextFrameRendering();
            }
        }

        /// <summary>Frames one picture is spread over; 1 draws it whole.</summary>
        public int WorldLayerSlices
        {
            get => _worldLayerSlices;
            set => _worldLayerSlices = Math.Clamp(value, 1, 16);
        }

        /// <summary>Diagnostics: no new pictures, to see how well the last one stands in for another camera.</summary>
        public bool WorldLayerFrozen { get; set; }

        /// <summary>Whether a slowly moving camera keeps a picture as long as it will do; off for a comparison.</summary>
        public bool WorldLayerKeep
        {
            get => _worldLayerKeepOverride ?? true;
            set => _worldLayerKeepOverride = value;
        }

        public float WorldLayerMargin
        {
            get => _worldLayerMargin;
            set => _worldLayerMargin = Math.Clamp(value, 0f, 0.25f);
        }

        private bool WorldLayerWanted => WorldLayerEnabled && _worldLayerUnavailable == false && _liteMode && _snapshotFrame == false;

        private object DescribeWorldLayer()
        {
            return new
            {
                enabled = WorldLayerEnabled,
                unavailable = _worldLayerUnavailable,
                active = _worldLayerActive,
                slices = _worldLayerSlices,
                pictureSlices = _worldLayerPictureSlices,
                metres = MathF.Round(_worldLayerMetres, 3),
                keep = WorldLayerKeep,
                keptFrames = _worldLayerKeptFrames,
                margin = _worldLayerMargin,
                width = _worldLayerWidth,
                height = _worldLayerHeight,
                frames = _worldLayerFrames,
                exactFrames = _worldLayerExactFrames,
                pictures = _worldLayerPictures,
                wholePictures = _worldLayerWholePictures,
                slicesDrawn = _worldLayerSlicesDrawn,
                discarded = _worldLayerDiscarded,
                draws = _worldLayerDraws.Count,
                reason = _worldLayerReason,
            };
        }

        private void ResetWorldLayer()
        {
            _worldLayerInProgress = false;
            _worldLayerScanValid = false;
            _worldLayerHasLastPose = false;
            _worldLayerActive = false;
            if (_worldLayerFront is { } front)
            {
                front.Valid = false;
            }
        }

        /// <summary>
        /// Before the main scene pass: draws this frame's slice and says whether the pass can take the static world from
        /// the last finished picture. Leaves the scene target bound and the main camera's uniforms set. When the frame before was one in
        /// between, that one has drawn the slice, and this only makes sure that the picture still does.
        /// </summary>
        private bool AdvanceWorldLayer(
            OpenGlApi api,
            WorldCameraPose pose,
            float aspect,
            float drawDistance,
            Matrix4x4 viewProjection,
            Vector3 eye,
            int framebuffer,
            int width,
            int height)
        {
            var advancedBefore = _worldLayerAdvancedBetween && _betweenThisFrame == false;
            _worldLayerAdvancedBetween = false;
            _worldLayerActive = false;
            _worldLayerPose = pose;
            if (WorldLayerWanted == false)
            {
                _worldLayerReason = "off";
                return false;
            }

            if (_wireframeFrame
                || QualityLevel > 0
                || _staticMeshUsesCells == false
                || _opaqueStaticExperiment != 0
                || framebuffer == 0
                || framebuffer != checked((int)_sceneFramebuffer))
            {
                _worldLayerReason = "not in this mode";
                ResetWorldLayer();
                return false;
            }

            if (EnsureWorldLayer(api, width, height) == false)
            {
                _worldLayerUnavailable = true;
                _worldLayerReason = "not supported";
                DiagnosticsHub.Record("renderer", "The world layer cannot be used on this graphics driver.");
                BindMainScene(api, viewProjection, eye, framebuffer, width, height);
                return false;
            }

            TakeGaps(api);
            var far = WorldSkyline.FarPlane(drawDistance);
            var cells = HashStaticCells();
            var content = HashStillWorldContent();
            var environment = HashCode.Combine(_environmentLightDirection, _environmentLightColor, _environmentLighting);
            var state = HashCode.Combine(_debugView, EffectiveLiteShading, _underwater, _waterEnabled, _transparentFaceSortEnabled, EffectiveLiteDetail, _litePixelCull);
            var front = _worldLayerFront!;
            var cut = front.Valid == false
                || front.State != state
                || front.FieldOfView != _currentFieldOfView
                || front.Far != far
                || Vector3.DistanceSquared(front.Pose.Eye, pose.Eye) > WorldLayerCutDistance * WorldLayerCutDistance
                || Vector3.Dot(ViewDirection(front.Pose), ViewDirection(pose)) < WorldLayerCutCosine;
            if (advancedBefore && cut == false && _worldLayerScanValid && cells == _worldLayerScannedCells)
            {
                _worldLayerActive = true;
                return true;
            }

            if (_worldLayerInProgress && (cut || cells != _worldLayerScannedCells))
            {
                // Its batches may be gone, or it would be finished for a place the camera has left
                _worldLayerInProgress = false;
                _worldLayerDiscarded++;
                _worldLayerRestarts++;
            }

            if (WorldLayerFrozen && front.Valid && cells == _worldLayerScannedCells)
            {
                _worldLayerReason = "frozen";
            }
            else if (_worldLayerInProgress == false)
            {
                var still = SamePose(front.Pose, pose);
                var (plannedSlices, leadFrames) = PlanWorldLayerPicture(pose);
                var kept = still == false && KeepsWorldLayerPicture(front, pose, plannedSlices);
                if (kept)
                {
                    _worldLayerKeptFrames++;
                }

                var age = Stopwatch.GetElapsedTime(front.Started).TotalSeconds;
                var reason = cut ? "camera cut"
                    : cells != front.Cells || _worldLayerScanValid == false || cells != _worldLayerScannedCells ? "geometry changed"
                    : still == false && kept == false ? "camera moves"
                    : content != front.Content && age >= StillWorldContentSeconds ? "lights or textures changed"
                    : environment != front.Environment && age >= StillWorldEnvironmentSeconds ? "daylight changed"
                    : age >= StillWorldMaximumSeconds ? "due"
                    : null;
                _worldLayerReason = reason ?? (still ? "still" : "covers the view");
                if (reason is not null)
                {
                    var back = _worldLayerBack!;
                    var slices = cut || _worldLayerRestarts > 2 ? 1 : plannedSlices;
                    _worldLayerPictureSlices = slices;
                    back.Pose = cut ? pose : ExpectedPose(pose, slices == plannedSlices ? leadFrames : slices * 1.5f);
                    back.FieldOfView = _currentFieldOfView;
                    back.Far = far;
                    back.Cells = cells;
                    back.Content = content;
                    back.Environment = environment;
                    back.State = state;
                    back.Started = Stopwatch.GetTimestamp();
                    BeginWorldLayer(api, back, aspect, width, height, cells);
                    if (slices == 1)
                    {
                        DrawWorldLayerSlice(api, back, aspect, width, height, whole: true);
                        _worldLayerWholePictures++;
                    }
                }
            }
            else
            {
                DrawWorldLayerSlice(api, _worldLayerBack!, aspect, width, height, whole: false);
            }

            _worldLayerLastPose = pose;
            _worldLayerHasLastPose = true;
            _worldLayerAdvancedBetween = _betweenThisFrame;
            BindMainScene(api, viewProjection, eye, framebuffer, width, height);
            _worldLayerActive = _worldLayerFront!.Valid;
            return _worldLayerActive;
        }

        private static bool SamePose(in WorldCameraPose left, in WorldCameraPose right)
        {
            return Vector3.DistanceSquared(left.Eye, right.Eye) <= 0.0005f * 0.0005f
                && Vector3.DistanceSquared(ViewDirection(left), ViewDirection(right)) <= 0.00002f * 0.00002f
                && Vector3.DistanceSquared(left.Up, right.Up) <= 0.00002f * 0.00002f;
        }

        private static Vector3 ViewDirection(in WorldCameraPose pose)
        {
            return Vector3.Normalize(pose.Focus - pose.Eye);
        }

        /// <summary>Where the camera will be in so many frames if it goes on as in the last one.</summary>
        private WorldCameraPose ExpectedPose(in WorldCameraPose pose, float frames)
        {
            return _worldLayerHasLastPose ? WorldLayerMath.Lead(_worldLayerLastPose, pose, frames, WorldLayerMaximumLeadMetres, WorldLayerMaximumLeadRadians) : pose;
        }

        /// <summary>The frames for the next picture and how far ahead its camera is, by how fast the camera is.</summary>
        private (int Slices, float LeadFrames) PlanWorldLayerPicture(in WorldCameraPose pose)
        {
            if (WorldLayerKeep == false || _worldLayerSlices == 1 || _worldLayerHasLastPose == false)
            {
                return (_worldLayerSlices, _worldLayerSlices * 1.5f);
            }

            var fewest = WorldLayerMath.SlicesFor(Vector3.Distance(_worldLayerLastPose.Eye, pose.Eye), NearDepthSearch ? _worldLayerMetres : float.MaxValue, _worldLayerSlices);
            if (fewest == 1)
            {
                return (1, 0f);
            }

            return WorldLayerMath.PlanPicture(
                WorldLayerMath.Drift(_worldLayerLastPose, pose, WorldLayerDriftMetres, WorldLayerDriftRadians), fewest, WorldLayerMostSlices);
        }

        /// <summary>
        /// Whether the last picture still does for a moving camera until a new one could be ready. A camera that has come to
        /// rest gets one of its own.
        /// </summary>
        private bool KeepsWorldLayerPicture(WorldLayerTarget front, in WorldCameraPose pose, int slices)
        {
            return WorldLayerKeep
                && _worldLayerHasLastPose
                && SamePose(_worldLayerLastPose, pose) == false
                && WorldLayerMath.Drift(front.Pose, pose, WorldLayerDriftMetres, WorldLayerDriftRadians) < 1f
                && WorldLayerMath.Drift(front.Pose, ExpectedPose(pose, slices), WorldLayerDriftMetres, WorldLayerDriftRadians) < 1f;
        }

        private Matrix4x4 WorldLayerViewProjection(WorldLayerTarget target, float aspect, Vector3 origin, int width, int height)
        {
            var pose = target.Pose;
            var moved = pose with { Eye = pose.Eye - origin, Focus = pose.Focus - origin };
            return CreateViewProjection(moved, aspect, target.Far, target.FieldOfView)
                * Matrix4x4.CreateScale(width / (float)_worldLayerWidth, height / (float)_worldLayerHeight, 1f);
        }

        /// <summary>First slice: collects the batches seen from the layer's camera and lays down their depth.</summary>
        private void BeginWorldLayer(OpenGlApi api, WorldLayerTarget target, float aspect, int width, int height, int cells)
        {
            var viewProjection = WorldLayerViewProjection(target, aspect, Vector3.Zero, width, height);
            var eye = SecondLifeCoordinates.ToRenderPosition(target.Pose.Eye);
            var forward = SecondLifeCoordinates.ToRenderPosition(target.Pose.Focus) - eye;
            PrepareWorldLayerBetween(api, viewProjection, eye, width, height);
            BindMainScene(api, viewProjection, eye, checked((int)target.Framebuffer), _worldLayerWidth, _worldLayerHeight);
            api.DepthMask(true);
            RestoreSceneColorMask(api);
            api.Clear(OpenGlApi.ColorBufferBit | OpenGlApi.DepthBufferBit);
            _worldLayerDraws.Clear();
            DrawSceneBatches(
                api,
                eye,
                forward,
                viewProjection,
                WorldFrustum.FromViewProjection(viewProjection),
                mainView: true,
                mainFramebuffer: checked((int)target.Framebuffer),
                mainWidth: width,
                mainHeight: height,
                staticScanOnly: true);
            _worldLayerScannedCells = cells;
            _worldLayerScanValid = true;
            _worldLayerInProgress = true;
            _worldLayerNextDraw = 0;
            _worldLayerNextSlice = 1;
            _worldLayerWeight = 0;
            foreach (var draw in _worldLayerDraws)
            {
                _worldLayerWeight += WorldLayerWeight(draw);
            }

            DrawStaticOpaqueDraws(
                api, _worldLayerDraws, 0, _worldLayerDraws.Count, viewProjection, eye, GetDrawDistance(), mainView: true, depthPrepass: true, colour: false);
            _worldLayerSlicesDrawn++;
        }

        private static long WorldLayerWeight(in DeferredStaticDraw draw)
        {
            return WorldLayerDrawWeight + (draw.Batch.IndexCount / 3);
        }

        private void DrawWorldLayerSlice(OpenGlApi api, WorldLayerTarget target, float aspect, int width, int height, bool whole)
        {
            var viewProjection = WorldLayerViewProjection(target, aspect, Vector3.Zero, width, height);
            var eye = SecondLifeCoordinates.ToRenderPosition(target.Pose.Eye);
            PrepareWorldLayerBetween(api, viewProjection, eye, width, height);
            BindMainScene(api, viewProjection, eye, checked((int)target.Framebuffer), _worldLayerWidth, _worldLayerHeight);
            ResetScenePassState(api);
            InvalidateMaterialTextureBindings();
            var end = _worldLayerDraws.Count;
            // Planned over many frames, but the camera got faster: the picture on show no longer does, so hurry
            var slices = _worldLayerPictureSlices > _worldLayerSlices
                && WorldLayerMath.Drift(_worldLayerFront!.Pose, _worldLayerLastPose, WorldLayerDriftMetres, WorldLayerDriftRadians) > 1.25f
                    ? _worldLayerSlices
                    : _worldLayerPictureSlices;
            if (whole == false && _worldLayerNextSlice < _worldLayerPictureSlices - 1)
            {
                var share = _worldLayerWeight / Math.Max(1, slices - 1);
                end = _worldLayerNextDraw;
                for (var weight = 0L; end < _worldLayerDraws.Count && weight < share; end++)
                {
                    weight += WorldLayerWeight(_worldLayerDraws[end]);
                }
            }

            if (end > _worldLayerNextDraw)
            {
                DrawStaticOpaqueDraws(
                    api, _worldLayerDraws, _worldLayerNextDraw, end - _worldLayerNextDraw, viewProjection, eye, GetDrawDistance(), mainView: true, depthPrepass: false);
            }

            _worldLayerSlicesDrawn++;
            _worldLayerNextDraw = end;
            _worldLayerNextSlice++;
            if (end < _worldLayerDraws.Count)
            {
                return;
            }

            _worldLayerInProgress = false;
            _worldLayerRestarts = 0;
            _worldLayerPictures++;
            target.Near = BuildNearDepth(api, target.Near, target.Depth, _worldLayerWidth, _worldLayerHeight, readsGaps: true);
            target.Valid = true;
            (_worldLayerFront, _worldLayerBack) = (_worldLayerBack, _worldLayerFront);
        }

        /// <summary>The world program with one camera, drawing into one target.</summary>
        private void BindMainScene(OpenGlApi api, Matrix4x4 viewProjection, Vector3 eye, int framebuffer, int width, int height)
        {
            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
            api.Viewport(0, 0, width, height);
            api.UseProgram(_program);
            api.UniformMatrix4fv(_viewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.Uniform3f(_cameraPositionLocation, eye.X, eye.Y, eye.Z);
        }

        /// <summary>What the scan of the static cells found beside the opaque batches (called at the end of the scan).</summary>
        private void KeepWorldLayerScan(List<DeferredStaticDraw> draws, List<TransparentEntry> transparent, bool hasWater, bool exclusionSeen, int count)
        {
            SplitStillWorldAnimated(draws);
            SortStaticOpaqueDraws(draws, mainView: true);
            _worldLayerDraws.AddRange(draws);
            _stillWorldTransparent.Clear();
            _stillWorldTransparent.AddRange(transparent);
            _stillWorldBlendCandidates.Clear();
            _stillWorldBlendCandidates.AddRange(_staticBlendCandidates);
            _stillWorldHasWater = hasWater;
            _stillWorldExclusionSeen = exclusionSeen;
            _stillWorldCount = count;
            _stillWorldValid = false;
        }

        /// <summary>Puts the last finished picture into the scene target as the current camera sees it.</summary>
        private void CompositeWorldLayer(OpenGlApi api, WorldCameraPose pose, float aspect, int framebuffer, int width, int height)
        {
            var front = _worldLayerFront!;
            _worldLayerFrames++;
            if (SamePose(front.Pose, pose))
            {
                // The middle of the picture is the window, pixel for pixel
                _worldLayerExactFrames++;
                api.BindFramebuffer(OpenGlApi.ReadFramebuffer, front.Framebuffer);
                api.BindFramebuffer(OpenGlApi.DrawFramebuffer, checked((uint)framebuffer));
                api.BlitFramebuffer!(
                    _worldLayerMarginX, _worldLayerMarginY, _worldLayerMarginX + width, _worldLayerMarginY + height, 0, 0, width, height,
                    OpenGlApi.ColorBufferBit | OpenGlApi.DepthBufferBit,
                    (uint)OpenGlApi.Nearest);
                api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
                return;
            }

            // Both cameras relative to the picture's own: far from the region's corner the inverse would lose its last digits
            var from = WorldLayerViewProjection(front, aspect, front.Pose.Eye, width, height);
            var to = CreateViewProjection(
                pose with { Eye = pose.Eye - front.Pose.Eye, Focus = pose.Focus - front.Pose.Eye }, aspect, front.Far, front.FieldOfView);
            Matrix4x4.Invert(from, out var fromInverse);
            Matrix4x4.Invert(to, out var toInverse);
            api.UseProgram(_worldLayerProgram);
            api.BindVertexArray(_skyVertexArray);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.Always);
            api.DepthMask(true);
            api.Disable(OpenGlApi.Blend);
            SetCullFace(api, false);
            api.ActiveTexture(OpenGlApi.Texture0 + 1);
            api.BindTexture(OpenGlApi.Texture2D, front.Depth);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, front.Colour);
            api.Uniform1i(_worldLayerLocations.Colour, 0);
            api.Uniform1i(_worldLayerLocations.Depth, 1);
            api.UniformMatrix4fv(_worldLayerLocations.Warp, 1, false, MatrixToOpenGlColumnMajor(fromInverse * to));
            api.UniformMatrix4fv(_worldLayerLocations.Back, 1, false, MatrixToOpenGlColumnMajor(toInverse * from));
            api.Uniform2f(_worldLayerLocations.Scale, width / (float)_worldLayerWidth, height / (float)_worldLayerHeight);
            SetNearDepthSearch(
                api, _worldLayerLocations.Near, front.Near, front.Depth, 2, _worldLayerWidth, _worldLayerHeight, Vector3.Distance(front.Pose.Eye, pose.Eye), 3);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
            api.UseProgram(_program);
            SetCullFace(api, true);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            InvalidateMaterialTextureBindings();
            InvalidateBlendStateCache();
        }

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetWorldLayerShaderSources(GlProfileType profileType)
        {
            // For each pixel the place in the picture is searched whose surface the new camera sees there: start as if
            // everything were at the far plane (right for a turning camera), then correct by the error that the depth
            // found there leaves. Where the camera moved, the same from the nearest thing around (NearDepthSearchSource).
            return BuildDofVariants(profileType, """
                uniform sampler2D uColour;
                uniform highp sampler2D uDepth;
                uniform highp mat4 uWarp;
                uniform highp mat4 uBack;
                uniform vec2 uScale;
                in vec2 vUv;
                out vec4 outputColor;
                """ + "\n" + NearDepthSearchSource + "\n" + """
                void main()
                {
                    highp vec3 found = search(uWarp, uBack, vUv * 2.0 - 1.0, uScale);
                    highp vec4 seen = uWarp * vec4(found.xy, found.z * 2.0 - 1.0, 1.0);
                    outputColor = vec4(colourAt(found), 1.0);
                    gl_FragDepth = found.z >= 1.0 ? 1.0 : clamp(seen.z / max(seen.w, 0.05) * 0.5 + 0.5, 0.0, 1.0);
                }
                """);
        }

        private bool EnsureWorldLayer(OpenGlApi api, int width, int height)
        {
            var marginX = (int)MathF.Ceiling(width * _worldLayerMargin);
            var marginY = (int)MathF.Ceiling(height * _worldLayerMargin);
            var fullWidth = width + (2 * marginX);
            var fullHeight = height + (2 * marginY);
            if (_worldLayerFront is not null && _worldLayerWidth == fullWidth && _worldLayerHeight == fullHeight
                && _worldLayerMarginX == marginX && _worldLayerHdr == _hdrSceneActive)
            {
                return true;
            }

            DeleteWorldLayerTargets(api);
            if (api.BlitFramebuffer is null || api.GenFramebuffers is null || api.FramebufferTexture2D is null || api.CheckFramebufferStatus is null
                || _skyVertexArray == 0 || EnsureWorldLayerProgram(api) == false)
            {
                return false;
            }

            _worldLayerWidth = fullWidth;
            _worldLayerHeight = fullHeight;
            _worldLayerMarginX = marginX;
            _worldLayerMarginY = marginY;
            _worldLayerHdr = _hdrSceneActive;
            _worldLayerFront = CreateWorldLayerTarget(api);
            _worldLayerBack = CreateWorldLayerTarget(api);
            if (_worldLayerFront is null || _worldLayerBack is null)
            {
                DeleteWorldLayerTargets(api);
                return false;
            }

            return true;
        }

        private bool _worldLayerHdr;

        private WorldLayerTarget? CreateWorldLayerTarget(OpenGlApi api)
        {
            var target = new WorldLayerTarget
            {
                Colour = _worldLayerHdr
                    ? CreateStillWorldTexture(api, OpenGlApi.Rgba16F, OpenGlApi.Rgba, OpenGlApi.HalfFloat, _worldLayerWidth, _worldLayerHeight)
                    : CreateStillWorldTexture(api, OpenGlApi.Rgba, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, _worldLayerWidth, _worldLayerHeight),
            };
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            target.Depth = CreateStillWorldTexture(
                api, (int)OpenGlApi.DepthComponent24, OpenGlApi.DepthComponent, OpenGlApi.UnsignedInt, _worldLayerWidth, _worldLayerHeight);
            InvalidateMaterialTextureBindings();
            api.GenFramebuffers!(1, out target.Framebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, target.Framebuffer);
            api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, target.Colour, 0);
            api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.DepthAttachment, OpenGlApi.Texture2D, target.Depth, 0);
            if (api.CheckFramebufferStatus!(OpenGlApi.Framebuffer) == OpenGlApi.FramebufferComplete)
            {
                return target;
            }

            DeleteWorldLayerTarget(api, target);
            return null;
        }

        private bool EnsureWorldLayerProgram(OpenGlApi api)
        {
            if (_worldLayerProgram != 0)
            {
                return true;
            }

            foreach (var sources in GetWorldLayerShaderSources(_glProfileType))
            {
                try
                {
                    _worldLayerProgram = CreateLinkedProgram(api, sources.VertexShader, sources.FragmentShader);
                    _worldLayerLocations = new WorldLayerLocations(
                        api.GetUniformLocation(_worldLayerProgram, "uColour"),
                        api.GetUniformLocation(_worldLayerProgram, "uDepth"),
                        api.GetUniformLocation(_worldLayerProgram, "uWarp"),
                        api.GetUniformLocation(_worldLayerProgram, "uBack"),
                        api.GetUniformLocation(_worldLayerProgram, "uScale"),
                        NearDepthLocations.Get(api, _worldLayerProgram));
                    return true;
                }
                catch (NotSupportedException exception)
                {
                    Trace.TraceWarning($"World layer shader unavailable ({sources.Name}): {exception.Message}");
                }
            }

            return false;
        }

        private void DeleteWorldLayerTargets(OpenGlApi api)
        {
            if (_worldLayerFront is { } front)
            {
                DeleteWorldLayerTarget(api, front);
            }

            if (_worldLayerBack is { } back)
            {
                DeleteWorldLayerTarget(api, back);
            }

            ForgetWorldLayerTargets();
        }

        private static void DeleteWorldLayerTarget(OpenGlApi api, WorldLayerTarget target)
        {
            if (target.Framebuffer != 0)
            {
                api.DeleteFramebuffers?.Invoke(1, ref target.Framebuffer);
            }

            if (target.Colour != 0)
            {
                api.DeleteTextures(1, ref target.Colour);
            }

            if (target.Depth != 0)
            {
                api.DeleteTextures(1, ref target.Depth);
            }

            if (target.Near is { } near)
            {
                DeleteNearDepth(api, near);
                target.Near = null;
            }
        }

        private void DeleteWorldLayerResources(OpenGlApi api)
        {
            DeleteWorldLayerTargets(api);
            if (_worldLayerProgram != 0)
            {
                api.DeleteProgram(_worldLayerProgram);
                _worldLayerProgram = 0;
            }
        }

        private void ForgetWorldLayerTargets()
        {
            _worldLayerFront = null;
            _worldLayerBack = null;
            _worldLayerWidth = 0;
            _worldLayerHeight = 0;
            _worldLayerDraws.Clear();
            ResetWorldLayer();
        }

        /// <summary>After the graphics context was lost, and everything in it.</summary>
        private void ForgetWorldLayerResources()
        {
            ForgetWorldLayerTargets();
            _worldLayerProgram = 0;
            _worldLayerUnavailable = false;
        }
    }
}
