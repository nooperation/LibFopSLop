using System.Diagnostics;
using System.Runtime;
using Avalonia.Threading;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A time in which the UI thread answered nothing, with what else is known of it.</summary>
    public sealed record UiStall(DateTimeOffset Began, double Milliseconds, double GcPauseMilliseconds, double JitMilliseconds, string Note);

    /// <summary>
    /// For diagnostics: asks the UI thread again and again whether it is there, and keeps the times it was not. It cannot tell what the thread did;
    /// the note says what the check was doing, and <c>dotnet-trace</c> tells the rest.
    /// </summary>
    public sealed class UiStallWatch
    {
        private const int MostStalls = 500;
        private static readonly TimeSpan s_between = TimeSpan.FromMilliseconds(10);
        private readonly Lock _gate = new();
        private readonly List<UiStall> _stalls = [];
        private CancellationTokenSource? _running;

        public static UiStallWatch Shared { get; } = new();

        /// <summary>Goes into the stalls that follow.</summary>
        public string Note { get; set; } = string.Empty;

        public bool IsRunning => _running is not null;

        public void Start(double atLeastMilliseconds)
        {
            Stop();
            var running = new CancellationTokenSource();
            _running = running;
            new Thread(() => Watch(TimeSpan.FromMilliseconds(atLeastMilliseconds), running.Token)) { IsBackground = true, Name = "UI stall watch" }.Start();
        }

        public void Stop()
        {
            _running?.Cancel();
            _running = null;
        }

        /// <summary>The stalls so far, which are forgotten when <paramref name="clear"/> is set.</summary>
        public IReadOnlyList<UiStall> Take(bool clear)
        {
            lock (_gate)
            {
                UiStall[] stalls = [.. _stalls];
                if (clear)
                {
                    _stalls.Clear();
                }

                return stalls;
            }
        }

        private void Watch(TimeSpan atLeast, CancellationToken token)
        {
            using var answered = new ManualResetEventSlim();
            while (token.IsCancellationRequested == false)
            {
                answered.Reset();
                var began = Stopwatch.GetTimestamp();
                var pauses = GC.GetTotalPauseDuration();
                var compiled = JitInfo.GetCompilationTime();
                var note = Note;
                Dispatcher.UIThread.Post(answered.Set, DispatcherPriority.Send);
                try
                {
                    answered.Wait(token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                var took = Stopwatch.GetElapsedTime(began);
                if (took >= atLeast)
                {
                    lock (_gate)
                    {
                        if (_stalls.Count < MostStalls)
                        {
                            _stalls.Add(new UiStall(
                                DateTimeOffset.Now - took,
                                Math.Round(took.TotalMilliseconds, 1),
                                Math.Round((GC.GetTotalPauseDuration() - pauses).TotalMilliseconds, 1),
                                Math.Round((JitInfo.GetCompilationTime() - compiled).TotalMilliseconds, 1),
                                note));
                        }
                    }
                }

                token.WaitHandle.WaitOne(s_between);
            }
        }
    }
}
