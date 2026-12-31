using System.Diagnostics;
using Avalonia;
using Avalonia.Media;
using Avalonia.OpenGL;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Avalonia.Skia;
using SkiaSharp;

namespace LibFopSLop.Avalonia.Controls;

/// <summary>
/// Pictures the window is drawn from without a copy. The thread that draws the window opens our texture itself and keeps the last one it was
/// sent until there is a newer one. Three textures are enough: one shown, one on its way, one being drawn. A lock in the texture (the
/// Direct3D keyed mutex, always with key 0) is held only while somebody draws from or into it.
/// </summary>
internal sealed class LentPictures : IGlPictures
{
    private const int MostTextures = 4;
    private readonly ICompositionGlContext _context;
    private readonly IGlContextExternalObjectsFeature _external;
    private readonly CompositionCustomVisual _visual;
    private readonly Handler _handler = new();
    private readonly List<Picture> _pictures = [];
    private readonly List<Picture> _outgrown = [];
    private Picture? _current;
    private long _turn;

    private LentPictures(ICompositionGlContext context, IGlContextExternalObjectsFeature external)
    {
        _context = context;
        _external = external;
        _visual = context.Compositor.CreateCustomVisual(_handler);
    }

    /// <summary>When a texture was last drawn into, and whether the window's thread has it, which gives it back by <see cref="IsLent"/>.</summary>
    internal class Turn
    {
        private volatile bool _isLent;

        public long LastDrawn { get; set; }

        public bool IsLent
        {
            get => _isLent;
            set => _isLent = value;
        }
    }

    private sealed class Picture(IGlExportableExternalImageTexture texture, PixelSize size) : Turn
    {
        public IGlExportableExternalImageTexture Texture { get; } = texture;

        public IPlatformHandle Handle { get; } = texture.GetHandle();

        public PlatformGraphicsExternalImageProperties Properties { get; } = texture.Properties;

        public PixelSize Size { get; } = size;
    }

    /// <summary>Tells the window's thread to close a texture, or all of them.</summary>
    private sealed record Retired(Picture? Picture);

    public string Route => "lent";

    public CompositionVisual Visual => _visual;

    /// <summary>Diagnostics: lets the next picture fail in the window's thread, to see that the framework's way takes over.</summary>
    internal static volatile bool FailNext;

    /// <summary>The window's thread could not draw from our textures.</summary>
    public bool HasFailed => _handler.HasFailed;

    /// <summary>Null where textures are not passed on by a Direct3D handle.</summary>
    public static LentPictures? TryCreate(ICompositionGlContext context)
    {
        const string Handle = KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureGlobalSharedHandle;
        return OperatingSystem.IsWindows()
            && context.GlContext.TryGetFeature(typeof(IGlContextExternalObjectsFeature)) is IGlContextExternalObjectsFeature external
            && external.SupportedExportableExternalImageTypes.Contains(Handle)
            ? new LentPictures(context, external)
            : null;
    }

    public (int Texture, int Target) Begin(PixelSize size)
    {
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
            // The window's thread may not have opened it yet, so not before that is done with it
            if (_outgrown[index].IsLent == false)
            {
                _visual.SendHandlerMessage(new Retired(_outgrown[index]));
                DisposeTexture(_outgrown[index]);
                _outgrown.RemoveAt(index);
            }
        }

        _current = Select(_pictures, MostTextures);
        if (_current is null)
        {
            _current = new Picture(
                _external.CreateImage(
                    KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureGlobalSharedHandle, size, PlatformGraphicsExternalImageFormat.R8G8B8A8UNorm),
                size);
            _pictures.Add(_current);
        }

        _current.Texture.AcquireKeyedMutex(0);
        return (_current.Texture.TextureId, _current.Texture.TextureType);
    }

    /// <summary>
    /// The one that has rested longest. Null asks for another texture; with <paramref name="most"/> of them the window is far behind,
    /// and the oldest is taken from it, which the lock makes safe.
    /// </summary>
    internal static T? Select<T>(List<T> pictures, int most)
        where T : Turn
    {
        return pictures.Where(static picture => picture.IsLent == false).MinBy(static picture => picture.LastDrawn)
            ?? (pictures.Count < most ? null : pictures.MinBy(static picture => picture.LastDrawn));
    }

    public void Show()
    {
        if (_current is not { } picture)
        {
            return;
        }

        _current = null;
        _context.GlContext.GlInterface.Flush();
        picture.Texture.ReleaseKeyedMutex(0);
        picture.LastDrawn = ++_turn;
        picture.IsLent = true;
        _visual.SendHandlerMessage(picture);
    }

    public void Drop()
    {
        _current?.Texture.ReleaseKeyedMutex(0);
        _current = null;
    }

    public ValueTask DisposeAsync()
    {
        Drop();
        _visual.SendHandlerMessage(new Retired(null));
        foreach (var picture in _pictures.Concat(_outgrown))
        {
            DisposeTexture(picture);
        }

        _pictures.Clear();
        _outgrown.Clear();
        return ValueTask.CompletedTask;
    }

    private static void DisposeTexture(Picture picture)
    {
        try
        {
            picture.Texture.Dispose();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Gone with its context
        }
    }

    /// <summary>Draws a picture over the whole control, on the window's thread.</summary>
    internal static void DrawImage(ISkiaSharpApiLease lease, SKImage image, PixelSize pictureSize, Vector size)
    {
        var canvas = lease.SkCanvas;
        var target = canvas.TotalMatrix.MapRect(new SKRect(0, 0, (float)size.X, (float)size.Y));
        var isExact = MathF.Abs(target.Width - pictureSize.Width) < 1f && MathF.Abs(target.Height - pictureSize.Height) < 1f;
        using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(Math.Clamp(lease.CurrentOpacity, 0, 1) * 255)) };
        canvas.DrawImage(
            image,
            new SKRect(0, 0, pictureSize.Width, pictureSize.Height),
            new SKRect(0, 0, (float)size.X, (float)size.Y),
            new SKSamplingOptions(isExact ? SKFilterMode.Nearest : SKFilterMode.Linear),
            paint);
    }

    /// <summary>The part on the thread that draws the window.</summary>
    private sealed class Handler : CompositionCustomVisualHandler
    {
        private readonly Dictionary<Picture, Opened> _opened = [];
        private Picture? _shown;
        private volatile bool _hasFailed;

        public bool HasFailed => _hasFailed;

        private sealed record Opened(IGlContext Context, IGlExternalImageTexture Texture, SKImage Image) : IDisposable
        {
            public void Dispose()
            {
                try
                {
                    using (Context.EnsureCurrent())
                    {
                        Image.Dispose();
                        Texture.Dispose();
                    }
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    // Gone with its context
                }
            }
        }

        public override void OnMessage(object message)
        {
            if (message is Picture picture)
            {
                if (ReferenceEquals(picture, _shown) == false)
                {
                    var last = _shown;
                    _shown = picture;
                    if (last is not null)
                    {
                        last.IsLent = false;
                    }
                }

                Invalidate();
            }
            else if (message is Retired { Picture: { } old })
            {
                Close(old);
            }
            else
            {
                _shown = null;
                foreach (var open in _opened.Keys.ToArray())
                {
                    Close(open);
                }
            }
        }

        public override void OnRender(ImmediateDrawingContext drawingContext)
        {
            if (_shown is not { } picture || _hasFailed)
            {
                return;
            }

            try
            {
                if (FailNext)
                {
                    FailNext = false;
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
            var opened = Open(lease, graphics, picture);
            opened.Texture.AcquireKeyedMutex(0);
            try
            {
                DrawImage(lease, opened.Image, picture.Size, EffectiveSize);
                // The commands must be out before the texture is given up
                lease.SkCanvas.Flush();
                graphics.Flush();
            }
            finally
            {
                opened.Texture.ReleaseKeyedMutex(0);
            }
        }

        private Opened Open(ISkiaSharpApiLease lease, GRContext graphics, Picture picture)
        {
            using var platform = _opened.TryGetValue(picture, out var known) && known.Context.IsLost == false ? null : lease.TryLeasePlatformGraphicsApi();
            if (platform is null)
            {
                return known ?? throw new NotSupportedException("The window's graphics context is out of reach.");
            }

            if (known is not null)
            {
                Close(picture);
            }

            var context = (IGlContext)platform.Context;
            var external = context.TryGetFeature(typeof(IGlContextExternalObjectsFeature)) as IGlContextExternalObjectsFeature
                ?? throw new NotSupportedException("The window's graphics context cannot open textures.");
            var texture = external.ImportImage(picture.Handle, picture.Properties);
            using var backend = new GRBackendTexture(
                picture.Size.Width, picture.Size.Height, false, new GRGlTextureInfo((uint)texture.TextureType, (uint)texture.TextureId, (uint)texture.InternalFormat));
            var origin = picture.Properties.TopLeftOrigin ? GRSurfaceOrigin.TopLeft : GRSurfaceOrigin.BottomLeft;
            if (SKImage.FromTexture(graphics, backend, origin, SKColorType.Rgba8888, SKAlphaType.Opaque) is not { } image)
            {
                texture.Dispose();
                throw new NotSupportedException("Skia does not take the texture.");
            }

            var opened = new Opened(context, texture, image);
            _opened.Add(picture, opened);
            return opened;
        }

        private void Close(Picture picture)
        {
            if (_opened.Remove(picture, out var opened))
            {
                opened.Dispose();
            }
        }
    }
}
