using Avalonia;
using System;

namespace LibFopSLop.Avalonia;

class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // Decides where everything is kept, crash reports too
        Services.PortableData.FinishCopy();
        // Before anything else, so a failure during startup is reported too.
        Services.CrashReporter.Install();
        if (Services.OutsideLinks.FromArguments(args) is { } link)
        {
            if (Services.OutsideLinks.TrySend(link))
            {
                return;
            }

            Services.OutsideLinks.StartupLink = link;
        }

        Services.StartArguments.Current = Services.StartArguments.Read(args);
        if (OperatingSystem.IsWindows() && Services.StartArguments.Current is { } start && Services.SignedInAccount.BringToFront(start.Account))
        {
            return;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
        return ApplyCompositionOverride(builder);
    }

    /// <summary>
    /// Window composition mode on Windows (<c>LIBFOPSLOP_COMPOSITION</c>): <c>lowlatency</c>, <c>dcomp</c>,
    /// <c>winui</c>, <c>redirection</c> pick one Win32 composition mode (with the framework's other modes as
    /// fallback); <c>swapchain</c> keeps the default modes but renders into a flip-model composition swapchain;
    /// <c>default</c> keeps Avalonia's defaults. Unset, one- and two-processor machines and sessions that start
    /// with lite mode saved on get <c>lowlatency</c> (<see cref="Services.FrameThreadPolicy.SelectComposition"/>)
    /// and everything else the defaults.
    /// </summary>
    private static AppBuilder ApplyCompositionOverride(AppBuilder builder)
    {
        if (OperatingSystem.IsWindows() == false)
        {
            return builder;
        }

        var value = Services.FrameThreadPolicy.SelectComposition(
            Environment.GetEnvironmentVariable("LIBFOPSLOP_COMPOSITION"),
            Services.FrameThreadPolicy.FewProcessors,
            Services.FrameThreadPolicy.SavedLiteMode());
        Services.FrameThreadPolicy.Composition = value;
        var options = new Win32PlatformOptions();
        Win32CompositionMode? mode = value switch
        {
            "lowlatency" => Win32CompositionMode.LowLatencyDxgiSwapChain,
            "dcomp" => Win32CompositionMode.DirectComposition,
            "winui" => Win32CompositionMode.WinUIComposition,
            "redirection" => Win32CompositionMode.RedirectionSurface,
            _ => null,
        };
        if (mode is { } selected)
        {
            // The low-latency swap chain needs Direct3D feature level 11_3, so keep the framework's own order
            // behind it: an older graphics adapter falls back to what it would have used anyway.
            options.CompositionMode = selected switch
            {
                Win32CompositionMode.RedirectionSurface => [selected],
                Win32CompositionMode.LowLatencyDxgiSwapChain =>
                [
                    selected,
                    Win32CompositionMode.WinUIComposition,
                    Win32CompositionMode.DirectComposition,
                    Win32CompositionMode.RedirectionSurface,
                ],
                _ => [selected, Win32CompositionMode.RedirectionSurface],
            };
        }
        else if (value == "swapchain")
        {
            options.UseCompositionSwapChain = true;
        }
        else
        {
            return builder;
        }

        if (value == "lowlatency")
        {
            builder = builder.AfterPlatformServicesSetup(static _ =>
            {
                if (OperatingSystem.IsWindows())
                {
                    Services.RetainedSwapChain.Install();
                }
            });
        }

        return builder.With(options);
    }
}
