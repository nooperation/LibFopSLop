using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.OpenGL;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;

namespace LibFopSLop.Avalonia.Controls;

/// <summary>
/// A control drawn with OpenGL. The same to its heirs as the framework's OpenGlControlBase, whose life cycle it follows, but the finished
/// picture need not be copied on its way to the window: the framework takes a snapshot of it in a new texture every frame,
/// while here the window is drawn from the picture itself (<see cref="LentPictures"/>, <see cref="SharedPictures"/>). Where that cannot be done it goes the framework's way
/// (<see cref="CopiedPictures"/>).
/// </summary>
public abstract class GlSurfaceControl : Control
{
    private static bool s_lends = Environment.GetEnvironmentVariable("LIBFOPSLOP_PRESENT")?.Trim().ToLowerInvariant() != "copy";
    private readonly Action _update;
    private bool _updateQueued;
    private Task<bool>? _initialization;
    private GlSurfaceResources? _resources;
    private Compositor? _compositor;
    private int _generation;

    protected GlSurfaceControl()
    {
        _update = Update;
    }

    /// <summary>Whether pictures are lent to the window where possible. For comparisons it can be switched at any time.</summary>
    internal static bool LendsPictures
    {
        get => s_lends;
        set => s_lends = value;
    }

    /// <summary>How the pictures get to the window now, for /status.</summary>
    internal string PictureRoute => _resources?.Route ?? "none";

    /// <summary>Null until it is made and after it is gone.</summary>
    protected IGlContext? SurfaceContext => _resources?.Context;

    protected GlVersion GlVersion => _resources?.Context.Version ?? default;

    private bool IsReady => _initialization is { Status: TaskStatus.RanToCompletion, Result: true } && _resources is not null;

    /// <summary>The context has been made and is current.</summary>
    protected virtual void OnOpenGlInit(GlInterface gl)
    {
    }

    /// <summary>The context is about to go and is current.</summary>
    protected virtual void OnOpenGlDeinit(GlInterface gl)
    {
    }

    /// <summary>The context is gone, and everything in it.</summary>
    protected virtual void OnOpenGlLost()
    {
    }

    protected abstract void OnOpenGlRender(GlInterface gl, int framebuffer);

    public void RequestNextFrameRendering()
    {
        if ((_initialization is null || IsReady) && _updateQueued == false && _compositor is not null)
        {
            _updateQueued = true;
            _compositor.RequestCompositionUpdate(_update);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _compositor = ElementComposition.GetElementVisual(this)?.Compositor ?? Compositor.TryGetDefaultCompositor();
        RequestNextFrameRendering();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CleanUp();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == BoundsProperty && _resources is { } resources)
        {
            resources.SetVisualSize(new Vector(Bounds.Width, Bounds.Height));
            RequestNextFrameRendering();
        }

        base.OnPropertyChanged(change);
    }

    private void CleanUp()
    {
        _generation++;
        if (IsReady)
        {
            try
            {
                using (_resources!.Context.EnsureCurrent())
                {
                    OnOpenGlDeinit(_resources.Context.GlInterface);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Trace.TraceError($"The graphics objects could not be freed: {exception}");
            }
        }

        ElementComposition.SetElementChildVisual(this, null);
        _updateQueued = false;
        ForgetResources();
        _initialization = null;
    }

    private void ForgetResources()
    {
        if (_resources is { } resources)
        {
            _resources = null;
            _ = resources.DisposeAsync().AsTask();
        }
    }

    private bool EnsureInitialized()
    {
        if (_initialization is not null)
        {
            if (IsReady == false)
            {
                // Under way, or there is no OpenGL to be had here
                return false;
            }

            if (_resources!.IsLost == false)
            {
                return true;
            }

            _initialization = null;
            ForgetResources();
            OnOpenGlLost();
        }

        _initialization = InitializeAsync();
        _ = DrawWhenInitializedAsync(_initialization);
        return false;
    }

    private async Task DrawWhenInitializedAsync(Task<bool> initialization)
    {
        try
        {
            if (await initialization)
            {
                RequestNextFrameRendering();
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.TraceError($"OpenGL could not be started: {exception}");
        }
    }

    private async Task<bool> InitializeAsync()
    {
        if (_compositor is not { } compositor)
        {
            return false;
        }

        var generation = _generation;
        var context = await compositor.TryCreateCompatibleGlContextAsync();
        if (context is null)
        {
            Trace.TraceWarning("OpenGL and the window's own drawing do not work together on this computer.");
            return false;
        }

        if (generation != _generation)
        {
            // Taken out of the window in the meantime
            await context.DisposeAsync();
            return false;
        }

        try
        {
            _resources = new GlSurfaceResources(context);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.TraceError($"OpenGL could not be started: {exception}");
            await context.DisposeAsync();
            CleanUp();
            return false;
        }

        using (_resources.Context.MakeCurrent())
        {
            OnOpenGlInit(_resources.Context.GlInterface);
        }

        return true;
    }

    private void Update()
    {
        _updateQueued = false;
        if (this.GetPresentationSource() is not { } source || EnsureInitialized() == false)
        {
            return;
        }

        var resources = _resources!;
        if (resources.SelectPictures(s_lends))
        {
            resources.SetVisualSize(new Vector(Bounds.Width, Bounds.Height));
            ElementComposition.SetElementChildVisual(this, resources.Visual);
        }

        var scaling = source.RenderScaling;
        var size = new PixelSize(Math.Max(1, (int)(Bounds.Width * scaling)), Math.Max(1, (int)(Bounds.Height * scaling)));
        using (resources.BeginDraw(size))
        {
            OnOpenGlRender(resources.Context.GlInterface, resources.Framebuffer);
        }
    }
}
