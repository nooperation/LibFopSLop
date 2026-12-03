using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Views
{
    public partial class AboutLandWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly AboutLandViewModel? _viewModel;
        private readonly SoundPreviewService _music = new();

        public AboutLandWindow()
        {
            InitializeComponent();
        }

        public AboutLandWindow(MainViewModel owner, SimParcelProperties parcel)
            : this()
        {
            _owner = owner;
            _viewModel = new AboutLandViewModel(owner, parcel);
            DataContext = _viewModel;
            _viewModel.ResidentProfileRequested += (_, agentId) =>
                _owner.RequestResidentProfile(agentId, _viewModel.OwnerName);
            _viewModel.GroupInfoRequested += (_, groupId) =>
                _owner.RequestGroupInfo(groupId, _viewModel.OwnerName);
            _viewModel.PlayMusicRequested += (_, _) => PlayParcelMusic();
            _viewModel.StopMusicRequested += (_, _) => _music.Stop();
            Opened += (_, _) =>
            {
                if (_viewModel.RefreshCommand.CanExecute(null))
                {
                    _viewModel.RefreshCommand.Execute(null);
                }
            };
            Closed += (_, _) =>
            {
                _music.Stop();
                _music.Dispose();
            };
        }

        private void PlayParcelMusic()
        {
            if (_viewModel is null || _owner is null)
            {
                return;
            }

            var url = _viewModel.Parcel.MusicUrl;
            if (string.IsNullOrWhiteSpace(url))
            {
                _owner.Announcer.Announce("This parcel has no music stream.", AnnouncementPriority.Polite);
                return;
            }

            try
            {
                _music.PlayStream(url);
                _owner.Announcer.Announce("Parcel music started.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                _owner.Announcer.Announce(
                    $"Parcel music could not be played: {exception.Message}",
                    AnnouncementPriority.Assertive);
            }
        }

        private void OnOwnerClick(object? sender, RoutedEventArgs e)
        {
            _viewModel?.OpenOwner();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
