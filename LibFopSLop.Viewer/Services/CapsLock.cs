using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.Services;

/// <summary>Whether Caps Lock is on. Only Windows can be asked; elsewhere it counts as off.</summary>
internal static class CapsLock
{
    private const int CapitalKey = 0x14;

    /// <summary>Diagnostics: pretends a state, so that no test has to press the key of the person at the computer.</summary>
    internal static bool? Pretended { get; set; }

    internal static bool IsOn => Pretended ?? (OperatingSystem.IsWindows() && (GetKeyState(CapitalKey) & 1) != 0);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int key);
}
