using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.Services;

/// <summary>Calls into Windows' COM objects by the place of a method in their table.</summary>
internal static class ComCalls
{
    public static T Method<T>(IntPtr instance, int slot)
        where T : Delegate
    {
        return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));
    }

    public static void Release(ref IntPtr instance)
    {
        if (instance != IntPtr.Zero)
        {
            Marshal.Release(instance);
            instance = IntPtr.Zero;
        }
    }
}
