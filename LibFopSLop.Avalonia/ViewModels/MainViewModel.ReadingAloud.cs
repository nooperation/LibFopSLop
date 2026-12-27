using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        /// <summary>Reads what is announced aloud (<see cref="ViewerSettings.SelfVoicing"/>).</summary>
        public bool ReadsAloud
        {
            get => _settings.SelfVoicing;
            set
            {
                if (_settings.SelfVoicing == value)
                {
                    return;
                }

                _settings.SelfVoicing = value;
                _settings.Save();
                Announcer.ApplySettings(_settings);
                OnPropertyChanged();
                Announcer.Announce(value ? "Messages are read aloud." : "Messages are not read aloud.", AnnouncementPriority.Polite);
            }
        }

        /// <summary>Silence for now: what comes in next is read again.</summary>
        public RelayCommand StopSpeakingCommand => field ??= new RelayCommand(Announcer.CancelSpeech);
    }
}
