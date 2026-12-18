using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.OpenGL;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>What a snapshot renders: the output size and whether UI overlays and HUD attachments are included.</summary>
    public sealed record WorldSnapshotOptions(int Width, int Height, bool IncludeInterface = false, bool IncludeHud = false);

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
        private int _maximumSnapshotSize = SnapshotSizeLimit;

        /// <summary>The largest side this context can snapshot (the GL texture limit, capped at <see cref="SnapshotSizeLimit"/>).</summary>
        public int MaximumSnapshotSize => _maximumSnapshotSize;

        private sealed class SnapshotRequest(WorldSnapshotOptions options)
        {
            public WorldSnapshotOptions Options { get; } = options;

            public TaskCompletionSource<WorldViewportCapture?> Completion { get; } =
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
            EnsureUiThread();
            var request = new SnapshotRequest(options);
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

                _snapshotFrame = true;
                _snapshotOutputWidth = width;
                _snapshotOutputHeight = height;
                _snapshotIncludeInterface = request.Options.IncludeInterface;
                _snapshotIncludeHud = request.Options.IncludeHud;
                try
                {
                    OnOpenGlRenderCore(gl, checked((int)framebuffer));
                }
                finally
                {
                    _snapshotFrame = false;
                }

                api.PixelStorei?.Invoke(OpenGlApi.PackAlignment, 1);
                api.BindFramebuffer(OpenGlApi.Framebuffer, framebuffer);
                var pixels = GC.AllocateUninitializedArray<byte>(checked(width * height * 4));
                var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                try
                {
                    api.ReadPixels(0, 0, width, height, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, handle.AddrOfPinnedObject());
                }
                finally
                {
                    handle.Free();
                }

                if (api.GetError is { } readError && readError() == GlOutOfMemory)
                {
                    request.Completion.TrySetException(new InvalidOperationException($"Ran out of GPU memory rendering a {width} × {height} snapshot."));
                    return;
                }

                _lastSnapshotMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                request.Completion.TrySetResult(new WorldViewportCapture(width, height, pixels) { Frame = Interlocked.Read(ref _renderedFrames) });
            }
            catch (Exception exception)
            {
                request.Completion.TrySetException(exception);
            }
            finally
            {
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

        private double _lastSnapshotMilliseconds;

        /// <summary>Diagnostics: render-thread time of the last snapshot (offscreen frame and readback).</summary>
        internal double LastSnapshotMilliseconds => _lastSnapshotMilliseconds;
    }
}
