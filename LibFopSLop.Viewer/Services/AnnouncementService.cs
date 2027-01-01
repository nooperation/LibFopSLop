using System.Diagnostics;
using System.Runtime.Versioning;
using System.Speech.Synthesis;
using Avalonia.Threading;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Services
{
    public enum AnnouncementPriority
    {
        Polite,
        Assertive,
    }

    public enum WindowSpeech
    {
        None,
        Said,
        SaidByItsStatusLine,
    }

    /// <param name="IsChat">A line of chat being read out, rather than what the viewer itself has to say.</param>
    public sealed record Announcement(string Text, AnnouncementPriority Priority, bool IsChat = false);

    /// <summary>
    /// Delivers screen-reader announcements through Avalonia's UI Automation live region and,
    /// when enabled, optional self-voicing through SAPI. Call <see cref="Announce"/> on the UI thread.
    /// </summary>
    public sealed class AnnouncementService : ObservableObject, IDisposable
    {
        private ViewerSettings _settings;
        private SpeechSynthesizer? _synthesizer;
        private string _liveText = string.Empty;
        private string _urgentLiveText = string.Empty;
        private readonly LiveLines _polite;
        private readonly LiveLines _urgent;
        private bool _disposed;
        private bool _isOtherWindowInUse;
        // SpeakCompleted may come on another thread
        private readonly Lock _speechGate = new();
        private readonly SpeechQueue _speech = new();
        private bool _isSpeaking;
        private string? _lastSpoken;

        public AnnouncementService(ViewerSettings settings)
        {
            _settings = settings;
            _polite = new LiveLines(text => LiveText = text, static (action, time) => DispatcherTimer.RunOnce(action, time));
            _urgent = new LiveLines(text => UrgentLiveText = text, static (action, time) => DispatcherTimer.RunOnce(action, time));
        }

        /// <summary>Bound to a visible TextBlock whose LiveSetting is Polite.</summary>
        public string LiveText
        {
            get => _liveText;
            private set => SetProperty(ref _liveText, value);
        }

        /// <summary>Bound to a visible TextBlock whose LiveSetting is Assertive.</summary>
        public string UrgentLiveText
        {
            get => _urgentLiveText;
            private set => SetProperty(ref _urgentLiveText, value);
        }

        public event EventHandler<Announcement>? Announced;

        /// <summary>
        /// Says a text in the window in use when that is not the main one. Most of what is announced is also put in the status line
        /// of a window, before or after, and would be heard twice.
        /// </summary>
        public Func<string, AnnouncementPriority, WindowSpeech>? SayInWindow { get; set; }

        /// <summary>Does something once the current work of the window is done.</summary>
        internal Action<Action> Later { get; init; } = static action => Dispatcher.UIThread.Post(action, DispatcherPriority.Background);

        /// <summary>The status bar is silent then: <see cref="SayInWindow"/> says it where the keyboard is.</summary>
        public bool IsOtherWindowInUse
        {
            get => _isOtherWindowInUse;
            set => SetProperty(ref _isOtherWindowInUse, value);
        }

        /// <param name="aloud">What the voice says instead of <paramref name="text"/>.</param>
        public void Announce(string text, AnnouncementPriority priority = AnnouncementPriority.Polite, string? aloud = null)
        {
            if (_disposed || string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            var normalized = NormalizeForSpeech(text);
            SayAgain(normalized, priority);

            Announced?.Invoke(this, new Announcement(normalized, priority, aloud is not null));
            if (_settings.SelfVoicing == true)
            {
                Speak(SpokenText.For(aloud is null ? normalized : NormalizeForSpeech(aloud)), priority);
            }
        }

        /// <summary>Only for a screen reader: not by the voice, and not to those who listen to <see cref="Announced"/>.</summary>
        public void SayAgain(string text, AnnouncementPriority priority)
        {
            var lines = priority == AnnouncementPriority.Assertive ? _urgent : _polite;
            if (SayInWindow is not { } say)
            {
                lines.Add(text);
                return;
            }

            // After the status line of the window got its text
            Later(
                () =>
                {
                    if (_disposed == false && say(text, priority) != WindowSpeech.SaidByItsStatusLine)
                    {
                        lines.Add(text);
                    }
                });
        }

        /// <summary>Takes the last urgent text off the status bar once it no longer holds, such as why a sign-in failed.</summary>
        public void ClearUrgent() => _urgent.Clear();

        internal object SpeechDiagnostics
        {
            get
            {
                lock (_speechGate)
                {
                    return new { isOn = _settings.SelfVoicing, isSpeaking = _isSpeaking, waiting = _speech.Count, leftOut = _speech.LeftOutTotal, last = _lastSpoken };
                }
            }
        }

        /// <summary>Stops speech immediately, with everything that waits.</summary>
        public void CancelSpeech()
        {
            lock (_speechGate)
            {
                _speech.Clear();
            }

            if (!OperatingSystem.IsWindows() || _synthesizer is null)
            {
                return;
            }

            try
            {
                _synthesizer.SpeakAsyncCancelAll();
            }
            catch (InvalidOperationException)
            {
            }
        }

        public void ApplySettings(ViewerSettings settings)
        {
            _settings = settings;
            if (settings.SelfVoicing == false)
            {
                CancelSpeech();
            }

            if (_synthesizer is not null && OperatingSystem.IsWindows())
            {
                ApplySpeechSettings(_synthesizer);
            }
        }

        /// <summary>Installed SAPI voice names. Empty on platforms without SAPI.</summary>
        public static IReadOnlyList<string> GetInstalledVoices()
        {
            if (!OperatingSystem.IsWindows())
            {
                return Array.Empty<string>();
            }

            try
            {
                return GetInstalledVoiceNames();
            }
            catch (Exception exception) when (exception is PlatformNotSupportedException or InvalidOperationException)
            {
                Debug.WriteLine($"Could not enumerate voices: {exception}");
                return Array.Empty<string>();
            }
        }

        [SupportedOSPlatform("windows")]
        private static IReadOnlyList<string> GetInstalledVoiceNames()
        {
            using var synthesizer = new SpeechSynthesizer();
            return synthesizer.GetInstalledVoices()
                .Where(voice => voice.Enabled && !string.IsNullOrWhiteSpace(voice.VoiceInfo.Name))
                .Select(voice => voice.VoiceInfo.Name!)
                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }

        private void Speak(string text, AnnouncementPriority priority)
        {
            if (!OperatingSystem.IsWindows() || _settings.SelfVoicingVolume <= 0)
            {
                return;
            }

            try
            {
                var synthesizer = GetSynthesizer();
                bool interrupts;
                lock (_speechGate)
                {
                    _speech.Rate = Math.Clamp(_settings.SelfVoicingRate, -10, 10);
                    _speech.Add(text, priority == AnnouncementPriority.Assertive);
                    interrupts = _isSpeaking && priority == AnnouncementPriority.Assertive;
                }

                if (interrupts)
                {
                    // Its end starts the next one, which is this
                    synthesizer.SpeakAsyncCancelAll();
                    return;
                }

                SpeakNext(synthesizer);
            }
            catch (Exception exception) when (exception is PlatformNotSupportedException or InvalidOperationException)
            {
                Debug.WriteLine($"Self-voicing failed: {exception}");
            }
        }

        [SupportedOSPlatform("windows")]
        private void SpeakNext(SpeechSynthesizer synthesizer)
        {
            string? text;
            lock (_speechGate)
            {
                if (_isSpeaking || _disposed || (text = _speech.Next()) is null)
                {
                    return;
                }

                _isSpeaking = true;
                _lastSpoken = text;
            }

            try
            {
                synthesizer.SpeakAsync(text);
            }
            catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException)
            {
                lock (_speechGate)
                {
                    _isSpeaking = false;
                }

                Debug.WriteLine($"Self-voicing failed: {exception}");
            }
        }

        [SupportedOSPlatform("windows")]
        private void OnSpeakCompleted(object? sender, SpeakCompletedEventArgs e)
        {
            lock (_speechGate)
            {
                _isSpeaking = false;
            }

            if (sender is SpeechSynthesizer synthesizer)
            {
                SpeakNext(synthesizer);
            }
        }

        [SupportedOSPlatform("windows")]
        private SpeechSynthesizer GetSynthesizer()
        {
            if (_synthesizer is not null)
            {
                return _synthesizer;
            }

            var synthesizer = new SpeechSynthesizer();
            synthesizer.SetOutputToDefaultAudioDevice();
            ApplySpeechSettings(synthesizer);
            synthesizer.SpeakCompleted += OnSpeakCompleted;
            _synthesizer = synthesizer;
            return synthesizer;
        }

        [SupportedOSPlatform("windows")]
        private void ApplySpeechSettings(SpeechSynthesizer synthesizer)
        {
            synthesizer.Rate = Math.Clamp(_settings.SelfVoicingRate, -10, 10);
            synthesizer.Volume = Math.Clamp(_settings.SelfVoicingVolume, 0, 100);
            if (string.IsNullOrWhiteSpace(_settings.SelfVoicingVoice))
            {
                return;
            }

            try
            {
                var match = synthesizer.GetInstalledVoices()
                    .FirstOrDefault(voice => voice.Enabled
                        && string.Equals(voice.VoiceInfo.Name, _settings.SelfVoicingVoice, StringComparison.OrdinalIgnoreCase));
                if (match?.VoiceInfo.Name is { Length: > 0 } voiceName)
                {
                    synthesizer.SelectVoice(voiceName);
                }
            }
            catch (ArgumentException)
            {
                // The remembered voice disappeared with an OS or language-pack change. Keep the default.
            }
        }

        private static string NormalizeForSpeech(string text)
        {
            return text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        public void Dispose()
        {
            if (_disposed == true)
            {
                return;
            }

            _disposed = true;
            if (OperatingSystem.IsWindows() && _synthesizer is not null)
            {
                try
                {
                    _synthesizer.SpeakAsyncCancelAll();
                    _synthesizer.Dispose();
                }
                catch (ObjectDisposedException)
                {
                }

                _synthesizer = null;
            }
        }
    }
}
