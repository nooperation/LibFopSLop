using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Asks Windows not to go to sleep by itself, which would end the session. The screen may still go dark. The wish
    /// belongs to the thread that says it, so always ask from the UI thread; it ends with the process.
    /// </summary>
    public sealed class ComputerAwake
    {
        private const uint Continuous = 0x80000000;
        private const uint SystemRequired = 0x00000001;

        private readonly Func<uint, uint> _ask;

        public ComputerAwake()
            : this(static flags => OperatingSystem.IsWindows() ? SetThreadExecutionState(flags) : 0)
        {
        }

        internal ComputerAwake(Func<uint, uint> ask)
        {
            _ask = ask;
        }

        /// <summary>True while Windows has agreed to stay awake.</summary>
        public bool IsKept { get; private set; }

        /// <summary>Says it only when something changes. False when it was refused, which the next call tries again.</summary>
        public bool Keep(bool isWanted)
        {
            if (isWanted == IsKept)
            {
                return true;
            }

            // The answer is the wish from before, and zero for a failure
            if (_ask(isWanted ? Continuous | SystemRequired : Continuous) == 0)
            {
                return false;
            }

            IsKept = isWanted;
            return true;
        }

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint flags);
    }
}
