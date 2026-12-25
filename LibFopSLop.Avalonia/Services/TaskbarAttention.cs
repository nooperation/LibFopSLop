using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Flashes the window's taskbar button until the window comes to the front. Does nothing off Windows.</summary>
    internal static class TaskbarAttention
    {
        private const uint FlashTray = 0x2;
        private const uint UntilForeground = 0xC;
        private const uint FlashCount = 3;

        public static bool Flash(Window window)
        {
            if (OperatingSystem.IsWindows() == false || window.TryGetPlatformHandle() is not { Handle: var handle } || handle == IntPtr.Zero)
            {
                return false;
            }

            var info = new FlashInfo
            {
                Size = (uint)Marshal.SizeOf<FlashInfo>(),
                Window = handle,
                Flags = FlashTray | UntilForeground,
                Count = FlashCount,
            };
            FlashWindowEx(ref info);
            return true;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FlashInfo
        {
            public uint Size;
            public IntPtr Window;
            public uint Flags;
            public uint Count;
            public uint Timeout;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FlashWindowEx(ref FlashInfo info);
    }
}
