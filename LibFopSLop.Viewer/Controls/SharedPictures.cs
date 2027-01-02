using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.OpenGL;
using Avalonia.Rendering.Composition;
using Avalonia.Skia;
using LibFopSLop.Avalonia.Services;
using SkiaSharp;

namespace LibFopSLop.Avalonia.Controls;

/// <summary>
/// <see cref="LentPictures"/> for phones: the window's context shares its objects with ours, so it draws our textures as they are.
/// Fences tell each side when the graphics chip is done with a texture on the other, so that neither thread has to wait for it.
/// </summary>
internal sealed class SharedPictures : IGlPictures
{
    private const int MostTextures = 4;
    private const int Texture2D = 0x0DE1;
    private const int TextureBinding2D = 0x8069;
    private const int Rgba = 0x1908;
    private const int Rgba8 = 0x8058;
    private const int UnsignedByte = 0x1401;
    private const int MinFilter = 0x2801;
    private const int MagFilter = 0x2800;
    private const int WrapS = 0x2802;
    private const int WrapT = 0x2803;
    private const int Linear = 0x2601;
    private const int ClampToEdge = 0x812F;
    /// <summary>How long a picture may take before the next one is drawn all the same, in nanoseconds.</summary>
    private const ulong LongestWait = 250_000_000;

    /// <summary>How long the window's thread gets to let go of the textures before they are deleted.</summary>
    private static readonly TimeSpan s_closingTime = TimeSpan.FromMilliseconds(500);

    private readonly ICompositionGlContext _context;
    private readonly Fences _fences;
    private readonly CompositionCustomVisual _visual;
    private readonly Handler _handler;
    private readonly List<Picture> _pictures = [];
    private readonly List<Picture> _outgrown = [];
    private Picture? _current;
    private long _turn;
    // The end of the last picture. One may be under way while the next is prepared, not more: the window would lag behind the finger
    private IntPtr _underWay;

    private SharedPictures(ICompositionGlContext context, Fences fences)
    {
        _context = context;
        _fences = fences;
        _handler = new Handler(context.GlContext, fences);
        _visual = context.Compositor.CreateCustomVisual(_handler);
    }

    private sealed class Picture(int texture, PixelSize size) : LentPictures.Turn
    {
        // Fences, zero when there is nothing to wait for. Whoever takes one out deletes it.
        private IntPtr _drawn;
        private IntPtr _read;

        public int Texture { get; } = texture;

        public PixelSize Size { get; } = size;

        /// <summary>Set by us: the picture is finished.</summary>
        public IntPtr ExchangeDrawn(IntPtr fence) => Interlocked.Exchange(ref _drawn, fence);

        /// <summary>Set by the window's thread: it has read the picture for the last time.</summary>
        public IntPtr ExchangeRead(IntPtr fence) => Interlocked.Exchange(ref _read, fence);
    }

    /// <summary>Tells the window's thread to forget a picture, or all of them.</summary>
    private sealed record Retired(Picture? Picture, TaskCompletionSource? Done = null);

    /// <summary>The functions are the same for every context.</summary>
    private sealed class Fences(OpenGlApi.GlFenceSync fence, OpenGlApi.GlClientWaitSync wait, Fences.GlWaitSync queueWait, OpenGlApi.GlDeleteSync delete)
    {
        private const uint GpuCommandsComplete = 0x9117;
        private const uint FlushCommands = 1;
        private const ulong Ignored = ulong.MaxValue;

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        public delegate void GlWaitSync(IntPtr sync, uint flags, ulong timeout);

        public static Fences? TryLoad(GlInterface gl)
        {
            return Load<OpenGlApi.GlFenceSync>(gl, "glFenceSync") is { } fence
                && Load<OpenGlApi.GlClientWaitSync>(gl, "glClientWaitSync") is { } wait
                && Load<GlWaitSync>(gl, "glWaitSync") is { } queueWait
                && Load<OpenGlApi.GlDeleteSync>(gl, "glDeleteSync") is { } delete
                    ? new Fences(fence, wait, queueWait, delete)
                    : null;
        }

        private static T? Load<T>(GlInterface gl, string name)
            where T : Delegate
        {
            var address = gl.GetProcAddress(name);
            return address == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(address);
        }

        public IntPtr Create() => fence(GpuCommandsComplete, 0);

        /// <summary>This thread waits, but not for ever.</summary>
        public void WaitAndDelete(IntPtr sync)
        {
            if (sync != IntPtr.Zero)
            {
                _ = wait(sync, FlushCommands, LongestWait);
                delete(sync);
            }
        }

        /// <summary>The graphics chip waits before it goes on with what this thread asks of it next.</summary>
        public void QueueWaitAndDelete(IntPtr sync)
        {
            if (sync != IntPtr.Zero)
            {
                queueWait(sync, 0, Ignored);
                delete(sync);
            }
        }

        public void Delete(IntPtr sync)
        {
            if (sync != IntPtr.Zero)
            {
                delete(sync);
            }
        }
    }

    public string Route => "shared";

    public CompositionVisual Visual => _visual;

    public bool HasFailed => _handler.HasFailed;

    /// <summary>Null elsewhere than on phones, where it has been tried. Our context has to be current.</summary>
    public static SharedPictures? TryCreate(ICompositionGlContext context)
    {
        if (OperatingSystem.IsAndroid() == false)
        {
            return null;
        }

        using (context.GlContext.EnsureCurrent())
        {
            return Fences.TryLoad(context.GlContext.GlInterface) is { } fences ? new SharedPictures(context, fences) : null;
        }
    }

    public (int Texture, int Target) Begin(PixelSize size)
    {
        _fences.WaitAndDelete(_underWay);
        _underWay = IntPtr.Zero;
        for (var index = _pictures.Count - 1; index >= 0; index--)
        {
            if (_pictures[index].Size != size)
            {
                _outgrown.Add(_pictures[index]);
                _pictures.RemoveAt(index);
            }
        }

        for (var index = _outgrown.Count - 1; index >= 0; index--)
        {
            if (_outgrown[index].IsLent == false)
            {
                _visual.SendHandlerMessage(new Retired(_outgrown[index]));
                Delete(_outgrown[index]);
                _outgrown.RemoveAt(index);
            }
        }

        _current = LentPictures.Select(_pictures, MostTextures);
        if (_current is null)
        {
            _current = new Picture(CreateTexture(size), size);
            _pictures.Add(_current);
        }

        _fences.WaitAndDelete(_current.ExchangeRead(IntPtr.Zero));
        return (_current.Texture, Texture2D);
    }

    public void Show()
    {
        if (_current is not { } picture)
        {
            return;
        }

        _current = null;
        _fences.Delete(picture.ExchangeDrawn(_fences.Create()));
        _underWay = _fences.Create();
        // Another context may only wait for a fence that is on its way to the graphics chip
        _context.GlContext.GlInterface.Flush();
        picture.LastDrawn = ++_turn;
        picture.IsLent = true;
        _visual.SendHandlerMessage(picture);
    }

    public void Drop() => _current = null;

    public async ValueTask DisposeAsync()
    {
        Drop();
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _visual.SendHandlerMessage(new Retired(null, closed));
        await Task.WhenAny(closed.Task, Task.Delay(s_closingTime));
        try
        {
            using (_context.GlContext.MakeCurrent())
            {
                _fences.Delete(_underWay);
                foreach (var picture in _pictures.Concat(_outgrown))
                {
                    Delete(picture);
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Gone with their context
        }

        _underWay = IntPtr.Zero;
        _pictures.Clear();
        _outgrown.Clear();
    }

    private int CreateTexture(PixelSize size)
    {
        var gl = _context.GlContext.GlInterface;
        gl.GetIntegerv(TextureBinding2D, out var bound);
        var texture = gl.GenTexture();
        gl.BindTexture(Texture2D, texture);
        gl.TexImage2D(Texture2D, 0, Rgba8, size.Width, size.Height, 0, Rgba, UnsignedByte, IntPtr.Zero);
        gl.TexParameteri(Texture2D, MinFilter, Linear);
        gl.TexParameteri(Texture2D, MagFilter, Linear);
        gl.TexParameteri(Texture2D, WrapS, ClampToEdge);
        gl.TexParameteri(Texture2D, WrapT, ClampToEdge);
        gl.BindTexture(Texture2D, bound);
        return texture;
    }

    private void Delete(Picture picture)
    {
        _fences.Delete(picture.ExchangeDrawn(IntPtr.Zero));
        _fences.Delete(picture.ExchangeRead(IntPtr.Zero));
        _context.GlContext.GlInterface.DeleteTexture(picture.Texture);
    }

    /// <summary>The part on the thread that draws the window.</summary>
    private sealed class Handler(IGlContext drawing, Fences fences) : CompositionCustomVisualHandler
    {
        private readonly Dictionary<Picture, SKImage> _opened = [];
        private readonly List<Picture> _returning = [];
        private Picture? _shown;
        private bool _isShownDrawn;
        private volatile bool _hasFailed;

        public bool HasFailed => _hasFailed;

        public override void OnMessage(object message)
        {
            if (message is Picture picture)
            {
                if (ReferenceEquals(picture, _shown) == false)
                {
                    GiveBack();
                    _shown = picture;
                }

                Invalidate();
            }
            else if (message is Retired { Picture: { } old })
            {
                Close(old);
            }
            else if (message is Retired { Done: var done })
            {
                _shown = null;
                _returning.Clear();
                foreach (var open in _opened.Keys.ToArray())
                {
                    Close(open);
                }

                done?.TrySetResult();
            }
        }

        private void GiveBack()
        {
            if (_shown is not { } last)
            {
                return;
            }

            if (_isShownDrawn)
            {
                // Its last window may still be under way on the graphics chip; a fence can only be set while drawing
                _returning.Add(last);
            }
            else
            {
                last.IsLent = false;
            }

            _isShownDrawn = false;
        }

        public override void OnRender(ImmediateDrawingContext drawingContext)
        {
            if (_shown is not { } picture || _hasFailed)
            {
                return;
            }

            try
            {
                if (LentPictures.FailNext)
                {
                    LentPictures.FailNext = false;
                    throw new InvalidOperationException("Asked to fail.");
                }

                Draw(drawingContext, picture);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Trace.TraceWarning($"The world's picture could not be shown without a copy: {exception}");
                _hasFailed = true;
            }
        }

        private void Draw(ImmediateDrawingContext drawingContext, Picture picture)
        {
            if (drawingContext.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature skia)
            {
                throw new NotSupportedException("The window is not drawn with Skia.");
            }

            using var lease = skia.Lease();
            var graphics = lease.GrContext ?? throw new NotSupportedException("The window is not drawn by the graphics card.");
            if (_opened.TryGetValue(picture, out var image) == false)
            {
                image = Open(lease, graphics, picture);
                _opened.Add(picture, image);
            }

            foreach (var read in _returning)
            {
                fences.Delete(read.ExchangeRead(fences.Create()));
                read.IsLent = false;
            }

            _returning.Clear();
            fences.QueueWaitAndDelete(picture.ExchangeDrawn(IntPtr.Zero));
            FrameWork.Listener?.PictureShown(isNew: _isShownDrawn == false);
            _isShownDrawn = true;
            LentPictures.DrawImage(lease, image, picture.Size, EffectiveSize);
        }

        private SKImage Open(ISkiaSharpApiLease lease, GRContext graphics, Picture picture)
        {
            using (var platform = lease.TryLeasePlatformGraphicsApi())
            {
                if (platform?.Context is not IGlContext window || window.IsSharedWith(drawing) == false)
                {
                    throw new NotSupportedException("The window's graphics context does not share its textures with ours.");
                }
            }

            using var backend = new GRBackendTexture(
                picture.Size.Width, picture.Size.Height, false, new GRGlTextureInfo(Texture2D, (uint)picture.Texture, Rgba8));
            return SKImage.FromTexture(graphics, backend, GRSurfaceOrigin.BottomLeft, SKColorType.Rgba8888, SKAlphaType.Opaque)
                ?? throw new NotSupportedException("Skia does not take the texture.");
        }

        private void Close(Picture picture)
        {
            if (_opened.Remove(picture, out var image))
            {
                image.Dispose();
            }
        }
    }
}
