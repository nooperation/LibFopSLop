using System.Collections.ObjectModel;
using System.Numerics;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public enum SearchCategory
    {
        People,
        Groups,
        Places,
        Events,
        Classifieds,
    }

    public sealed class SearchResultRow : ObservableObject
    {
        private static readonly IBrush[] InitialBrushes =
        [
            new ImmutableSolidColorBrush(Color.Parse("#3D7DD8")),
            new ImmutableSolidColorBrush(Color.Parse("#25935F")),
            new ImmutableSolidColorBrush(Color.Parse("#B64E86")),
            new ImmutableSolidColorBrush(Color.Parse("#8E6BC8")),
            new ImmutableSolidColorBrush(Color.Parse("#2B8F98")),
            new ImmutableSolidColorBrush(Color.Parse("#C0611F")),
            new ImmutableSolidColorBrush(Color.Parse("#5E6B7A")),
        ];

        private Bitmap? _avatarImage;
        private bool _avatarLoading;
        private bool _avatarImageAttempted;

        public SearchResultRow(
            SearchCategory category,
            string title,
            string subtitle,
            object payload,
            string primaryLabel,
            string secondaryLabel = "")
        {
            Category = category;
            Title = title;
            Subtitle = subtitle;
            Payload = payload;
            PrimaryLabel = primaryLabel;
            SecondaryLabel = secondaryLabel;
        }

        public SearchCategory Category { get; }
        public string Title { get; }
        public string Subtitle { get; }
        public object Payload { get; }
        public string PrimaryLabel { get; }
        public string SecondaryLabel { get; }
        public bool HasSecondary => SecondaryLabel.Length > 0;
        public string AccessibleName => $"{Title}. {Subtitle}";
        public bool IsPerson => Category == SearchCategory.People;
        public Guid AgentId => Payload is DirectoryPerson person ? person.AgentId : Guid.Empty;
        public string Initial => string.IsNullOrWhiteSpace(Title) ? "?" : Title.Trim()[..1].ToUpperInvariant();
        public IBrush InitialBrush => InitialBrushes[(AgentId.GetHashCode() & 0x7FFFFFFF) % InitialBrushes.Length];
        public string AvatarImageAlt => $"Profile picture of {Title}";
        public bool HasAvatarImage => AvatarImage is not null;
        public bool HasNoAvatarImage => AvatarImage is null;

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

        public async Task EnsureAvatarImageAsync(SecondLifeClient client, TextureImageService textures, CancellationToken token)
        {
            if (IsPerson == false || AgentId == Guid.Empty || AvatarImage is not null || _avatarLoading || _avatarImageAttempted)
            {
                return;
            }

            _avatarLoading = true;
            _avatarImageAttempted = true;
            try
            {
                var profile = await client.Avatar.GetAgentProfileAsync(AgentId, token).ConfigureAwait(true);
                if (profile.SlImageId != Guid.Empty)
                {
                    AvatarImage = await textures.GetTextureAsync(client, profile.SlImageId, token).ConfigureAwait(true);
                }
            }
            catch (Exception) when (token.IsCancellationRequested == false)
            {
                // The coloured initial stays when a profile picture is unavailable.
            }
            finally
            {
                _avatarLoading = false;
            }
        }
    }

    /// <summary>Directory search over people, groups, places, events, and classifieds.</summary>
    public sealed class SearchViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private string _query = string.Empty;
        private int _categoryIndex;
        private SearchResultRow? _selectedResult;
        private string _detailText = string.Empty;
        private string _status = "Enter a search and choose a category.";
        private string _errorMessage = string.Empty;
        private bool _isBusy;

        public SearchViewModel(MainViewModel owner)
        {
            _owner = owner;
            SearchCommand = new AsyncRelayCommand(SearchAsync, () => !IsBusy && Query.Trim().Length > 0, ReportError);
            PrimaryCommand = new AsyncRelayCommand(RunPrimaryAsync, () => SelectedResult is not null, ReportError);
            SecondaryCommand = new AsyncRelayCommand(RunSecondaryAsync, () => SelectedResult?.HasSecondary == true, ReportError);
        }

        public IReadOnlyList<string> Categories { get; } = ["People", "Groups", "Places", "Events", "Classifieds"];
        public ObservableCollection<SearchResultRow> Results { get; } = [];

        public string Query
        {
            get => _query;
            set
            {
                if (SetProperty(ref _query, value))
                {
                    SearchCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public int CategoryIndex
        {
            get => _categoryIndex;
            set
            {
                if (SetProperty(ref _categoryIndex, value))
                {
                    OnPropertyChanged(nameof(PrimaryLabel));
                    OnPropertyChanged(nameof(SecondaryLabel));
                }
            }
        }

        public SearchResultRow? SelectedResult
        {
            get => _selectedResult;
            set
            {
                if (SetProperty(ref _selectedResult, value))
                {
                    DetailText = string.Empty;
                    OnPropertyChanged(nameof(PrimaryLabel));
                    OnPropertyChanged(nameof(SecondaryLabel));
                    OnPropertyChanged(nameof(HasSecondary));
                    OnPropertyChanged(nameof(ShowPrimaryAction));
                    OnPropertyChanged(nameof(ShowSecondaryAction));
                    PrimaryCommand.RaiseCanExecuteChanged();
                    SecondaryCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string PrimaryLabel => SelectedResult?.PrimaryLabel ?? "Action";
        public string SecondaryLabel => SelectedResult?.SecondaryLabel ?? "More";
        public bool HasSecondary => SelectedResult?.HasSecondary == true;
        public bool ShowPrimaryAction => SelectedResult is { IsPerson: false };
        public bool ShowSecondaryAction => SelectedResult is { IsPerson: false, HasSecondary: true };

        public string DetailText
        {
            get => _detailText;
            private set
            {
                if (SetProperty(ref _detailText, value))
                {
                    OnPropertyChanged(nameof(HasDetail));
                }
            }
        }

        public bool HasDetail => DetailText.Length > 0;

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

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    SearchCommand.RaiseCanExecuteChanged();
                    PrimaryCommand.RaiseCanExecuteChanged();
                    SecondaryCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public AsyncRelayCommand SearchCommand { get; }
        public AsyncRelayCommand PrimaryCommand { get; }
        public AsyncRelayCommand SecondaryCommand { get; }

        private SearchCategory Category => (SearchCategory)Math.Clamp(CategoryIndex, 0, 4);

        private async Task SearchAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            DetailText = string.Empty;
            Results.Clear();
            Status = $"Searching {Categories[CategoryIndex]}…";
            var peopleRows = new List<SearchResultRow>();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                var token = timeout.Token;
                var query = Query.Trim();
                switch (Category)
                {
                    case SearchCategory.People:
                        foreach (var person in await client.Directory.FindPeopleAsync(query, cancellationToken: token).ConfigureAwait(true))
                        {
                            var subtitle = $"{(person.Online ? "Online" : "Offline")}{(string.IsNullOrWhiteSpace(person.Group) ? string.Empty : $", {person.Group}")}";
                            var row = new SearchResultRow(SearchCategory.People, person.DisplayName, subtitle, person, "Instant message", "Profile");
                            Results.Add(row);
                            peopleRows.Add(row);
                        }

                        break;
                    case SearchCategory.Groups:
                        foreach (var group in await client.Directory.FindGroupsAsync(query, cancellationToken: token).ConfigureAwait(true))
                        {
                            Results.Add(new SearchResultRow(SearchCategory.Groups, group.Name, $"{group.Members:N0} members", group, "Group info"));
                        }

                        break;
                    case SearchCategory.Places:
                        foreach (var place in await client.Directory.FindPlacesAsync(query, cancellationToken: token).ConfigureAwait(true))
                        {
                            var subtitle = $"{place.Dwell:N1} dwell{(place.ForSale ? ", for sale" : string.Empty)}{(place.Auction ? ", auction" : string.Empty)}";
                            Results.Add(new SearchResultRow(SearchCategory.Places, place.Name, subtitle, place, "Teleport to place", "Details"));
                        }

                        break;
                    case SearchCategory.Events:
                        foreach (var searchEvent in await client.Directory.FindEventsAsync(query, cancellationToken: token).ConfigureAwait(true))
                        {
                            Results.Add(new SearchResultRow(SearchCategory.Events, searchEvent.Name, searchEvent.Date, searchEvent, "Event details", "Teleport to event"));
                        }

                        break;
                    case SearchCategory.Classifieds:
                        foreach (var classified in await client.Directory.FindClassifiedsAsync(query, cancellationToken: token).ConfigureAwait(true))
                        {
                            var subtitle = $"L${classified.PriceForListing:N0}, expires {classified.ExpirationDate.LocalDateTime:d}";
                            Results.Add(new SearchResultRow(SearchCategory.Classifieds, classified.Name, subtitle, classified, "Classified details"));
                        }

                        break;
                }

                Status = Results.Count == 0 ? "No matches." : $"{Results.Count} result{(Results.Count == 1 ? string.Empty : "s")}.";
                SelectedResult = Results.FirstOrDefault();
                if (peopleRows.Count > 0)
                {
                    _ = LoadPeopleImagesAsync(client, peopleRows);
                }

                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "The search failed.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task LoadPeopleImagesAsync(SecondLifeClient client, IReadOnlyList<SearchResultRow> rows)
        {
            try
            {
                using var gate = new SemaphoreSlim(3);
                await Task.WhenAll(rows.Select(async row =>
                {
                    await gate.WaitAsync(_owner.SessionToken).ConfigureAwait(true);
                    try
                    {
                        await row.EnsureAvatarImageAsync(client, _owner.Textures, _owner.SessionToken).ConfigureAwait(true);
                    }
                    finally
                    {
                        gate.Release();
                    }
                })).ConfigureAwait(true);
            }
            catch (Exception)
            {
                // Profile pictures are optional; the coloured initials remain.
            }
        }

        private async Task RunPrimaryAsync()
        {
            if (SelectedResult is not { } row)
            {
                return;
            }

            switch (row.Payload)
            {
                case DirectoryGroup group:
                    _owner.RequestGroupInfo(group.GroupId, group.Name);
                    break;
                case DirectoryPlace place:
                    await TeleportToPlaceAsync(place).ConfigureAwait(true);
                    break;
                case DirectoryEvent searchEvent:
                    await ShowEventDetailsAsync(searchEvent).ConfigureAwait(true);
                    break;
                case DirectoryClassified classified:
                    await ShowClassifiedDetailsAsync(classified).ConfigureAwait(true);
                    break;
            }
        }

        private async Task RunSecondaryAsync()
        {
            if (SelectedResult is not { } row)
            {
                return;
            }

            switch (row.Payload)
            {
                case DirectoryPlace place:
                    await ShowPlaceDetailsAsync(place).ConfigureAwait(true);
                    break;
                case DirectoryEvent searchEvent:
                    await TeleportToEventAsync(searchEvent).ConfigureAwait(true);
                    break;
            }
        }

        private async Task TeleportToPlaceAsync(DirectoryPlace place)
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                Status = $"Looking up {place.Name}…";
                var info = await client.Parcels.RequestParcelInfoAsync(place.ParcelId, _owner.SessionToken).ConfigureAwait(true);
                DetailText = FormatParcel(info);
                await TeleportToGlobalAsync(info.GlobalPosition.X, info.GlobalPosition.Y, info.GlobalPosition.Z, info.Name).ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task ShowPlaceDetailsAsync(DirectoryPlace place)
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var info = await client.Parcels.RequestParcelInfoAsync(place.ParcelId, _owner.SessionToken).ConfigureAwait(true);
                DetailText = FormatParcel(info);
                Status = $"Details for {info.Name}.";
                _owner.Announcer.Announce(DetailText, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private static string FormatParcel(Protocol.Wire.ParcelInfo info)
        {
            return $"{info.Name}\nRegion: {info.SimName}\nDescription: {info.Description}\nArea: {info.ActualArea:N0} square meters\nDwell: {info.Dwell:N1}\nSale price: L${info.SalePrice:N0}";
        }

        private async Task ShowEventDetailsAsync(DirectoryEvent searchEvent)
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var info = await client.Directory.GetEventInfoAsync(searchEvent.EventId, _owner.SessionToken).ConfigureAwait(true);
                DetailText = $"{info.Name}\nBy {info.Creator}\n{info.Date}\nRegion: {info.SimName}\n{info.Description}";
                Status = $"Event details for {info.Name}.";
                _owner.Announcer.Announce(DetailText, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task TeleportToEventAsync(DirectoryEvent searchEvent)
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var info = await client.Directory.GetEventInfoAsync(searchEvent.EventId, _owner.SessionToken).ConfigureAwait(true);
                DetailText = $"{info.Name}\nBy {info.Creator}\n{info.Date}\nRegion: {info.SimName}\n{info.Description}";
                await TeleportToGlobalAsync(info.GlobalX, info.GlobalY, info.GlobalZ, info.Name).ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task TeleportToGlobalAsync(double globalX, double globalY, double globalZ, string label)
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            var handle = RegionsClient.HandleFromGlobal(globalX, globalY);
            var position = new Vector3(
                (float)(globalX - Math.Floor(globalX / 256) * 256),
                (float)(globalY - Math.Floor(globalY / 256) * 256),
                (float)Math.Max(0, globalZ));
            Status = $"Teleporting to {label}…";
            var entered = await client.Teleport.ToRegionAsync(handle, position, Vector3.UnitX, _owner.SessionToken).ConfigureAwait(true);
            Status = $"Arrived in {entered.Name}.";
            _owner.Announcer.Announce($"Arrived in {entered.Name}.", AnnouncementPriority.Polite);
        }

        private async Task ShowClassifiedDetailsAsync(DirectoryClassified classified)
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var details = await client.Avatar.GetClassifiedAsync(classified.ClassifiedId, _owner.SessionToken).ConfigureAwait(true);
                var expires = DateTimeOffset.FromUnixTimeSeconds(details.ExpirationDate).LocalDateTime;
                DetailText = $"{details.Name}\n{details.Description}\nPrice: L${details.PriceForListing:N0}\nExpires: {expires:d}";
                Status = $"Classified details for {details.Name}.";
                _owner.Announcer.Announce(DetailText, AnnouncementPriority.Polite);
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
