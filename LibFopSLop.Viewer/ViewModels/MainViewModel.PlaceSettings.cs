using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Settings that apply by themselves in a region or on a parcel, and go back when leaving it.</summary>
    public sealed partial class MainViewModel
    {
        private (string Region, string Parcel)? _placeSettingsCheckedAt;

        public event EventHandler? PlaceSettingsRequested;

        public IReadOnlyList<PlaceSettings> PlaceSettings =>
            [.. _settings.PlaceSettings.OrderBy(static place => place.PlaceText, StringComparer.CurrentCultureIgnoreCase)];

        public IReadOnlyDictionary<PlaceSetting, PlaceLoan> PlaceLoans => _settings.PlaceLoans;

        public void RequestPlaceSettings() => PlaceSettingsRequested?.Invoke(this, EventArgs.Empty);

        /// <summary>The value in force now.</summary>
        public double GetPlaceSetting(PlaceSetting setting)
        {
            return setting switch
            {
                PlaceSetting.DrawDistance => WorldDrawDistance,
                PlaceSetting.AllSounds => MasterVolumePercent,
                PlaceSetting.Music => MusicVolumePercent,
                PlaceSetting.Sounds => Percent(_settings.AudioLevelSfx),
                PlaceSetting.Ambient => Percent(_settings.AudioLevelAmbient),
                PlaceSetting.Voice => Percent(_settings.AudioLevelVoice),
                _ => (double)ShownPeople,
            };

            static double Percent(double level) => Math.Round(Math.Clamp(level, 0d, 1d) * 100d);
        }

        /// <summary>The user's usual value: the one from before while a place has lent another.</summary>
        public double GetUsualSetting(PlaceSetting setting)
        {
            var now = GetPlaceSetting(setting);
            return _settings.PlaceLoans.TryGetValue(setting, out var loan) && Math.Abs(loan.Lent - now) < 0.5 ? loan.Before : now;
        }

        /// <summary>Keeps settings for a place from now on. They replace what was set for the same place.</summary>
        public PlaceSettings? SetPlaceSettings(string region, string? parcel, IReadOnlyDictionary<PlaceSetting, double> values)
        {
            var place = new PlaceSettings(region, parcel, values.ToDictionary(static pair => pair.Key, static pair => Services.PlaceSettings.Clean(pair.Key, pair.Value)));
            if (Services.PlaceSettings.IsValid(place) == false)
            {
                return null;
            }

            _settings.PlaceSettings.RemoveAll(other => other.IsSamePlace(region, parcel));
            _settings.PlaceSettings.Add(place);
            _settings.Save();
            _placeSettingsCheckedAt = null;
            DiagnosticsHub.Record("place-settings", "Place kept.", new { place.PlaceText, place.ValuesText });
            return place;
        }

        public void RemovePlaceSettings(PlaceSettings place)
        {
            if (_settings.PlaceSettings.RemoveAll(other => other.IsSamePlace(place.RegionName, place.ParcelName)) > 0)
            {
                _settings.Save();
                _placeSettingsCheckedAt = null;
                DiagnosticsHub.Record("place-settings", "Place removed.", new { place.PlaceText });
            }
        }

        private void ForgetPlaceSettingsPlace()
        {
            _placeSettingsCheckedAt = null;
        }

        private void TickPlaceSettings()
        {
            if ((_settings.PlaceSettings.Count == 0 && _settings.PlaceLoans.Count == 0)
                || FindTagPlace() is not { } here
                || here == _placeSettingsCheckedAt)
            {
                return;
            }

            _placeSettingsCheckedAt = here;
            var place = Services.PlaceSettings.Find(_settings.PlaceSettings, here.Region, here.Parcel);
            var before = _settings.PlaceLoans.ToArray();
            var changes = PlaceLoan.Arrive(_settings.PlaceLoans, place?.Values, GetPlaceSetting);
            foreach (var (setting, value) in changes)
            {
                ApplyPlaceSetting(setting, value);
            }

            if (changes.Count == 0 && before.SequenceEqual(_settings.PlaceLoans))
            {
                return;
            }

            _settings.Save();
            if (changes.Count > 0)
            {
                NotifySoundPreferences();
                AddSystemMessage(place is null
                    ? $"Your usual settings are back: {Services.PlaceSettings.Describe(changes)}."
                    : $"Set for this place: {Services.PlaceSettings.Describe(changes)}.", ChatMessageKind.System);
            }

            DiagnosticsHub.Record("place-settings", "Checked a place.", new { place = place?.PlaceText, changes = Services.PlaceSettings.Describe(changes), lent = _settings.PlaceLoans.Count });
        }

        private void ApplyPlaceSetting(PlaceSetting setting, double value)
        {
            switch (setting)
            {
                case PlaceSetting.DrawDistance:
                    WorldDrawDistance = (int)value;
                    break;
                case PlaceSetting.AllSounds:
                    MasterVolumePercent = value;
                    break;
                case PlaceSetting.Music:
                    MusicVolumePercent = value;
                    break;
                case PlaceSetting.Sounds:
                    _settings.AudioLevelSfx = value / 100d;
                    break;
                case PlaceSetting.Ambient:
                    _settings.AudioLevelAmbient = value / 100d;
                    break;
                case PlaceSetting.Voice:
                    _settings.AudioLevelVoice = value / 100d;
                    break;
                case PlaceSetting.People:
                    ShownPeople = (ShownPeople)(int)value;
                    break;
            }
        }
    }
}
