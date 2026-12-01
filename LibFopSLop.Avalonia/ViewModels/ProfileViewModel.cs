using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Loads and edits one resident profile.</summary>
    public sealed class ProfileViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private string _displayName;
        private string _about = string.Empty;
        private string _firstLifeAbout = string.Empty;
        private string _notes = string.Empty;
        private string _memberSince = string.Empty;
        private string _online = string.Empty;
        private string _groups = string.Empty;
        private string _picks = string.Empty;
        private string _status = "Loading profile…";
        private string _errorMessage = string.Empty;
        private bool _isLoading;
        private bool _canEdit;
        private Bitmap? _avatarImage;
        private Bitmap? _firstLifeImage;
        private string _imageStatus = string.Empty;

        public ProfileViewModel(MainViewModel owner, Guid agentId, string name)
        {
            _owner = owner;
            AgentId = agentId;
            _displayName = name;
            IsSelf = agentId == owner.SelfId;
            LoadCommand = new AsyncRelayCommand(LoadAsync, () => !IsLoading, ReportError);
            SaveAboutCommand = new AsyncRelayCommand(SaveAboutAsync, () => CanEditAbout, ReportError);
            SaveFirstLifeCommand = new AsyncRelayCommand(SaveFirstLifeAsync, () => IsSelf, ReportError);
            SaveNotesCommand = new AsyncRelayCommand(SaveNotesAsync, () => CanEditNotes, ReportError);
        }

        public Guid AgentId { get; }
        public bool IsSelf { get; }

        public string DisplayName
        {
            get => _displayName;
            private set
            {
                if (SetProperty(ref _displayName, value))
                {
                    OnPropertyChanged(nameof(WindowTitle));
                }
            }
        }

        public string WindowTitle => $"Profile — {DisplayName}";

        public string About
        {
            get => _about;
            set => SetProperty(ref _about, value);
        }

        public string FirstLifeAbout
        {
            get => _firstLifeAbout;
            set => SetProperty(ref _firstLifeAbout, value);
        }

        public string Notes
        {
            get => _notes;
            set => SetProperty(ref _notes, value);
        }

        public string MemberSince
        {
            get => _memberSince;
            private set => SetProperty(ref _memberSince, value);
        }

        public string Online
        {
            get => _online;
            private set => SetProperty(ref _online, value);
        }

        public string Groups
        {
            get => _groups;
            private set => SetProperty(ref _groups, value);
        }

        public string Picks
        {
            get => _picks;
            private set => SetProperty(ref _picks, value);
        }

        public string Status
        {
            get => _status;
            private set => SetProperty(ref _status, value);
        }

        public string ErrorMessage
        {
            get => _errorMessage;
            private set
            {
                if (SetProperty(ref _errorMessage, value))
                {
                    OnPropertyChanged(nameof(HasError));
                }
            }
        }

        public bool HasError => ErrorMessage.Length > 0;

        public bool IsLoading
        {
            get => _isLoading;
            private set
            {
                if (SetProperty(ref _isLoading, value))
                {
                    OnPropertyChanged(nameof(CanEditNotes));
                    OnPropertyChanged(nameof(IsNotesReadOnly));
                    LoadCommand.RaiseCanExecuteChanged();
                    SaveAboutCommand.RaiseCanExecuteChanged();
                    SaveFirstLifeCommand.RaiseCanExecuteChanged();
                    SaveNotesCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public bool CanEditAbout
        {
            get => _canEdit;
            private set
            {
                if (SetProperty(ref _canEdit, value))
                {
                    OnPropertyChanged(nameof(IsAboutReadOnly));
                    SaveAboutCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public bool IsAboutReadOnly => !CanEditAbout;
        public bool IsFirstLifeReadOnly => !IsSelf;
        public bool CanEditNotes => !IsLoading;
        public bool IsNotesReadOnly => IsLoading;

        public Bitmap? AvatarImage
        {
            get => _avatarImage;
            private set
            {
                if (SetProperty(ref _avatarImage, value))
                {
                    OnPropertyChanged(nameof(HasAvatarImage));
                    OnPropertyChanged(nameof(HasNoAvatarImage));
                }
            }
        }

        public Bitmap? FirstLifeImage
        {
            get => _firstLifeImage;
            private set
            {
                if (SetProperty(ref _firstLifeImage, value))
                {
                    OnPropertyChanged(nameof(HasFirstLifeImage));
                    OnPropertyChanged(nameof(HasNoFirstLifeImage));
                }
            }
        }

        public bool HasAvatarImage => AvatarImage is not null;
        public bool HasNoAvatarImage => AvatarImage is null;
        public bool HasFirstLifeImage => FirstLifeImage is not null;
        public bool HasNoFirstLifeImage => FirstLifeImage is null;
        public string AvatarImageAlt => $"Profile picture of {DisplayName}";
        public string FirstLifeImageAlt => $"First life picture of {DisplayName}";

        public string ImageStatus
        {
            get => _imageStatus;
            private set => SetProperty(ref _imageStatus, value);
        }

        public AsyncRelayCommand LoadCommand { get; }
        public AsyncRelayCommand SaveAboutCommand { get; }
        public AsyncRelayCommand SaveFirstLifeCommand { get; }
        public AsyncRelayCommand SaveNotesCommand { get; }

        public async Task LoadAsync()
        {
            var client = _owner.Client;
            if (client is null || AgentId == Guid.Empty)
            {
                ErrorMessage = "Sign in to Second Life first.";
                Status = string.Empty;
                IsLoading = false;
                return;
            }

            IsLoading = true;
            ErrorMessage = string.Empty;
            Status = "Loading profile…";
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                var token = timeout.Token;

                try
                {
                    var document = await client.Avatar.GetAgentProfileAsync(AgentId, token).ConfigureAwait(true);
                    About = document.SlAboutText ?? string.Empty;
                    FirstLifeAbout = document.FlAboutText ?? string.Empty;
                    Notes = document.Notes ?? string.Empty;
                    MemberSince = FormatMemberSince(document.MemberSince);
                    Online = document.Online ? "Online" : "Offline";
                    Groups = document.Groups.Count == 0 ? "No groups listed." : string.Join(", ", document.Groups.Select(group => group.Name));
                    Picks = document.Picks.Count == 0 ? "No picks listed." : string.Join(", ", document.Picks.Select(pick => pick.Name));
                    CanEditAbout = IsSelf;
                }
                catch (Exception)
                {
                    var profile = await client.Avatar.GetProfileAsync(AgentId, token).ConfigureAwait(true);
                    About = profile.About ?? string.Empty;
                    FirstLifeAbout = profile.FirstLifeAbout ?? string.Empty;
                    Notes = profile.Notes;
                    MemberSince = profile.MemberSince is { } since
                        ? $"Member since {since.LocalDateTime:d}"
                        : "Member since unknown";
                    if (profile.Online is { } online)
                    {
                        Online = online == true ? "Online" : "Offline";
                    }
                    else
                    {
                        Online = string.Empty;
                    }
                    Groups = profile.Groups is { Count: > 0 }
                        ? string.Join(", ", profile.Groups.Select(group => group.Name))
                        : "No groups listed.";
                    Picks = "Picks are not available through the legacy profile service.";
                    CanEditAbout = IsSelf;
                }

                var avatarImageId = Guid.Empty;
                var firstLifeImageId = Guid.Empty;
                try
                {
                    var document = await client.Avatar.GetAgentProfileAsync(AgentId, token).ConfigureAwait(true);
                    avatarImageId = document.SlImageId;
                    firstLifeImageId = document.FlImageId;
                }
                catch (Exception)
                {
                    try
                    {
                        var profile = await client.Avatar.GetProfileAsync(AgentId, token).ConfigureAwait(true);
                        avatarImageId = profile.ImageId ?? Guid.Empty;
                        firstLifeImageId = profile.FirstLifeImageId ?? Guid.Empty;
                    }
                    catch (Exception)
                    {
                    }
                }

                await LoadImagesAsync(client, avatarImageId, firstLifeImageId, token).ConfigureAwait(true);

                if (string.IsNullOrWhiteSpace(DisplayName) || DisplayName == "Resolving name…")
                {
                    try
                    {
                        var name = await client.Names.GetAsync(AgentId, token).ConfigureAwait(true);
                        if (!string.IsNullOrWhiteSpace(name.DisplayName) && name.DisplayName != "??")
                        {
                            DisplayName = name.DisplayName;
                        }
                    }
                    catch (Exception)
                    {
                    }
                }

                Status = "Profile loaded.";
                _owner.Announcer.Announce($"Profile for {DisplayName} loaded.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Profile could not be loaded.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                IsLoading = false;
            }
        }

        private async Task LoadImagesAsync(SecondLifeClient client, Guid avatarImageId, Guid firstLifeImageId, CancellationToken token)
        {
            var loaded = 0;
            if (avatarImageId != Guid.Empty)
            {
                AvatarImage = await _owner.Textures.GetTextureAsync(client, avatarImageId, token).ConfigureAwait(true);
                if (AvatarImage is not null)
                {
                    loaded++;
                }
            }

            if (firstLifeImageId != Guid.Empty && firstLifeImageId != avatarImageId)
            {
                FirstLifeImage = await _owner.Textures.GetTextureAsync(client, firstLifeImageId, token).ConfigureAwait(true);
                if (FirstLifeImage is not null)
                {
                    loaded++;
                }
            }

            ImageStatus = loaded == 0 ? "No profile pictures were available." : "Profile pictures loaded.";
        }

        private static string FormatMemberSince(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "Member since unknown";
            }

            if (DateTimeOffset.TryParse(value, out var parsed) == true)
            {
                return $"Member since {parsed.LocalDateTime:d}";
            }

            return $"Member since {value}";
        }

        private async Task SaveAboutAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var profile = await client.Avatar.SetAboutAsync(About, _owner.SessionToken).ConfigureAwait(true);
                About = profile.About ?? About;
                _owner.Announcer.Announce("Profile description saved.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task SaveFirstLifeAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var profile = await client.Avatar.SetFirstLifeAboutAsync(FirstLifeAbout, _owner.SessionToken).ConfigureAwait(true);
                FirstLifeAbout = profile.FirstLifeAbout ?? FirstLifeAbout;
                _owner.Announcer.Announce("First life description saved.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task SaveNotesAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var profile = await client.Avatar.SetNotesAsync(AgentId, Notes, _owner.SessionToken).ConfigureAwait(true);
                Notes = profile.Notes;
                _owner.Announcer.Announce("Private notes saved.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
            _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
        }
    }
}
