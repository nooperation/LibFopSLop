using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// The still world (lite mode, not official behaviour): while the camera does not move, the opaque static world
    /// (land, buildings, trees) is drawn once and kept with its depth; the following frames copy it back and draw only
    /// what moves on top. The picture is the same. docs/viewer.md, "Lite mode", "The still world".
    /// </summary>
    public sealed partial class WorldViewport
    {
        /// <summary>A kept picture is drawn anew after this time whatever happened, which mends anything not watched.</summary>
        private const double StillWorldMaximumSeconds = 1.0;

        /// <summary>Lights and arriving textures: seconds between two new pictures while they keep changing.</summary>
        private const double StillWorldContentSeconds = 0.1;

        /// <summary>Sun, moon and sky light change all the time under a day cycle, in steps nobody sees.</summary>
        private const double StillWorldEnvironmentSeconds = 0.5;

        /// <summary>Frames the camera has to stand before the first picture is kept: a copy costs time as well.</summary>
        private const int StillWorldSettleFrames = 2;

        private bool _stillWorldEnabled = true;
        private bool _stillWorldSupported = true;
        private uint _stillWorldFramebuffer;
        private uint _stillWorldColor;
        private uint _stillWorldDepth;
        private int _stillWorldWidth;
        private int _stillWorldHeight;
        private bool _stillWorldHdr;
        private bool _stillWorldValid;
        private bool _stillWorldCaptureDue;
        private bool _stillWorldRestored;
        private int _stillWorldSteadyFrames;
        private long _stillWorldCaptured;
        private StillWorldView _stillWorldView;
        private StillWorldView _stillWorldCapturedView;
        private int _stillWorldContent;
        private int _stillWorldEnvironment;
        private int _stillWorldTextureSerial;

        // What the scan of the static cells found beside the opaque batches, for the frames that skip it
        private readonly List<TransparentEntry> _stillWorldTransparent = [];
        private readonly List<StaticBlendCandidate> _stillWorldBlendCandidates = [];
        private readonly List<DeferredStaticDraw> _stillWorldAnimated = [];
        private bool _stillWorldHasWater;
        private bool _stillWorldExclusionSeen;
        private int _stillWorldCount;

        private long _stillWorldFrames;
        private long _stillWorldCaptures;
        private long _stillWorldFullFrames;
        private string _stillWorldRefusal = "not drawn yet";

        /// <summary>Everything a kept picture depends on at once: any difference means a new picture in this frame.</summary>
        private readonly record struct StillWorldView(
            Vector3 Eye,
            Vector3 Forward,
            Vector3 Up,
            float FieldOfView,
            int Width,
            int Height,
            float DrawDistance,
            float MinimumPixelRadius,
            int Cells,
            int DebugState)
        {
            // Under a fiftieth of a pixel at 1,000 px of focal length
            private const float EyeTolerance = 0.0005f;
            private const float DirectionToleranceSquared = 0.00002f * 0.00002f;

            public bool Matches(in StillWorldView other)
            {
                return Width == other.Width
                    && Height == other.Height
                    && Cells == other.Cells
                    && DebugState == other.DebugState
                    && FieldOfView == other.FieldOfView
                    && DrawDistance == other.DrawDistance
                    && MinimumPixelRadius == other.MinimumPixelRadius
                    && Vector3.DistanceSquared(Eye, other.Eye) <= EyeTolerance * EyeTolerance
                    && Vector3.DistanceSquared(Forward, other.Forward) <= DirectionToleranceSquared
                    && Vector3.DistanceSquared(Up, other.Up) <= DirectionToleranceSquared;
            }
        }

        /// <summary>Diagnostics A/B: false draws the whole world every frame, as outside lite mode.</summary>
        public bool StillWorldEnabled
        {
            get => _stillWorldEnabled;
            set
            {
                _stillWorldEnabled = value;
                _stillWorldValid = false;
                RequestNextFrameRendering();
            }
        }

        /// <summary>
        /// The picture is copied from and to the scene target, which a full-resolution lite frame does without. It is asked
        /// for once the camera stands, so that a moving camera does not pay for it. Not with tone mapping on, which only a
        /// scene target shows: the colours would change whenever the camera stops.
        /// </summary>
        private bool StillWorldWantsTarget => WorldLayerWanted
            || (_liteMode && _stillWorldEnabled && _stillWorldSupported
                && _snapshotFrame == false && _hdrTonemapRequested == false && _stillWorldSteadyFrames > 0);

        private object DescribeStillWorld()
        {
            return new
            {
                enabled = _stillWorldEnabled,
                supported = _stillWorldSupported,
                framesFromPicture = _stillWorldFrames,
                pictures = _stillWorldCaptures,
                framesDrawn = _stillWorldFullFrames,
                lastFrameFromPicture = _stillWorldRestored,
                reason = _stillWorldRefusal,
                animatedBatches = _stillWorldAnimated.Count,
            };
        }

        /// <summary>
        /// Start of the main scene pass: whether this frame can use the kept picture. When it cannot, it also decides
        /// whether the world drawn now is to be kept.
        /// </summary>
        private bool PrepareStillWorld(int framebuffer, int width, int height, Vector3 forward, Vector3 eye, float drawDistance, float minimumPixelRadius)
        {
            _stillWorldCaptureDue = false;
            _stillWorldRestored = false;
            if (_liteMode == false
                || _stillWorldEnabled == false
                || _stillWorldSupported == false
                || _snapshotFrame
                || _wireframeFrame
                || QualityLevel > 0
                || _staticMeshUsesCells == false
                || _opaqueStaticExperiment != 0)
            {
                _stillWorldValid = false;
                _stillWorldSteadyFrames = 0;
                _stillWorldRefusal = "not in this mode";
                _stillWorldFullFrames++;
                return false;
            }

            var view = new StillWorldView(
                eye,
                Vector3.Normalize(forward),
                _lateSkyUp,
                _currentFieldOfView,
                width,
                height,
                drawDistance,
                minimumPixelRadius,
                HashStaticCells(),
                HashCode.Combine(_debugView, EffectiveLiteShading, _underwater, _waterEnabled, _transparentFaceSortEnabled, _sceneFramebuffer, _hdrSceneActive));
            // Against the kept view, not the last frame's: a slow drift must not add up
            var reference = _stillWorldValid ? _stillWorldCapturedView : _stillWorldView;
            var steady = view.Matches(reference);
            _stillWorldSteadyFrames = steady ? _stillWorldSteadyFrames + 1 : 0;
            if (steady == false)
            {
                _stillWorldValid = false;
                _stillWorldView = view;
                _stillWorldRefusal = view.Cells != reference.Cells ? "geometry changed" : "camera moved";
                _stillWorldFullFrames++;
                return false;
            }

            if (framebuffer == 0 || framebuffer != checked((int)_sceneFramebuffer))
            {
                // At full resolution the world is drawn straight into the window; the next frame has a target
                // (StillWorldWantsTarget)
                _stillWorldValid = false;
                _stillWorldView = view;
                _stillWorldRefusal = "no scene target";
                _stillWorldFullFrames++;
                return false;
            }

            var content = HashStillWorldContent();
            var environment = HashCode.Combine(_environmentLightDirection, _environmentLightColor, _environmentLighting);
            if (_stillWorldValid)
            {
                var age = Stopwatch.GetElapsedTime(_stillWorldCaptured).TotalSeconds;
                var allowed = content != _stillWorldContent ? StillWorldContentSeconds
                    : environment != _stillWorldEnvironment ? StillWorldEnvironmentSeconds
                    : StillWorldMaximumSeconds;
                if (age < allowed)
                {
                    _stillWorldRestored = true;
                    _stillWorldFrames++;
                    _stillWorldRefusal = string.Empty;
                    return true;
                }

                _stillWorldRefusal = content != _stillWorldContent ? "lights or textures changed"
                    : environment != _stillWorldEnvironment ? "daylight changed"
                    : "due";
            }
            else
            {
                _stillWorldRefusal = "camera just stopped";
            }

            _stillWorldFullFrames++;
            _stillWorldValid = false;
            if (_stillWorldSteadyFrames >= StillWorldSettleFrames)
            {
                _stillWorldCaptureDue = true;
                _stillWorldView = view;
                _stillWorldContent = content;
                _stillWorldEnvironment = environment;
            }

            return false;
        }

        /// <summary>The cells and their batch lists by identity: a cell that is replaced, patched or moved is a new object.</summary>
        private int HashStaticCells()
        {
            var hash = 17;
            foreach (var cell in _gpuStaticCells)
            {
                hash = unchecked((hash * 31) + RuntimeHelpers.GetHashCode(cell));
                hash = unchecked((hash * 31) + RuntimeHelpers.GetHashCode(cell.Batches));
            }

            return hash;
        }

        private int HashStillWorldContent()
        {
            var hash = new HashCode();
            hash.Add(_stillWorldTextureSerial);
            hash.Add(_colorsActive ? TextureColors.Shared.Serial : 0);
            foreach (var light in _framePointLights)
            {
                hash.Add(light.Position);
                hash.Add(light.Color);
                hash.Add(light.Radius);
            }

            foreach (var light in _frameSpotLights)
            {
                hash.Add(light.Position);
                hash.Add(light.Color);
                hash.Add(light.Direction);
            }

            return hash.ToHashCode();
        }

        /// <summary>
        /// Takes the batches whose texture moves out of the list of the kept picture; they are drawn after it in every
        /// frame.
        /// </summary>
        private void SplitStillWorldAnimated(List<DeferredStaticDraw> draws)
        {
            _stillWorldAnimated.Clear();
            var kept = 0;
            for (var index = 0; index < draws.Count; index++)
            {
                var draw = draws[index];
                if (draw.Batch.Material.TextureAnimation is not null)
                {
                    _stillWorldAnimated.Add(draw);
                    continue;
                }

                draws[kept++] = draw;
            }

            draws.RemoveRange(kept, draws.Count - kept);
        }

        private void CaptureStillWorld(
            OpenGlApi api,
            int framebuffer,
            int width,
            int height,
            List<TransparentEntry> transparent,
            bool hasWater,
            bool exclusionSeen,
            int count)
        {
            _stillWorldCaptureDue = false;
            if (EnsureStillWorldTarget(api, width, height) == false)
            {
                _stillWorldSupported = false;
                return;
            }

            CopyStillWorld(api, checked((uint)framebuffer), _stillWorldFramebuffer, checked((uint)framebuffer), width, height);
            _stillWorldTransparent.Clear();
            _stillWorldTransparent.AddRange(transparent);
            _stillWorldBlendCandidates.Clear();
            _stillWorldBlendCandidates.AddRange(_staticBlendCandidates);
            _stillWorldHasWater = hasWater;
            _stillWorldExclusionSeen = exclusionSeen;
            _stillWorldCount = count;
            _stillWorldCapturedView = _stillWorldView;
            _stillWorldCaptured = Stopwatch.GetTimestamp();
            _stillWorldValid = true;
            _stillWorldCaptures++;
        }

        private void RestoreStillWorld(OpenGlApi api, int framebuffer, int width, int height)
        {
            CopyStillWorld(api, _stillWorldFramebuffer, checked((uint)framebuffer), checked((uint)framebuffer), width, height);
        }

        private static void CopyStillWorld(OpenGlApi api, uint source, uint destination, uint bound, int width, int height)
        {
            api.BindFramebuffer(OpenGlApi.ReadFramebuffer, source);
            api.BindFramebuffer(OpenGlApi.DrawFramebuffer, destination);
            api.BlitFramebuffer!(
                0, 0, width, height, 0, 0, width, height,
                OpenGlApi.ColorBufferBit | OpenGlApi.DepthBufferBit,
                (uint)OpenGlApi.Nearest);
            api.BindFramebuffer(OpenGlApi.Framebuffer, bound);
        }

        private bool EnsureStillWorldTarget(OpenGlApi api, int width, int height)
        {
            if (_stillWorldFramebuffer != 0 && _stillWorldWidth == width && _stillWorldHeight == height
                && _stillWorldHdr == _hdrSceneActive)
            {
                return true;
            }

            DeleteStillWorldTarget(api);
            if (api.BlitFramebuffer is null || api.GenFramebuffers is null || api.FramebufferTexture2D is null || api.CheckFramebufferStatus is null)
            {
                return false;
            }

            // The formats of the scene target (CreateSceneTarget): a depth copy needs the same one on both sides
            _stillWorldHdr = _hdrSceneActive;
            _stillWorldColor = _stillWorldHdr
                ? CreateStillWorldTexture(api, OpenGlApi.Rgba16F, OpenGlApi.Rgba, OpenGlApi.HalfFloat, width, height)
                : CreateStillWorldTexture(api, OpenGlApi.Rgba, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, width, height);
            _stillWorldDepth = CreateStillWorldTexture(
                api, (int)OpenGlApi.DepthComponent24, OpenGlApi.DepthComponent, OpenGlApi.UnsignedInt, width, height);
            api.GenFramebuffers(1, out _stillWorldFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _stillWorldFramebuffer);
            api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _stillWorldColor, 0);
            api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.DepthAttachment, OpenGlApi.Texture2D, _stillWorldDepth, 0);
            var complete = api.CheckFramebufferStatus(OpenGlApi.Framebuffer) == OpenGlApi.FramebufferComplete;
            api.BindFramebuffer(OpenGlApi.Framebuffer, _sceneFramebuffer);
            InvalidateMaterialTextureBindings();
            if (complete == false)
            {
                DeleteStillWorldTarget(api);
                return false;
            }

            _stillWorldWidth = width;
            _stillWorldHeight = height;
            return true;
        }

        private static uint CreateStillWorldTexture(OpenGlApi api, int internalFormat, uint format, uint type, int width, int height)
        {
            api.ActiveTexture(OpenGlApi.Texture0);
            api.GenTextures(1, out var texture);
            api.BindTexture(OpenGlApi.Texture2D, texture);
            api.TexImage2D(OpenGlApi.Texture2D, 0, internalFormat, width, height, 0, format, type, IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            return texture;
        }

        private void DeleteStillWorldTarget(OpenGlApi api)
        {
            if (_stillWorldFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _stillWorldFramebuffer);
            }

            if (_stillWorldColor != 0)
            {
                api.DeleteTextures(1, ref _stillWorldColor);
            }

            if (_stillWorldDepth != 0)
            {
                api.DeleteTextures(1, ref _stillWorldDepth);
            }

            ForgetStillWorldTarget();
        }

        private void ForgetStillWorldTarget()
        {
            _stillWorldFramebuffer = 0;
            _stillWorldColor = 0;
            _stillWorldDepth = 0;
            _stillWorldWidth = 0;
            _stillWorldHeight = 0;
            _stillWorldValid = false;
            _stillWorldSupported = true;
            _stillWorldTransparent.Clear();
            _stillWorldBlendCandidates.Clear();
            _stillWorldAnimated.Clear();
        }
    }
}
