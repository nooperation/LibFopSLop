using System.Collections.ObjectModel;
using System.Numerics;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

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
        public string AccessibleName => HasSubtitle ? $"{Title}. {Subtitle}" : Title;
        public bool HasSubtitle => Subtitle.Length > 0;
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
                    AvatarImage = await textures.GetTextureAsync(client, profile.SlImageId, token, TextureImageService.RowDimension).ConfigureAwait(true);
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
    public sealed partial class SearchViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private string _query = string.Empty;
        private int _categoryIndex;
        private int _eventDayIndex;
        private SearchResultRow? _selectedResult;
        private string _detailText = string.Empty;
        private string _status = "Enter a search and choose a category.";
        private string _errorMessage = string.Empty;
        private bool _isBusy;

        public SearchViewModel(MainViewModel owner)
        {
            _owner = owner;
            SearchCommand = new AsyncRelayCommand(SearchAsync, () => !IsBusy && (IsEventSearch || Query.Trim().Length > 0), ReportError);
            MoreCommand = new AsyncRelayCommand(LoadMoreAsync, () => IsBusy == false && HasMore, ReportError);
            PrimaryCommand = new AsyncRelayCommand(RunPrimaryAsync, () => SelectedResult is not null, ReportError);
            SecondaryCommand = new AsyncRelayCommand(RunSecondaryAsync, () => SelectedResult?.HasSecondary == true, ReportError);
            ReminderCommand = new AsyncRelayCommand(ToggleReminderAsync, () => ShowReminderAction, ReportError);
            owner.EventRemindersChanged += OnRemindersChanged;
            ShowChoices();
        }

        /// <summary>Asks for the window of a place: its picture, owner, map and picks.</summary>
        public event Action<DirectoryPlace>? PlaceRequested;

        /// <summary>Stops listening to the main view model; the window calls it when it closes.</summary>
        public void Detach()
        {
            _owner.EventRemindersChanged -= OnRemindersChanged;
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
                    OnPropertyChanged(nameof(IsEventSearch));
                    ShowChoices();
                    SearchCommand.RaiseCanExecuteChanged();
                    OnPropertyChanged(nameof(PrimaryLabel));
                    OnPropertyChanged(nameof(SecondaryLabel));
                }
            }
        }

        /// <summary>Events can be listed without a search text, by day.</summary>
        public bool IsEventSearch => Category == SearchCategory.Events;

        public IReadOnlyList<string> EventDays { get; } =
        [
            "Now and next", "Today", "Tomorrow",
            .. Enumerable.Range(2, 5).Select(static days => $"In {days} days"),
        ];

        public int EventDayIndex
        {
            get => _eventDayIndex;
            set => SetProperty(ref _eventDayIndex, value);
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
                    OnPropertyChanged(nameof(ShowReminderAction));
                    OnPropertyChanged(nameof(ReminderLabel));
                    ReminderCommand.RaiseCanExecuteChanged();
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

        /// <summary>An event that has not begun can be remembered (LLFloaterEvent's Notify button).</summary>
        public bool ShowReminderAction => SelectedResult?.Payload is DirectoryEvent searchEvent
            && (IsReminded(searchEvent) || DateTimeOffset.FromUnixTimeSeconds(searchEvent.UnixTime) > TrueTime.UtcNow);

        public string ReminderLabel => SelectedResult?.Payload is DirectoryEvent searchEvent && IsReminded(searchEvent) ? "Don't remind me" : "Remind me";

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
                    MoreCommand.RaiseCanExecuteChanged();
                    PrimaryCommand.RaiseCanExecuteChanged();
                    SecondaryCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public AsyncRelayCommand SearchCommand { get; }
        public AsyncRelayCommand MoreCommand { get; }
        public AsyncRelayCommand PrimaryCommand { get; }
        public AsyncRelayCommand SecondaryCommand { get; }
        public AsyncRelayCommand ReminderCommand { get; }

        private SearchCategory Category => (SearchCategory)Math.Clamp(CategoryIndex, 0, 4);

        // The grid sends one more than a page to say that there are more (llpaneldirbrowser.cpp:1130-1137)
        private const int PageSize = 100;

        /// <summary>One page of one search: "More results" asks for the same with another start.</summary>
        private sealed record SearchPage(SearchCategory Category, string Query, string Day, int Topic, uint Ratings, int Start);

        private SearchPage? _nextPage;

        public bool HasMore => _nextPage is not null;

        private Task SearchAsync()
        {
            _owner.RememberSearch(new RecentSearch((int)Category, Query));
            if (HasRatings && ChosenRatings == 0)
            {
                // "NoContentToSearch" (llpaneldirplaces.cpp:124-128)
                Status = "Choose at least one rating to search in.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Assertive);
                return Task.CompletedTask;
            }

            return LoadPageAsync(new SearchPage(Category, Query.Trim(), EventDay(EventDayIndex), ChosenTopic, ChosenRatings, 0));
        }

        public IReadOnlyList<RecentSearch> Recent => _owner.Settings.RecentSearches;

        public void SearchAgain(RecentSearch search)
        {
            ArgumentNullException.ThrowIfNull(search);
            CategoryIndex = search.Category;
            Query = search.Text;
            if (SearchCommand.CanExecute(null))
            {
                SearchCommand.Execute(null);
            }
        }

        public void ForgetSearches()
        {
            _owner.ForgetSearches();
            Status = "The list of your searches is empty.";
            _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
        }

        private Task LoadMoreAsync() => _nextPage is { } page ? LoadPageAsync(page) : Task.CompletedTask;

        private void SetNextPage(SearchPage? page)
        {
            _nextPage = page;
            OnPropertyChanged(nameof(HasMore));
            MoreCommand.RaiseCanExecuteChanged();
        }

        /// <summary>The rows of one page that are not listed yet, and whether another page follows.</summary>
        internal static (IReadOnlyList<SearchResultRow> Rows, bool HasMore) TakePage(IReadOnlyList<SearchResultRow> received, IEnumerable<SearchResultRow> listed)
        {
            var known = listed.Select(static row => row.Payload).ToHashSet();
            return ([.. received.Take(PageSize).Where(row => known.Contains(row.Payload) == false)], received.Count > PageSize);
        }

        private async Task LoadPageAsync(SearchPage page)
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            var isFirst = page.Start == 0;
            if (isFirst)
            {
                DetailText = string.Empty;
                _received.Clear();
                Results.Clear();
                SetNextPage(null);
            }

            Status = $"Searching {Categories[(int)page.Category]}…";
            var received = new List<SearchResultRow>();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                var token = timeout.Token;
                var query = page.Query;
                switch (page.Category)
                {
                    case SearchCategory.People:
                        foreach (var person in await client.Directory.FindPeopleAsync(query, page.Start, cancellationToken: token).ConfigureAwait(true))
                        {
                            received.Add(new SearchResultRow(SearchCategory.People, person.DisplayName, PersonNote(person), person, "Instant message", "Profile"));
                        }

                        break;
                    case SearchCategory.Groups:
                        foreach (var group in await client.Directory.FindGroupsAsync(query, page.Start, cancellationToken: token).ConfigureAwait(true))
                        {
                            received.Add(new SearchResultRow(SearchCategory.Groups, group.Name, $"{group.Members:N0} members", group, "Group info"));
                        }

                        break;
                    case SearchCategory.Places:
                        foreach (var place in await client.Directory.FindPlacesAsync(query, page.Ratings | DirFindFlags.DwellSort, page.Start, (sbyte)page.Topic, token).ConfigureAwait(true))
                        {
                            var subtitle = $"Traffic {place.Dwell:N0}{(place.ForSale ? ", for sale" : string.Empty)}{(place.Auction ? ", auction" : string.Empty)}";
                            received.Add(new SearchResultRow(SearchCategory.Places, place.Name, subtitle, place, "Teleport to place", "Details"));
                        }

                        break;
                    case SearchCategory.Events:
                        foreach (var searchEvent in await client.Directory.FindEventsAsync(query, page.Day, (uint)page.Topic, DirFindFlags.DateEvents | page.Ratings, page.Start, token).ConfigureAwait(true))
                        {
                            received.Add(EventRow(searchEvent));
                        }

                        break;
                    case SearchCategory.Classifieds:
                        foreach (var classified in await client.Directory.FindClassifiedsAsync(query, page.Start, (uint)page.Topic, (page.Ratings & DirFindFlags.IncludeMature) != 0, (page.Ratings & DirFindFlags.IncludeAdult) != 0, token, (page.Ratings & DirFindFlags.IncludePg) != 0).ConfigureAwait(true))
                        {
                            var subtitle = $"L${classified.PriceForListing:N0}{ClassifiedPlace.Day(", expires ", classified.ExpirationDate.ToUnixTimeSeconds())}";
                            received.Add(new SearchResultRow(SearchCategory.Classifieds, classified.Name, subtitle, classified, "Classified details"));
                        }

                        break;
                }

                var (rows, hasMore) = TakePage(received, _received);
                _received.AddRange(rows);
                Reorder();

                SetNextPage(hasMore ? page with { Start = page.Start + PageSize } : null);
                Status = Results.Count == 0
                    ? "No matches."
                    : $"{Results.Count} result{(Results.Count == 1 ? string.Empty : "s")}{(hasMore ? ", and there are more" : string.Empty)}.";
                if (isFirst)
                {
                    SelectedResult = Results.FirstOrDefault();
                }

                if (page.Category == SearchCategory.People && rows.Count > 0)
                {
                    _ = LoadPeopleImagesAsync(client, rows);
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

        /// <summary>The grid leaves the online flag of the people it lists empty, so only a set one says anything.</summary>
        internal static string PersonNote(DirectoryPerson person)
        {
            return string.Join(", ", new[] { person.Online ? "Online" : string.Empty, person.Group.Trim() }.Where(static text => text.Length > 0));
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
                    PlaceRequested?.Invoke(place);
                    break;
                case DirectoryEvent searchEvent:
                    await TeleportToEventAsync(searchEvent).ConfigureAwait(true);
                    break;
            }
        }

        /// <summary>A double click or Enter on a row: what there is to read about it. Never a teleport.</summary>
        public void OpenResult(SearchResultRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            SelectedResult = row;
            switch (row.Payload)
            {
                case DirectoryPerson person:
                    _owner.RequestResidentProfile(person.AgentId, row.Title);
                    break;
                case DirectoryPlace place:
                    PlaceRequested?.Invoke(place);
                    break;
                default:
                    PrimaryCommand.Execute(null);
                    break;
            }
        }

        private bool IsReminded(DirectoryEvent searchEvent)
        {
            return _owner.EventReminders.Contains(searchEvent.EventId);
        }

        /// <summary>Sets the reminder of the selected event, or cancels it.</summary>
        public async Task ToggleReminderAsync()
        {
            if (SelectedResult?.Payload is not DirectoryEvent searchEvent)
            {
                return;
            }

            var remind = IsReminded(searchEvent) == false;
            var starts = DateTimeOffset.FromUnixTimeSeconds(searchEvent.UnixTime);
            await _owner.SetEventReminderAsync(new EventReminder(searchEvent.EventId, searchEvent.Name, searchEvent.Date, starts), remind).ConfigureAwait(true);
            Status = remind
                ? $"You will be reminded five minutes before {searchEvent.Name}, which starts {starts.LocalDateTime:g} your time."
                : $"You will not be reminded of {searchEvent.Name}.";
            _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
        }

        private void OnRemindersChanged(object? sender, EventArgs e)
        {
            OnPropertyChanged(nameof(ShowReminderAction));
            OnPropertyChanged(nameof(ReminderLabel));
            ReminderCommand.RaiseCanExecuteChanged();
        }

        /// <summary>Shows one event by its number, for links and reminders.</summary>
        public async Task ShowEventAsync(uint eventId)
        {
            if (_owner.Client is not { } client)
            {
                return;
            }

            try
            {
                ErrorMessage = string.Empty;
                Status = "Reading the event…";
                var info = await client.Directory.GetEventInfoAsync(eventId, _owner.SessionToken).ConfigureAwait(true);
                CategoryIndex = (int)SearchCategory.Events;
                _received.Clear();
                Results.Clear();
                SetNextPage(null);
                var found = new DirectoryEvent(Guid.Empty, info.Name, info.EventId, info.Date, info.DateUtc, info.EventFlags, 0);
                Results.Add(EventRow(found));
                SelectedResult = Results[0];
                DetailText = await DescribeEventAsync(client, info).ConfigureAwait(true);
                Status = $"Event details for {info.Name}.";
            }
            catch (Exception exception)
            {
                Status = "The event could not be read.";
                ReportError(exception);
            }
        }

        // "u" is what runs now or later; a number counts days from today
        private static string EventDay(int index)
        {
            return index <= 0 ? "u" : (index - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        private static SearchResultRow EventRow(DirectoryEvent searchEvent)
        {
            return new SearchResultRow(SearchCategory.Events, searchEvent.Name, EventSubtitle(searchEvent), searchEvent, "Event details", "Teleport to event");
        }

        private static string EventSubtitle(DirectoryEvent searchEvent)
        {
            var starts = DateTimeOffset.FromUnixTimeSeconds(searchEvent.UnixTime).LocalDateTime;
            // DirEventsReply's flags hold the rating: 0 General, 1 Moderate, 2 Adult (llpaneldirbrowser.cpp:629-638)
            var rating = searchEvent.EventFlags switch
            {
                1 => ", Moderate",
                2 => ", Adult",
                _ => string.Empty,
            };
            return $"{searchEvent.Date} Second Life time, {starts:g} your time{rating}";
        }

        private async Task<string> DescribeEventAsync(SecondLifeClient client, DirectoryEventInfo info)
        {
            // The grid gives the creator's id here
            var creator = info.Creator;
            if (Guid.TryParse(creator, out var creatorId) && creatorId != Guid.Empty)
            {
                try
                {
                    var name = await client.Names.ResolveAgentNameAsync(creatorId, _owner.SessionToken).ConfigureAwait(true);
                    creator = _owner.RlvNameFor(creatorId, name.FullName);
                }
                catch (Exception) when (_owner.SessionToken.IsCancellationRequested == false)
                {
                    creator = "(name not available)";
                }
            }

            var starts = DateTimeOffset.FromUnixTimeSeconds(info.DateUtc).LocalDateTime;
            return $"{info.Name}\nBy {creator}\n{info.Date} Second Life time, {starts:g} your time\nRegion: {info.SimName}\n{info.Description}";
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

        private static string FormatParcel(Protocol.Wire.ParcelInfo info)
        {
            return $"{info.Name}\nRegion: {info.SimName}\nDescription: {info.Description}\nArea: {info.ActualArea:N0} square meters\nDwell: {info.Dwell:N1}";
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
                DetailText = await DescribeEventAsync(client, info).ConfigureAwait(true);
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
                DetailText = await DescribeEventAsync(client, info).ConfigureAwait(true);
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

        private Task ShowClassifiedDetailsAsync(DirectoryClassified classified)
        {
            return _owner.ShowClassifiedAsync?.Invoke(classified.ClassifiedId, true) ?? Task.CompletedTask;
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
            _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
        }
    }
}
