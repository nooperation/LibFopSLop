using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// The live half of the Sound &amp; Media preferences: the status bar's master volume, mute-all and music level, the
    /// parcel music gain (<c>audio_update_volume</c>'s internet stream gain, llvieweraudio.cpp:466-479), and the
    /// listener velocity while seated (<c>get_listener_velocity</c>, :513-524).
    /// </summary>
    public sealed partial class MainViewModel
    {
        private float _parcelMusicGain = -1f;

        /// <summary>Raised when the effective parcel music gain changes; the window applies it to the stream.</summary>
        public event EventHandler<float>? ParcelMusicGainChanged;

        public float ParcelMusicGain => Math.Max(_parcelMusicGain, 0f) * (SleepTimer?.LoudnessAt(TrueTime.Now) ?? 1f);

        /// <summary>AudioLevelMaster as 0-100, applied at once (the status bar volume control).</summary>
        public double MasterVolumePercent
        {
            get => Math.Round(Math.Clamp(_settings.AudioLevelMaster, 0d, 1d) * 100d);
            set
            {
                var level = Math.Clamp(value, 0d, 100d) / 100d;
                if (Math.Abs(level - _settings.AudioLevelMaster) < 0.0005)
                {
                    return;
                }

                _settings.AudioLevelMaster = level;
                OnPropertyChanged();
            }
        }

        /// <summary>MuteAudio, applied at once (the status bar mute toggle).</summary>
        public bool MuteAllAudio
        {
            get => _settings.MuteAudio;
            set
            {
                if (_settings.MuteAudio == value)
                {
                    return;
                }

                _settings.MuteAudio = value;
                OnPropertyChanged();
            }
        }

        /// <summary>AudioLevelVoice as 0-100, applied at once.</summary>
        public double VoiceVolumePercent
        {
            get => _settings.AudioLevelVoice * 100;
            set
            {
                _settings.AudioLevelVoice = Math.Clamp(value / 100, 0, 1);
                OnPropertyChanged();
            }
        }

        /// <summary>EnableVoiceChat, taking hold at once: off leaves voice and any call.</summary>
        public bool IsVoiceEnabled
        {
            get => _settings.EnableVoiceChat;
            set
            {
                _settings.EnableVoiceChat = value;
                NotifyVoicePreferences();
            }
        }

        /// <summary>AudioLevelMusic as 0-100, applied at once (the parcel music volume next to the stream controls).</summary>
        public double MusicVolumePercent
        {
            get => Math.Round(Math.Clamp(_settings.AudioLevelMusic, 0d, 1d) * 100d);
            set
            {
                var level = Math.Clamp(value, 0d, 100d) / 100d;
                if (Math.Abs(level - _settings.AudioLevelMusic) < 0.0005)
                {
                    return;
                }

                _settings.AudioLevelMusic = level;
                OnPropertyChanged();
            }
        }

        /// <summary>The levels under the master volume, for the status bar's Levels button.</summary>
        public IReadOnlyList<VolumeLevel> VolumeLevels => _volumeLevels ??=
        [
            new VolumeLevel("Buttons and alerts", () => _settings.AudioLevelUi, value => _settings.AudioLevelUi = value,
                () => _settings.MuteUi, value => _settings.MuteUi = value),
            new VolumeLevel("Wind and water", () => _settings.AudioLevelAmbient, value => _settings.AudioLevelAmbient = value,
                () => _settings.MuteAmbient, value => _settings.MuteAmbient = value),
            new VolumeLevel("Sounds in the world", () => _settings.AudioLevelSfx, value => _settings.AudioLevelSfx = value,
                () => _settings.MuteSounds, value => _settings.MuteSounds = value),
            new VolumeLevel("Music", () => _settings.AudioLevelMusic, value => MusicVolumePercent = value * 100d,
                () => _settings.MuteMusic, value => _settings.MuteMusic = value),
            new VolumeLevel("Voice", () => _settings.AudioLevelVoice, value => _settings.AudioLevelVoice = value,
                () => _settings.MuteVoice, value => _settings.MuteVoice = value),
        ];

        private IReadOnlyList<VolumeLevel>? _volumeLevels;

        /// <summary>Keeps the levels when the user is done with them, rather than at every step of a slider.</summary>
        public void SaveVolumeLevels()
        {
            _settings.Save();
        }

        private void NotifySoundPreferences()
        {
            foreach (var level in _volumeLevels ?? [])
            {
                level.Notify();
            }

            OnPropertyChanged(nameof(MasterVolumePercent));
            OnPropertyChanged(nameof(MuteAllAudio));
            OnPropertyChanged(nameof(MusicVolumePercent));
        }

        /// <summary>
        /// mute x master x music x teleport fade, or 0 when music is muted. The progress (teleport/login) screen fades
        /// the stream out, as <c>LLViewerAudio</c>'s forced teleport fade does.
        /// </summary>
        private void UpdateParcelMusicGain(AudioMuteState mute)
        {
            var settings = _settings;
            var gain = mute.Muted || settings.MuteMusic || IsWorldSettling
                ? 0f
                : (float)(Math.Clamp(settings.AudioLevelMaster, 0d, 1d) * Math.Clamp(settings.AudioLevelMusic, 0d, 1d));
            if (Math.Abs(gain - _parcelMusicGain) < 0.001f)
            {
                return;
            }

            _parcelMusicGain = gain;
            ParcelMusicGainChanged?.Invoke(this, gain);
        }

        /// <summary>
        /// The listener velocity: the agent's, or while seated the velocity of the seat's root object, so a vehicle's
        /// own sounds get no false Doppler shift.
        /// </summary>
        private Vector3 ListenerVelocity(SecondLifeClient client)
        {
            if (client.Avatar.FindSeat(SelfId) is { } seat)
            {
                return seat.Velocity ?? Vector3.Zero;
            }

            return client.Avatar.Motion?.Velocity ?? Vector3.Zero;
        }

        private readonly record struct AudioMuteState(bool Muted);
    }
}
