using System.IO;
using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Diagnostics (<c>frameBurst</c>): every frame shown, one after the other, as pictures. A single capture asks for a frame that draws the world,
    /// so it can show neither a frame in between nor what changes from one frame to the next, which is what flickers. Reading the pixels
    /// makes the frames slow; a camera sweep goes on meanwhile as at the frame rate asked for.
    /// </summary>
    public sealed partial class WorldViewport
    {
        private const int MostBurstFrames = 60;
        private readonly List<(WorldViewportCapture Picture, bool IsBetween)> _burst = [];
        private int _burstRemaining;
        private float _burstStep = 1f / 60f;
        private string _burstFolder = string.Empty;

        /// <summary>Writes the next frames to a folder as <c>00w.png</c> (whole) or <c>01b.png</c> (in between).</summary>
        public void StartFrameBurst(int frames, string folder, float framesPerSecond = 60f)
        {
            EnsureUiThread();
            _burst.Clear();
            _burstStep = 1f / Math.Clamp(framesPerSecond, 1f, 240f);
            _burstFolder = Path.GetFullPath(folder);
            _burstRemaining = Math.Clamp(frames, 1, MostBurstFrames);
            // From the start of a sweep, so that two bursts show the same places
            _cameraSweepElapsed = 0f;
            RequestNextFrameRendering();
        }

        private float SweepSeconds(float frameSeconds) => _burstRemaining > 0 ? _burstStep : frameSeconds;

        private void RecordBurstFrame(OpenGlApi api, int framebuffer, int width, int height)
        {
            if (_burstRemaining == 0 || _snapshotFrame || api.ReadPixels is null)
            {
                return;
            }

            var pixels = new byte[checked(width * height * 4)];
            var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                api.PixelStorei?.Invoke(OpenGlApi.PackAlignment, 1);
                api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
                api.ReadPixels(0, 0, width, height, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, handle.AddrOfPinnedObject());
            }
            finally
            {
                handle.Free();
            }

            _burst.Add((new WorldViewportCapture(width, height, pixels), _betweenThisFrame));
            if (--_burstRemaining > 0)
            {
                return;
            }

            var frames = _burst.ToArray();
            var folder = _burstFolder;
            _burst.Clear();
            _ = Task.Run(() => WriteBurst(frames, folder));
        }

        private static void WriteBurst((WorldViewportCapture Picture, bool IsBetween)[] frames, string folder)
        {
            try
            {
                Directory.CreateDirectory(folder);
                for (var index = 0; index < frames.Length; index++)
                {
                    var (picture, isBetween) = frames[index];
                    File.WriteAllBytes(
                        Path.Combine(folder, $"{index:00}{(isBetween ? 'b' : 'w')}.png"),
                        PngEncoder.EncodeRgbaBottomUp(picture.Width, picture.Height, picture.RgbaPixelsBottomUp));
                }

                DiagnosticsHub.Record("renderer", "Frame burst written.", new { frames = frames.Length, folder });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                DiagnosticsHub.Record("renderer", "Frame burst not written.", new { error = exception.Message });
            }
        }
    }
}
