using Avalonia;
using Avalonia.OpenGL;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;

namespace LibFopSLop.Avalonia.Controls;

/// <summary>Where the pictures of a <see cref="GlSurfaceControl"/> are drawn, and how they get to the window.</summary>
internal interface IGlPictures : IAsyncDisposable
{
    string Route { get; }

    CompositionVisual Visual { get; }

    /// <summary>The window could not draw from these pictures; they have to come another way.</summary>
    bool HasFailed => false;

    /// <summary>A texture to draw into. The caller ends with <see cref="Show"/> or <see cref="Drop"/>.</summary>
    (int Texture, int Target) Begin(PixelSize size);

    void Show();

    void Drop();
}

/// <summary>The context of a <see cref="GlSurfaceControl"/> with the framebuffer it draws into. On the UI thread only.</summary>
internal sealed class GlSurfaceResources : IAsyncDisposable
{
    private const int FramebufferTarget = 0x8D40;
    private const int FramebufferComplete = 0x8CD5;
    private const int ColorAttachment = 0x8CE0;
    private const int DepthAttachment = 0x8D00;
    private const int Renderbuffer = 0x8D41;
    private const int RenderbufferBinding = 0x8CA7;
    private const int DepthComponent16 = 0x81A5;
    private const int DepthComponent = 0x1902;
    private readonly ICompositionGlContext _context;
    private IGlPictures? _pictures;
    private bool _lends;
    private bool _cannotLend;
    private int _depthBuffer;
    private PixelSize _depthSize;

    public GlSurfaceResources(ICompositionGlContext context)
    {
        _context = context;
        using (Context.MakeCurrent())
        {
            Framebuffer = Context.GlInterface.GenFramebuffer();
        }
    }

    public IGlContext Context => _context.GlContext;

    public int Framebuffer { get; private set; }

    public bool IsLost => _context.IsValidForInterop == false;

    public string Route => _pictures?.Route ?? "none";

    public CompositionVisual? Visual => _pictures?.Visual;

    public void SetVisualSize(Vector size)
    {
        if (_pictures is not null)
        {
            _pictures.Visual.Size = size;
        }
    }

    /// <summary>True when the pictures now come another way, with a visual of their own.</summary>
    public bool SelectPictures(bool lend)
    {
        if (_pictures is { HasFailed: true })
        {
            _cannotLend = true;
        }

        lend &= _cannotLend == false;
        if (_pictures is not null && _lends == lend)
        {
            return false;
        }

        _lends = lend;
        var old = _pictures;
        _pictures = lend ? (IGlPictures?)LentPictures.TryCreate(_context) ?? SharedPictures.TryCreate(_context) : null;
        if (_pictures is null)
        {
            _cannotLend |= lend;
            _lends = false;
            _pictures = new CopiedPictures(_context);
        }

        if (old is not null)
        {
            _ = old.DisposeAsync().AsTask();
        }

        return true;
    }

    public IDisposable BeginDraw(PixelSize size)
    {
        var pictures = _pictures ?? throw new InvalidOperationException("Nowhere to draw yet.");
        var restore = Context.EnsureCurrent();
        var hasPicture = false;
        var isStarted = false;
        try
        {
            var gl = Context.GlInterface;
            gl.BindFramebuffer(FramebufferTarget, Framebuffer);
            UpdateDepthBuffer(gl, size);
            var (texture, target) = pictures.Begin(size);
            hasPicture = true;
            gl.FramebufferTexture2D(FramebufferTarget, ColorAttachment, target, texture, 0);
            var status = gl.CheckFramebufferStatus(FramebufferTarget);
            if (status != FramebufferComplete)
            {
                throw new InvalidOperationException($"The framebuffer cannot be drawn into (0x{status:X}, error 0x{gl.GetError():X}).");
            }

            isStarted = true;
            return new Drawing(this, pictures, target, restore);
        }
        finally
        {
            if (isStarted == false)
            {
                try
                {
                    if (hasPicture)
                    {
                        pictures.Drop();
                    }
                }
                finally
                {
                    restore.Dispose();
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (IsLost == false)
        {
            try
            {
                using (Context.MakeCurrent())
                {
                    var gl = Context.GlInterface;
                    gl.DeleteFramebuffer(Framebuffer);
                    if (_depthBuffer != 0)
                    {
                        gl.DeleteRenderbuffer(_depthBuffer);
                    }
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // The context went away just now, and they with it
            }
        }

        Framebuffer = 0;
        _depthBuffer = 0;
        if (_pictures is { } pictures)
        {
            _pictures = null;
            await pictures.DisposeAsync();
        }

        await _context.DisposeAsync();
    }

    private void UpdateDepthBuffer(GlInterface gl, PixelSize size)
    {
        if (size == _depthSize && _depthBuffer != 0)
        {
            return;
        }

        gl.GetIntegerv(RenderbufferBinding, out var bound);
        if (_depthBuffer != 0)
        {
            gl.DeleteRenderbuffer(_depthBuffer);
        }

        _depthBuffer = gl.GenRenderbuffer();
        gl.BindRenderbuffer(Renderbuffer, _depthBuffer);
        gl.RenderbufferStorage(
            Renderbuffer, Context.Version.Type == GlProfileType.OpenGLES ? DepthComponent16 : DepthComponent, size.Width, size.Height);
        gl.FramebufferRenderbuffer(FramebufferTarget, DepthAttachment, Renderbuffer, _depthBuffer);
        gl.BindRenderbuffer(Renderbuffer, bound);
        _depthSize = size;
    }

    private sealed class Drawing(GlSurfaceResources owner, IGlPictures pictures, int target, IDisposable restore) : IDisposable
    {
        public void Dispose()
        {
            try
            {
                // Out of our framebuffer before anybody else reads it
                var gl = owner.Context.GlInterface;
                gl.BindFramebuffer(FramebufferTarget, owner.Framebuffer);
                gl.FramebufferTexture2D(FramebufferTarget, ColorAttachment, target, 0, 0);
                pictures.Show();
            }
            finally
            {
                restore.Dispose();
            }
        }
    }
}

/// <summary>The framework's way: it copies each picture into a texture of its own.</summary>
internal sealed class CopiedPictures : IGlPictures
{
    private readonly ICompositionGlContext _context;
    private readonly CompositionDrawingSurface _surface;
    private readonly List<(ICompositionGlTexture Texture, Task? LastShown)> _textures = [];
    private ICompositionGlTextureLease? _lease;
    private int _current;

    public CopiedPictures(ICompositionGlContext context)
    {
        _context = context;
        _surface = context.Compositor.CreateDrawingSurface();
        var visual = context.Compositor.CreateSurfaceVisual();
        visual.Surface = _surface;
        Visual = visual;
    }

    public string Route => "copied";

    public CompositionVisual Visual { get; }

    public (int Texture, int Target) Begin(PixelSize size)
    {
        var free = -1;
        var freeCount = 0;
        for (var index = _textures.Count - 1; index >= 0; index--)
        {
            var (texture, lastShown) = _textures[index];
            var isFree = texture.IsReadyForDraw;
            var hasFailed = lastShown is { IsCompleted: true, Status: not TaskStatus.RanToCompletion };
            if (hasFailed || (isFree && texture.Size != size))
            {
                _ = texture.DisposeAsync().AsTask();
                _textures.RemoveAt(index);
                free = free > index ? free - 1 : free;
            }
            else if (isFree)
            {
                free = freeCount++ == 0 ? index : free;
            }
        }

        // One of the same size should always be on its way, or this thread may have to wait for the window's
        if (freeCount < 2)
        {
            _textures.Add((_context.CreateTexture(_surface, size), null));
            free = _textures.Count - 1;
        }

        _current = free;
        _lease = _textures[free].Texture.BeginDraw();
        return (_lease.TextureInfo.TextureId, _lease.TextureInfo.Target);
    }

    public void Show()
    {
        if (_lease is { } lease)
        {
            _lease = null;
            if (OperatingSystem.IsWindows() == false)
            {
                // Windows locks a picture until it is finished. Elsewhere the window's thread reads the texture as it is, and
                // without this showed some before the last things (the HUD) were drawn.
                _context.GlContext.GlInterface.Finish();
            }

            _textures[_current] = (_textures[_current].Texture, lease.PresentAsync());
        }
    }

    public void Drop()
    {
        _lease?.Dispose();
        _lease = null;
    }

    public async ValueTask DisposeAsync()
    {
        _surface.Dispose();
        foreach (var (texture, _) in _textures.ToArray())
        {
            await texture.DisposeAsync();
        }

        _textures.Clear();
    }
}
