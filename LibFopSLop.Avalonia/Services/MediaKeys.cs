using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace LibFopSLop.Avalonia.Services;

internal enum MediaKey
{
    PlayPause = 1,
    Stop,
    Next,
    Previous,
}

/// <summary>
/// The music keys of the keyboard. While they are held Windows brings them to this program alone, also when another one is in
/// front, so they are only held while the viewer's own music plays or waits to go on.
/// </summary>
internal sealed class MediaKeys(Window window, Action<MediaKey> pressed) : IDisposable
{
    private const uint HotKeyMessage = 0x0312;
    private const uint NoRepeat = 0x4000;
    // Other parts of the window have no hot keys, but the numbers are shared with whatever gets some later.
    private const int FirstId = 0x4D00;

    private readonly List<MediaKey> _held = [];
    private IntPtr _handle;

    /// <summary>The keys Windows gave; another program can have taken some of them first.</summary>
    internal IReadOnlyList<MediaKey> Held => _held;

    internal void Hold(bool hold)
    {
        if (hold == (_handle != IntPtr.Zero))
        {
            return;
        }

        if (hold == false)
        {
            foreach (var key in _held)
            {
                UnregisterHotKey(_handle, FirstId + (int)key);
            }

            _held.Clear();
            _handle = IntPtr.Zero;
            Win32Properties.RemoveWndProcHookCallback(window, OnMessage);
            return;
        }

        if (OperatingSystem.IsWindows() == false || window.TryGetPlatformHandle() is not { Handle: var handle } || handle == IntPtr.Zero)
        {
            return;
        }

        _handle = handle;
        Win32Properties.AddWndProcHookCallback(window, OnMessage);
        foreach (var key in Enum.GetValues<MediaKey>())
        {
            if (RegisterHotKey(handle, FirstId + (int)key, NoRepeat, VirtualKey(key)))
            {
                _held.Add(key);
            }
        }
    }

    public void Dispose() => Hold(false);

    private IntPtr OnMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == HotKeyMessage && _held.Contains((MediaKey)((int)wParam - FirstId)))
        {
            handled = true;
            pressed((MediaKey)((int)wParam - FirstId));
        }

        return IntPtr.Zero;
    }

    private static uint VirtualKey(MediaKey key)
    {
        return key switch
        {
            MediaKey.Next => 0xB0,
            MediaKey.Previous => 0xB1,
            MediaKey.Stop => 0xB2,
            _ => 0xB3,
        };
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}
