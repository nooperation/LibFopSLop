using System.Runtime.InteropServices;

namespace LibFopSLop.Cli
{
    internal sealed class ConsoleCloseRegistration : IDisposable
    {
        private const uint ConsoleCloseEvent = 2;
        private readonly ConsoleHandler? _handler;
        private readonly PosixSignalRegistration? _terminate;

        public ConsoleCloseRegistration(CancellationTokenSource shutdown, Task finished)
        {
            if (OperatingSystem.IsWindows() == true)
            {
                ConsoleHandler handler = kind =>
                {
                    if (kind != ConsoleCloseEvent)
                    {
                        return false;
                    }

                    if (finished.IsCompleted == false)
                    {
                        shutdown.Cancel();
                        // Windows limits the lifetime of the handler, so never wait for the full logout deadline.
                        finished.Wait(TimeSpan.FromSeconds(3));
                    }
                    return true;
                };

                if (SetConsoleCtrlHandler(handler, true) == true)
                {
                    _handler = handler;
                }
                else if (Console.IsInputRedirected == false)
                {
                    Console.Error.WriteLine("Console-close logout unavailable; use /quit or Ctrl+C.");
                }
            }
            else
            {
                _terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
                {
                    context.Cancel = true;
                    shutdown.Cancel();
                });
            }
        }

        public void Dispose()
        {
            _terminate?.Dispose();
            if (_handler is not null)
            {
                SetConsoleCtrlHandler(_handler, false);
            }
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private delegate bool ConsoleHandler(uint kind);

        [DllImport("Kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetConsoleCtrlHandler(ConsoleHandler handler, [MarshalAs(UnmanagedType.Bool)] bool add);
    }
}
