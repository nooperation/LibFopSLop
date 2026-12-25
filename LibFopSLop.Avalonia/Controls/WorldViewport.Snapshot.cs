using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>What a snapshot renders: the output size and whether UI overlays and HUD attachments are included.</summary>
    public sealed record WorldSnapshotOptions(int Width, int Height, bool IncludeInterface = false, bool IncludeHud = false, bool HideAvatars = false);

    /// <summary>A 360° picture, and the compass direction of its middle.</summary>
    public sealed record WorldPanorama(WorldViewportCapture Image, double CompassDegrees);

    /// <summary>
    /// File > Snapshot (llfloatersnapshot.cpp, LLViewerWindow::rawSnapshot at llviewerwindow.cpp:5274). The render callback
    /// draws one extra frame through the normal frame code into an offscreen RGBA8 + depth target at the requested
    /// size, reads it back and then renders the presented frame as usual. Like the official defaults, name tags,
    /// hover text, beacons and other interface overlays (RenderUIInSnapshot 0) and HUD attachments
    /// (RenderHUDInSnapshot 0) are left out unless asked for. Like the official deferred path (rawSnapshot reallocates
    /// its screen buffers at the image size when it fits GL_MAX_TEXTURE_SIZE, llviewerwindow.cpp:5340-5375), every size
    /// up to <see cref="MaximumSnapshotSize"/> is one pass; the scene targets grow for that frame only. A context that
    /// runs out of GPU memory reports GL_OUT_OF_MEMORY as an error instead of returning a partial image.
    /// Nothing is allocated or rendered when no snapshot is pending.
    /// </summary>
    public sealed partial class WorldViewport
    {
        /// <summary>Largest snapshot side (MAX_SNAPSHOT_IMAGE_SIZE, llviewerwindow.h:152).</summary>
        public const int SnapshotSizeLimit = 7680;

        private const uint GlOutOfMemory = 0x0505;

        private const uint MaxTextureSizeParameter = 0x0D33;

        private SnapshotRequest? _pendingSnapshot;
        private bool _snapshotFrame;
        private int _snapshotOutputWidth;
        private int _snapshotOutputHeight;
        private bool _snapshotIncludeInterface;
        private bool _snapshotIncludeHud;
        // 360CaptureHideAvatars, also for flat pictures
        private bool _snapshotHideAvatars;
        // The camera of this snapshot frame instead of the live one
        private (WorldCameraPose Pose, float FieldOfView)? _snapshotCamera;
        private int _maximumSnapshotSize = SnapshotSizeLimit;

        /// <summary>The largest side this context can snapshot (the GL texture limit, capped at <see cref="SnapshotSizeLimit"/>).</summary>
        public int MaximumSnapshotSize => _maximumSnapshotSize;

        private sealed class SnapshotRequest(WorldSnapshotOptions options, IReadOnlyList<(WorldCameraPose Pose, float FieldOfView)?> cameras)
        {
            public WorldSnapshotOptions Options { get; } = options;

            /// <summary>One picture each, all of the same moment. Null is the live camera.</summary>
            public IReadOnlyList<(WorldCameraPose Pose, float FieldOfView)?> Cameras { get; } = cameras;

            public TaskCompletionSource<IReadOnlyList<WorldViewportCapture>?> Completion { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        /// <summary>
        /// Renders one frame at <paramref name="options"/>' size into an offscreen target and returns its pixels
        /// (RGBA, bottom-up). Must be called on the UI thread.
        /// </summary>
        public async Task<WorldViewportCapture?> CaptureSnapshotAsync(
            WorldSnapshotOptions options,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(options);
            var pictures = await CapturePicturesAsync(new SnapshotRequest(options, [null]), timeout, cancellationToken).ConfigureAwait(false);
            return pictures?[0];
        }

        /// <summary>
        /// Renders everything around the camera into one equirectangular image, twice as wide as high, whose middle is where the
        /// camera looks (LLFloater360Capture::capture360Images). Must be called on the UI thread.
        /// </summary>
        public async Task<WorldPanorama?> CapturePanoramaAsync(int width, TimeSpan timeout, bool hideAvatars = false, CancellationToken cancellationToken = default)
        {
            EnsureUiThread();
            if (Camera is not { } camera)
            {
                return null;
            }

            var pose = camera.CapturePose();
            var direction = pose.Focus - pose.Eye;
            var heading = MathF.Atan2(direction.Y, direction.X);
            // Shadows are placed around the focus, so it keeps its distance
            var distance = Math.Max(direction.Length(), 1f);
            var side = Math.Min(PanoramaComposer.SidePixels(width), MaximumSnapshotSize);
            var fieldOfView = PanoramaComposer.FieldOfView(side);
            var cameras = PanoramaComposer.Sides(heading)
                .Select(view => ((WorldCameraPose, float)?)(new WorldCameraPose(pose.Eye, pose.Eye + (view.Look * distance)) { Up = view.Up }, fieldOfView))
                .ToArray();
            var pictures = await CapturePicturesAsync(new SnapshotRequest(new WorldSnapshotOptions(side, side, HideAvatars: hideAvatars), cameras), timeout, cancellationToken).ConfigureAwait(false);
            return pictures is null
                ? null
                : new WorldPanorama(
                    await Task.Run(() => PanoramaComposer.Compose(pictures, width), cancellationToken).ConfigureAwait(false),
                    PanoramaComposer.CompassDegrees(heading));
        }

        private async Task<IReadOnlyList<WorldViewportCapture>?> CapturePicturesAsync(
            SnapshotRequest request,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            EnsureUiThread();
            var previous = Interlocked.Exchange(ref _pendingSnapshot, request);
            previous?.Completion.TrySetResult(null);
            RequestNextFrameRendering();
            try
            {
                return await request.Completion.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                Interlocked.CompareExchange(ref _pendingSnapshot, null, request);
                return null;
            }
        }

        /// <summary>Render thread, before the presented frame: renders a pending snapshot into its own target.</summary>
        private void RenderPendingSnapshot(GlInterface gl)
        {
            var request = Interlocked.Exchange(ref _pendingSnapshot, null);
            if (request is null)
            {
                return;
            }

            var api = _api;
            if (api is null || InitializationError is not null)
            {
                request.Completion.TrySetResult(null);
                return;
            }

            if (api.ReadPixels is null || api.SupportsProbeCapture == false)
            {
                request.Completion.TrySetException(new NotSupportedException("The OpenGL context cannot render offscreen snapshots."));
                return;
            }

            if (api.GetIntegerv is { } getIntegerv)
            {
                getIntegerv(MaxTextureSizeParameter, out var maxTextureSize);
                if (maxTextureSize > 0)
                {
                    _maximumSnapshotSize = Math.Min(SnapshotSizeLimit, maxTextureSize);
                }
            }

            var width = Math.Clamp(request.Options.Width, 16, _maximumSnapshotSize);
            var height = Math.Clamp(request.Options.Height, 16, _maximumSnapshotSize);
            uint colorTexture = 0;
            uint depthTexture = 0;
            uint framebuffer = 0;
            var started = Stopwatch.GetTimestamp();
            if (api.GetError is { } drain)
            {
                // GetError returns the oldest queued error; clear what earlier frames left so the checks below see ours.
                for (var guard = 0; guard < 16 && drain() != 0; guard++)
                {
                }
            }

            try
            {
                api.GenTextures(1, out colorTexture);
                api.BindTexture(OpenGlApi.Texture2D, colorTexture);
                api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, width, height, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, IntPtr.Zero);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
                api.GenTextures(1, out depthTexture);
                api.BindTexture(OpenGlApi.Texture2D, depthTexture);
                api.TexImage2D(OpenGlApi.Texture2D, 0, (int)OpenGlApi.DepthComponent24, width, height, 0, OpenGlApi.DepthComponent, OpenGlApi.UnsignedInt, IntPtr.Zero);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
                api.BindTexture(OpenGlApi.Texture2D, 0);
                api.GenFramebuffers!(1, out framebuffer);
                api.BindFramebuffer(OpenGlApi.Framebuffer, framebuffer);
                api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, colorTexture, 0);
                api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.DepthAttachment, OpenGlApi.Texture2D, depthTexture, 0);
                var status = api.CheckFramebufferStatus!(OpenGlApi.Framebuffer);
                if (status != OpenGlApi.FramebufferComplete)
                {
                    request.Completion.TrySetException(new InvalidOperationException($"Snapshot target incomplete: framebuffer status 0x{status:x}."));
                    return;
                }

                if (api.GetError is { } getError && getError() == GlOutOfMemory)
                {
                    request.Completion.TrySetException(new InvalidOperationException($"Not enough GPU memory for a {width} × {height} snapshot."));
                    return;
                }

                void Render((WorldCameraPose Pose, float FieldOfView)? camera)
                {
                    _snapshotFrame = true;
                    _snapshotOutputWidth = width;
                    _snapshotOutputHeight = height;
                    _snapshotIncludeInterface = request.Options.IncludeInterface;
                    _snapshotIncludeHud = request.Options.IncludeHud;
                    _snapshotHideAvatars = request.Options.HideAvatars;
                    _snapshotCamera = camera;
                    try
                    {
                        OnOpenGlRenderCore(gl, checked((int)framebuffer));
                    }
                    finally
                    {
                        _snapshotFrame = false;
                        _snapshotHideAvatars = false;
                        _snapshotCamera = null;
                    }
                }

                if (request.Options.HideAvatars)
                {
                    // Shadow maps are kept between frames and one or two are redrawn in each: these frames replace all of
                    // them, so that no shadow of an avatar is left
                    Array.Clear(_shadowCascadeCaptured);
                    Array.Fill(_shadowCascadeDirty, true);
                    for (var frame = 0; frame < _shadowCascadeDirty.Length; frame++)
                    {
                        Render(request.Cameras[0]);
                    }
                }

                var pictures = new List<WorldViewportCapture>(request.Cameras.Count);
                foreach (var camera in request.Cameras)
                {
                    Render(camera);
                    pictures.Add(new WorldViewportCapture(width, height, ReadSnapshotPixels(api, framebuffer, width, height)) { Frame = Interlocked.Read(ref _renderedFrames) });
                }

                if (api.GetError is { } readError && readError() == GlOutOfMemory)
                {
                    request.Completion.TrySetException(new InvalidOperationException($"Ran out of GPU memory rendering a {width} × {height} snapshot."));
                    return;
                }

                _lastSnapshotMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                request.Completion.TrySetResult(pictures);
            }
            catch (Exception exception)
            {
                request.Completion.TrySetException(exception);
            }
            finally
            {
                if (request.Options.HideAvatars)
                {
                    _shadowNeedsDynamicCapture = true;
                }

                if (framebuffer != 0)
                {
                    api.DeleteFramebuffers!(1, ref framebuffer);
                }

                if (colorTexture != 0)
                {
                    api.DeleteTextures(1, ref colorTexture);
                }

                if (depthTexture != 0)
                {
                    api.DeleteTextures(1, ref depthTexture);
                }
            }
        }

        private static byte[] ReadSnapshotPixels(OpenGlApi api, uint framebuffer, int width, int height)
        {
            api.PixelStorei?.Invoke(OpenGlApi.PackAlignment, 1);
            api.BindFramebuffer(OpenGlApi.Framebuffer, framebuffer);
            var pixels = GC.AllocateUninitializedArray<byte>(checked(width * height * 4));
            var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                api.ReadPixels!(0, 0, width, height, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, handle.AddrOfPinnedObject());
                return pixels;
            }
            finally
            {
                handle.Free();
            }
        }

        private double _lastSnapshotMilliseconds;

        /// <summary>Diagnostics: render-thread time of the last snapshot (offscreen frame and readback).</summary>
        internal double LastSnapshotMilliseconds => _lastSnapshotMilliseconds;
    }
}
