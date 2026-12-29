using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Whether the computer runs on its battery.</summary>
    public static class PowerSource
    {
        private const byte Offline = 0;

        /// <summary>False also when the system does not say.</summary>
        public static bool IsOnBattery()
        {
            return OperatingSystem.IsWindows() && GetSystemPowerStatus(out var status) && status.AcLineStatus == Offline;
        }

        /// <summary>The frame rate cap to use: 0 is no cap, and a battery cap never raises the usual one.</summary>
        public static int FrameRateCap(int usual, int onBattery, bool isOnBattery)
        {
            if (isOnBattery == false || onBattery <= 0)
            {
                return usual;
            }

            return usual <= 0 ? onBattery : Math.Min(usual, onBattery);
        }

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

        [StructLayout(LayoutKind.Sequential)]
        private struct SystemPowerStatus
        {
            public byte AcLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }
    }
}
