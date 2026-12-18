using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.Input
{
    /// <summary>
    /// Windows cursor interop for mouselook. Avalonia exposes no raw-mouse or cursor-warp API, and the
    /// pointer is captured while the cursor is hidden, so a position-delta look stalls as soon as the
    /// invisible cursor reaches a screen edge. The official viewer reads raw WM_INPUT deltas and drives
    /// the cursor to the centre (LLWindowWin32::gatherInput, llviewerwindow.cpp:3548-3585, 4151-4170);
    /// the equivalent here is to read the physical cursor position each move and recenter it, which
    /// makes the recenter event itself a zero delta.
    /// </summary>
    internal static class MouselookPointer
    {
        public readonly record struct ScreenPoint(int X, int Y);

        public static bool IsSupported => OperatingSystem.IsWindows();

        /// <summary>The physical cursor position in virtual-screen pixels.</summary>
        public static bool TryGetCursorPosition(out ScreenPoint point)
        {
            if (OperatingSystem.IsWindows() && GetCursorPos(out var native))
            {
                point = new ScreenPoint(native.X, native.Y);
                return true;
            }

            point = default;
            return false;
        }

        /// <summary>Converts a window-client pixel into virtual-screen pixels.</summary>
        public static bool TryClientToScreen(IntPtr windowHandle, int clientX, int clientY, out ScreenPoint point)
        {
            if (OperatingSystem.IsWindows() && windowHandle != IntPtr.Zero)
            {
                var native = new NativePoint { X = clientX, Y = clientY };
                if (ClientToScreen(windowHandle, ref native))
                {
                    point = new ScreenPoint(native.X, native.Y);
                    return true;
                }
            }

            point = default;
            return false;
        }

        /// <summary>Moves the physical cursor. Returns false when the platform refused.</summary>
        public static bool Warp(ScreenPoint point)
        {
            return OperatingSystem.IsWindows() && SetCursorPos(point.X, point.Y);
        }

        /// <summary>
        /// Presses or releases a mouse button at the current cursor as real input, so it reaches the foreground window
        /// through the normal pointer pipeline. The gamepad's simulated clicks use this, as LLAgent::applyExternalActions
        /// dispatches them through LLViewerWindow exactly like a hardware click.
        /// </summary>
        public static void SendButton(bool right, bool down)
        {
            if (OperatingSystem.IsWindows())
            {
                const uint LeftDown = 0x0002, LeftUp = 0x0004, RightDown = 0x0008, RightUp = 0x0010;
                mouse_event(right ? (down ? RightDown : RightUp) : (down ? LeftDown : LeftUp), 0, 0, 0, UIntPtr.Zero);
            }
        }

        /// <summary>Whether a physical mouse button is down now (LLViewerWindow::getLeftMouseDown/getRightMouseDown).</summary>
        public static bool IsButtonDown(bool right)
        {
            const int LeftButton = 0x01, RightButton = 0x02;
            return OperatingSystem.IsWindows() && (GetAsyncKeyState(right ? RightButton : LeftButton) & 0x8000) != 0;
        }

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int virtualKey);

        [DllImport("user32.dll")]
        private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extraInfo);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out NativePoint point);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ClientToScreen(IntPtr windowHandle, ref NativePoint point);
    }
}
