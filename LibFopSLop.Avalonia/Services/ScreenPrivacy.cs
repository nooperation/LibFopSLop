using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Which windows other programs cannot take pictures of.</summary>
    public enum ScreenPrivacyMode
    {
        Off,

        /// <summary>All but the main window: chats of their own, the inventory, profiles and so on.</summary>
        OtherWindows,

        AllWindows,
    }

    /// <summary>
    /// Leaves windows out of screenshots, recordings and shared screens (SetWindowDisplayAffinity). They look as always on the screen
    /// itself. Older versions of Windows show a black area in their place. Does nothing off Windows.
    /// </summary>
    internal static class ScreenPrivacy
    {
        private const uint Everywhere = 0;
        private const uint BlackInCaptures = 0x1;
        private const uint NotInCaptures = 0x11;

        public static ScreenPrivacyMode Mode { get; private set; }

        public static bool Hides(ScreenPrivacyMode mode, bool isMainWindow) =>
            mode == ScreenPrivacyMode.AllWindows || (mode == ScreenPrivacyMode.OtherWindows && isMainWindow == false);

        public static void SetMode(ScreenPrivacyMode mode, IEnumerable<Window> windows)
        {
            if (Mode == mode)
            {
                return;
            }

            Mode = mode;
            foreach (var window in windows)
            {
                Apply(window);
            }
        }

        /// <summary>For a window that opens, or a menu or hint over one, which is a window to the system too.</summary>
        public static void ApplyToNew(TopLevel opened)
        {
            if (Mode != ScreenPrivacyMode.Off)
            {
                Apply(opened);
            }
        }

        private static void Apply(TopLevel topLevel)
        {
            if (OperatingSystem.IsWindows() == false || topLevel.TryGetPlatformHandle() is not { Handle: var handle } || handle == IntPtr.Zero)
            {
                return;
            }

            if (Hides(Mode, OwningWindow(topLevel) is MainWindow) == false)
            {
                SetWindowDisplayAffinity(handle, Everywhere);
            }
            else if (SetWindowDisplayAffinity(handle, NotInCaptures) == false && SetWindowDisplayAffinity(handle, BlackInCaptures) == false)
            {
                DiagnosticsHub.Record("screen-privacy", "A window could not be left out of screen captures.", new { window = topLevel.GetType().Name, error = Marshal.GetLastPInvokeError() });
            }
        }

        /// <summary>The window a menu belongs to, also for a menu that hangs on another.</summary>
        private static TopLevel OwningWindow(TopLevel topLevel)
        {
            var owner = topLevel;
            while (owner is PopupRoot { Parent: Popup popup }
                && TopLevel.GetTopLevel(popup.PlacementTarget ?? popup) is { } next
                && ReferenceEquals(next, owner) == false)
            {
                owner = next;
            }

            return owner;
        }

        /// <summary>Whether the system leaves the window out now; null when it cannot be asked.</summary>
        public static bool? IsHidden(TopLevel topLevel)
        {
            return OperatingSystem.IsWindows() && topLevel.TryGetPlatformHandle() is { Handle: var handle } && GetWindowDisplayAffinity(handle, out var affinity)
                ? affinity != Everywhere
                : null;
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowDisplayAffinity(IntPtr window, out uint affinity);
    }
}
