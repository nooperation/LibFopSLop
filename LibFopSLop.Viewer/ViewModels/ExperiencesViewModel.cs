using System.Collections.ObjectModel;
using System.Globalization;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One experience in a list: name, maturity and the row the profile opens from.</summary>
    public sealed class ExperienceItem(Guid id, string name, string description, string maturity)
    {
        public Guid Id { get; } = id;
        public string Name { get; } = name;
        public string Description { get; } = description;
        public string Maturity { get; } = maturity;
        public bool HasMaturity => Maturity.Length > 0;
        public string AccessibleName => Maturity.Length == 0 ? Name : $"{Name}, {Maturity}";

        public override string ToString() => AccessibleName;
    }

    /// <summary>One Experience log row (<c>LLPanelExperienceLog</c>): time, experience, event, object, parcel, repeat count.</summary>
    public sealed class ExperienceEventItem : ObservableObject
    {
        private string _time;
        private int _count = 1;
        private string _experienceName;

        public ExperienceEventItem(Guid experienceId, string experienceName, int permission, string eventText, string objectName, string parcelName, Guid ownerId, string time)
        {
            ExperienceId = experienceId;
            _experienceName = experienceName;
            Permission = permission;
            EventText = eventText;
            ObjectName = objectName;
            ParcelName = parcelName;
            OwnerId = ownerId;
            _time = time;
        }

        public override string ToString() => Summary;

        public Guid ExperienceId { get; }
        public int Permission { get; }
        public string EventText { get; }
        public string ObjectName { get; }
        public string ParcelName { get; }
        public Guid OwnerId { get; }

        public string ExperienceName
        {
            get => _experienceName;
            set
            {
                if (SetProperty(ref _experienceName, value))
                {
                    OnPropertyChanged(nameof(Summary));
                }
            }
        }

        public string Time
        {
            get => _time;
            set
            {
                if (SetProperty(ref _time, value))
                {
                    OnPropertyChanged(nameof(Summary));
                }
            }
        }

        public int Count
        {
            get => _count;
            set
            {
                if (SetProperty(ref _count, value))
                {
                    OnPropertyChanged(nameof(Summary));
                }
            }
        }

        public string Summary => Count > 1
            ? $"{Time}  {EventText}: {ExperienceName} ({ObjectName}, {ParcelName}) x{Count}"
            : $"{Time}  {EventText}: {ExperienceName} ({ObjectName}, {ParcelName})";
    }

    /// <summary>
    /// Experiences floater (XP1, <c>LLFloaterExperiences</c>, llfloaterexperiences.cpp:60-158): Search, Allowed, Blocked,
    /// Admin, Contributor and Owned lists plus the event log; each list row opens the experience profile.
    /// </summary>
    public sealed class ExperiencesViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private string _status = string.Empty;
        private string _searchText = string.Empty;
        private int _searchPage;
        private bool _canPurchase;
        private bool _hasNextSearchPage;
        private ExperienceItem? _selected;

        public ExperiencesViewModel(MainViewModel owner)
        {
            _owner = owner;
            RefreshCommand = new AsyncRelayCommand(RefreshAsync);
            SearchCommand = new AsyncRelayCommand(() => SearchAsync(0), () => string.IsNullOrWhiteSpace(SearchText) == false);
            NextPageCommand = new AsyncRelayCommand(() => SearchAsync(_searchPage + 1), () => _hasNextSearchPage);
            PreviousPageCommand = new AsyncRelayCommand(() => SearchAsync(_searchPage - 1), () => _searchPage > 0);
            ClearLogCommand = new RelayCommand(() => _owner.ExperienceEvents.Clear());
        }

        public ObservableCollection<ExperienceItem> SearchResults { get; } = [];
        public ObservableCollection<ExperienceItem> Allowed { get; } = [];
        public ObservableCollection<ExperienceItem> Blocked { get; } = [];
        public ObservableCollection<ExperienceItem> Admin { get; } = [];
        public ObservableCollection<ExperienceItem> Contributor { get; } = [];
        public ObservableCollection<ExperienceItem> Owned { get; } = [];
        public ObservableCollection<ExperienceEventItem> Events => _owner.ExperienceEvents;

        public AsyncRelayCommand RefreshCommand { get; }
        public AsyncRelayCommand SearchCommand { get; }
        public AsyncRelayCommand NextPageCommand { get; }
        public AsyncRelayCommand PreviousPageCommand { get; }
        public RelayCommand ClearLogCommand { get; }

        public string Status
        {
            get => _status;
            private set => SetProperty(ref _status, value);
        }

        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                {
                    SearchCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public int SearchPage => _searchPage;

        /// <summary>The service offered acquiring an experience (the AgentExperiences <c>purchase</c> key).</summary>
        public bool CanPurchase
        {
            get => _canPurchase;
            private set => SetProperty(ref _canPurchase, value);
        }

        public ExperienceItem? Selected
        {
            get => _selected;
            set => SetProperty(ref _selected, value);
        }

        public async Task RefreshAsync()
        {
            if (_owner.Client is not { } client)
            {
                Status = "Not connected.";
                return;
            }

            Status = "Loading experiences…";
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var lists = await client.Experiences.GetAllowedAsync(timeout.Token).ConfigureAwait(true);
                var admin = await ReadOrEmptyAsync(() => client.Experiences.GetAdminAsync(timeout.Token)).ConfigureAwait(true);
                var contributor = await ReadOrEmptyAsync(() => client.Experiences.GetCreatorAsync(timeout.Token)).ConfigureAwait(true);
                GridHttp.AgentExperienceAcquireResult? agent = null;
                try
                {
                    agent = await client.Experiences.GetAgentStateAsync(timeout.Token).ConfigureAwait(true);
                }
                catch (Exception error) when (error is HttpRequestException or InvalidOperationException or FormatException)
                {
                }

                var owned = agent?.Experiences is { Count: > 0 } agentOwned ? agentOwned : lists.Owned;
                CanPurchase = agent?.CanPurchase == true;
                var everyId = lists.Experiences.Concat(lists.Blocked).Concat(admin).Concat(contributor).Concat(owned).Distinct().ToArray();
                await _owner.ResolveExperiencesAsync(everyId, timeout.Token).ConfigureAwait(true);
                Fill(Allowed, lists.Experiences);
                Fill(Blocked, lists.Blocked);
                Fill(Admin, admin);
                Fill(Contributor, contributor);
                Fill(Owned, owned);
                Status = string.Create(CultureInfo.CurrentCulture,
                    $"{Allowed.Count} allowed, {Blocked.Count} blocked, {Admin.Count} admin, {Contributor.Count} contributor, {Owned.Count} owned.");
            }
            catch (Exception error) when (error is HttpRequestException or InvalidOperationException or OperationCanceledException or FormatException)
            {
                Status = "Experiences could not be loaded: " + error.Message;
            }
        }

        public async Task SearchAsync(int page)
        {
            if (_owner.Client is not { } client || string.IsNullOrWhiteSpace(SearchText) || page < 0)
            {
                return;
            }

            Status = "Searching…";
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var rows = await client.Experiences.SearchAsync(SearchText.Trim(), page, timeout.Token).ConfigureAwait(true);
                _owner.RememberExperiences(rows);
                SearchResults.Clear();
                foreach (var row in rows)
                {
                    SearchResults.Add(_owner.ToExperienceItem(row));
                }

                _searchPage = page;
                // The service pages by ExperienceSearchPageSize; a full page may have a next one (LLPanelExperiencePicker).
                _hasNextSearchPage = rows.Count >= GridHttp.ExperienceSearchPageSize;
                OnPropertyChanged(nameof(SearchPage));
                NextPageCommand.RaiseCanExecuteChanged();
                PreviousPageCommand.RaiseCanExecuteChanged();
                Status = rows.Count == 0 ? "No experiences found." : string.Create(CultureInfo.CurrentCulture, $"Page {page + 1}: {rows.Count} experiences.");
            }
            catch (Exception error) when (error is HttpRequestException or InvalidOperationException or OperationCanceledException or FormatException)
            {
                Status = "Search failed: " + error.Message;
            }
        }

        private void Fill(ObservableCollection<ExperienceItem> target, IReadOnlyList<Guid> ids)
        {
            target.Clear();
            foreach (var id in ids)
            {
                target.Add(_owner.ExperienceItemFor(id));
            }
        }

        private static async Task<IReadOnlyList<Guid>> ReadOrEmptyAsync(Func<Task<IReadOnlyList<Guid>>> read)
        {
            try
            {
                return await read().ConfigureAwait(true);
            }
            catch (Exception error) when (error is HttpRequestException or InvalidOperationException or FormatException)
            {
                return [];
            }
        }
    }

    /// <summary>
    /// Experience profile (<c>LLFloaterExperienceProfile::refreshExperience</c>, llfloaterexperienceprofile.cpp:304-460):
    /// name, logo, description, location SLURL, marketplace, owner, group, maturity, grid/land scope, privileged, and the
    /// resident's Allow/Block/Forget preference.
    /// </summary>
    public sealed class ExperienceProfileViewModel : ObservableObject
    {
        public const int PropertyInvalid = 1 << 0;
        public const int PropertyPrivileged = 1 << 3;
        public const int PropertyGrid = 1 << 4;
        public const int PropertyPrivate = 1 << 5;
        public const int PropertyDisabled = 1 << 6;
        public const int PropertySuspended = 1 << 7;

        private readonly MainViewModel _owner;
        private string _name = string.Empty;
        private string _description = string.Empty;
        private string _location = string.Empty;
        private string _marketplace = string.Empty;
        private string _ownerName = string.Empty;
        private string _groupName = string.Empty;
        private string _maturity = string.Empty;
        private string _scope = string.Empty;
        private string _preference = string.Empty;
        private string _status = string.Empty;
        private string _flags = string.Empty;
        private Guid _ownerId;
        private Guid _groupId;
        private Guid _logoId;
        private bool _privileged;

        public ExperienceProfileViewModel(MainViewModel owner, Guid experienceId)
        {
            _owner = owner;
            ExperienceId = experienceId;
            AllowCommand = new AsyncRelayCommand(() => SetPreferenceAsync("Allow"), () => _privileged == false && _preference != "Allow");
            BlockCommand = new AsyncRelayCommand(() => SetPreferenceAsync("Block"), () => _privileged == false && _preference != "Block");
            ForgetCommand = new AsyncRelayCommand(() => SetPreferenceAsync(null), () => _privileged == false && _preference.Length > 0);
            OpenOwnerCommand = new RelayCommand(() => _owner.RequestResidentProfile(_ownerId, OwnerName), () => _ownerId != Guid.Empty);
            OpenGroupCommand = new RelayCommand(() => _owner.RequestGroupInfo(_groupId, GroupName), () => _groupId != Guid.Empty);
            TeleportCommand = new AsyncRelayCommand(TeleportAsync, () => ExperienceLocation.TryParse(Location, out _));
        }

        public Guid ExperienceId { get; }
        public AsyncRelayCommand AllowCommand { get; }
        public AsyncRelayCommand BlockCommand { get; }
        public AsyncRelayCommand ForgetCommand { get; }
        public RelayCommand OpenOwnerCommand { get; }
        public RelayCommand OpenGroupCommand { get; }
        public AsyncRelayCommand TeleportCommand { get; }

        public string Name { get => _name; private set => SetProperty(ref _name, value); }
        public string Description { get => _description; private set => SetProperty(ref _description, value); }
        public string Location
        {
            get => _location;
            private set
            {
                if (SetProperty(ref _location, value))
                {
                    OnPropertyChanged(nameof(HasLocation));
                }
            }
        }

        public string Marketplace
        {
            get => _marketplace;
            private set
            {
                if (SetProperty(ref _marketplace, value))
                {
                    OnPropertyChanged(nameof(HasMarketplace));
                }
            }
        }

        /// <summary>The official hides the location and marketplace panels when empty (refreshExperience).</summary>
        public bool HasLocation => _location.Length > 0;

        public bool HasMarketplace => _marketplace.Length > 0;
        public string OwnerName { get => _ownerName; private set => SetProperty(ref _ownerName, value); }
        public string GroupName { get => _groupName; private set => SetProperty(ref _groupName, value); }
        public string Maturity { get => _maturity; private set => SetProperty(ref _maturity, value); }
        public string Scope { get => _scope; private set => SetProperty(ref _scope, value); }
        public string Flags { get => _flags; private set => SetProperty(ref _flags, value); }
        public Guid LogoId { get => _logoId; private set => SetProperty(ref _logoId, value); }
        public string Slurl => $"secondlife:///app/experience/{ExperienceId:D}/profile";
        public bool HasGroup => _groupId != Guid.Empty;
        public bool Privileged => _privileged;

        /// <summary>"Allow", "Block" or empty (no preference); the official shows the matching button state.</summary>
        public string Preference
        {
            get => _preference;
            private set
            {
                if (SetProperty(ref _preference, value))
                {
                    OnPropertyChanged(nameof(PreferenceText));
                    AllowCommand.RaiseCanExecuteChanged();
                    BlockCommand.RaiseCanExecuteChanged();
                    ForgetCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string PreferenceText => _privileged
            ? "Privileged experience: always allowed."
            : Preference switch
            {
                "Allow" => "You allow this experience.",
                "Block" => "You block this experience.",
                _ => "No preference set; the experience asks before taking permissions.",
            };

        public string Status { get => _status; private set => SetProperty(ref _status, value); }

        public async Task LoadAsync()
        {
            if (_owner.Client is not { } client)
            {
                Status = "Not connected.";
                return;
            }

            Status = "Loading…";
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var row = await client.Experiences.GetAsync(ExperienceId, timeout.Token).ConfigureAwait(true);
                if (row is null)
                {
                    Status = "This experience was not found.";
                    return;
                }

                _owner.RememberExperiences([row]);
                Apply(row);
                if (_privileged == false)
                {
                    Preference = NormalizePreference(await client.Experiences.GetPreferenceAsync(ExperienceId, timeout.Token).ConfigureAwait(true));
                }

                await ResolveNamesAsync(client, timeout.Token).ConfigureAwait(true);
                Status = string.Empty;
            }
            catch (Exception error) when (error is HttpRequestException or InvalidOperationException or OperationCanceledException or FormatException)
            {
                Status = "The experience could not be loaded: " + error.Message;
            }
        }

        internal void Apply(ExperienceRow row)
        {
            var fields = row.Fields.Entries;
            Name = row.Name;
            Description = row.Description;
            Location = ExperienceFields.String(fields, "slurl");
            _ownerId = ExperienceFields.Uuid(fields, "agent_id");
            _groupId = ExperienceFields.Uuid(fields, "group_id");
            var properties = ExperienceFields.Integer(fields, "properties");
            _privileged = (properties & PropertyPrivileged) != 0;
            Maturity = ExperienceFields.MaturityText(ExperienceFields.Integer(fields, "maturity"));
            Scope = (properties & PropertyGrid) != 0 ? "Grid-wide" : "Land-scope";
            var flags = new List<string>();
            if ((properties & PropertyPrivileged) != 0)
            {
                flags.Add("Privileged");
            }

            if ((properties & PropertyDisabled) != 0)
            {
                flags.Add("Disabled");
            }

            if ((properties & PropertySuspended) != 0)
            {
                flags.Add("Suspended");
            }

            if ((properties & PropertyPrivate) != 0)
            {
                flags.Add("Private");
            }

            Flags = string.Join(", ", flags);
            var (marketplace, logo) = ExperienceFields.Metadata(ExperienceFields.String(fields, "extended_metadata"));
            Marketplace = marketplace;
            LogoId = logo;
            OnPropertyChanged(nameof(HasGroup));
            OnPropertyChanged(nameof(Privileged));
            OnPropertyChanged(nameof(PreferenceText));
            OpenOwnerCommand.RaiseCanExecuteChanged();
            OpenGroupCommand.RaiseCanExecuteChanged();
            TeleportCommand.RaiseCanExecuteChanged();
            AllowCommand.RaiseCanExecuteChanged();
            BlockCommand.RaiseCanExecuteChanged();
            ForgetCommand.RaiseCanExecuteChanged();
        }

        private async Task ResolveNamesAsync(SecondLifeClient client, CancellationToken token)
        {
            if (_ownerId != Guid.Empty)
            {
                try
                {
                    OwnerName = (await client.Names.ResolveAgentNameAsync(_ownerId, token).ConfigureAwait(true)).FullName;
                }
                catch (Exception error) when (error is HttpRequestException or InvalidOperationException or TimeoutException)
                {
                    OwnerName = _ownerId.ToString("D");
                }
            }

            if (_groupId != Guid.Empty)
            {
                try
                {
                    var groups = await client.Names.ResolveGroupNamesAsync([_groupId], token).ConfigureAwait(true);
                    GroupName = groups.FirstOrDefault()?.Name ?? _groupId.ToString("D");
                }
                catch (Exception error) when (error is HttpRequestException or InvalidOperationException or TimeoutException)
                {
                    GroupName = _groupId.ToString("D");
                }
            }
        }

        private async Task SetPreferenceAsync(string? permission)
        {
            if (_owner.Client is not { } client)
            {
                return;
            }

            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var applied = permission is null
                    ? await client.Experiences.ForgetPreferenceAsync(ExperienceId, timeout.Token).ConfigureAwait(true)
                    : await client.Experiences.SetPreferenceAsync(ExperienceId, permission, timeout.Token).ConfigureAwait(true);
                Preference = NormalizePreference(applied);
                Status = permission is null ? "Preference forgotten." : $"Preference set to {permission}.";
                _owner.NotifyExperiencePreferenceChanged(ExperienceId);
                Services.DiagnosticsHub.Record("experiences", "Experience preference changed.", new { experience = ExperienceId, requested = permission ?? "Forget", applied = Preference });
            }
            catch (Exception error) when (error is HttpRequestException or InvalidOperationException or OperationCanceledException or FormatException)
            {
                Status = "The preference could not be changed: " + error.Message;
            }
        }

        private async Task TeleportAsync()
        {
            if (ExperienceLocation.TryParse(Location, out var location))
            {
                await _owner.TeleportToRegionPointAsync(location.Region, location.X, location.Y, location.Z).ConfigureAwait(true);
            }
        }

        private static string NormalizePreference(string? value) => value switch
        {
            null => string.Empty,
            _ when value.Equals("Allow", StringComparison.OrdinalIgnoreCase) => "Allow",
            _ when value.Equals("Block", StringComparison.OrdinalIgnoreCase) => "Block",
            _ => string.Empty,
        };
    }

    /// <summary>Field readers for experience service rows, tolerant of the integer/string/uuid encodings the service mixes.</summary>
    internal static class ExperienceFields
    {
        public static string String(IReadOnlyDictionary<string, LlsdXml.Value> fields, string key) =>
            fields.TryGetValue(key, out var value) ? value switch
            {
                LlsdXml.Scalar<string> text => text.Data,
                LlsdXml.Scalar<Uri> uri => uri.Data.OriginalString,
                LlsdXml.Undefined => string.Empty,
                _ => value.ToString() ?? string.Empty,
            } : string.Empty;

        public static Guid Uuid(IReadOnlyDictionary<string, LlsdXml.Value> fields, string key) =>
            fields.TryGetValue(key, out var value) ? value switch
            {
                LlsdXml.Scalar<Guid> uuid => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParse(text.Data, out var parsed) => parsed,
                _ => Guid.Empty,
            } : Guid.Empty;

        public static int Integer(IReadOnlyDictionary<string, LlsdXml.Value> fields, string key) =>
            fields.TryGetValue(key, out var value) ? value switch
            {
                LlsdXml.Scalar<int> number => number.Data,
                LlsdXml.Scalar<uint> number => (int)number.Data,
                LlsdXml.Scalar<double> real => (int)real.Data,
                LlsdXml.Scalar<string> text when int.TryParse(text.Data, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
                _ => 0,
            } : 0;

        /// <summary>LLFloaterExperienceProfile::setMaturityString: the simulator access bytes PG 13, Mature 21, Adult 42.</summary>
        public static string MaturityText(int maturity) => maturity switch
        {
            >= 42 => "Adult",
            >= 21 => "Moderate",
            >= 13 => "General",
            _ => string.Empty,
        };

        /// <summary>extended_metadata is an LLSD XML string with <c>marketplace</c> and <c>logo</c> (refreshExperience).</summary>
        public static (string Marketplace, Guid Logo) Metadata(string xml)
        {
            if (string.IsNullOrWhiteSpace(xml))
            {
                return (string.Empty, Guid.Empty);
            }

            try
            {
                if (LlsdXml.Read(XDocument.Parse(xml)) is LlsdXml.Map map)
                {
                    return (String(map.Entries, "marketplace"), Uuid(map.Entries, "logo"));
                }
            }
            catch (Exception error) when (error is System.Xml.XmlException or FormatException or LlsdXml.ParseException)
            {
            }

            return (string.Empty, Guid.Empty);
        }
    }

    /// <summary>Region name and position from an experience location (a SLURL, maps URL or "Region/x/y/z").</summary>
    internal readonly record struct ExperienceLocation(string Region, double X, double Y, double Z)
    {
        private static readonly string[] s_prefixes =
        [
            "secondlife:///app/teleport/",
            "secondlife://",
            "https://maps.secondlife.com/secondlife/",
            "http://maps.secondlife.com/secondlife/",
            "https://slurl.com/secondlife/",
            "http://slurl.com/secondlife/",
        ];

        public static bool TryParse(string? text, out ExperienceLocation location)
        {
            location = default;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            var rest = text.Trim();
            foreach (var prefix in s_prefixes)
            {
                if (rest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    rest = rest[prefix.Length..];
                    break;
                }
            }

            var parts = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                return false;
            }

            var region = Uri.UnescapeDataString(parts[0]).Trim();
            if (region.Length == 0 || region.Contains(':'))
            {
                return false;
            }

            location = new ExperienceLocation(region, Coordinate(parts, 1, 128), Coordinate(parts, 2, 128), Coordinate(parts, 3, 0));
            return true;

            static double Coordinate(string[] parts, int index, double fallback) =>
                parts.Length > index && double.TryParse(parts[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;
        }
    }
}
