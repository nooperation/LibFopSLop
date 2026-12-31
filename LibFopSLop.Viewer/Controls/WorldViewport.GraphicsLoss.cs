using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.OpenGL;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls;

/// <summary>
/// The graphics card can drop out while the viewer runs: a driver update or crash, a laptop changing between its two cards, a
/// remote desktop session. Everything on the card is gone then. Avalonia makes a new context right after it told so
/// (GlSurfaceControl.EnsureInitialized); the scene itself is still in memory and is uploaded to it again.
/// </summary>
public partial class WorldViewport
{
    private readonly GraphicsLosses _graphicsLosses = new();
    private DispatcherTimer? _graphicsReturnTimer;
    private int _graphicsReturnTries;
    // Avalonia offers a new context after every loss; not taken while the card keeps dropping out
    private bool _graphicsGivenUp;
    // Diagnostics: until then no context is to be had, as while a driver is being replaced
    private long _graphicsAwayUntil;

    /// <summary>Stands in for any graphics function: the caller cleans up the arguments in the 64-bit conventions, whatever they are.</summary>
    [UnmanagedCallersOnly]
    private static IntPtr DoNothing() => IntPtr.Zero;

    /// <summary>How often the graphics card dropped out since the start.</summary>
    internal int GraphicsLossCount => _graphicsLosses.Total;

    protected override void OnOpenGlLost()
    {
        var again = _graphicsLosses.Note(Environment.TickCount64);
        DiagnosticsHub.Record("renderer", "The graphics context was lost.", new { count = _graphicsLosses.Total, again });
        try
        {
            _cullFaceEnabled = null;
            CancelMeshBuild();
            WorldTextureCompressionSupport.ContextLost();
            if (_api is { } lost)
            {
                // Its objects are gone with the context, and their numbers may soon belong to objects of the new one
                lost.VariantGroup?.StopBuilding();
                lost.VariantGroup = null;
                ReleaseGraphics(new OpenGlApi(CreateNothing()));
            }
        }
        catch (Exception exception)
        {
            Trace.TraceError($"The 3D view could not be cleared after the graphics context was lost: {exception}");
            DiagnosticsHub.Record("renderer", "Clearing after the loss failed.", new { type = exception.GetType().Name, message = exception.Message, stack = exception.StackTrace });
        }

        _api = null;
        ResetOpenGlHandles();
        if (again == false)
        {
            _graphicsGivenUp = true;
            _graphicsReturnTimer?.Stop();
            PostRendererFailure("3D unavailable", "The graphics card stopped working several times. Its driver may need an update.");
            return;
        }

        _graphicsReturnTries = 0;
        AwaitGraphics();
        RequestNextFrameRendering();
    }

    /// <summary>Tries once more after a failure, at the user's request.</summary>
    public void RetryGraphics()
    {
        _graphicsGivenUp = false;
        _graphicsLosses.Forgive();
        InitializationError = null;
        FailureDetail = null;
        StatusText = "Starting 3D again…";
        _graphicsReturnTries = 0;
        StartGraphicsAnew();
        AwaitGraphics();
    }

    /// <summary>
    /// Avalonia asks for a new context once. While a driver is being replaced there is none to be had, so ask again for a while.
    /// </summary>
    private void AwaitGraphics()
    {
        if (_graphicsReturnTimer is null)
        {
            _graphicsReturnTimer = new DispatcherTimer(DispatcherPriority.Background);
            _graphicsReturnTimer.Tick += (_, _) => CheckGraphicsReturn();
        }

        _graphicsReturnTimer.Stop();
        _graphicsReturnTimer.Interval = ReturnDelay(_graphicsReturnTries);
        _graphicsReturnTimer.Start();
    }

    /// <summary>3, 6, 12, 24 and 48 seconds: about a minute and a half in all.</summary>
    internal static TimeSpan ReturnDelay(int tries) => TimeSpan.FromSeconds(3 * Math.Pow(2, Math.Clamp(tries, 0, 4)));

    private void CheckGraphicsReturn()
    {
        _graphicsReturnTimer?.Stop();
        if (_api is not null && InitializationError is null)
        {
            return;
        }

        if (IsEffectivelyVisible == false || _isAttached == false)
        {
            // Out of sight nothing is drawn, so nothing is asked for either
            AwaitGraphics();
            return;
        }

        if (++_graphicsReturnTries > 5)
        {
            PostRendererFailure("3D unavailable", "The graphics card dropped out and did not come back.");
            return;
        }

        DiagnosticsHub.Record("renderer", "Asking for a graphics context again.", new { attempt = _graphicsReturnTries });
        StartGraphicsAnew();
        // Taken back as soon as there is a context
        PostRendererFailure("3D unavailable", "The graphics card dropped out. Trying to start 3D again…");
        AwaitGraphics();
    }

    /// <summary>Taking the control out of the window and putting it back is what makes Avalonia ask for a context anew.</summary>
    private void StartGraphicsAnew()
    {
        if (Parent is not Panel panel || panel.Children.IndexOf(this) is not (>= 0 and var index))
        {
            return;
        }

        panel.Children.RemoveAt(index);
        panel.Children.Insert(index, this);
        RequestNextFrameRendering();
    }

    /// <summary>A graphics interface whose every function does nothing and answers zero.</summary>
    internal static GlInterface CreateNothing()
    {
        var nothing = typeof(WorldViewport).GetMethod(nameof(DoNothing), BindingFlags.Static | BindingFlags.NonPublic)!.MethodHandle.GetFunctionPointer();
        return new GlInterface(new GlVersion(GlProfileType.OpenGLES, 3, 0), _ => nothing);
    }

    /// <summary>
    /// Diagnostics: makes Avalonia believe that the graphics device was removed, for this view and with <paramref name="window"/>
    /// for the drawing of the windows too. No new one is taken for <paramref name="awaySeconds"/>. The device itself is left alone, so no other program notices.
    /// </summary>
    internal string[] SimulateGraphicsLoss(bool window, double awaySeconds)
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        _graphicsAwayUntil = Environment.TickCount64 + (long)(awaySeconds * 1000);
        var marked = new List<string>();
        var resources = Field(this, "_resources");
        Mark("view", resources?.GetType().GetProperty("Context", Any)?.GetValue(resources));
        if (window && ElementComposition.GetElementVisual(this)?.Compositor is { } compositor)
        {
            var server = compositor.GetType().GetProperty("Server", Any)?.GetValue(compositor) ?? Field(compositor, "_server");
            var manager = server?.GetType().GetProperty("RenderInterface", Any)?.GetValue(server) ?? Field(server, "_renderInterface");
            Mark("window", manager?.GetType().GetProperty("GpuContext", Any)?.GetValue(manager));
        }

        RequestNextFrameRendering();
        return [.. marked];

        void Mark(string name, object? context)
        {
            var display = Field(context, "_disp");
            if (FindField(display, "_isLost") is { } flag)
            {
                flag.SetValue(display, true);
                marked.Add(name);
            }
        }

        static object? Field(object? owner, string name) => FindField(owner, name)?.GetValue(owner);

        static FieldInfo? FindField(object? owner, string name)
        {
            for (var type = owner?.GetType(); type is not null; type = type.BaseType)
            {
                if (type.GetField(name, Any | BindingFlags.DeclaredOnly) is { } field)
                {
                    return field;
                }
            }

            return null;
        }
    }
}
