using Avalonia;
using System;

namespace LibFopSLop.Avalonia;

class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp()
        .StartWithClassicDesktopLifetime(args);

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
    /// Performance A/B (<c>LIBFOPSLOP_COMPOSITION</c>): <c>lowlatency</c>, <c>dcomp</c>, <c>winui</c>,
    /// <c>redirection</c> pick one Win32 composition mode (with the redirection surface as fallback);
    /// <c>swapchain</c> keeps the default modes but renders into a flip-model composition swapchain. Unset keeps
    /// Avalonia's defaults.
    /// </summary>
    private static AppBuilder ApplyCompositionOverride(AppBuilder builder)
    {
        var value = Environment.GetEnvironmentVariable("LIBFOPSLOP_COMPOSITION")?.Trim().ToLowerInvariant();
        if (OperatingSystem.IsWindows() == false || string.IsNullOrEmpty(value))
        {
            return builder;
        }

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
            options.CompositionMode = selected == Win32CompositionMode.RedirectionSurface
                ? [selected]
                : [selected, Win32CompositionMode.RedirectionSurface];
        }
        else if (value == "swapchain")
        {
            options.UseCompositionSwapChain = true;
        }
        else
        {
            return builder;
        }

        return builder.With(options);
    }
}
