using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace LibFopSLop.Avalonia.Services;

/// <summary>
/// Tells when the computer goes to sleep and wakes again (WM_POWERBROADCAST), and when its clock or time zone is set (WM_TIMECHANGE). Windows waits about two seconds for the answer
/// to the first, so <paramref name="sleeps"/> has to be done by then.
/// </summary>
internal sealed class SleepWatch(Window window, Action sleeps, Action wakes, Action clockSet) : IDisposable
{
    internal const uint PowerMessage = 0x0218;
    internal const uint TimeMessage = 0x001E;
    internal const int Suspend = 0x4;
    internal const int ResumeByUser = 0x7;
    internal const int Resume = 0x12;

    private IntPtr _registration;
    private bool _isWatching;

    internal void Start()
    {
        if (_isWatching || OperatingSystem.IsWindows() == false || window.TryGetPlatformHandle() is not { Handle: var handle } || handle == IntPtr.Zero)
        {
            return;
        }

        _isWatching = true;
        Win32Properties.AddWndProcHookCallback(window, OnMessage);
        // Computers that only pretend to sleep (modern standby) tell nobody who did not ask. On the others the message then
        // comes twice, which does no harm.
        _registration = RegisterSuspendResumeNotification(handle, 0);
    }

    public void Dispose()
    {
        if (_isWatching == false)
        {
            return;
        }

        _isWatching = false;
        Win32Properties.RemoveWndProcHookCallback(window, OnMessage);
        if (_registration != IntPtr.Zero)
        {
            UnregisterSuspendResumeNotification(_registration);
            _registration = IntPtr.Zero;
        }
    }

    private IntPtr OnMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == TimeMessage)
        {
            clockSet();
        }
        else if (message == PowerMessage)
        {
            switch ((int)wParam)
            {
                case Suspend:
                    sleeps();
                    break;
                case Resume or ResumeByUser:
                    wakes();
                    break;
            }
        }

        return IntPtr.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterSuspendResumeNotification(IntPtr recipient, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterSuspendResumeNotification(IntPtr registration);
}
