using System.Diagnostics;
using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Pictures for a film (<see cref="FilmRecorder"/>): the finished frame is scaled into a target of the film's size and read
    /// into a pixel-pack buffer, which is mapped some frames later, when the graphics card is done with it. The render thread
    /// waits for nothing. Without a recorder nothing is allocated.
    /// </summary>
    public sealed partial class WorldViewport
    {
        private const int FilmBufferCount = 4;

        /// <summary>As with the appearance hints: mapping sooner blocks on ANGLE even with a signalled fence.</summary>
        private const int FilmReadbackFrames = 3;

        private readonly FilmReadback[] _filmReadbacks = [.. Enumerable.Range(0, FilmBufferCount).Select(static _ => new FilmReadback())];
        private FilmRecorder? _film;
        private FilmRecorder? _filmOfTarget;
        private uint _filmTexture;
        private uint _filmFramebuffer;
        private float _filmMilliseconds;
        private float _filmSlowestMilliseconds;

        private sealed class FilmReadback
        {
            public uint Buffer;
            public IntPtr Fence;
            public int Frames;
            public bool IsWaiting;
            public TimeSpan Time;
        }

        /// <summary>The film the frames go to, or null.</summary>
        public FilmRecorder? Film
        {
            get => Volatile.Read(ref _film);
            set
            {
                Volatile.Write(ref _film, value);
                RequestNextFrameRendering();
            }
        }

        /// <summary>What filming costs the render thread, in milliseconds a frame (diagnostics).</summary>
        public (float Last, float Slowest) FilmCost => (_filmMilliseconds, _filmSlowestMilliseconds);

        /// <summary>True when the graphics driver has what filming needs.</summary>
        public bool CanFilm => _api is { BlitFramebuffer: not null, ReadPixels: not null, MapBufferRange: not null, UnmapBuffer: not null, GenFramebuffers: not null };

        /// <summary>Render thread, after the world is complete (<paramref name="hasInterface"/> false) and again after name tags and HUDs.</summary>
        private void CaptureFilmFrame(OpenGlApi api, int framebuffer, int width, int height, bool hasInterface)
        {
            var film = Film;
            if (_snapshotFrame || (film is null && _filmOfTarget is null) || (film is not null && film.Options.WithInterface != hasInterface))
            {
                return;
            }

            var started = Stopwatch.GetTimestamp();
            if (ReferenceEquals(film, _filmOfTarget) == false)
            {
                FreeFilmTarget(api);
                _filmSlowestMilliseconds = 0;
                if (film is null || CanFilm == false || CreateFilmTarget(api, film) == false)
                {
                    api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
                    return;
                }
            }

            CollectFilmPictures(api, film!);
            var now = film!.Elapsed;
            var free = Array.Find(_filmReadbacks, static readback => readback.IsWaiting == false);
            if (free is not null && film.TakesPictureNow(now))
            {
                ReadFilmPicture(api, film, free, now, framebuffer, width, height);
            }

            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
            api.Viewport(0, 0, width, height);
            _filmMilliseconds = (float)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            _filmSlowestMilliseconds = Math.Max(_filmSlowestMilliseconds, _filmMilliseconds);
        }

        private bool CreateFilmTarget(OpenGlApi api, FilmRecorder film)
        {
            var (width, height) = (film.Options.Width, film.Options.Height);
            api.GenTextures(1, out _filmTexture);
            api.BindTexture(OpenGlApi.Texture2D, _filmTexture);
            api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, width, height, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
            api.BindTexture(OpenGlApi.Texture2D, 0);
            api.GenFramebuffers!(1, out _filmFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _filmFramebuffer);
            api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _filmTexture, 0);
            _filmOfTarget = film;
            if (api.CheckFramebufferStatus!(OpenGlApi.Framebuffer) != OpenGlApi.FramebufferComplete)
            {
                Trace.TraceWarning($"The film target of {width} x {height} is incomplete.");
                return false;
            }

            foreach (var readback in _filmReadbacks)
            {
                api.GenBuffers(1, out readback.Buffer);
                api.BindBuffer(OpenGlApi.PixelPackBuffer, readback.Buffer);
                api.BufferData(OpenGlApi.PixelPackBuffer, new IntPtr(width * height * 4), IntPtr.Zero, OpenGlApi.StreamRead);
            }

            api.BindBuffer(OpenGlApi.PixelPackBuffer, 0);
            return true;
        }

        private void ReadFilmPicture(OpenGlApi api, FilmRecorder film, FilmReadback readback, TimeSpan now, int framebuffer, int width, int height)
        {
            var (filmWidth, filmHeight) = (film.Options.Width, film.Options.Height);
            // The view may have changed its shape since the film began: the whole of it stays in the picture
            var scale = Math.Min(filmWidth / (double)width, filmHeight / (double)height);
            var shownWidth = Math.Min(filmWidth, (int)Math.Round(width * scale));
            var shownHeight = Math.Min(filmHeight, (int)Math.Round(height * scale));
            var left = (filmWidth - shownWidth) / 2;
            var bottom = (filmHeight - shownHeight) / 2;
            api.Disable(OpenGlApi.ScissorTest);
            if (left > 1 || bottom > 1)
            {
                api.BindFramebuffer(OpenGlApi.Framebuffer, _filmFramebuffer);
                api.ClearColor(0, 0, 0, 1);
                api.Clear(OpenGlApi.ColorBufferBit);
            }

            api.BindFramebuffer(OpenGlApi.ReadFramebuffer, checked((uint)framebuffer));
            api.BindFramebuffer(OpenGlApi.DrawFramebuffer, _filmFramebuffer);
            api.BlitFramebuffer!(0, 0, width, height, left, bottom, left + shownWidth, bottom + shownHeight, OpenGlApi.ColorBufferBit, checked((uint)OpenGlApi.Linear));
            api.BindFramebuffer(OpenGlApi.Framebuffer, _filmFramebuffer);
            api.PixelStorei?.Invoke(OpenGlApi.PackAlignment, 1);
            api.BindBuffer(OpenGlApi.PixelPackBuffer, readback.Buffer);
            api.ReadPixels!(0, 0, filmWidth, filmHeight, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, IntPtr.Zero);
            api.BindBuffer(OpenGlApi.PixelPackBuffer, 0);
            readback.Fence = api.FenceSync?.Invoke(OpenGlApi.SyncGpuCommandsComplete, 0) ?? IntPtr.Zero;
            readback.Frames = 0;
            readback.Time = now;
            readback.IsWaiting = true;
        }

        /// <summary>Hands over the pictures that have arrived, the oldest first.</summary>
        private void CollectFilmPictures(OpenGlApi api, FilmRecorder film)
        {
            foreach (var readback in _filmReadbacks)
            {
                readback.Frames++;
            }

            while (_filmReadbacks.Where(static readback => readback.IsWaiting).MinBy(static readback => readback.Time) is { } oldest && HasArrived(api, oldest))
            {
                DeleteFilmFence(api, oldest);
                oldest.IsWaiting = false;
                var length = film.Options.Width * film.Options.Height * 4;
                api.BindBuffer(OpenGlApi.PixelPackBuffer, oldest.Buffer);
                var mapped = api.MapBufferRange!(OpenGlApi.PixelPackBuffer, IntPtr.Zero, new IntPtr(length), OpenGlApi.MapReadBit);
                if (mapped != IntPtr.Zero)
                {
                    var picture = film.RentPicture();
                    Marshal.Copy(mapped, picture, 0, length);
                    api.UnmapBuffer!(OpenGlApi.PixelPackBuffer);
                    film.AddPicture(picture, oldest.Time);
                }

                api.BindBuffer(OpenGlApi.PixelPackBuffer, 0);
            }
        }

        private static bool HasArrived(OpenGlApi api, FilmReadback readback)
        {
            const int MostFrames = 30;
            if (readback.Frames < FilmReadbackFrames)
            {
                return false;
            }

            if (readback.Fence == IntPtr.Zero || api.ClientWaitSync is not { } wait || readback.Frames >= MostFrames)
            {
                return true;
            }

            return wait(readback.Fence, 0, 0) is OpenGlApi.AlreadySignaled or OpenGlApi.ConditionSatisfied;
        }

        private void FreeFilmTarget(OpenGlApi api)
        {
            foreach (var readback in _filmReadbacks)
            {
                DeleteFilmFence(api, readback);
                readback.IsWaiting = false;
                if (readback.Buffer != 0)
                {
                    api.DeleteBuffers(1, ref readback.Buffer);
                    readback.Buffer = 0;
                }
            }

            if (_filmFramebuffer != 0)
            {
                api.DeleteFramebuffers!(1, ref _filmFramebuffer);
                _filmFramebuffer = 0;
            }

            if (_filmTexture != 0)
            {
                api.DeleteTextures(1, ref _filmTexture);
                _filmTexture = 0;
            }

            _filmOfTarget = null;
        }

        private static void DeleteFilmFence(OpenGlApi api, FilmReadback readback)
        {
            if (readback.Fence != IntPtr.Zero)
            {
                api.DeleteSync?.Invoke(readback.Fence);
                readback.Fence = IntPtr.Zero;
            }
        }

        /// <summary>The context is gone, and its objects with it.</summary>
        private void ForgetFilmTarget()
        {
            foreach (var readback in _filmReadbacks)
            {
                readback.Buffer = 0;
                readback.Fence = IntPtr.Zero;
                readback.IsWaiting = false;
            }

            _filmFramebuffer = 0;
            _filmTexture = 0;
            _filmOfTarget = null;
        }
    }
}
