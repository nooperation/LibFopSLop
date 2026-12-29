using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>When the viewer takes care to need less data.</summary>
    public enum SaveDataChoice
    {
        Never,

        /// <summary>On a metered connection, and once the limit of the month is used up.</summary>
        WhenNeeded,
        Always,
    }

    /// <summary>Whether data costs something on the connection in use, as Windows knows it (netlistmgr.h).</summary>
    public static class ConnectionCost
    {
        // NLM_CONNECTION_COST
        private const uint Fixed = 0x2;
        private const uint Variable = 0x4;
        private const uint OverDataLimit = 0x10000;
        private const uint Roaming = 0x40000;

        /// <summary>False also when the system does not say. Asks another process; call it off the UI thread.</summary>
        public static bool IsMetered()
        {
            if (OperatingSystem.IsWindows() == false)
            {
                return false;
            }

            object? manager = null;
            try
            {
                manager = new NetworkListManagerComObject();
                return ((INetworkCostManager)manager).GetCost(out var cost, IntPtr.Zero) >= 0 && IsMeteredCost(cost);
            }
            catch (Exception exception) when (exception is COMException or InvalidCastException or PlatformNotSupportedException)
            {
                return false;
            }
            finally
            {
                if (manager is not null)
                {
                    Marshal.FinalReleaseComObject(manager);
                }
            }
        }

        internal static bool IsMeteredCost(uint cost) => (cost & (Fixed | Variable | OverDataLimit | Roaming)) != 0;

        [ComImport]
        [Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B")]
        private class NetworkListManagerComObject
        {
        }

        /// <summary>What comes after the first method is not used.</summary>
        [ComImport]
        [Guid("DCB00008-570F-4A9B-8D69-199FDBA5723B")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface INetworkCostManager
        {
            [PreserveSig]
            int GetCost(out uint cost, IntPtr destination);
        }
    }
}
