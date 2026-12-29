using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.Audio
{
    /// <summary>
    /// The device the user picked for everything but voice; null follows the default of Windows. The older wave functions, which
    /// play the music, count the devices instead of naming them.
    /// </summary>
    public static class SoundOutput
    {
        private const int WaveMapper = -1;
        // DRV_QUERYFUNCTIONINSTANCEID and its SIZE (mmddk.h)
        private const int QueryId = 0x0800 + 17;
        private const int QueryIdSize = 0x0800 + 18;

        /// <summary>The endpoint id, as Windows names it.</summary>
        public static string? ChosenId { get; set; }

        /// <summary>The number of the chosen device, or the one that follows the default when it is not connected.</summary>
        public static int WaveNumber()
        {
            return ChosenId is { } chosen && OperatingSystem.IsWindows() ? Find(chosen, waveOutGetNumDevs(), WaveId) : WaveMapper;
        }

        internal static int Find(string id, int count, Func<int, string?> name)
        {
            for (var number = 0; number < count; number++)
            {
                if (string.Equals(name(number), id, StringComparison.OrdinalIgnoreCase))
                {
                    return number;
                }
            }

            return WaveMapper;
        }

        private static string? WaveId(int number)
        {
            if (waveOutMessage(number, QueryIdSize, out var bytes, 0) != 0 || bytes is <= 2 or > 4096)
            {
                return null;
            }

            var text = new char[bytes / 2];
            return waveOutMessage(number, QueryId, text, bytes) == 0 ? new string(text).TrimEnd('\0') : null;
        }

        [DllImport("winmm.dll")]
        private static extern int waveOutGetNumDevs();

        [DllImport("winmm.dll")]
        private static extern int waveOutMessage(nint device, int message, out int size, nint unused);

        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        private static extern int waveOutMessage(nint device, int message, [Out] char[] text, nint bytes);
    }
}
