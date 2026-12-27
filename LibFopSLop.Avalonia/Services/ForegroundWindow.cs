using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace LibFopSLop.Avalonia.Services;

/// <summary>
/// Which window has the keyboard. <see cref="Window.IsActive"/> only says which one of this program it would be: it is also
/// true for a viewer that opened behind another program, until the first click on it.
/// </summary>
internal static class ForegroundWindow
{
    internal static bool Is(Window window)
    {
        return OperatingSystem.IsWindows() && window.TryGetPlatformHandle() is { Handle: var handle } && handle != IntPtr.Zero
            ? GetForegroundWindow() == handle
            : window.IsActive;
    }

    /// <summary>Null where only the windows themselves can tell.</summary>
    internal static bool? IsOfThisProgram()
    {
        if (OperatingSystem.IsWindows() == false)
        {
            return null;
        }

        GetWindowThreadProcessId(GetForegroundWindow(), out var process);
        return process == Environment.ProcessId;
    }

    /// <summary>A full-screen program, such as a game or film, or a presentation.</summary>
    internal static bool WantsNoInterruption()
    {
        const int FullScreenProgram = 2;
        const int PresentationMode = 4;
        return OperatingSystem.IsWindows()
            && SHQueryUserNotificationState(out var state) == 0
            && state is >= FullScreenProgram and <= PresentationMode;
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
}
