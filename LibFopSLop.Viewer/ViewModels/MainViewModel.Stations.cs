using LibFopSLop.Avalonia.Models;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The user's own internet radio stations.</summary>
    public sealed partial class MainViewModel
    {
        private bool _isMusicOn;

        /// <summary>A stream plays or is being connected, the parcel's or a station.</summary>
        public bool IsMusicOn
        {
            get => _isMusicOn;
            internal set => SetProperty(ref _isMusicOn, value);
        }

        /// <summary>On a phone music is listened to with the screen off, whatever else is quiet then.</summary>
        public bool MusicGoesOnBehind { get; init; }

        public bool UsesMediaKeys => _settings.UseMediaKeys;

        public IReadOnlyList<MusicStation> MusicStations => [.. _settings.MusicStations.OrderBy(static station => station.Name, StringComparer.CurrentCultureIgnoreCase)];

        /// <summary>A station with the same address takes the new name.</summary>
        public void AddMusicStation(MusicStation station)
        {
            _settings.MusicStations.RemoveAll(before => before.Url == station.Url);
            _settings.MusicStations.Add(station);
            _settings.Save();
        }

        public void RemoveMusicStation(MusicStation station)
        {
            _settings.MusicStations.RemoveAll(before => before.Url == station.Url);
            _settings.Save();
        }
    }
}
