using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The sleep timer (World menu, /sleeptimer). It lasts until the viewer closes, and runs while signed out too: stations play there as well.</summary>
    public sealed partial class MainViewModel
    {
        private DispatcherTimer? _sleepTick;
        private bool _toldAboutSleep;

        /// <summary>Raised on the UI thread one minute before the end.</summary>
        public event EventHandler<SleepTimer>? SleepTimerNear;

        /// <summary>Raised on the UI thread at the end, before the viewer signs out: the music stops.</summary>
        public event EventHandler? SleepTimerDue;

        /// <summary>Null when none runs.</summary>
        public SleepTimer? SleepTimer { get; private set; }

        public string SleepTimerHeader => SleepTimer is { } timer ? $"Sleep ti_mer ({TimedBlock.UntilText(timer.Due, TrueTime.Now)})" : "Sleep ti_mer";

        public bool HasSleepTimer => SleepTimer is not null;

        /// <summary>Whether the viewer signs out too. Kept for the next time, and changes the timer that runs.</summary>
        public bool SleepTimerSignsOut
        {
            get => _settings.SleepTimerSignsOut;
            set
            {
                if (_settings.SleepTimerSignsOut == value)
                {
                    return;
                }

                _settings.SleepTimerSignsOut = value;
                _settings.Save();
                if (SleepTimer is { } timer)
                {
                    SleepTimer = timer with { SignsOut = value };
                }

                OnPropertyChanged(nameof(SleepTimerSignsOut));
            }
        }

        /// <param name="timer">Null takes the timer away.</param>
        public void SetSleepTimer(SleepTimer? timer)
        {
            SleepTimer = timer;
            _toldAboutSleep = false;
            DiagnosticsHub.Record("sleep-timer", timer is null ? "Taken away." : "Set.", timer);
            if (timer is not null)
            {
                _sleepTick ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => TickSleepTimer(TrueTime.Now));
                _sleepTick.Start();
            }
            else
            {
                _sleepTick?.Stop();
            }

            OnPropertyChanged(nameof(HasSleepTimer));
            OnPropertyChanged(nameof(SleepTimerHeader));
            // Music that got quieter comes back
            ParcelMusicGainChanged?.Invoke(this, ParcelMusicGain);
        }

        internal void TickSleepTimer(DateTimeOffset now)
        {
            if (SleepTimer is not { } timer)
            {
                return;
            }

            if (now >= timer.Due)
            {
                SleepTimerDue?.Invoke(this, EventArgs.Empty);
                SetSleepTimer(null);
                AddSystemMessage("The sleep timer stopped the music.", ChatMessageKind.System);
                if (timer.SignsOut && IsConnected)
                {
                    _ = DisconnectAsync("The sleep timer signed you out.");
                }

                return;
            }

            if (timer.LoudnessAt(now) >= 1)
            {
                return;
            }

            ParcelMusicGainChanged?.Invoke(this, ParcelMusicGain);
            if (_toldAboutSleep == false)
            {
                _toldAboutSleep = true;
                SleepTimerNear?.Invoke(this, timer);
            }
        }

        private string HandleSleepTimerCommand(string argument)
        {
            var now = TrueTime.Now;
            if (argument.Length == 0)
            {
                return SleepTimer?.Describe(now) ?? $"No sleep timer runs. {SleepTimer.Usage}";
            }

            if (argument.Equals("stop", StringComparison.OrdinalIgnoreCase) || argument.Equals("off", StringComparison.OrdinalIgnoreCase))
            {
                var had = HasSleepTimer;
                SetSleepTimer(null);
                return had ? "The sleep timer was stopped." : "No sleep timer runs.";
            }

            if (SleepTimer.Parse(argument, SleepTimerSignsOut, now) is not { } timer)
            {
                return SleepTimer.Usage;
            }

            SetSleepTimer(timer);
            return timer.Describe(now);
        }
    }
}
