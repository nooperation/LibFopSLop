using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Personal lighting (<c>LLFloaterEnvironmentAdjust</c>): opening it freezes the sky now showing into a local
    /// fixed sky (<c>captureCurrentEnvironment</c>, llfloaterenvironmentadjust.cpp:214-246) that wins over experience,
    /// parcel and region environments (ENV_LOCAL is ahead of ENV_PUSH in LLEnvironment's selection order) and stays
    /// across region changes until Reset (<c>clearEnvironment(ENV_LOCAL)</c>, :248-262). Edits rebuild only the sky
    /// document and re-resolve the lighting sample (uniforms); reflection probes are re-captured once the edits pause,
    /// and no geometry is rebuilt.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private static readonly TimeSpan PersonalProbeRefreshDelay = TimeSpan.FromMilliseconds(250);
        private LlsdXml.Map? _personalSky;
        private DispatcherTimer? _personalProbeTimer;

        public event EventHandler? PersonalLightingRequested;

        public void RequestPersonalLighting()
        {
            PersonalLightingRequested?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>True while a personal sky overrides the shared environment.</summary>
        public bool PersonalLightingActive => _personalSky is not null;

        /// <summary>Freezes the current parcel/region sky as the personal sky (no-op when one is active).</summary>
        public bool BeginPersonalLighting()
        {
            if (_personalSky is not null)
            {
                return true;
            }

            var baseSettings = _parcelEnvironmentSettings ?? _regionEnvironmentSettings ?? _environmentSettings;
            if (baseSettings is null
                || WorldPersonalSky.Capture(baseSettings, DateTimeOffset.UtcNow, EffectiveForcedEnvironmentPosition, CurrentEnvironmentAltitude) is not { } sky)
            {
                return false;
            }

            _personalSky = sky;
            ApplyEnvironmentSelection(0);
            OnPropertyChanged(nameof(PersonalLightingActive));
            DiagnosticsHub.Record("personal-lighting", "Personal lighting captured.", new { source = baseSettings.Name });
            return true;
        }

        /// <summary>Drops the personal sky; the shared environment returns instantly.</summary>
        public void ResetPersonalLighting()
        {
            if (_personalSky is null)
            {
                return;
            }

            _personalSky = null;
            _personalProbeTimer?.Stop();
            ApplyEnvironmentSelection(0);
            OnPropertyChanged(nameof(PersonalLightingActive));
            DiagnosticsHub.Record("personal-lighting", "Personal lighting reset.", new { source = ActiveEnvironmentSource });
        }

        public float? GetPersonalSkyValue(string id)
        {
            return _personalSky is { } sky ? WorldPersonalSky.Get(sky, id) : null;
        }

        /// <summary>Applies one control change to the personal sky and re-resolves the lighting.</summary>
        public void SetPersonalSkyValue(string id, float value)
        {
            if (_personalSky is not { } sky)
            {
                return;
            }

            _personalSky = WorldPersonalSky.Set(sky, id, value);
            if (BuildPersonalEnvironmentSettings() is not { } settings)
            {
                return;
            }

            // Install directly: an edit is not a document change, so no transition, texture queue or immediate
            // probe recapture.
            _environmentSettings = settings;
            _environmentTransitionFrom = null;
            _environmentTransitionTimer.Stop();
            _lastEnvironmentPosition = double.NaN;
            _lastEnvironmentTrack = -1;
            RefreshEnvironmentLighting();
            if (_personalProbeTimer is null)
            {
                _personalProbeTimer = new DispatcherTimer { Interval = PersonalProbeRefreshDelay };
                _personalProbeTimer.Tick += (_, _) =>
                {
                    _personalProbeTimer!.Stop();
                    RenderScene.MarkProbesStale();
                };
            }

            _personalProbeTimer.Stop();
            _personalProbeTimer.Start();
        }

        /// <summary>The personal fixed sky over the current parcel/region document (its water and day length stay live).</summary>
        private EnvironmentSettings? BuildPersonalEnvironmentSettings()
        {
            if (_personalSky is not { } sky)
            {
                return null;
            }

            var baseSettings = _parcelEnvironmentSettings ?? _regionEnvironmentSettings;
            return MergePushedEnvironment(baseSettings, sky, null, baseSettings?.DayLength ?? 14400, baseSettings?.DayOffset ?? 0) with
            {
                Name = "Personal lighting",
                TrackAltitudes = [],
            };
        }
    }
}
