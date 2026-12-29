using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// World > Performance (llfloaterperformance.cpp): FPS auto-tune and the avatar render-time cap. Persisted like the
    /// official: TargetFPS, TuningFPSStrategy, AutoTuneLock, AutoTuneImpostorByDistEnabled and
    /// AutoTuneImpostorFarAwayDistance. Session only: AutoTuneFPS (on at start only when locked), the draw-distance
    /// range (AutoTuneRenderFarClipMin/Target) and RenderAvatarMaxART.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private bool _worldAutoTuneFps;
        private bool _worldAutoTuneInitialized;
        private int _worldAutoTuneMinimumDrawDistance = 32;
        private int _worldAutoTuneTargetDrawDistance = 256;
        private double _worldAvatarMaximumRenderTime;
        private bool _worldPerformanceProfiling;
        private WorldPerformanceTuningSettings? _worldPerformanceTuning;
        private IReadOnlySet<Guid>? _worldTuningExemptAvatars;
        private long _worldTuningExemptRevision = -1;

        /// <summary>The tuning settings the viewport binds to; rebuilt when any field changes.</summary>
        public WorldPerformanceTuningSettings WorldPerformanceTuning => _worldPerformanceTuning ??= new WorldPerformanceTuningSettings(
            WorldAutoTuneFps,
            _settings.WorldTargetFps,
            (WorldTuningStrategy)Math.Clamp(_settings.WorldTuningStrategy, 0, 2),
            _settings.WorldAutoTuneLock,
            _worldAutoTuneMinimumDrawDistance,
            _worldAutoTuneTargetDrawDistance,
            _settings.WorldAutoTuneImpostorByDistance,
            _settings.WorldAutoTuneImpostorDistance,
            _worldAvatarMaximumRenderTime,
            _worldPerformanceProfiling);

        /// <summary>Residents set to Always render, whom the render-time cap never demotes.</summary>
        public IReadOnlySet<Guid> WorldTuningExemptAvatars
        {
            get
            {
                if (_worldTuningExemptAvatars is null || _worldTuningExemptRevision != _avatarRenderModeRevision)
                {
                    var exempt = new HashSet<Guid>();
                    foreach (var (id, mode) in _settings.WorldAvatarRenderModes)
                    {
                        if (mode == WorldAvatarRenderMode.AlwaysRender)
                        {
                            exempt.Add(id);
                        }
                    }

                    _worldTuningExemptAvatars = exempt;
                    _worldTuningExemptRevision = _avatarRenderModeRevision;
                }

                return _worldTuningExemptAvatars;
            }
        }

        /// <summary>AutoTuneFPS. Off at start unless AutoTuneLock is set (Tunables::initialiseFromSettings).</summary>
        public bool WorldAutoTuneFps
        {
            get
            {
                if (_worldAutoTuneInitialized == false)
                {
                    _worldAutoTuneInitialized = true;
                    _worldAutoTuneFps = _settings.WorldAutoTuneLock;
                }

                return _worldAutoTuneFps;
            }
            set
            {
                if (WorldAutoTuneFps == value)
                {
                    return;
                }

                _worldAutoTuneFps = value;
                OnPerformanceTuningChanged();
            }
        }

        public int WorldTargetFps
        {
            get => _settings.WorldTargetFps;
            set
            {
                value = Math.Clamp(value, 1, 120);
                if (_settings.WorldTargetFps == value)
                {
                    return;
                }

                _settings.WorldTargetFps = value;
                _settings.Save();
                OnPerformanceTuningChanged();
            }
        }

        public int WorldTuningStrategy
        {
            get => Math.Clamp(_settings.WorldTuningStrategy, 0, 2);
            set
            {
                value = Math.Clamp(value, 0, 2);
                if (_settings.WorldTuningStrategy == value)
                {
                    return;
                }

                _settings.WorldTuningStrategy = value;
                _settings.Save();
                OnPerformanceTuningChanged();
            }
        }

        public IReadOnlyList<string> WorldTuningStrategyOptions { get; } = ["Avatars only", "Avatars and scene", "Scene only"];

        public bool WorldAutoTuneLock
        {
            get => _settings.WorldAutoTuneLock;
            set
            {
                if (_settings.WorldAutoTuneLock == value)
                {
                    return;
                }

                _settings.WorldAutoTuneLock = value;
                _settings.Save();
                // handleAutoTuneLockChanged sets AutoTuneFPS to the lock value.
                _worldAutoTuneFps = value;
                OnPerformanceTuningChanged();
            }
        }

        public int WorldAutoTuneMinimumDrawDistance
        {
            get => _worldAutoTuneMinimumDrawDistance;
            set
            {
                value = Math.Clamp(value, 32, 1024);
                if (_worldAutoTuneMinimumDrawDistance == value)
                {
                    return;
                }

                _worldAutoTuneMinimumDrawDistance = value;
                OnPerformanceTuningChanged();
            }
        }

        public int WorldAutoTuneTargetDrawDistance
        {
            get => _worldAutoTuneTargetDrawDistance;
            set
            {
                value = Math.Clamp(value, 32, 1024);
                if (_worldAutoTuneTargetDrawDistance == value)
                {
                    return;
                }

                _worldAutoTuneTargetDrawDistance = value;
                OnPerformanceTuningChanged();
            }
        }

        public bool WorldAutoTuneImpostorByDistance
        {
            get => _settings.WorldAutoTuneImpostorByDistance;
            set
            {
                if (_settings.WorldAutoTuneImpostorByDistance == value)
                {
                    return;
                }

                _settings.WorldAutoTuneImpostorByDistance = value;
                _settings.Save();
                OnPerformanceTuningChanged();
            }
        }

        public int WorldAutoTuneImpostorDistance
        {
            get => _settings.WorldAutoTuneImpostorDistance;
            set
            {
                value = Math.Clamp(value, 16, 256);
                if (_settings.WorldAutoTuneImpostorDistance == value)
                {
                    return;
                }

                _settings.WorldAutoTuneImpostorDistance = value;
                _settings.Save();
                OnPerformanceTuningChanged();
            }
        }

        /// <summary>RenderAvatarMaxART in milliseconds: avatars at or over it draw as impostors; 0 is unlimited.</summary>
        public double WorldAvatarMaximumRenderTime
        {
            get => _worldAvatarMaximumRenderTime;
            set
            {
                value = value <= 0 || value >= WorldPerformanceTuner.ArtUnlimitedNanoseconds / 1_000_000.0 ? 0 : value;
                if (_worldAvatarMaximumRenderTime == value)
                {
                    return;
                }

                _worldAvatarMaximumRenderTime = value;
                OnPerformanceTuningChanged();
            }
        }

        /// <summary>The Performance window is open: measure avatar render times even when nothing is tuned.</summary>
        public bool WorldPerformanceProfiling
        {
            get => _worldPerformanceProfiling;
            set
            {
                if (_worldPerformanceProfiling == value)
                {
                    return;
                }

                _worldPerformanceProfiling = value;
                OnPerformanceTuningChanged();
            }
        }

        /// <summary>Applies a change the viewport's tuner made: draw distance steps, the tuned cap and switching itself off.</summary>
        public void ApplyPerformanceTunerChanges(WorldPerformanceTuningUpdate update)
        {
            var changes = update.Changes;
            if (update.ArtCapMilliseconds is { } capMilliseconds)
            {
                WorldAvatarMaximumRenderTime = capMilliseconds;
            }

            if (changes.DrawDistance is { } drawDistance)
            {
                WorldDrawDistance = (int)MathF.Round(drawDistance);
            }

            if (changes.Disabled)
            {
                WorldAutoTuneFps = false;
            }
        }

        public event EventHandler? PerformanceRequested;

        private void OnPerformanceTuningChanged([System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
        {
            _worldPerformanceTuning = null;
            OnPropertyChanged(propertyName);
            OnPropertyChanged(nameof(WorldPerformanceTuning));
        }
    }
}
